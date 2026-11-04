using Autofac;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Discovery.BuiltIn;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Naming.Options;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Neighborhood.Options;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Middleware.Registration;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Makaretu.Dns;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class SleepProxyWriterTests
{
    internal static SleepProxyRegistration Registration()
    {
        var reg = new SleepProxyRegistration("client", "client", new EdnsOwnerOption { PrimaryMac = PhysicalAddress.Parse("020000000001"), Sequence = 7 },
            new EdnsLeaseOption { Duration = TimeSpan.FromMinutes(10) });

        reg.IPAddresses[IPAddress.Parse("192.0.2.100")] = new();
        reg.Services.Add(new WatchedServiceInfo
        {
            Name = "Web",
            ServiceName = "http",
            Protocol = IPProtocol.TCP,
            Port = 80
        });

        return reg;
    }

    internal static SleepProxyService Proxy(bool extensions = true, Action<IDictionary<string, string>>? configure = null)
    {
        var properties = new Dictionary<string, string>();

        if (extensions)
        {
            properties["impl"] = "Desomnia";

            foreach (var pair in SleepProxyExtensionRegistry.Default.Capabilities.ToProperties())
                properties.Add(pair.Key, pair.Value);
        }

        configure?.Invoke(properties);

        return CreateProxyService(Advertisement(properties));
    }

    private static SleepProxyService CreateProxyService(ServiceInstance instance)
    {
        var builder = new ContainerBuilder();
        NetworkContext.RegisterServices(builder);
        NetworkContext.RegisterSleepProxy(builder, new());

        using var container = builder.Build();
        return container.Resolve<Func<ServiceInstance, SleepProxyService>>()(instance);
    }

    private static ServiceInstance Advertisement(IDictionary<string, string> properties) => new(new SRVRecord
    {
        Name = "10-10-10-10 proxy._sleep-proxy._udp.local",
        Target = "proxy.local",
        Port = 5353,
        TTL = TimeSpan.FromMinutes(5)
    })
    {
        Text = properties.Select(pair => $"{pair.Key}={pair.Value}").ToArray()
    };

    internal static Message RoundTrip(Message message)
    {
        RuntimeHelpers.RunClassConstructor(typeof(DNSService).TypeHandle);

        return (Message)new Message().Read(message.ToByteArray());
    }

    [Fact]
    public void ProductVersionDoesNotSubstituteForCapabilities()
    {
        var instance = Advertisement(new Dictionary<string, string> { ["impl"] = "Desomnia", ["ver"] = "99.0.0" });
        var proxy = Assert.IsType<DesomniaSleepProxyService>(CreateProxyService(instance));

        Assert.Throws<NotSupportedException>(() => SleepProxyRegistrationFormat.BuildUpdateMessage(Registration(), proxy));

        instance.Text = ["impl=Desomnia", "ver=99.0.0", "ext=1", "ext:service=1"];

        Assert.NotNull(SleepProxyRegistrationFormat.BuildUpdateMessage(Registration(), proxy));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("AnotherProxy")]
    public void ExtensionSupportDoesNotImplyDesomnia(string? implementation)
    {
        var properties = new Dictionary<string, string>
        {
            ["ext"] = "1",
            ["ext:service"] = "1"
        };

        if (implementation != null)
            properties["impl"] = implementation;

        var service = CreateProxyService(Advertisement(properties));
        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(Registration(), service);

        Assert.IsType<SleepProxyService>(service);
        Assert.True(service.Capabilities.Supports("ext", 1));
        Assert.Single(message.Options.OfType<EdnsNetworkServiceInfoOption>());
    }

    [Theory]
    [InlineData("3.4.0", "3.4.0")]
    [InlineData("3.4.0-alpha2", "3.4.0")]
    [InlineData("3.4.0-alpha2+build.123", "3.4.0")]
    [InlineData("3.4.0+build.123", "3.4.0")]
    [InlineData("3.4.0.5", "3.4.0.5")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("unknown", null)]
    public void DesomniaExposesItsNumericProductVersion(string? advertised, string? expected)
    {
        var properties = new Dictionary<string, string> { ["IMPL"] = "Desomnia" };

        if (advertised != null)
            properties["VER"] = advertised;

        var service = Assert.IsType<DesomniaSleepProxyService>(
            CreateProxyService(Advertisement(properties)));

        Assert.Equal(expected == null ? null : new Version(expected), service.Version);
        Assert.Empty(service.Capabilities.ToProperties());
    }

    [Fact]
    public void StandardProxyKeepsStandardDnsButCannotSilentlyDropPolicy()
    {
        var reg = Registration();
        var message = RoundTrip(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, Proxy(false)));

        Assert.DoesNotContain(message.Options, option => option is EdnsExtensibleOption);
        Assert.Single(((SleepProxyRegistration)message).Services);

        reg.Services[0].Add(new EveryHostFilterRuleInfo { Type = FilterRuleType.Must });

        Assert.Throws<NotSupportedException>(() => SleepProxyRegistrationFormat.BuildUpdateMessage(reg, Proxy(false)));
    }

    [Fact]
    public void FullInstanceAssociationKeepsTwoServicesOfSameTypeSeparate()
    {
        var reg = Registration();

        reg.Services[0].InstanceName = "First";
        reg.Services.Add(new WatchedServiceInfo
        {
            Name = "Second",
            InstanceName = "Second",
            ServiceName = "http",
            Port = 8080,
            HostRangeFilterRule = [new LocalRangeFilterRuleInfo { Type = FilterRuleType.Must }]
        });

        var message = RoundTrip(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, Proxy()));

        Assert.Equal(2, message.Options.OfType<EdnsNetworkServiceInfoOption>().Select(option => option.ServiceInstance).Distinct().Count());

        var received = (SleepProxyRegistration)message;

        Assert.Empty(received.Services.Single(service => service.Name == "Web"));
        Assert.Single(received.Services.Single(service => service.Name == "Second"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1,")]
    [InlineData("auto")]
    [InlineData("1, 2")]
    public void MalformedCapabilitiesAreNotStandardFallback(string value)
    {
        var proxy = CreateProxyService(Advertisement(new Dictionary<string, string> { ["ext"] = value }));

        Assert.Throws<FormatException>(() => SleepProxyRegistrationFormat.BuildUpdateMessage(Registration(), proxy));
    }

    [Fact]
    public void ExplicitVersionListsAreNotMinimumOrMaximumVersions()
    {
        var capabilities = SleepProxyCapabilities.Parse(new Dictionary<string, string> { ["EXT"] = "1,3", ["ext:filter"] = "2" });

        Assert.True(capabilities.Supports("ext", 3));
        Assert.False(capabilities.Supports("ext", 2));
        Assert.Throws<NotSupportedException>(() => capabilities.Select("ext:filter", [1]));
    }

    [Fact]
    public void PagingReordersDeduplicatesAndMergesCompleteOptions()
    {
        var reg = Registration();

        for (int i = 0; i < 12; i++)
            reg.Services.Add(new WatchedServiceInfo
            {
                Name = "Service" + i,
                ServiceName = "test" + i,
                Port = (ushort)(1000 + i)
            });

        var pages = MTUSleepProxyMessageSplitter.Split(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, Proxy()), 600);

        Assert.True(pages.Length > 1);
        Assert.All(pages, page => Assert.InRange(page.ToByteArray().Length, 1, 600));

        var burst = new SleepProxyRegistrationMessageBurst(RoundTrip(pages[^1]));

        foreach (var page in pages.Reverse())
        {
            burst.Add(RoundTrip(page));
            burst.Add(RoundTrip(page));
        }

        Assert.True(burst.IsSatisfied);
        Assert.Equal(pages.Length, burst.Count);

        var parsed = (SleepProxyRegistration)burst.Merge();

        Assert.Equal(reg.Services.Count, parsed.Services.Count);
    }

    [Fact]
    public void ChangedDuplicatePageAndIncompleteBurstsAreRejected()
    {
        var first = SleepProxyRegistrationFormat.BuildUpdateMessage(Registration(), Proxy());

        first.Options.OfType<EdnsPagingOption>().Single().Count = 2;

        var burst = new SleepProxyRegistrationMessageBurst(first);

        Assert.Throws<FormatException>(() => burst.Merge());

        var different = RoundTrip(first);

        different.Options.OfType<EdnsNetworkServiceInfoOption>().Single().Name = "changed";

        Assert.Throws<FormatException>(() => burst.Add(different));
    }

    [Fact]
    public void OversizedOptionIsNotSplitAndFragmentationRequiresExplicitOptIn()
    {
        var reg = Registration();

        reg.Services[0].Name = new string('x', 2000);

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(reg, Proxy());

        Assert.Throws<NotSupportedException>(() => MTUSleepProxyMessageSplitter.Split(message, 600));
        Assert.Single(MTUSleepProxyMessageSplitter.Split(message, null));

        var properties = Proxy().Properties.Where(pair => pair.Key != "ext:paging").ToDictionary();
        var proxy = CreateProxyService(Advertisement(properties));

        Assert.Throws<NotSupportedException>(() => MTUSleepProxyMessageSplitter.Split(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, proxy), 600));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DiscoverySharesTxtOnlyWithServicesItCreates(bool configured, bool initialTxt)
    {
        var network = new NetworkSegment()
        {
            Logger = NullLogger<NetworkSegment>.Instance,
            Device = null!,
            LocalRange = null!
        };
        var host = new NetworkHost("proxy") { Network = network };

        network.AddHost(host);

        var options = configured ? new ServiceOptions(ServiceFlags.Static) : default;
        var capabilities = SleepProxyExtensionRegistry.Default.Capabilities;
        SleepProxyService? existing = null;

        if (configured)
        {
            existing = new SleepProxyService(5353)
            {
                Name = "Pinned",
                Metrics = SleepProxyMetrics.Worst,
                Capabilities = capabilities,
                Properties = new Dictionary<string, string> { ["configured"] = "preserved" }
            };

            existing.InstanceName = "configured instance";
            existing.Priority = 9;
            existing.Weight = 7;
            host.AddService(existing, options);
        }

        using var detector = (IDisposable)new SleepProxyDetector
        {
            Network = network,
            Context = null!,
            Browser = null!,
            Logger = NullLogger<SleepProxyDetector>.Instance,
            CreateProxyService = (instance, _) => CreateProxyService(instance)
        };
        var instance = new ServiceInstance(new SRVRecord
        {
            Name = "10-10-10-10 proxy._sleep-proxy._udp.local",
            Target = "proxy.local",
            Port = 5353,
            TTL = TimeSpan.FromMinutes(5)
        })
        { Text = initialTxt ? ["impl=Desomnia", "ver=3.3.0"] : null };

        typeof(SleepProxyDetector).GetMethod("Adopt", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(detector, [instance]);

        var proxy = Assert.IsAssignableFrom<SleepProxyService>(Assert.Single(host.Services));

        if (!configured && initialTxt)
            Assert.Equal(new Version(3, 3, 0), Assert.IsType<DesomniaSleepProxyService>(proxy).Version);
        else
            Assert.IsType<SleepProxyService>(proxy);

        if (configured)
            Assert.Same(existing, proxy);

        Assert.Equal(configured, proxy.Capabilities.Supports("ext", 1));

        int serviceChanges = 0;
        host.ServiceAdded += (_, _) => serviceChanges++;
        host.ServiceRemoved += (_, _) => serviceChanges++;

        if (!initialTxt)
        {
            // Other responders may supply TXT later; their capabilities still become available.
            instance.Text = ["impl=AnotherProxy", "ext=1"];
            Assert.Same(proxy, Assert.Single(host.Services));
            Assert.True(proxy.Capabilities.Supports("ext", 1));
        }

        instance.Text = ["IMPL=Desomnia", "VER=3.4.0-alpha2", "ext=1"];

        Assert.Same(proxy, Assert.Single(host.Services));
        Assert.True(proxy.Capabilities.Supports("ext", 1));
        if (proxy is DesomniaSleepProxyService desomnia)
            Assert.Equal(new Version(3, 4, 0), desomnia.Version);

        instance.Text = ["impl=Apple", "ver=4.0.0"];

        Assert.Same(proxy, Assert.Single(host.Services));
        Assert.Equal(configured, proxy.Capabilities.Supports("ext", 1));

        instance.Text = null;

        Assert.Same(proxy, Assert.Single(host.Services));
        Assert.Equal(0, serviceChanges);
        Assert.Equal(options.Flags, host[proxy].Flags);
        if (configured)
            Assert.Equal("preserved", Assert.Single(proxy.Properties).Value);
        else
            Assert.Empty(proxy.Properties);
        if (proxy is DesomniaSleepProxyService cleared)
            Assert.Null(cleared.Version);

        if (configured)
        {
            Assert.Same(capabilities, proxy.Capabilities);
            Assert.Single(SleepProxyRegistrationFormat.BuildUpdateMessage(Registration(), proxy)
                .Options.OfType<EdnsNetworkServiceInfoOption>());

            Assert.Equal("Pinned", proxy.Name);
            Assert.Equal(SleepProxyMetrics.Worst, proxy.Metrics);
            Assert.Equal("configured instance", proxy.InstanceName);
            Assert.Equal((ushort)9, proxy.Priority);
            Assert.Equal((ushort)7, proxy.Weight);
        }

        await ((INetworkService)detector).Resume();
        instance.Text = ["impl=Desomnia", "ver=3.4.0"];

        Assert.Empty(host.Services);
        if (configured)
            Assert.Equal("preserved", Assert.Single(proxy.Properties).Value);
        else
            Assert.Same(instance.Properties, proxy.Properties); // the retained model remains a read-only live view
    }
}
