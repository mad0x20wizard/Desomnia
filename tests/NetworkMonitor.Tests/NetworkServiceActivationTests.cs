using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Makaretu.Dns;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class NetworkServiceActivationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FactoryCreatesIndependentServicesWithConfiguredMetadata(bool sleepProxy)
    {
        using var container = Container(sleepProxy);
        var createService = container.Resolve<Func<ServiceInfo, NetworkService>>();
        var info = new ServiceInfo
        {
            Name = "Web",
            ServiceName = "http",
            InstanceName = "Website",
            Port = 8080,
            Priority = 10,
            Weight = 20,
            Properties = new Dictionary<string, string> { ["PATH"] = "/site" }
        };

        var first = createService(info);
        var second = createService(info);

        Assert.NotSame(first, second);
        Assert.Equal("Web", first.Name);
        Assert.Equal("http", first.ServiceName);
        Assert.Equal("Website", first.InstanceName);
        Assert.Equal(new IPService(IPProtocol.TCP, 8080), (IPService)first);
        Assert.Equal((ushort)10, first.Priority);
        Assert.Equal((ushort)20, first.Weight);
        Assert.Equal("/site", first.Properties["path"]);
        Assert.Equal(info.LocalDomainName, first.LocalDomainName);

        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)first.Properties)["PATH"] = "/changed");

        Assert.Equal("/site", info.Properties["PATH"]);
        Assert.Equal("/site", second.Properties["path"]);
        Assert.Equal("ssh", createService(new ServiceInfo { Name = "SSH", Port = 22 }).ServiceName);
    }

    [Fact]
    public void SleepProxyRegistrationIsConfinedToItsNetworkScope()
    {
        using var root = new ContainerBuilder().Build();
        using var ordinary = root.BeginLifetimeScope(NetworkContext.RegisterServices);
        using var proxy = root.BeginLifetimeScope(builder =>
        {
            NetworkContext.RegisterServices(builder);
            NetworkContext.RegisterSleepProxy(builder, new());
        });

        var instance = Advertisement("sleep-proxy", "Desomnia");
        var info = new SleepProxyServiceInfo(5354) { Name = "Configured proxy" };

        Assert.IsType<NetworkService>(ordinary.Resolve<NetworkService>(TypedParameter.From(instance)));
        Assert.IsType<DesomniaSleepProxyService>(proxy.Resolve<NetworkService>(TypedParameter.From(instance)));
        Assert.IsType<SleepProxyService>(proxy.Resolve<NetworkService>(TypedParameter.From(info)));
        Assert.IsType<NetworkService>(ordinary.Resolve<NetworkService>(TypedParameter.From(info)));

        Assert.False(root.IsRegistered<NetworkService>());
        Assert.False(root.IsRegistered<SleepProxyService>());
        Assert.False(ordinary.IsRegistered<SleepProxyService>());
        Assert.False(ordinary.IsRegistered<DesomniaSleepProxyService>());
        Assert.False(ordinary.IsRegistered<SleepProxyExtensionRegistry>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitConstructorParametersRemainUsable(bool withConfiguration)
    {
        using var container = Container();
        var parameters = new List<Parameter>
        {
            new NamedParameter("name", "Direct"),
            new NamedParameter("service", new IPService(IPProtocol.UDP, 53))
        };

        if (withConfiguration)
            parameters.Add(TypedParameter.From(new ServiceInfo { Name = "Configured", Port = 80 }));

        var service = container.Resolve<NetworkService>(parameters);

        Assert.Equal("Direct", service.Name);
        Assert.Equal(new IPService(IPProtocol.UDP, 53), (IPService)service);
    }

    [Theory]
    [InlineData(typeof(NetworkService))]
    [InlineData(typeof(SleepProxyService))]
    public void ExplicitProxyParametersOverrideConfiguredDefaults(Type requested)
    {
        using var container = Container();
        var info = new SleepProxyServiceInfo(5354) { Name = "Configured proxy", Metrics = SleepProxyMetrics.Best };
        var service = Assert.IsType<SleepProxyService>(container.Resolve(requested,
            TypedParameter.From(info),
            new NamedParameter("name", "Explicit proxy"),
            new NamedParameter("port", (ushort)5355),
            TypedParameter.From(SleepProxyMetrics.Worst)));

        Assert.Equal("Explicit proxy", service.Name);
        Assert.Equal(new IPService(IPProtocol.UDP, 5355), (IPService)service);
        Assert.Equal(SleepProxyMetrics.Worst, service.Metrics);
    }

    [Theory]
    [InlineData(typeof(NetworkService))]
    [InlineData(typeof(SleepProxyService))]
    [InlineData(typeof(DesomniaSleepProxyService))]
    public void ExplicitProxyParametersOverrideAnAdvertisementWithoutParsingItsMetrics(Type requested)
    {
        using var container = Container();
        var instance = new ServiceInstance(new SRVRecord
        {
            Name = "proxy._sleep-proxy._udp.local", Target = "proxy.local", Port = 5354
        }) { Text = ["impl=Desomnia"] };

        var service = Assert.IsType<DesomniaSleepProxyService>(container.Resolve(requested,
            TypedParameter.From(instance),
            new NamedParameter("name", "Explicit proxy"),
            new NamedParameter("port", (ushort)5355),
            TypedParameter.From(SleepProxyMetrics.Worst)));

        Assert.Equal("Explicit proxy", service.Name);
        Assert.Equal(new IPService(IPProtocol.UDP, 5355), (IPService)service);
        Assert.Equal(SleepProxyMetrics.Worst, service.Metrics);
        Assert.Same(instance.Properties, service.Properties);
    }

    [Theory]
    [InlineData(typeof(SleepProxyService))]
    [InlineData(typeof(DesomniaSleepProxyService))]
    public void ExplicitProxyParametersWorkWithoutASource(Type requested)
    {
        using var container = Container();
        var service = Assert.IsAssignableFrom<SleepProxyService>(container.Resolve(requested,
            new NamedParameter("port", (ushort)5355),
            TypedParameter.From(SleepProxyMetrics.Worst)));

        Assert.Equal(requested, service.GetType());
        Assert.Equal("SleepProxy", service.Name);
        Assert.Equal(new IPService(IPProtocol.UDP, 5355), (IPService)service);
        Assert.Equal(SleepProxyMetrics.Worst, service.Metrics);
        Assert.Empty(service.Properties);
    }

    [Fact]
    public void WatchedServicesUseTheSameInitializationAndRetainTheirScopedSingleton()
    {
        using var container = Container();
        var info = new WatchedServiceInfo
        {
            Name = "Web", Port = 80, InstanceName = "Site", Priority = 3,
            Properties = { ["path"] = "/" }
        };
        using var first = new NetworkServiceContext(container, info);
        using var second = new NetworkServiceContext(container, info);

        Assert.Same(first.Service, first.Scope.Resolve<NetworkService>());
        Assert.NotSame(first.Service, second.Service);
        Assert.False(first.Scope.IsRegistered<ServiceInfo>());
        Assert.Equal("Site", first.Service.InstanceName);
        Assert.Equal((ushort)3, first.Service.Priority);
        Assert.Equal("/", first.Service.Properties["PATH"]);
        Assert.Equal(new IPService(IPProtocol.TCP, 80), (IPService)first.Service);
    }

    [Theory]
    [InlineData(typeof(NetworkService), "http", "Desomnia", typeof(NetworkService))]
    [InlineData(typeof(NetworkService), "sleep-proxy", "AnotherProxy", typeof(SleepProxyService))]
    [InlineData(typeof(NetworkService), "sleep-proxy", "Desomnia", typeof(DesomniaSleepProxyService))]
    [InlineData(typeof(SleepProxyService), "sleep-proxy", "AnotherProxy", typeof(SleepProxyService))]
    [InlineData(typeof(SleepProxyService), "sleep-proxy", "Desomnia", typeof(DesomniaSleepProxyService))]
    [InlineData(typeof(DesomniaSleepProxyService), "sleep-proxy", "Desomnia", typeof(DesomniaSleepProxyService))]
    public void AdvertisementSelectsTheImplementationAndSharesReadOnlyMetadata(Type requested, string name, string implementation, Type expected)
    {
        using var container = Container();
        var instance = Advertisement(name, implementation);
        var service = Assert.IsAssignableFrom<NetworkService>(container.Resolve(requested, TypedParameter.From(instance)));

        Assert.Equal(expected, service.GetType());
        Assert.Equal(instance.ServiceName, service.Name);
        Assert.Equal(instance.Service, (IPService)service);
        Assert.Equal(instance.Name, service.InstanceName);
        Assert.Equal((ushort)4, service.Priority);
        Assert.Equal((ushort)7, service.Weight);
        Assert.Same(instance.Properties, service.Properties);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)service.Properties).Clear());

        if (service is SleepProxyService proxy)
        {
            Assert.Equal(SleepProxyMetrics.Best, proxy.Metrics);
        }

        instance.Text = ["EXT=1", "path=/updated", "PATH=/ignored"];

        Assert.Equal("/updated", service.Properties["PATH"]);
        Assert.False(service.Properties.ContainsKey("impl"));
        Assert.Equal(expected, service.GetType());
        Assert.Same(instance.Properties, service.Properties);

        instance.Text = null;
        Assert.Empty(service.Properties);
    }

    [Theory]
    [InlineData(typeof(SleepProxyService), "http", "Desomnia")]
    [InlineData(typeof(DesomniaSleepProxyService), "http", "Desomnia")]
    [InlineData(typeof(DesomniaSleepProxyService), "sleep-proxy", "AnotherProxy")]
    public void ExplicitSpecializationsRejectIncompatibleAdvertisements(Type requested, string name, string implementation)
    {
        using var container = Container();

        var error = Assert.Throws<DependencyResolutionException>(() =>
            container.Resolve(requested, TypedParameter.From(Advertisement(name, implementation))));

        Assert.IsType<ArgumentException>(error.GetBaseException());
    }

    [Fact]
    public void StaticConfigurationDoesNotSelectTheDesomniaImplementation()
    {
        using var container = Container();
        var info = new SleepProxyServiceInfo { Name = "Configured proxy", Properties = { ["impl"] = "Desomnia" } };

        Assert.IsType<SleepProxyService>(container.Resolve<NetworkService>(TypedParameter.From(info)));

        var error = Assert.Throws<DependencyResolutionException>(() =>
            container.Resolve<DesomniaSleepProxyService>(TypedParameter.From(info)));

        Assert.IsType<ArgumentException>(error.GetBaseException());
    }

    [Fact]
    public void DesomniaSelectionRetainsTheSleepProxyRegistrationPreparation()
    {
        using var container = Container();
        int preparations = 0;
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterType<SleepProxyService>()
                .PropertiesAutowired()
                .OnPreparing(args =>
                {
                    preparations++;
                    args.AddParameter(SleepProxyMetrics.Worst);
                }));

        var service = Assert.IsType<DesomniaSleepProxyService>(scope.Resolve<NetworkService>(
            TypedParameter.From(Advertisement("sleep-proxy", "Desomnia"))));

        Assert.Equal(1, preparations);
        Assert.Equal(SleepProxyMetrics.Worst, service.Metrics);
    }

    [Fact]
    public void DiscoveryInsideAWatchedServiceScopeDoesNotInheritItsConfiguration()
    {
        using var container = Container();
        using var watched = new NetworkServiceContext(container, new WatchedServiceInfo { Name = "Web", Port = 80 });
        var instance = Advertisement("sleep-proxy", "Desomnia");
        var create = watched.Scope.Resolve<Func<ServiceInstance, SleepProxyMetrics, SleepProxyService>>();

        var service = create(instance, SleepProxyMetrics.Worst);

        Assert.IsType<DesomniaSleepProxyService>(service);
        Assert.Equal(SleepProxyMetrics.Worst, service.Metrics);
        Assert.Equal(instance.Service, (IPService)service);
        Assert.Same(instance.Properties, service.Properties);
        Assert.NotSame(service, create(instance, SleepProxyMetrics.Worst));
        Assert.Equal("Web", watched.Service.Name);
    }

    [Fact]
    public void WatchedServiceUsesItsOwnConfigurationDespiteAnExplicitSource()
    {
        using var container = Container();
        var info = new WatchedServiceInfo
        {
            Name = "Web", Port = 80, InstanceName = "Configured site",
            Properties = { ["path"] = "/configured" }
        };
        using var watched = new NetworkServiceContext(container, info);
        var instance = Advertisement("http", "AnotherServer");
        var service = watched.Scope.Resolve<NetworkService>(TypedParameter.From(instance));

        Assert.Equal(info.Name, service.Name);
        Assert.Equal((IPService)info, (IPService)service);
        Assert.Equal(info.InstanceName, service.InstanceName);
        Assert.Equal("/configured", service.Properties["path"]);
        Assert.False(service.Properties.ContainsKey("impl"));
        Assert.Same(service, watched.Service);
    }

    private static ServiceInstance Advertisement(string name, string implementation) => new(new SRVRecord
    {
        Name = $"10-10-10-10 proxy._{name}._udp.local",
        Target = "proxy.local",
        Port = 5354,
        Priority = 4,
        Weight = 7
    }) { Text = [$"impl={implementation}"] };

    [Theory]
    [InlineData("*")]
    [InlineData("service:example")]
    public void CapabilitiesResolveInTheCallingNetworkWithoutChangingConfiguration(string extensions)
    {
        using var container = Container();
        using var first = Network(container, 1);
        using var second = Network(container, 2);
        var selection = Capabilities(extensions);
        var info = new SleepProxyServiceInfo(5354) { Name = "proxy", Capabilities = selection };

        var firstService = Assert.IsType<SleepProxyService>(first.Resolve<Func<ServiceInfo, NetworkService>>()(info));
        var secondService = Assert.IsType<SleepProxyService>(second.Resolve<Func<ServiceInfo, NetworkService>>()(info));

        Assert.True(firstService.Capabilities.Supports("ext:service:example", 1));
        Assert.False(firstService.Capabilities.Supports("ext:service:example", 2));
        Assert.True(secondService.Capabilities.Supports("ext:service:example", 2));
        Assert.Same(selection, info.Capabilities);
        Assert.True(selection.RequiresResolution);
        Assert.Equal("proxy", firstService.Name);
        Assert.Equal(new IPService(IPProtocol.UDP, 5354), (IPService)firstService);
    }

    [Theory]
    [InlineData(typeof(NetworkService))]
    [InlineData(typeof(SleepProxyService))]
    public void ExplicitCapabilitiesOverrideTheConfiguredDefaults(Type requested)
    {
        using var container = Container();
        var capabilities = Capabilities("ext=1;filter=1");
        var info = new SleepProxyServiceInfo
        {
            Name = "Configured proxy", Capabilities = Capabilities("ext=1;service=1")
        };

        var service = Assert.IsType<SleepProxyService>(container.Resolve(requested,
            TypedParameter.From(info), TypedParameter.From(capabilities)));

        Assert.Same(capabilities, service.Capabilities);
        Assert.Equal(info.Name, service.Name);
        Assert.False(info.Capabilities.Supports("ext:filter", 1));
    }

    [Theory]
    [InlineData(typeof(NetworkService), "AnotherProxy", typeof(SleepProxyService))]
    [InlineData(typeof(SleepProxyService), "AnotherProxy", typeof(SleepProxyService))]
    [InlineData(typeof(NetworkService), "Desomnia", typeof(DesomniaSleepProxyService))]
    [InlineData(typeof(SleepProxyService), "Desomnia", typeof(DesomniaSleepProxyService))]
    [InlineData(typeof(DesomniaSleepProxyService), "Desomnia", typeof(DesomniaSleepProxyService))]
    public void ExplicitCapabilitiesSurviveAdvertisementSpecialization(Type requested, string implementation, Type expected)
    {
        using var container = Container();
        var capabilities = Capabilities("ext=1;filter=1");
        var instance = Advertisement("sleep-proxy", implementation);

        var service = Assert.IsAssignableFrom<SleepProxyService>(container.Resolve(requested,
            TypedParameter.From(instance), TypedParameter.From(capabilities)));

        Assert.Equal(expected, service.GetType());
        Assert.Same(capabilities, service.Capabilities);

        instance.Text = ["ext:filter=2"];

        Assert.Same(capabilities, service.Capabilities);
        Assert.False(service.Capabilities.Supports("ext:filter", 2));
    }

    [Fact]
    public void ReplacementRegistrationReceivesCapabilitiesDuringActivation()
    {
        using var container = Container();
        var capabilities = Capabilities("ext=1;service=1");
        SleepProxyCapabilities? activatedCapabilities = null;
        using var scope = container.BeginLifetimeScope(builder =>
            builder.RegisterType<SleepProxyService>()
                .PropertiesAutowired()
                .OnActivating(args => activatedCapabilities = args.Instance.Capabilities));

        var service = scope.Resolve<Func<ServiceInfo, NetworkService>>()(new SleepProxyServiceInfo
        {
            Name = "Configured proxy", Capabilities = capabilities
        });

        Assert.Same(capabilities, activatedCapabilities);
        Assert.Same(capabilities, Assert.IsType<SleepProxyService>(service).Capabilities);
        Assert.Equal("Configured proxy", service.Name);
    }

    [Fact]
    public void UnsupportedCapabilityAndActivationFailuresAreNotHiddenByFallback()
    {
        using var container = Container();
        using var network = Network(container, 1);
        var info = new SleepProxyServiceInfo
        {
            Name = "proxy", Capabilities = Capabilities("missing")
        };

        var unsupported = Assert.Throws<DependencyResolutionException>(() =>
            network.Resolve<Func<ServiceInfo, NetworkService>>()(info));

        Assert.IsType<NotSupportedException>(unsupported.GetBaseException());

        var failure = new InvalidOperationException("Activation failed.");
        using var failing = container.BeginLifetimeScope(builder =>
            builder.RegisterType<SleepProxyService>()
                .PropertiesAutowired()
                .OnActivating(_ => throw failure));

        var activation = Assert.Throws<DependencyResolutionException>(() =>
            failing.Resolve<Func<ServiceInfo, NetworkService>>()(new SleepProxyServiceInfo { Name = "proxy" }));

        Assert.Same(failure, activation.GetBaseException());
    }

    private static IContainer Container(bool sleepProxy = true)
    {
        var builder = new ContainerBuilder();
        NetworkContext.RegisterServices(builder);

        if (sleepProxy)
            NetworkContext.RegisterSleepProxy(builder, new());

        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        return builder.Build();
    }

    private static SleepProxyCapabilities Capabilities(string text) =>
        (SleepProxyCapabilities)System.ComponentModel.TypeDescriptor.GetConverter(typeof(SleepProxyCapabilities))
            .ConvertFromInvariantString(text)!;

    private static ILifetimeScope Network(ILifetimeScope parent, ushort version)
    {
        var registry = new SleepProxyExtensionRegistry([], [], [], []);
        registry.Capabilities.Add("ext:service:example", version);
        return parent.BeginLifetimeScope(builder => builder.RegisterInstance(registry));
    }
}
