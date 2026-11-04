using Autofac;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Context.Parameters;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetTools;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class RangeContextLifecycleTests
{
    private static readonly IPAddress Member = IPAddress.Parse("192.0.2.1");

    [Fact]
    public async Task StaticAndTransferredRangesResolveThroughTheSameLookup()
    {
        var info = new NetworkHostRangeInfo { Name = "configured" };
        using var fixture = new Fixture(info);
        await fixture.Network.DiscoverHostRanges();
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default, context: fixture.Network);
        protocol.Ranges.Add("received", new NetworkHostRangeInfo { Name = "received" });
        using var batch = fixture.Network.PrepareHandoffDefinitions(protocol);

        foreach (var name in new[] { "configured", "received" })
        {
            var context = fixture.Network.FindRangeContextBy(name)!;
            Assert.Same(context.Range, fixture.Network.FindRangeBy(name));
            Assert.Equal(name, ((NetworkResource)context.Range).Name);
            Assert.Same(fixture.Network.Network, context.Range.Network);
            Assert.False(fixture.Network.Scope.IsRegisteredWithName<NetworkHostRange>(name));
            Assert.False(fixture.Network.Scope.IsRegisteredWithName<NetworkRangeContext>(name));

            using var consumer = fixture.Network.Scope.BeginLifetimeScope(builder =>
                builder.RegisterType<RangeConsumer>().WithParameter(NetworkHostRangeParameter.FindBy(name)));
            Assert.Same(context.Range, consumer.Resolve<RangeConsumer>().Range);
        }

        Assert.Same(info, fixture.Network.FindRangeContextBy("configured")!.Config);
        batch.Commit();
    }

    [Fact]
    public void DisposedRangesLeaveNoLookupOrJanitorEntryAndTheirNamesCanBeReused()
    {
        using var fixture = new Fixture();
        var info = new ProviderRangeInfo { Name = "provider" };
        var original = Assert.IsType<ProviderRangeContext>(fixture.Network.CreateRangeContext(info));
        var janitor = fixture.Network.Scope.Resolve<NetworkJanitor>();
        janitor.MakeRangeEligibleForSweeping(original);

        Assert.Throws<ArgumentException>(() => fixture.Network.CreateRangeContext(info));
        Assert.Same(original, Assert.Single(fixture.Contexts));

        original.Dispose();
        Assert.Null(fixture.Network.FindRangeContextBy(info.Name));
        Assert.Null(fixture.Network.FindRangeBy(info.Name));

        var replacement = fixture.Network.CreateRangeContext(info);
        janitor.Sweep(DateTime.Now);

        Assert.Equal(1, original.Disposals);
        Assert.Same(replacement.Range, fixture.Network.FindRangeBy(info.Name));
        Assert.False(replacement.Range.IsDisposed);
    }

    [Fact]
    public async Task LocalProvidersJoinHostDiscoveryAfterAllMembershipsArePopulated()
    {
        using var fixture = new Fixture(
            new ProviderRangeInfo { Name = "provider", RequiredRange = "static", Filter = new("client") },
            new NetworkHostRangeInfo { Name = "static", HostRange = { new(new IPAddressRange(Member)) } });

        await fixture.Network.DiscoverHostRanges();

        Assert.Equal(2, fixture.Contexts.Count);
        var provider = Assert.IsType<ProviderRangeContext>(fixture.Contexts[0]);
        Assert.True(provider.MembersAvailable);
        Assert.Null(fixture.Network.FindHostBy("client"));

        var host = Assert.Single(fixture.Network.CreateDynamicFilterHosts()).Host;

        Assert.Equal("client", host.Name);
        Assert.True(host.IsReferencedByFilterRules);
        provider.Dispose();
        Assert.False(host.IsReferencedByFilterRules);
        Assert.Single(fixture.Contexts);

        fixture.Network.Dispose();
        Assert.Empty(fixture.Contexts);
        Assert.Equal(1, provider.Disposals);
    }

    [Fact]
    public void RangeFiltersResolveIndependentlyOfProviderActivation()
    {
        using var fixture = new Fixture();
        var pending = fixture.Network.CreateRangeContext(new ProviderRangeInfo { Name = "pending", Filter = new("client") });
        var failed = fixture.Network.CreateRangeContext(new ProviderRangeInfo
        {
            Name = "failed", Filter = new("failed-client"), FailActivation = true
        });

        Assert.Equal(2, fixture.Contexts.Count);
        Assert.Throws<InvalidOperationException>(() => failed.Activate(fixture.Network));
        var hosts = fixture.Network.CreateDynamicFilterHosts().Select(context => context.Host).ToArray();

        Assert.Equal(new[] { "client", "failed-client" }, hosts.Select(host => host.Name));
        Assert.All(hosts, host => Assert.True(host.IsReferencedByFilterRules));

        pending.Activate(fixture.Network);

        Assert.Empty(fixture.Network.CreateDynamicFilterHosts());
        failed.Scope.Dispose();
        Assert.False(hosts[1].IsReferencedByFilterRules);
        Assert.Same(pending, Assert.Single(fixture.Contexts));
    }

    [Fact]
    public async Task NetworkShutdownOwnsInactiveAndFailedProvidersToo()
    {
        using var fixture = new Fixture(new ProviderRangeInfo { Name = "failed", FailActivation = true });
        await fixture.Network.DiscoverHostRanges(); // logs failure but retains the range and its existing members
        var failed = Assert.IsType<ProviderRangeContext>(Assert.Single(fixture.Contexts));
        var inactive = Assert.IsType<ProviderRangeContext>(fixture.Network.CreateRangeContext(new ProviderRangeInfo { Name = "inactive" }));

        fixture.Network.Dispose();

        Assert.Empty(fixture.Contexts);
        Assert.Equal(1, failed.Disposals);
        Assert.Equal(1, inactive.Disposals);
        Assert.True(failed.Range.IsDisposed);
        Assert.True(inactive.Range.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransferredProvidersAreRemovedOnRollbackOrJanitorCleanup(bool commit)
    {
        using var fixture = new Fixture();
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default, context: fixture.Network);
        protocol.Ranges.Add("provider", new ProviderRangeInfo { Name = "provider" });
        protocol.Ranges.Add("static", new NetworkHostRangeInfo { Name = "static" });

        ProviderRangeContext provider;
        using (var batch = fixture.Network.PrepareHandoffDefinitions(protocol))
        {
            Assert.Equal(2, fixture.Contexts.Count);
            provider = Assert.IsType<ProviderRangeContext>(fixture.Contexts[0]);
            if (commit)
                batch.Commit();
        }

        if (commit)
        {
            Assert.Equal(2, fixture.Contexts.Count);
            fixture.Network.Scope.Resolve<NetworkJanitor>().Sweep(DateTime.Now);
        }

        Assert.Empty(fixture.Contexts);
        Assert.Null(fixture.Network.FindRangeBy("provider"));
        Assert.Null(fixture.Network.FindRangeBy("static"));
        Assert.True(provider.Range.IsDisposed);
        fixture.Network.Dispose();
        Assert.Equal(1, provider.Disposals);
    }

    private sealed class ProviderRangeInfo : NetworkHostRangeInfo
    {
        public HostFilterRuleInfo? Filter { get; init; }
        public string? RequiredRange { get; init; }
        public bool FailActivation { get; init; }
    }

    private sealed class RangeConsumer(NetworkHostRange range)
    {
        public NetworkHostRange Range => range;
    }

    // This provider has no dependency on knocking or DynamicRangeContext.
    private sealed class ProviderRangeContext(ILifetimeScope parent, ProviderRangeInfo info) : NetworkRangeContext(parent, info)
    {
        public bool MembersAvailable { get; private set; }
        public int Disposals { get; private set; }

        protected override void RegisterRange(ContainerBuilder builder, NetworkHostRangeInfo config)
        {
            base.RegisterRange(builder, config);
            if (((ProviderRangeInfo)config).Filter is HostFilterRuleInfo filter)
                RegisterFilterRules(builder, [filter]);
        }

        public override void Activate(NetworkContext network)
        {
            if (info.FailActivation)
                throw new InvalidOperationException("Provider unavailable.");

            MembersAvailable = info.RequiredRange == null || network.FindRangeBy(info.RequiredRange)!.Contains(Member);
        }

        public override void Dispose()
        {
            Disposals++;
            base.Dispose();
        }
    }

    private sealed class Fixture : IDisposable
    {
        public NetworkContext Network { get; }
        public List<NetworkRangeContext> Contexts { get; } = [];

        public Fixture(params NetworkHostRangeInfo[] ranges)
        {
            Network = (NetworkContext)RuntimeHelpers.GetUninitializedObject(typeof(NetworkContext));
            var config = new NetworkMonitorConfig();
            foreach (var range in ranges)
                config.HostRange.Add(range);

            var builder = new ContainerBuilder();
            NetworkContext.RegisterServices(builder);
            builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
            builder.RegisterInstance(new NetworkSegment()
            {
                Logger = NullLogger<NetworkSegment>.Instance, Device = null!, LocalRange = null!
            });
            builder.RegisterInstance(Network).ExternallyOwned();
            builder.RegisterType<NetworkJanitor>().SingleInstance();
            builder.RegisterType<NetworkHostContext>().WithParameter(TypedParameter.From(config)).ExternallyOwned();
            builder.RegisterNetworkRangeType();
            builder.RegisterNetworkRangeType<ProviderRangeContext, ProviderRangeInfo>();

            typeof(NetworkContext).GetProperty("Config")!.SetValue(Network, config);
            typeof(FilterContext).GetField("_dynamicHostFilters", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Network, new ConcurrentBag<string>());
            Set("_hostContexts", new List<NetworkHostContext>());
            Set("_rangeContexts", Contexts);
            Set("_handoffHosts", new Dictionary<NetworkHost, NetworkHostInfo>());
            typeof(Context.Context).GetProperty("Scope", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Network, builder.Build());
        }

        private void Set(string field, object value) => typeof(NetworkContext).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Network, value);

        public void Dispose() => Network.Dispose();
    }
}
