using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Knocking;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Device.Filter;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Neighborhood.Options;
using MadWizard.Desomnia.Network.Watch;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class ContextTypeSelectionTests
{
    [Fact]
    public void HttpSelectionPreservesHostScopeDefaultsAndExplicitOptions()
    {
        using var container = Container();
        var hostInfo = new WatchedHostInfo { Name = "host", AdvertiseServices = true, AdvertiseTimeout = TimeSpan.FromMinutes(7) };
        var hostRule = new StaticHostFilterRule { Type = FilterRuleType.May, Addresses = [IPAddress.Loopback] };
        using var host = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterInstance(hostInfo);
            builder.RegisterInstance<FilterRule>(hostRule);
        });
        var info = new WatchedHTTPServiceInfo { Name = "web", Method = "GET" };
        var options = new ServiceOptions(ServiceFlags.Static) { Expires = DateTime.Now.AddHours(1) };

        using var context = host.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info), TypedParameter.From(options));

        Assert.IsType<HTTPServiceContext>(context);
        Assert.IsType<HTTPServiceWatch>(context.Watch);
        Assert.IsType<HTTPFilterContextParser>(context.Scope.Resolve<IFilterContextParser>());
        Assert.Equal(options, context.Options);
        Assert.Equal(hostInfo.AdvertiseTimeout, info.AdvertiseTimeout);
        Assert.Contains(hostRule, context.Watch.Filter.Value.Rules);
        Assert.Equal(new TCPTrafficType(80, WithData: true), Assert.Single(context.Scope.Resolve<IEnumerable<TrafficFilterRequest>>()).Types.Single());
    }

    [Fact]
    public void OrdinaryServicesStillUseTheBaseContext()
    {
        using var container = Container();
        using var context = container.Resolve<NetworkServiceContext>(TypedParameter.From(new WatchedServiceInfo { Name = "dns", Protocol = IPProtocol.UDP, Port = 53 }));

        Assert.IsType<NetworkServiceContext>(context);
        Assert.IsType<NetworkServiceWatch>(context.Watch);
        Assert.IsType<DefaultFilterContextParser>(context.Scope.Resolve<IFilterContextParser>());
    }

    [Fact]
    public void PluginOverridesConstructTopLevelAndNestedRulesWithoutLeakingChildren()
    {
        using var container = Container();
        var tracker = container.Resolve<DisposalTracker>();
        var info = new PluginServiceInfo
        {
            Name = "plugin",
            HostFilterRule = [new PluginHostInfo { Type = FilterRuleType.Must, IPv4 = IPAddress.Loopback }],
            RequestFilterRule =
            [
                new()
                {
                    Type = FilterRuleType.May,
                    Path = "/allowed",
                    RequestFilterRule =
                    [
                        new()
                        {
                            Type = FilterRuleType.Must,
                            HostFilterRule = [new PluginHostInfo { Type = FilterRuleType.Must, IPv4 = IPAddress.Loopback }]
                        }
                    ]
                }
            ]
        };

        using (var context = container.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info)))
        {
            Assert.IsType<PluginServiceContext>(context);
            var rules = context.Watch.Filter.Value.Rules;

            Assert.Equal(2, rules.Length);
            Assert.Single(rules.OfType<PluginHostRule>());
            var request = Assert.Single(rules.OfType<HTTPRequestFilterRule>());
            Assert.IsType<PluginHostRule>(Assert.Single(Assert.Single(request.RequestRules).HostRules));
            Assert.True(context.Watch.Verify(FilterConfigurationTests.Http("127.0.0.1", "GET", "/allowed")));
            Assert.False(context.Watch.Verify(FilterConfigurationTests.Http("127.0.0.1", "GET", "/other")));
            Assert.Equal(0, tracker.Disposals);
        }

        Assert.Equal(2, tracker.Disposals);
        container.Dispose();
        Assert.Equal(2, tracker.Disposals);
    }

    [Fact]
    public void UnknownServiceSubtypesDoNotFallBackToOrdinaryServices()
    {
        using var container = Container();

        var error = Assert.Throws<DependencyResolutionException>(() => container.Resolve<NetworkServiceContext>(
            TypedParameter.From<WatchedServiceInfo>(new UnknownServiceInfo { Name = "unknown" })));

        Assert.IsType<NotSupportedException>(error.GetBaseException());
        Assert.Contains(nameof(UnknownServiceInfo), error.GetBaseException().Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KnownHostRuleSubtypesUseTheirBaseInterpretationUnlessOverridden(bool nested)
    {
        using var container = Container();
        var info = new WatchedHTTPServiceInfo { Name = "web" };
        var rule = new PluginHostInfo { Type = FilterRuleType.Must, IPv4 = IPAddress.Loopback };

        if (nested)
            info.RequestFilterRule.Add(new() { Type = FilterRuleType.Must, HostFilterRule = [rule] });
        else
            info.HostFilterRule.Add(rule);

        using var context = new HTTPServiceContext(container, info);
        var registered = Assert.Single(context.Watch.Filter.Value.Rules);

        if (nested)
            registered = Assert.Single(Assert.IsType<HTTPRequestFilterRule>(registered).HostRules);

        Assert.IsType<StaticHostFilterRule>(registered);
        Assert.True(context.Watch.Verify(FilterConfigurationTests.Http("127.0.0.1", "GET", "/")));
        Assert.False(context.Watch.Verify(FilterConfigurationTests.Http("192.0.2.1", "GET", "/")));
    }

    [Fact]
    public void RangeSelectionPreservesTransportRestrictionsAndScopeOwnership()
    {
        using var container = Container();
        var info = new DynamicHostRangeInfo
        {
            Name = "knock",
            ServiceFilterRule = [new() { Type = FilterRuleType.May, Protocol = IPProtocol.TCP | IPProtocol.UDP, Port = 80 }]
        };
        NetworkHostRange range;

        using (var context = container.Resolve<NetworkRangeContext>(TypedParameter.From<NetworkHostRangeInfo>(info)))
        {
            Assert.IsType<DynamicRangeContext>(context);
            range = context.Range;
            var serviceRange = Assert.IsType<NetworkServiceHostRange>(range);

            Assert.Equal(new[] { IPProtocol.TCP, IPProtocol.UDP }, serviceRange.Rules.Select(rule => rule.Service.Protocol));
            Assert.False(range.IsDisposed);
        }

        Assert.True(range.IsDisposed);
        using var plain = container.Resolve<NetworkRangeContext>(TypedParameter.From(new NetworkHostRangeInfo { Name = "plain" }));
        Assert.IsType<NetworkRangeContext>(plain);
        Assert.IsType<NetworkHostRange>(plain.Range);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HooksReachLaterChildScopesAndKeepRegistrationsCustomizable(bool httpFirst)
    {
        var builder = new ContainerBuilder();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        int activations = 0;

        if (httpFirst)
            builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();

        builder.RegisterNetworkServiceType<PluginServiceContext, PluginServiceInfo>()
            .WithParameter(new NamedParameter("label", "custom label"))
            .WithProperty(nameof(PluginServiceContext.Marker), "custom property")
            .OnActivated(_ => activations++);

        if (!httpFirst)
            builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();

        using var root = builder.Build();
        using var network = root.BeginLifetimeScope(builder =>
            builder.RegisterNetworkServiceType()
                .ConfigurePipeline(p => p.Use(new DefaultNetworkServiceOptions(new NetworkMonitorConfig()))));
        var hostInfo = new WatchedHostInfo { Name = "host", AdvertiseTimeout = TimeSpan.FromMinutes(7) };
        using var host = network.BeginLifetimeScope(builder => builder.RegisterInstance(hostInfo));
        var info = new PluginServiceInfo { Name = "plugin" };
        var options = new ServiceOptions(ServiceFlags.Static) { Expires = DateTime.Now.AddHours(1) };

        // Both declarations must work: a base-typed parameter and a concrete-typed parameter.
        var first = Assert.IsType<PluginServiceContext>(host.Resolve<NetworkServiceContext>(
            TypedParameter.From<WatchedServiceInfo>(info), TypedParameter.From(options)));
        var second = Assert.IsType<PluginServiceContext>(host.Resolve<NetworkServiceContext>(
            TypedParameter.From(info), TypedParameter.From(options)));

        try
        {
            Assert.NotSame(first, second);
            Assert.Equal(2, activations);
            Assert.Equal("custom label", first.Label);
            Assert.Equal("custom property", first.Marker);
            Assert.Equal(options, first.Options);
            Assert.Equal(hostInfo.AdvertiseTimeout, info.AdvertiseTimeout);

            host.Dispose();
            network.Dispose();
            root.Dispose();

            Assert.Equal(0, first.Disposals);
            Assert.Equal(0, second.Disposals);
        }
        finally
        {
            first.Dispose();
            second.Dispose();
        }

        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, second.Disposals);
    }

    [Fact]
    public void DuplicateServiceMappingsAreRejectedInTheSameAndChildScopes()
    {
        var builder = new ContainerBuilder();
        builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();

        var error = Assert.Throws<InvalidOperationException>(() =>
            builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>());

        Assert.Contains(nameof(WatchedHTTPServiceInfo), error.Message);

        using var root = builder.Build();

        Assert.Throws<InvalidOperationException>(() => root.BeginLifetimeScope(child =>
            child.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>()));
    }

    [Fact]
    public void DuplicateRangeMappingsAreRejected()
    {
        var builder = new ContainerBuilder();
        builder.RegisterNetworkRangeType<DynamicRangeContext, DynamicHostRangeInfo>();

        var error = Assert.Throws<InvalidOperationException>(() =>
            builder.RegisterNetworkRangeType<DynamicRangeContext, DynamicHostRangeInfo>());

        Assert.Contains(nameof(DynamicHostRangeInfo), error.Message);
    }

    [Fact]
    public void SiblingScopesCanRegisterIndependentSpecializations()
    {
        var builder = new ContainerBuilder();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        using var root = builder.Build();

        using var first = root.BeginLifetimeScope(child =>
        {
            child.RegisterInstance(Network());
            child.RegisterNetworkRangeType();
            child.RegisterNetworkRangeType<DynamicRangeContext, DynamicHostRangeInfo>();
        });
        using var second = root.BeginLifetimeScope(child =>
        {
            child.RegisterInstance(Network());
            child.RegisterNetworkRangeType();
            child.RegisterNetworkRangeType<DynamicRangeContext, DynamicHostRangeInfo>();
        });

        using var firstContext = first.Resolve<NetworkRangeContext>(TypedParameter.From<NetworkHostRangeInfo>(new DynamicHostRangeInfo { Name = "first" }));
        using var secondContext = second.Resolve<NetworkRangeContext>(TypedParameter.From<NetworkHostRangeInfo>(new DynamicHostRangeInfo { Name = "second" }));

        Assert.IsType<DynamicRangeContext>(firstContext);
        Assert.IsType<DynamicRangeContext>(secondContext);
        Assert.NotSame(firstContext, secondContext);
        Assert.Same(first.Resolve<NetworkSegment>(), firstContext.Range.Network);
        Assert.Same(second.Resolve<NetworkSegment>(), secondContext.Range.Network);
    }

    [Fact]
    public void UnknownHttpAndRangeSubtypesDoNotFallBackToTheirParents()
    {
        using var root = Container();

        var serviceError = Assert.Throws<DependencyResolutionException>(() => root.Resolve<NetworkServiceContext>(
            TypedParameter.From<WatchedServiceInfo>(new UnknownHTTPServiceInfo { Name = "unknown" })));
        var rangeError = Assert.Throws<DependencyResolutionException>(() => root.Resolve<NetworkRangeContext>(
            TypedParameter.From<NetworkHostRangeInfo>(new UnknownRangeInfo { Name = "unknown" })));

        Assert.IsType<NotSupportedException>(serviceError.GetBaseException());
        Assert.Contains(nameof(UnknownHTTPServiceInfo), serviceError.GetBaseException().Message);
        Assert.IsType<NotSupportedException>(rangeError.GetBaseException());
        Assert.Contains(nameof(UnknownRangeInfo), rangeError.GetBaseException().Message);
    }

    [Fact]
    public void PluginModulesCanExtendABaseRegistrationAlreadyAddedToTheRegistry()
    {
        var builder = new ContainerBuilder();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        builder.RegisterNetworkServiceType();
        builder.RegisterModule<HTTPContextModule>();

        using var root = builder.Build();
        using var context = root.Resolve<NetworkServiceContext>(
            TypedParameter.From<WatchedServiceInfo>(new WatchedHTTPServiceInfo { Name = "web" }));

        Assert.IsType<HTTPServiceContext>(context);
    }

    private static IContainer Container()
    {
        var builder = new ContainerBuilder();
        builder.RegisterInstance(Network());
        NetworkContext.RegisterServices(builder);
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        builder.RegisterType<DisposalTracker>().SingleInstance();
        builder.RegisterType<RuleFilter>().As<IFilter>();
        builder.RegisterType<DefaultFilterContextParser>().As<IFilterContextParser>();
        builder.RegisterNetworkServiceType()
            .ConfigurePipeline(p => p.Use(new DefaultNetworkServiceOptions(new NetworkMonitorConfig())));
        builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();
        builder.RegisterNetworkServiceType<PluginServiceContext, PluginServiceInfo>();
        builder.RegisterNetworkRangeType();
        builder.RegisterNetworkRangeType<DynamicRangeContext, DynamicHostRangeInfo>();
        return builder.Build();
    }

    private static NetworkSegment Network() => new()
    {
        Logger = NullLogger<NetworkSegment>.Instance, Device = null!, LocalRange = null!
    };

    private sealed class UnknownServiceInfo : WatchedServiceInfo { }
    private sealed class UnknownHTTPServiceInfo : WatchedHTTPServiceInfo { }
    private sealed class UnknownRangeInfo : NetworkHostRangeInfo { }
    private sealed class PluginServiceInfo : WatchedHTTPServiceInfo { }
    private sealed class PluginHostInfo : HostFilterRuleInfo { }

    private sealed class HTTPContextModule : Autofac.Module
    {
        protected override void Load(ContainerBuilder builder) =>
            builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();
    }

    private sealed class PluginServiceContext(ILifetimeScope parent, PluginServiceInfo info, ServiceOptions options = default, string label = "default")
        : HTTPServiceContext(parent, info, options)
    {
        public string Label => label;
        public string? Marker { get; set; }
        public int Disposals { get; private set; }

        public override void Dispose()
        {
            Disposals++;

            base.Dispose();
        }

        protected override bool RegisterFilterRule(ContainerBuilder builder, IFilterRuleInfo rule)
        {
            if (rule is PluginHostInfo host)
            {
                RegisterRule<PluginHostRule>(builder, host)
                    .WithProperty(nameof(PluginHostRule.Address), host.IPv4);

                return false;
            }

            return base.RegisterFilterRule(builder, rule);
        }
    }

    private sealed class DisposalTracker { public int Disposals; }

    private sealed class PluginHostRule : HostFilterRule, IDisposable
    {
        public required IPAddress Address { get; init; }
        public required DisposalTracker Tracker { get; init; }

        public override bool MatchesAddress(IPAddress ip) => Address.Equals(ip);

        public void Dispose() => Tracker.Disposals++;
    }
}
