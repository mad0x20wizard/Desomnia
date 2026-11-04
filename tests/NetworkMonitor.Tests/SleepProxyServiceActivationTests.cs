using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Datagram;
using MadWizard.Desomnia.Network.Device.Filter;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Middleware;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using Makaretu.Dns;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class SleepProxyServiceActivationTests
{
    [Fact]
    public void InjectedServiceIsInitializedOnceAndItsPortLivesWithTheNetworkScope()
    {
        using var root = Container();
        ushort port;

        using (var network = root.BeginLifetimeScope(builder =>
            builder.RegisterType<LocalDesomniaSleepProxyService>()
                .WithParameter(TypedParameter.From(SleepProxyMetrics.Best))
                .ConfigurePipeline(p => p.Use(new LocalSleepProxyService(null)))
                .SingleInstance()))
        {
            var instance = new ServiceInstance(new SRVRecord
            {
                Name = "10-10-10-10 remote._sleep-proxy._udp.local", Target = "remote.local", Port = 5354
            }) { Text = ["impl=Desomnia", "ver=3.4.0"] };
            var create = network.Resolve<Func<ServiceInstance, NetworkService>>();
            var remote = Assert.IsType<DesomniaSleepProxyService>(create(instance));

            var service = network.Resolve<Consumer>().Service;
            port = ((IPService)service).Port;

            Assert.NotEqual((ushort)0, port);
            Assert.Same(service, network.Resolve<LocalDesomniaSleepProxyService>());
            Assert.Equal(SleepProxyMetrics.Best, service.Metrics);
            Assert.Equal(ProductInfo.Name, service.Properties["IMPL"]);
            Assert.Equal(ProductInfo.Version, service.Properties["VER"]);
            Assert.True(service.Capabilities.Supports("ext", 1));
            Assert.True(service.Capabilities.Supports("ext:service:example", 2));
            AssertPortInUse(port);

            Assert.NotSame(service, remote);
            Assert.NotSame(remote, create(instance));
            Assert.IsType<DesomniaSleepProxyService>(network.Resolve<DesomniaSleepProxyService>(TypedParameter.From(instance)));
            Assert.Equal((ushort)5354, ((IPService)remote).Port);
            Assert.False(remote.Capabilities.Supports("ext", 1));
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)service.Properties).Clear());
        }

        // Disposing the network must release the port even while the root socket service lives.
        using var rebound = Bind(port);
    }

    [Fact]
    public void FailedActivationReleasesItsReservationImmediately()
    {
        using var root = Container();
        ushort port = 0;
        using var network = root.BeginLifetimeScope(builder =>
            builder.RegisterType<LocalDesomniaSleepProxyService>()
                .WithParameter(TypedParameter.From(SleepProxyMetrics.Best))
                .ConfigurePipeline(p => p.Use(new LocalSleepProxyService(null)))
                .OnActivating(args =>
                {
                    port = ((IPService)args.Instance).Port;
                    throw new InvalidOperationException("Activation failed.");
                })
                .SingleInstance());

        Assert.Throws<DependencyResolutionException>(() => network.Resolve<LocalDesomniaSleepProxyService>());
        Assert.NotEqual((ushort)0, port);

        using var rebound = Bind(port);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PortRemainsReservedUntilItsLastOwnerDisposes(bool shared)
    {
        using var sockets = new UDPSocketService(NullLoggerFactory.Instance);
        using var first = sockets.Reserve(0, shared);
        using var second = sockets.Reserve(first.Port, shared);

        Assert.Equal(first.Port, second.Port);
        Assert.Throws<InvalidOperationException>(() => sockets.Reserve(first.Port, !shared));
        AssertPortInUse(first.Port);

        first.Dispose();
        first.Dispose();
        AssertPortInUse(second.Port);

        second.Dispose();
        using var rebound = Bind(second.Port);
    }

    private static IContainer Container()
    {
        var registry = new SleepProxyExtensionRegistry([], [], [], []);
        registry.Capabilities.Add("ext:service:example", 2);

        var builder = new ContainerBuilder();
        NetworkContext.RegisterServices(builder);
        NetworkContext.RegisterSleepProxy(builder, new());
        builder.RegisterInstance<ILoggerFactory>(NullLoggerFactory.Instance);
        builder.RegisterInstance(registry);
        builder.RegisterType<UDPSocketService>().SingleInstance();
        builder.RegisterType<TrafficFilterRequest>();
        builder.RegisterType<Consumer>();
        return builder.Build();
    }

    private static void AssertPortInUse(ushort port) => Assert.Throws<SocketException>(() =>
    {
        using var competing = Bind(port);
    });

    private static Socket Bind(ushort port)
    {
        var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp)
        {
            DualMode = true,
            ExclusiveAddressUse = true
        };

        try
        {
            socket.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class Consumer(LocalDesomniaSleepProxyService service)
    {
        public LocalDesomniaSleepProxyService Service => service;
    }
}
