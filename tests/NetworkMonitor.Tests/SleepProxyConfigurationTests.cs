using Autofac;
using MadWizard.Desomnia.Configuration.Binding;
using MadWizard.Desomnia.Configuration.Model;
using MadWizard.Desomnia.Configuration.Xml;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Microsoft.Extensions.Configuration;
using Makaretu.Dns;
using System.ComponentModel;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class SleepProxyConfigurationTests
{
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "service=1;filter=1;range=1;")]
    [InlineData(true, "service=1;filter=1;range=1;")]
    [InlineData(false, "service;filter;range")]
    [InlineData(true, "service;filter;range")]
    public void StaticNodesBindTypedCapabilities(bool shorthand, string? extensions)
    {
        var info = ReadService(shorthand, extensions);

        if (string.IsNullOrEmpty(extensions))
            Assert.Null(info.Capabilities);
        else
            Assert.IsType<SleepProxyCapabilities>(info.Capabilities);

        using var container = Container();
        var service = Assert.IsType<SleepProxyService>(container.Resolve<Func<ServiceInfo, NetworkService>>()(info));

        Assert.Empty(service.Properties);
        Assert.Equal((ushort)5354, ((IPService)service).Port);
        Assert.Equal(SleepProxyMetrics.Worst, service.Metrics);

        if (string.IsNullOrEmpty(extensions))
        {
            Assert.IsType<SleepProxyService>(service);
        }
        else
        {
            var capabilities = service.Capabilities;

            if (info.Capabilities!.RequiresResolution)
                Assert.NotSame(info.Capabilities, capabilities);
            else
                Assert.Same(info.Capabilities, capabilities);

            Assert.True(capabilities.Supports("ext", 1));
            Assert.True(capabilities.Supports("ext:service", 1));
            Assert.True(capabilities.Supports("ext:filter", 1));
            Assert.True(capabilities.Supports("ext:range", 1));
            Assert.False(capabilities.Supports("ext:paging", 1));
            Assert.All(capabilities.ToProperties(), pair => Assert.Equal("1", pair.Value));
        }
    }

    [Theory]
    [InlineData("service=1:http=1;filter=1:http=1;range=1;")]
    [InlineData(" service = 1 : http = 1 ; filter = 1 : http = 1 ; range = 1 ")]
    public void ExplicitVersionsRemainPinnedEvenWhenNewerVersionsAreAvailable(string text)
    {
        var capabilities = Convert(text).Resolve(Supported());

        Assert.Equal("1", capabilities.ToProperties().ToDictionary()["ext:service:http"]);
        Assert.False(capabilities.Supports("ext:service:http", 3));
        Assert.False(capabilities.Supports("ext:service", 2));
        Assert.Equal(6, capabilities.ToProperties().Count());
    }

    [Fact]
    public void OmittedVersionsSelectTheLatestForEachNestedPath()
    {
        var capabilities = Convert("service:http;filter:http;range:dynamic:geo").Resolve(Supported());
        var versions = capabilities.ToProperties().ToDictionary();

        Assert.Equal("2", versions["ext:service"]);
        Assert.Equal("3", versions["ext:service:http"]);
        Assert.Equal("3", versions["ext:filter:http"]);
        Assert.Equal("2", versions["ext:range:dynamic"]);
        Assert.Equal("4", versions["ext:range:dynamic:geo"]);
        Assert.False(versions.ContainsKey("ext:range:geo"));
        Assert.All(versions, pair => Assert.DoesNotContain(',', pair.Value));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("*;")]
    public void WildcardUsesAllInstalledCapabilitiesAndCanBeResolvedPerNetwork(string text)
    {
        var selection = Convert(text);
        var core = selection.Resolve(SleepProxyExtensionRegistry.Default.Capabilities);
        var plugins = selection.Resolve(Supported());

        Assert.True(core.Supports("ext:range:dynamic", 1));
        Assert.False(core.Supports("ext:service:http", 3));
        Assert.True(plugins.Supports("ext:service:http", 3));
        Assert.Equal(Supported().ToProperties().Count(), plugins.ToProperties().Count());
        Assert.All(plugins.ToProperties(), pair => Assert.DoesNotContain(',', pair.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticProxyUsesTheSuppliedRegistryAndKeepsItsSelectedVersions(bool shorthand)
    {
        var info = ReadService(shorthand, "*");
        info.Properties["ext:service:http"] = "1";
        using var container = Container(Supported());
        var service = Assert.IsType<SleepProxyService>(container.Resolve<Func<ServiceInfo, NetworkService>>()(info));

        Assert.True(info.Capabilities!.RequiresResolution);
        Assert.False(service.Capabilities.RequiresResolution);
        Assert.True(service.Capabilities.Supports("ext:service:http", 3));
        Assert.Equal("1", service.Properties["ext:service:http"]);

        Assert.True(service.Capabilities.Supports("ext:service:http", 3));
        Assert.False(service.Capabilities.Supports("ext:service:http", 1));
    }

    [Fact]
    public void WriterUsesTheTypedStaticCapabilities()
    {
        var info = ReadService(false, "service=1");
        info.Properties["ext:service"] = "999";

        using var container = Container();
        var service = Assert.IsType<SleepProxyService>(container.Resolve<Func<ServiceInfo, NetworkService>>()(info));
        var registration = SleepProxyWriterTests.Registration();

        Assert.NotNull(SleepProxyRegistrationFormat.BuildUpdateMessage(registration, service));
    }

    [Fact]
    public void ExplicitEmptyCapabilitiesDoNotFallBackToProperties()
    {
        var capabilities = new SleepProxyCapabilities();
        var service = new SleepProxyService(5353)
        {
            Metrics = SleepProxyMetrics.Best,
            Capabilities = capabilities,
            Properties = new Dictionary<string, string> { ["ext"] = "1", ["ext:service"] = "1" }
        };

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(SleepProxyWriterTests.Registration(), service);

        Assert.Same(capabilities, service.Capabilities);
        Assert.Empty(service.Capabilities.ToProperties());
        Assert.DoesNotContain(message.Options, option => option is Naming.Options.EdnsExtensibleOption);
    }

    [Fact]
    public void FrameworkVersionCanBePinnedExplicitly()
    {
        var supported = SleepProxyCapabilities.Parse(new Dictionary<string, string>
        {
            ["ext"] = "1,2",
            ["ext:service"] = "1,2"
        });
        var capabilities = Convert("ext=1;service").Resolve(supported);

        Assert.True(capabilities.Supports("ext", 1));
        Assert.False(capabilities.Supports("ext", 2));
        Assert.True(capabilities.Supports("ext:service", 2));
    }

    [Theory]
    [InlineData("range=1:dynamic;range:dynamic:geo")]
    [InlineData("range:dynamic:geo;range=1:dynamic")]
    public void RepeatedParentsShareOneExplicitVersion(string text)
    {
        var versions = Convert(text).Resolve(Supported()).ToProperties().ToDictionary();

        Assert.Equal("1", versions["ext:range"]);
        Assert.Equal("2", versions["ext:range:dynamic"]);
        Assert.Equal("4", versions["ext:range:dynamic:geo"]);
    }

    [Theory]
    [InlineData("service=1,2")]
    [InlineData("service=0")]
    [InlineData("service=65536")]
    [InlineData("service=-1")]
    [InlineData("service=")]
    [InlineData("service=latest")]
    [InlineData("service=1=2")]
    [InlineData("service::http")]
    [InlineData("service:")]
    [InlineData("service; ;filter")]
    [InlineData("service;;")]
    [InlineData(";")]
    [InlineData("service=1;SERVICE=2")]
    [InlineData("service:http=1;service:http=2")]
    [InlineData("*;service")]
    [InlineData("service:*")]
    [InlineData("ser vice")]
    public void InvalidDeclarationsFailDuringBinding(string text)
    {
        // Merely reading the configuration must fail, before constructing a runtime service.
        Assert.Throws<ConfigurationValueException>(() => ReadService(false, text));
        Assert.Throws<ConfigurationValueException>(() => ReadService(true, text));
    }

    [Theory]
    [InlineData("service=99")]
    [InlineData("service:http")]
    [InlineData("missing=1")]
    public void UnsupportedSelectionsFailBeforeHandoff(string text)
    {
        var info = ReadService(false, text);

        Assert.Throws<NotSupportedException>(() => info.Capabilities!.Resolve(SleepProxyExtensionRegistry.Default.Capabilities));
    }

    [Fact]
    public void DiscoveredCapabilitiesStillAcceptMultipleAdvertisedVersionsAndTxtUpdates()
    {
        var instance = new Naming.ServiceInstance(new Makaretu.Dns.SRVRecord
        {
            Name = "10-10-10-10 proxy._sleep-proxy._udp.local", Target = "proxy.local", Port = 5353
        }) { Text = ["ext:filter=1,2"] };

        using var container = Container();
        var service = container.Resolve<Func<Naming.ServiceInstance, SleepProxyService>>()(instance);

        Assert.True(service.Capabilities.Supports("ext:filter", 1));
        Assert.True(service.Capabilities.Supports("ext:filter", 2));

        instance.Text = ["ext:filter=2"];

        Assert.False(service.Capabilities.Supports("ext:filter", 1));
    }

    [Fact]
    public void StaticConfigurationDoesNotInferCapabilitiesFromProductVersion()
    {
        var info = new SleepProxyServiceInfo { Name = "proxy" };

        info.Properties["impl"] = "Desomnia";
        info.Properties["ver"] = "3.4.0";

        using var container = Container();
        Assert.IsType<SleepProxyService>(container.Resolve<Func<ServiceInfo, NetworkService>>()(info));
    }

    private static Autofac.IContainer Container(SleepProxyCapabilities? supported = null)
    {
        var registry = new SleepProxyExtensionRegistry([], [], [], []);

        if (supported != null)
            foreach (var (name, versions) in supported.ToProperties())
                registry.Capabilities.Add(name, versions.Split(',').Select(ushort.Parse).ToArray());

        var builder = new ContainerBuilder();
        NetworkContext.RegisterServices(builder);
        NetworkContext.RegisterSleepProxy(builder, new());
        builder.RegisterInstance(registry);
        return builder.Build();
    }

    private static SleepProxyCapabilities Convert(string text)
        => (SleepProxyCapabilities)TypeDescriptor.GetConverter(typeof(SleepProxyCapabilities)).ConvertFromInvariantString(text)!;

    private static SleepProxyCapabilities Supported() => SleepProxyCapabilities.Parse(new Dictionary<string, string>
    {
        ["ext"] = "1",
        ["ext:paging"] = "1",
        ["ext:service"] = "1,2",
        ["ext:service:http"] = "1,3",
        ["ext:filter"] = "1,2",
        ["ext:filter:http"] = "1,3",
        ["ext:range"] = "1,2",
        ["ext:range:dynamic"] = "1,2",
        ["ext:range:dynamic:geo"] = "1,4"
    });

    private static SleepProxyServiceInfo ReadService(bool shorthand, string? extensions)
    {
        string attribute = extensions == null ? "" : $"ext=\"{extensions}\"";
        NetworkHostInfo info = shorthand
            ? Read<NetworkSleepProxyInfo>($"<SleepProxy name=\"proxy\" port=\"5354\" metrics=\"worst\" {attribute} />")
            : Read<NetworkHostInfo>($"<Host name=\"proxy\"><SleepProxyService port=\"5354\" metrics=\"worst\" {attribute} /></Host>");

        return Assert.IsType<SleepProxyServiceInfo>(Assert.Single(info.Services));
    }

    private static T Read<T>(string xml)
    {
        var path = Path.GetTempFileName();

        try
        {
            File.WriteAllText(path, xml);

            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().Add(new ExtendedXmlConfigurationSource(path)
            {
                Collections = CollectionElements.Derive([typeof(T)])
            }).Build();

            return StrictConfigurationBinder.Get<T>(configuration, options => options.BindNonPublicProperties = true)!;
        }
        finally
        {
            File.Delete(path);
        }
    }
}
