using Autofac;
using Autofac.Features.OwnedInstances;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Knocking;
using MadWizard.Desomnia.Network.Configuration.Options;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetTools;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class SleepProxyDefinitionTests
{
    [Fact]
    public void DynamicRangeRoundTripKeepsBothPoliciesAndEffectiveSecrets()
    {
        var reg = SleepProxyWriterTests.Registration();

        var definition = new DynamicHostRangeInfo
        {
            Name = "knocking",
            KnockMethod = "test",
            KnockProtocol = IPProtocol.UDP,
            KnockPort = 62201,
            KnockTimeout = TimeSpan.FromMinutes(5),
            ProofIP = true,
            ProofTime = TimeSpan.FromSeconds(5),
            SharedSecret =
            [
                new SharedSecretData("héllo")
                {
                    Label = "desktop",
                    Passthrough = true,
                    Encoding = Encoding.UTF8,
                    Key = new KeyData("secret"),
                    AuthKey = new AuthKeyData("auth") { Type = MadWizard.Desomnia.Network.Knocking.Secrets.DigestType.SHA256 }
                }
            ],
            HostFilterRule = [new("client") { Type = FilterRuleType.Must }],
            ServiceFilterRule = [new() { Protocol = IPProtocol.TCP, Port = 80, Type = FilterRuleType.Must }]
        };
        definition.HostRange.Add(new(IPAddressRange.Parse("192.0.2.0/24")));
        definition.Host.Add(new NetworkHostInfo { Name = "client" });
        reg.FilterRanges.Add(definition);

        var received = (SleepProxyRegistration)SleepProxyWriterTests.RoundTrip(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, SleepProxyWriterTests.Proxy()));
        var range = Assert.IsType<DynamicHostRangeInfo>(Assert.Single(received.FilterRanges));

        Assert.Single(range.HostFilterRule);
        Assert.Single(range.ServiceFilterRule);
        Assert.True(range.ProofIP);
        Assert.True(range.SharedSecret[0].Passthrough);

        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);

        Assert.True(protocol.RangesMatch(reg.FilterRanges[0], range));

        range.KnockTimeout = TimeSpan.FromMinutes(6);

        Assert.False(protocol.RangesMatch(reg.FilterRanges[0], range));
    }

    [Fact]
    public void SharedGlobalsSurviveUntilTheLastActualRuleIsReleased()
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();

        protocol.Hosts.Add("member", new() { Name = "member", Addresses = [IPAddress.Parse("192.0.2.1")] });
        protocol.Ranges.Add("group", new() { Name = "group", Host = { new NetworkHostInfo { Name = "member" } } });

        using (var batch = fixture.Context.PrepareHandoffDefinitions(protocol))
            batch.Commit();

        var range = fixture.Context.FindRangeBy("group")!;
        using var first = new DynamicHostRangeFilterRule { Type = FilterRuleType.Must, Range = range };
        using var second = new DynamicHostRangeFilterRule { Type = FilterRuleType.Must, Range = range };

        using (var same = fixture.Context.PrepareHandoffDefinitions(protocol))
            same.Commit();

        Assert.Same(range, fixture.Context.FindRangeBy("group"));

        fixture.Janitor.Sweep(DateTime.Now);

        Assert.NotNull(fixture.Context.FindHostBy("member"));

        ((IDisposable)first).Dispose();
        fixture.Janitor.Sweep(DateTime.Now);

        Assert.Same(range, fixture.Context.FindRangeBy("group"));

        ((IDisposable)second).Dispose();
        fixture.Janitor.Sweep(DateTime.Now);

        Assert.Null(fixture.Context.FindRangeBy("group"));
        Assert.Null(fixture.Context.FindHostBy("member"));
    }

    [Fact]
    public void ConflictsRejectTheBatchWithoutChangingExistingDefinitions()
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();

        protocol.Ranges.Add("group", new() { Name = "group", HostRange = { new IPAddressRangeInfo(IPAddressRange.Parse("192.0.2.0/24")) } });

        using (var batch = fixture.Context.PrepareHandoffDefinitions(protocol))
            batch.Commit();

        var original = fixture.Context.FindRangeBy("group");

        protocol.Hosts.Add("new", new() { Name = "new" });
        protocol.Ranges["group"] = new() { Name = "group", HostRange = { new IPAddressRangeInfo(IPAddressRange.Parse("198.51.100.0/24")) } };

        Assert.Throws<FormatException>(() => fixture.Context.PrepareHandoffDefinitions(protocol));
        Assert.Null(fixture.Context.FindHostBy("new"));
        Assert.Same(original, fixture.Context.FindRangeBy("group"));
    }

    [Fact]
    public void FailedProviderRollsBackOnlyNewObjects()
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();

        protocol.Hosts.Add("new", new() { Name = "new" });
        protocol.Ranges.Add("failed", new FailedRange { Name = "failed" });

        Assert.Throws<InvalidOperationException>(() => fixture.Context.PrepareHandoffDefinitions(protocol));
        Assert.Null(fixture.Context.FindHostBy("new"));
        Assert.Null(fixture.Context.FindRangeBy("failed"));
    }

    [Fact]
    public void RangeContextActivatesAfterMembersExistAndDisposesItsProviderBeforeTheRange()
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();
        protocol.Hosts.Add("member", new() { Name = "member", Addresses = [IPAddress.Parse("192.0.2.1")] });
        protocol.Ranges.Add("managed", new ManagedRange { Name = "managed", Host = { new() { Name = "member" } } });

        using (var batch = fixture.Context.PrepareHandoffDefinitions(protocol))
            batch.Commit();

        var range = fixture.Context.FindRangeBy("managed")!;
        using var reference = new DynamicHostRangeFilterRule { Type = FilterRuleType.Must, Range = range };

        Assert.True(fixture.RangeLifetime.MembersAvailable);
        fixture.Janitor.Sweep(DateTime.Now);
        Assert.Equal(0, fixture.RangeLifetime.Disposals);

        ((IDisposable)reference).Dispose();
        fixture.Janitor.Sweep(DateTime.Now);

        Assert.Equal(1, fixture.RangeLifetime.Disposals);
        Assert.True(fixture.RangeLifetime.RangeAliveDuringDisposal);
        Assert.True(range.IsDisposed);
        Assert.Null(fixture.Context.FindRangeBy("managed"));
    }

    [Fact]
    public void StaticDefinitionsAreReusedAndNeverMadeSweepable()
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();

        protocol.Ranges.Add("static", new() { Name = "static", HostRange = { new IPAddressRangeInfo(IPAddressRange.Parse("203.0.113.0/24")) } });

        using (var batch = fixture.Context.PrepareHandoffDefinitions(protocol))
            batch.Commit();

        fixture.Janitor.Sweep(DateTime.Now);

        Assert.Same(fixture.StaticRange, fixture.Context.FindRangeBy("static"));
    }

    [Fact]
    public void CyclicRangeDependenciesCannotKeepAbandonedGlobalsAlive()
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();

        protocol.Ranges.Add("a", new DynamicHostRangeInfo { Name = "a", HostRangeFilterRule = [new("b")] });
        protocol.Ranges.Add("b", new DynamicHostRangeInfo { Name = "b", HostRangeFilterRule = [new("a")] });

        Assert.Throws<FormatException>(() => protocol.ValidateReferences([]));
    }

    [Fact]
    public void DynamicRangeCodecIncludesItsNamedFilterDependencies()
    {
        using var fixture = new Fixture();
        var definitions = fixture.Protocol();
        definitions.Hosts.Add("client", new() { Name = "client" });

        using (var batch = fixture.Context.PrepareHandoffDefinitions(definitions))
            batch.Commit();

        var protocol = fixture.Protocol();
        protocol.Ranges.Add("knocking", new DynamicHostRangeInfo
        {
            Name = "knocking",
            HostFilterRule = [new("client")],
            HostRangeFilterRule = [new("static")]
        });

        protocol.IncludeDependencies();

        Assert.Contains("client", protocol.Hosts.Keys);
        Assert.Contains("static", protocol.Ranges.Keys);
        protocol.ValidateReferences([]);
    }

    [Fact]
    public void BuiltInDynamicRangePoliciesValidateReferencesAndRejectCycles()
    {
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);
        protocol.Ranges.Add("knocking", new DynamicHostRangeInfo
        {
            Name = "knocking",
            HostFilterRule = [new("client")],
            HostRangeFilterRule = [new("source")]
        });

        Assert.Contains("Unknown host reference 'client'", Assert.Throws<FormatException>(() => protocol.ValidateReferences([])).Message);
        protocol.Hosts.Add("client", new() { Name = "client" });

        Assert.Contains("Unknown range reference 'source'", Assert.Throws<FormatException>(() => protocol.ValidateReferences([])).Message);
        protocol.Ranges.Add("source", new() { Name = "source" });
        protocol.ValidateReferences([]);

        // Plain ranges still validate their ordinary members, without a filter policy.
        protocol.Ranges["source"].Host.Add(new() { Name = "member" });
        Assert.Contains("Unknown host reference 'member'", Assert.Throws<FormatException>(() => protocol.ValidateReferences([])).Message);

        protocol.Ranges["source"] = new DynamicHostRangeInfo
        {
            Name = "source",
            HostRangeFilterRule = [new("knocking")]
        };
        Assert.Contains("Cyclic global range dependencies", Assert.Throws<FormatException>(() => protocol.ValidateReferences([])).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServiceScopeDisposalReleasesNestedTransferredReferences(bool http)
    {
        using var fixture = new Fixture();
        var protocol = fixture.Protocol();

        protocol.Hosts.Add("member", new() { Name = "member", Addresses = [IPAddress.Parse("192.0.2.1")] });

        using (var batch = fixture.Context.PrepareHandoffDefinitions(protocol))
            batch.Commit();

        IFilterRuleInfo root = http
            ? new HTTPRequestFilterRuleInfo { Type = FilterRuleType.Must }
            : new EveryHostFilterRuleInfo { Type = FilterRuleType.Must };

        var children = Assert.IsAssignableFrom<IFilterRuleInfoCollection>(root);
        var member = new HostFilterRuleInfo { Type = FilterRuleType.Must, Name = "member" };

        if (http)
        {
            var child = new HTTPRequestFilterRuleInfo { Type = FilterRuleType.Must };
            child.Add(member);
            children.Add(child);
        }
        else
        {
            children.Add(member);
        }

        using (var scope = CreatePolicyScope(fixture.Context.Scope, root))
        {
            var filter = scope.Scope.Resolve<IFilter>();

            Assert.False(filter.ShouldFilter(FilterConfigurationTests.Http("192.0.2.1", "GET", "/")));
            Assert.Equal("member", Assert.Single(scope.FindMissingDynamicHosts([])));

            fixture.Janitor.Sweep(DateTime.Now);

            Assert.NotNull(fixture.Context.FindHostBy("member"));
        }

        fixture.Janitor.Sweep(DateTime.Now);

        Assert.Null(fixture.Context.FindHostBy("member"));
    }

    [Fact]
    public void MissingHostsAreCreatedForNestedServicePolicies()
    {
        using var fixture = new Fixture();
        var request = new HTTPRequestFilterRuleInfo
        {
            Type = FilterRuleType.Must,
            RequestFilterRule =
            [
                new()
                {
                    Type = FilterRuleType.Must,
                    HostFilterRule = [new("nested-client") { Type = FilterRuleType.Must }]
                }
            ]
        };
        using var service = CreatePolicyScope(fixture.Context.Scope, request);
        using var parent = new ParentPolicyScope(fixture.Context.Scope, service);

        var hosts = fixture.Context.CreateDynamicFilterHosts(parent);

        Assert.Equal("nested-client", Assert.Single(hosts).Host.Name);
        Assert.NotNull(fixture.Context.FindHostBy("nested-client"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReplacementReleasesThePreviousLease(bool failCreation)
    {
        using var fixture = new Fixture();
        var incoming = SleepProxyWriterTests.Registration();

        incoming.FilterRanges.Add(new() { Name = "static", HostRange = { new IPAddressRangeInfo(IPAddressRange.Parse("198.51.100.0/24")) } });

        var existing = new SleepProxyRegistration("client", "client", new Naming.Options.EdnsOwnerOption { PrimaryMac = incoming.PhysicalAddress, Sequence = 6 },
            new Naming.Options.EdnsLeaseOption { Duration = TimeSpan.FromHours(1) });
        var oldLease = new SleepProxyLease(TimeSpan.FromHours(1)) { Registration = existing };
        using var old = new Owned<SleepProxyLease>(oldLease, oldLease);
        bool oldDisposed = false, oldResourcesDisposed = false, newDisposed = false;

        oldLease.Disposed += (_, _) => oldDisposed = true;
        oldLease.AddInstanceForDisposal(Nito.Disposables.Disposable.Create(() => oldResourcesDisposed = true));

        var registrar = new SleepProxyRegistrar(new SleepProxyOptions(AutoDiscoveryType.Everything)
        {
            LeaseLimit = 1, // replacement remains possible when the pool is full
            LeaseDurationMin = TimeSpan.FromHours(1),
            LeaseDurationMax = TimeSpan.FromHours(1)
        })
        {
            Context = fixture.Context,
            Logger = NullLogger<SleepProxyRegistrar>.Instance,
            Extensions = SleepProxyExtensionRegistry.Default,
            Reachability = null!,
            CreateLease = (registration, duration) =>
            {
                Assert.True(oldDisposed);
                Assert.True(oldResourcesDisposed);

                if (failCreation)
                    throw new InvalidOperationException("Lease creation failed.");

                var lease = new SleepProxyLease(duration) { Registration = registration };

                lease.Disposed += (_, _) => newDisposed = true;

                return new Owned<SleepProxyLease>(lease, lease);
            }
        };
        var active = (ConcurrentDictionary<PhysicalAddress, Owned<SleepProxyLease>>)typeof(SleepProxyRegistrar)
            .GetField("_activeLeases", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(registrar)!;

        active[existing.PhysicalAddress] = old;

        if (failCreation)
            Assert.Throws<InvalidOperationException>(() => registrar.Register(incoming, out _));
        else
            Assert.Throws<FormatException>(() => registrar.Register(incoming, out _));

        Assert.Empty(active);
        Assert.True(oldDisposed);
        Assert.True(oldResourcesDisposed);
        Assert.Equal(!failCreation, newDisposed);
        Assert.Same(fixture.StaticRange, fixture.Context.FindRangeBy("static"));
        Assert.False(fixture.StaticRange.IsDisposed);
    }

    private sealed class ParentPolicyScope : FilterContext, IIEnumerable<FilterContext>
    {
        private readonly FilterContext _child;

        public ParentPolicyScope(ILifetimeScope parent, FilterContext child) : base(parent)
        {
            Scope = parent.BeginLifetimeScope();
            _child = child;
        }

        public IEnumerator<FilterContext> GetEnumerator() => ((IEnumerable<FilterContext>)[_child]).GetEnumerator();
    }

    private static FilterContext CreatePolicyScope(ILifetimeScope parent, IFilterRuleInfo rule)
    {
        if (rule is HTTPRequestFilterRuleInfo request)
            return new HTTPServiceContext(parent, new WatchedHTTPServiceInfo
            {
                Name = "HTTP",
                RequestFilterRule = [request]
            });

        return new PolicyScope(parent, rule);
    }

    private sealed class PolicyScope : FilterContext
    {
        public PolicyScope(ILifetimeScope parent, IFilterRuleInfo rule) : base(parent)
        {
            Scope = parent.BeginLifetimeScope(builder =>
            {
                RegisterFilterRules(builder, [rule]);
                builder.RegisterType<RuleFilter>().As<IFilter>();
            });
        }
    }

    private sealed class FailedRange : NetworkHostRangeInfo { }

    private sealed class ManagedRange : NetworkHostRangeInfo { }

    private sealed class RangeLifetime
    {
        public bool MembersAvailable;
        public bool RangeAliveDuringDisposal;
        public int Disposals;
    }

    private sealed class ManagedRangeContext(ILifetimeScope parent, ManagedRange info, RangeLifetime lifetime) : NetworkRangeContext(parent, info)
    {
        public override void Activate(NetworkContext network)
        {
            lifetime.MembersAvailable = network.FindHostBy("member") != null && Range.Contains(IPAddress.Parse("192.0.2.1"));
            Scope.Disposer.AddInstanceForDisposal(Nito.Disposables.Disposable.Create(() =>
            {
                lifetime.Disposals++;
                lifetime.RangeAliveDuringDisposal = !Range.IsDisposed;
            }));
        }
    }

    private sealed class FailedRangeContext(ILifetimeScope parent, FailedRange info) : NetworkRangeContext(parent, info)
    {
        public override void Activate(NetworkContext context) =>
            throw new InvalidOperationException("Provider unavailable.");
    }

    private sealed class Fixture : IDisposable
    {
        public NetworkContext Context { get; }
        public NetworkJanitor Janitor { get; }
        public NetworkHostRange StaticRange { get; }

        public RangeLifetime RangeLifetime { get; } = new();

        public Fixture()
        {
            Context = (NetworkContext)RuntimeHelpers.GetUninitializedObject(typeof(NetworkContext));

            var network = new NetworkSegment()
            {
                Logger = NullLogger<NetworkSegment>.Instance,
                Device = null!,
                LocalRange = null!
            };
            var config = new NetworkMonitorConfig();

            config.HostRange.Add(new NetworkHostRangeInfo { Name = "static" });
            config.HostRange[0].HostRange.Add(new IPAddressRangeInfo(IPAddressRange.Parse("203.0.113.0/24")));

            var builder = new ContainerBuilder();

            NetworkContext.RegisterServices(builder);
            builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
            builder.RegisterInstance(network);
            builder.RegisterNetworkRangeType();
            builder.RegisterNetworkRangeType<FailedRangeContext, FailedRange>();
            builder.RegisterInstance(RangeLifetime);
            builder.RegisterNetworkRangeType<ManagedRangeContext, ManagedRange>();
            builder.RegisterType<RuleFilter>().As<IFilter>();
            builder.RegisterType<DynamicHostFilterRule>().AsSelf();
            builder.RegisterType<HTTPRequestFilterRule>().AsSelf();
            builder.RegisterType<DynamicHostRangeFilterRule>().AsSelf();
            builder.RegisterInstance(Context).ExternallyOwned();
            builder.RegisterType<NetworkHostContext>().WithParameter(TypedParameter.From(config)).ExternallyOwned();
            builder.RegisterType<NetworkJanitor>().SingleInstance();

            var scope = builder.Build();

            typeof(NetworkContext).GetProperty("Config")!.SetValue(Context, config);
            Set("_hostContexts", new List<NetworkHostContext>());
            Set("_rangeContexts", new List<NetworkRangeContext>());
            Set("_handoffHosts", new Dictionary<NetworkHost, NetworkHostInfo>());
            typeof(MadWizard.Desomnia.Network.Context.Context).GetProperty("Scope", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Context, scope);
            Janitor = scope.Resolve<NetworkJanitor>();

            Context.DiscoverHostRanges().GetAwaiter().GetResult();
            StaticRange = Context.FindRangeBy("static")!;
        }

        private void Set(string field, object value) => typeof(NetworkContext).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Context, value);

        public SleepProxyProtocol Protocol() => new(SleepProxyExtensionRegistry.Default, context: Context);

        public void Dispose() => Context.Dispose();
    }
}
