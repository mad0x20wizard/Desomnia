using Autofac;
using MadWizard.Desomnia.Configuration;
using MadWizard.Desomnia.Configuration.Xml;
using MadWizard.Desomnia.Network.Address;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Demand;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Watch;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PacketDotNet;
using System.Net;
using System.Collections.Concurrent;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class DemandRequestMatchingTests
{
    private sealed class RegistrationModule : Module
    {
        public void Register(ContainerBuilder builder) => Load(builder, new ModuleConfig<NetworkMonitorConfig>());
    }

    private sealed class HttpContextRule : FilterRule<IHTTPFilterContext>
    {
        public override bool Matches(IHTTPFilterContext context) => true;
    }

    private sealed class UdpPayloadRule : FilterRule<IIPServicePayloadFilterContext>
    {
        public List<string> EvaluatedPayloads { get; } = [];

        public override bool Matches(IIPServicePayloadFilterContext context)
        {
            var payload = System.Text.Encoding.ASCII.GetString(context.PayloadData);
            EvaluatedPayloads.Add(payload);
            return payload == "allowed";
        }
    }

    private sealed class TestWatch : NetworkHostWatch
    {
        public bool Online { get; set; }
        public override bool IsOnline => Online;
    }

    private sealed class Fixture : IDisposable
    {
        public IContainer Container { get; }
        public ILifetimeScope Scope { get; }
        public TestWatch Watch { get; }
        public int CoordinatorCreations { get; private set; }
        public List<DemandRequest> Requests { get; } = [];
        public ConcurrentQueue<string> Errors { get; } = [];
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<DemandRequest, TaskCompletionSource> _finished = new();

        // Pause background evaluation at its logging scope so matching tests can
        // enqueue an exact history before letting the real request worker run.
        private sealed class RequestLogger(Fixture fixture) : ILogger<DemandRequestCoordinator>
        {
            public bool IsEnabled(LogLevel level) => true;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            {
                if (state is IEnumerable<KeyValuePair<string, object>> values
                    && values.FirstOrDefault(pair => pair.Key == "Request").Value is DemandRequest request)
                {
                    fixture._resume.Task.GetAwaiter().GetResult();
                    return new CompletionScope(fixture._finished[request]);
                }
                return null;
            }
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (level >= LogLevel.Error)
                    fixture.Errors.Enqueue(formatter(state, exception));
            }
        }
        private sealed class CompletionScope(TaskCompletionSource completion) : IDisposable
        {
            public void Dispose() => completion.TrySetResult();
        }

        public DemandRequest? Dispatch(INetworkCapture capture, FlowDirection direction = FlowDirection.Inbound)
        {
            int previous = Requests.Count;
            Watch.Coordinator.Process(capture, direction);
            return Requests.Count > previous ? Requests[^1] : null;
        }

        public void Resume() => _resume.TrySetResult();
        public Task Finished(DemandRequest request) => _finished[request].Task.WaitAsync(TimeSpan.FromSeconds(5));

        public Fixture(int parallel = 8, int timeout = 1000)
        {
            var network = new NetworkSegment()
            {
                Logger = NullLogger<NetworkSegment>.Instance,
                Device = null!, LocalRange = null!
            };
            var host = new NetworkHost("target") { Network = network };
            var builder = new ContainerBuilder();
            new RegistrationModule().Register(builder);
            builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
            builder.Register(_ =>
            {
                CoordinatorCreations++;
                return new RequestLogger(this);
            }).As<ILogger<DemandRequestCoordinator>>();
            builder.RegisterInstance(new AddressMappingService(null!)
            {
                Logger = NullLogger<AddressMappingService>.Instance,
                Network = network, Device = null!, Monitor = null!
            });
            builder.RegisterType<DemandRequest>().InstancePerRequest().OnActivated(args =>
            {
                Requests.Add(args.Instance);
                _finished[args.Instance] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            });
            Container = builder.Build();
            Scope = Container.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkHostLifetimeScopeTag,
                builder => builder.RegisterInstance(host));
            Watch = new TestWatch
            {
                Host = host, Network = network, Scope = Scope, Device = null!,
                Logger = NullLogger<NetworkHostWatch>.Instance,
                AdvertiseOptions = default, HandoffOptions = default,
                DemandOptions = new() { Parallel = parallel, Timeout = TimeSpan.FromMilliseconds(timeout) },
                Parser = new DefaultFilterContextParser(), Filter = new(() => new RuleFilter([]))
            };
        }

        public NetworkServiceWatch AddService(ushort port = 80, bool http = false,
            IPProtocol protocol = IPProtocol.TCP, FilterRule[]? rules = null)
        {
            // A service-local parser is supplied to its watch; requests still use the host scope.
            var scope = Scope.BeginLifetimeScope(builder =>
                builder.RegisterInstance<IFilterContextParser>(http ? new HTTPFilterContextParser() : new DefaultFilterContextParser()));
            var watch = new NetworkServiceWatch(new NetworkService("service", new(protocol, port)) { Properties = new Dictionary<string, string>() })
            {
                Parser = scope.Resolve<IFilterContextParser>(),
                Filter = new(() => new RuleFilter(rules ?? (http ? [new HttpContextRule { Type = FilterRuleType.Must }] : [])))
            };
            Watch.Host.AddService(watch.Service);
            watch.Demand += _ => Task.CompletedTask;
            Watch.StartTracking(watch, adopt: false);
            return watch;
        }

        public void Dispose()
        {
            Watch.Dispose();
            Resume();
            Task.WhenAll(_finished.Values.Select(completion => completion.Task)).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Scope.Dispose();
            Container.Dispose();
        }
    }

    private static EthernetCapture Tcp(ushort sourcePort = 50000, ushort targetPort = 80, string target = "192.0.2.20")
        => new(new EthernetPacket(FilterParserPackets.PeerMac, FilterParserPackets.WatchedMac, EthernetType.IPv4)
        {
            PayloadPacket = new IPv4Packet(FilterParserPackets.Peer, IPAddress.Parse(target))
            {
                PayloadPacket = new TcpPacket(sourcePort, targetPort) { Synchronize = true, SequenceNumber = 100 }
            }
        }.MakeCopy());

    [Fact]
    public async Task CoordinatorIsLazyUntilTrafficIsObserved()
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        var service = fixture.AddService();

        await fixture.Watch.StartWatch();
        Assert.False(fixture.Watch.HasOngoingRequests);
        Assert.Equal(0, fixture.CoordinatorCreations);
        fixture.Dispatch(FilterParserPackets.Tcp(100, "out", outbound: true), FlowDirection.Outbound);
        fixture.Dispatch(FilterParserPackets.Tcp(100, "in"));
        Assert.True(fixture.Watch.StopTracking(service));
        await fixture.Watch.StopWatch(gracefully: false);
        fixture.Watch.Dispose();

        Assert.Equal(1, fixture.CoordinatorCreations);
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public void CoordinatorBelongsToTheHostScopeAndIsSharedWithItsServices()
    {
        using var fixture = new Fixture();
        Assert.Equal(0, fixture.CoordinatorCreations);
        var coordinator = fixture.Watch.Coordinator;

        Assert.Same(coordinator, fixture.Watch.Coordinator);
        Assert.Same(coordinator, fixture.Scope.Resolve<DemandRequestCoordinator>());
        using var service = fixture.Scope.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkServiceLifetimeScopeTag);
        Assert.Same(coordinator, service.Resolve<DemandRequestCoordinator>());

        using var otherScope = fixture.Container.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkHostLifetimeScopeTag);
        var otherWatch = new TestWatch
        {
            Host = fixture.Watch.Host, Scope = otherScope, Network = fixture.Watch.Network, Device = null!,
            Logger = NullLogger<NetworkHostWatch>.Instance,
            AdvertiseOptions = default, HandoffOptions = default, DemandOptions = default,
            Filter = new(() => new RuleFilter([])), Parser = new DefaultFilterContextParser()
        };
        Assert.NotSame(coordinator, otherWatch.Coordinator);
        Assert.Equal(2, fixture.CoordinatorCreations);
    }

    [Fact]
    public async Task HostScopeDisposalCancelsAnUnfinishedRequest()
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        var coordinator = fixture.Watch.Coordinator;
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        var execution = fixture.Finished(request);
        fixture.Resume();
        Assert.False(execution.IsCompleted);

        fixture.Scope.Dispose();
        await execution.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(DemandResult.Cancelled, request.Result);
        Assert.False(fixture.Watch.HasOngoingRequests);
        Assert.Null(fixture.Dispatch(Tcp()));
    }

    [Fact]
    public async Task CaptureDispatchExecutesDemandAndClosesItsRequestScope()
    {
        using var fixture = new Fixture();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ILifetimeScope? requestScope = null;
        DemandRequest? request = null;
        int demands = 0;
        fixture.Scope.ChildLifetimeScopeBeginning += (_, args) => requestScope = args.LifetimeScope;
        fixture.Watch.Demand += @event =>
        {
            demands++;
            Assert.IsType<DemandEvent>(@event);
            Assert.NotNull(requestScope);
            request = requestScope.Resolve<DemandRequest>();
            // The coordinator already registered its cleanup before the event is invoked.
            requestScope.CurrentScopeEnding += (_, _) => closed.TrySetResult();
            return Task.CompletedTask;
        };

        fixture.Dispatch(Tcp());
        fixture.Resume();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, demands);
        Assert.NotNull(request);
        Assert.Equal(DemandResult.Valid, request.Result);
        Assert.False(fixture.Watch.HasOngoingRequests);
        Assert.Equal(1, fixture.CoordinatorCreations);
    }

    [Theory]
    [InlineData(50001, 80, "192.0.2.20", false)]
    [InlineData(50000, 81, "192.0.2.20", false)]
    [InlineData(50000, 80, "192.0.2.21", false)]
    [InlineData(50001, 80, "192.0.2.20", true)]
    [InlineData(50000, 81, "192.0.2.20", true)]
    [InlineData(50000, 80, "192.0.2.21", true)]
    public void DifferentEndpointsCreateSeparateRequests(ushort sourcePort, ushort targetPort, string target, bool services)
    {
        using var fixture = new Fixture();
        if (services)
        {
            fixture.AddService(80);
            fixture.AddService(81);
        }
        var first = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        var capture = Tcp(sourcePort, targetPort, target);
        var second = Assert.IsType<DemandRequest>(fixture.Dispatch(capture));

        Assert.NotSame(first, second);
        Assert.False(first.Matches(capture));
        Assert.True(second.Matches(capture));
        Assert.Equal(first.Number + 1, second.Number);
        Assert.Null(fixture.Dispatch(capture));
    }

    [Fact]
    public void ParallelLimitRemainsHostWideAcrossServices()
    {
        using var fixture = new Fixture(parallel: 1);
        fixture.AddService(80);
        fixture.AddService(81);
        var first = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        Assert.Null(fixture.Dispatch(Tcp(targetPort: 81)));

        ((IDisposable)first).Dispose();
        Assert.NotNull(fixture.Dispatch(Tcp(targetPort: 81)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddressResolutionContinuesInTheSameRequest(bool ipv6)
    {
        using var fixture = new Fixture();
        fixture.AddService();
        INetworkCapture resolution = ipv6
            ? new EthernetCapture(new EthernetPacket(FilterParserPackets.PeerMac, FilterParserPackets.WatchedMac, EthernetType.IPv6)
            {
                PayloadPacket = new IPv6Packet(IPAddress.Parse("2001:db8::10"), IPAddress.Parse("ff02::1:ff00:20"))
                    .WithNDPNeighborSolicitation(IPAddress.Parse("2001:db8::20"), FilterParserPackets.PeerMac)
            }.MakeCopy())
            : FilterParserPackets.Arp();
        int scopes = 0;
        fixture.Scope.ChildLifetimeScopeBeginning += (_, _) => scopes++;
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(resolution));
        var syn = FilterParserPackets.Tcp(100, syn: true, ipv6: ipv6);

        Assert.True(request.InAddressResolution);
        Assert.Null(fixture.Dispatch(syn));
        Assert.False(request.InAddressResolution);
        Assert.Equal(syn.SourceEndPoint, request.SourceEndPoint);
        Assert.Equal(syn.TargetEndPoint, request.TargetEndPoint);
        Assert.Equal(1, request.Number);
        Assert.Equal(1, scopes);

        fixture.Resume();
        await fixture.Finished(request);
        Assert.Equal(new[] { resolution, syn }, request.ToArray());
        Assert.IsAssignableFrom<IIPServiceFilterContext>(fixture.Watch.Parser.CreateContext(request.ToArray(), FlowDirection.Inbound));
    }

    [Fact]
    public async Task SynRetriesJoinButANewAttemptDoesNotMixItsHistory()
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        var syn = FilterParserPackets.Tcp(100, syn: true);
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(syn));
        Assert.Null(fixture.Dispatch(syn));
        Assert.Null(fixture.Dispatch(FilterParserPackets.Tcp(200, syn: true)));
        var headers = FilterParserPackets.Tcp(101, "GET / HTTP/1.1\r\nHost: test\r\n\r\n");
        Assert.Null(fixture.Dispatch(headers));
        Assert.Single(fixture.Requests);

        fixture.Resume();
        await fixture.Finished(request);
        Assert.Equal(DemandResult.Valid, request.Result);
        Assert.Equal(new[] { syn, syn, headers }, request.ToArray());
    }

    [Fact]
    public async Task HttpServiceUsesItsParserAndCountsTheReconstructedPayloadOnce()
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        fixture.AddService(81);
        const string headers = "GET / HTTP/1.1\r\nHost: test\r\n";
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(FilterParserPackets.Tcp(100, syn: true)));
        var execution = fixture.Finished(request);
        fixture.Resume();

        Assert.False(execution.IsCompleted);
        Assert.Null(fixture.Dispatch(FilterParserPackets.Tcp(101, headers)));
        Assert.Null(fixture.Dispatch(FilterParserPackets.Tcp(101 + (uint)headers.Length, "\r\n")));
        await execution.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(DemandResult.Valid, request.Result);
        Assert.IsAssignableFrom<IHTTPFilterContext>(new HTTPFilterContextParser().CreateContext(request.ToArray(), FlowDirection.Inbound));
        var usage = Assert.IsType<NetworkHostUsage>(Assert.Single(fixture.Watch.Inspect(TimeSpan.FromSeconds(1))));
        Assert.Equal(headers.Length + 2, usage.Bytes);
        Assert.Equal(headers.Length + 2, Assert.Single(usage.Tokens.OfType<NetworkServiceUsage>()).Bytes);
        var ordinary = fixture.Watch.FindServiceWatch(new(IPProtocol.TCP, 81))!.CreateContext([FilterParserPackets.Tcp(100, "ordinary payload", servicePort: 81)]);
        Assert.IsAssignableFrom<IIPServicePayloadFilterContext>(ordinary);
        Assert.IsNotAssignableFrom<IHTTPFilterContext>(ordinary);
    }

    [Fact]
    public async Task UdpIsIndependentOfTcpAndUsesTheSameRequestLifecycle()
    {
        using var fixture = new Fixture();
        var tcp = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        var capture = FilterParserPackets.Udp("datagram");
        var udp = Assert.IsType<DemandRequest>(fixture.Dispatch(capture));
        Assert.False(tcp.Matches(capture));
        Assert.Equal(2, fixture.Watch.Coordinator.Count);
        fixture.Resume();
        await Task.WhenAll(fixture.Finished(tcp), fixture.Finished(udp));
        Assert.Equal(DemandResult.Valid, udp.Result);
        Assert.Same(capture, Assert.Single(udp));
        Assert.False(fixture.Watch.HasOngoingRequests);
        var usage = Assert.IsType<NetworkHostUsage>(Assert.Single(fixture.Watch.Inspect(TimeSpan.FromSeconds(1))));
        Assert.Equal(capture.PayloadLength, usage.Bytes);
    }

    [Theory]
    [InlineData("rejected", "allowed", false)]
    [InlineData("allowed", "rejected", true)]
    public async Task QueuedUdpStopsAtTheFirstDefinitiveDecision(string firstPayload, string secondPayload, bool accepted)
    {
        using var fixture = new Fixture();
        var rule = new UdpPayloadRule { Type = FilterRuleType.Must };
        fixture.AddService(protocol: IPProtocol.UDP, rules: [rule]);
        DemandEvent? demand = null;
        fixture.Watch.Demand += @event =>
        {
            demand = Assert.IsType<DemandEvent>(@event);
            return Task.CompletedTask;
        };
        var resolution = FilterParserPackets.Arp();
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(resolution));
        var first = FilterParserPackets.Udp(firstPayload);
        var second = FilterParserPackets.Udp(secondPayload);
        Assert.Null(fixture.Dispatch(first));
        Assert.Null(fixture.Dispatch(second));

        fixture.Resume();
        await fixture.Finished(request);

        Assert.Equal(accepted ? DemandResult.Valid : DemandResult.Filtered, request.Result);
        Assert.Equal(new[] { firstPayload }, rule.EvaluatedPayloads);
        Assert.Equal(new[] { resolution, first }, request.ToArray());
        if (accepted)
        {
            Assert.NotNull(demand);
            Assert.True(demand.CanBeForwarded);
            Assert.Equal(new[] { resolution, first }, demand.ToArray());
        }
        else
        {
            Assert.Null(demand);
            Assert.Empty(fixture.Watch.Inspect(TimeSpan.FromSeconds(1)));
        }
    }

    [Fact]
    public async Task ServiceRemovalCancelsOnlyItsRequests()
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        var http = fixture.AddService(http: true);
        fixture.AddService(81, http: true);
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        var other = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp(targetPort: 81)));
        var execution = fixture.Finished(request);
        Assert.False(execution.IsCompleted);

        Assert.True(fixture.Watch.StopTracking(http));
        fixture.Resume();
        await execution.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(DemandResult.Cancelled, request.Result);
        Assert.Null(other.Result);
        Assert.False(request.EnqueuePacket(FilterParserPackets.Tcp(101, "late")));
        fixture.Watch.Host.RemoveService(http.Service);
        fixture.AddService(http: true);
        Assert.NotNull(fixture.Dispatch(Tcp()));
    }

    [Fact]
    public async Task StoppingHostCancelsWaitingRequests()
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        await fixture.Watch.StartWatch();
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        var execution = fixture.Finished(request);
        fixture.Resume();
        Assert.False(execution.IsCompleted);

        await fixture.Watch.StopWatch(gracefully: false);
        await execution.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(DemandResult.Cancelled, request.Result);
    }

    [Fact]
    public async Task IncompleteRequestExpiresAndReleasesItsSlot()
    {
        using var fixture = new Fixture(parallel: 1, timeout: 30);
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));

        fixture.Resume();
        await fixture.Finished(request);

        Assert.Equal(DemandResult.Timeout, request.Result);
        Assert.NotNull(fixture.Dispatch(Tcp()));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ReconstructedDemandCountsOnePacketAndDeduplicatesRetransmittedBytes(int threshold, bool expectedUsage)
    {
        using var fixture = new Fixture();
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        fixture.Watch.Threshold = new TransmissionThreshold { Amount = threshold };
        var syn = FilterParserPackets.Tcp(100, syn: true);
        const string headers = "GET / HTTP/1.1\r\nHost: test\r\n";
        var data = FilterParserPackets.Tcp(101, headers);
        var end = FilterParserPackets.Tcp(101 + (uint)headers.Length, "\r\n");
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(syn));
        Assert.Null(fixture.Dispatch(data));
        Assert.Null(fixture.Dispatch(data));
        Assert.Null(fixture.Dispatch(end));

        fixture.Resume();
        await fixture.Finished(request);

        Assert.Equal(DemandResult.Valid, request.Result);
        var usage = fixture.Watch.Inspect(TimeSpan.FromSeconds(1)).ToArray();
        if (expectedUsage)
            Assert.Equal(headers.Length + 2, Assert.IsType<NetworkHostUsage>(Assert.Single(usage)).Bytes);
        else
            Assert.Empty(usage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneDatagramsUseRequestLimitsAndPreserveEventEndpoints(bool icmp)
    {
        using var fixture = new Fixture(parallel: 1);
        INetworkCapture capture = icmp
            ? new EthernetCapture(new EthernetPacket(FilterParserPackets.PeerMac, FilterParserPackets.WatchedMac, EthernetType.IPv4)
            {
                PayloadPacket = new IPv4Packet(FilterParserPackets.Peer, FilterParserPackets.Watched)
                {
                    PayloadPacket = new IcmpV4Packet(new PacketDotNet.Utils.ByteArraySegment(new byte[8]))
                    {
                        TypeCode = IcmpV4TypeCode.EchoRequest
                    }
                }
            }.MakeCopy())
            : FilterParserPackets.Udp("datagram");
        DemandEvent? demand = null;
        fixture.Watch.Demand += @event =>
        {
            demand = Assert.IsType<DemandEvent>(@event);
            return Task.CompletedTask;
        };
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(capture));
        Assert.Null(fixture.Dispatch(Tcp(sourcePort: 50001)));
        Assert.Single(fixture.Requests);

        fixture.Resume();
        await fixture.Finished(request);

        Assert.Equal(DemandResult.Valid, request.Result);
        Assert.NotNull(demand);
        Assert.Equal(capture.SourceEndPoint, demand.SourceEndPoint);
        Assert.Equal(capture.TargetEndPoint, demand.TargetEndPoint);
        Assert.True(demand.CanBeForwarded);
        Assert.Same(capture, Assert.Single(demand));
        Assert.False(fixture.Watch.HasOngoingRequests);
    }

    [Fact]
    public async Task OutboundTrafficDoesNotJoinAnInboundRequest()
    {
        using var fixture = new Fixture();
        var syn = FilterParserPackets.Tcp(100, syn: true);
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(syn));
        var reply = FilterParserPackets.Tcp(200, "response", outbound: true);
        Assert.Null(fixture.Dispatch(reply, FlowDirection.Outbound));
        Assert.Single(fixture.Requests);

        fixture.Resume();
        await fixture.Finished(request);

        Assert.Same(syn, Assert.Single(request));
        var usage = Assert.IsType<NetworkHostUsage>(Assert.Single(fixture.Watch.Inspect(TimeSpan.FromSeconds(1))));
        Assert.Equal(reply.PayloadLength, usage.Bytes);
    }

    [Fact]
    public async Task MalformedHttpEndsTheRequestWithoutDemandAndReleasesItsSlot()
    {
        using var fixture = new Fixture(parallel: 1);
        fixture.Watch.Online = true;
        fixture.AddService(http: true);
        int demands = 0;
        fixture.Watch.Demand += _ => { demands++; return Task.CompletedTask; };
        var request = Assert.IsType<DemandRequest>(fixture.Dispatch(Tcp()));
        Assert.Null(fixture.Dispatch(FilterParserPackets.Tcp(101, "GET / HTTP/1.1\r\n\r\n")));

        fixture.Resume();
        await fixture.Finished(request);

        Assert.Equal(DemandResult.Error, request.Result);
        Assert.Equal(0, demands);
        Assert.Empty(fixture.Watch.Inspect(TimeSpan.FromSeconds(1)));
        Assert.NotNull(fixture.Dispatch(Tcp()));
    }
}
