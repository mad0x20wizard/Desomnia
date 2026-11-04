using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Configuration.Filter;
using Autofac;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Handoff.Registration;
using MadWizard.Desomnia.Network.Naming.Options;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using MadWizard.Desomnia.Network.Watch;
using Makaretu.Dns;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.ComponentModel;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class SleepProxyExtensionTests
{
    [Fact]
    public void SpecializedServiceKeepsItsTypedRulesAlongsideInheritedHostRules()
    {
        var service = new TestService { Name = "Test" };
        var host = new HostFilterRuleInfo("client") { Type = FilterRuleType.Must };
        var filter = new TestFilter { Type = FilterRuleType.May, Value = "FILTER" };

        service.Add(host);
        service.Add(filter);

        Assert.Same(host, Assert.Single(service.HostFilterRule));
        Assert.Same(filter, Assert.Single(service.TestFilterRule));
        Assert.Equal(new IFilterRuleInfo[] { host, filter }, service);

        var ordinary = new WatchedServiceInfo { Name = "Ordinary" };
        Assert.Throws<ArgumentException>(() => ordinary.Add(filter));
        Assert.Throws<ArgumentException>(() => ordinary.Add(new HTTPRequestFilterRuleInfo()));
        Assert.Empty(ordinary);

        ((IFilterRuleInfoCollection)service).Clear();
        Assert.Empty(service.HostFilterRule);
        Assert.Empty(service.TestFilterRule);
    }

    [Fact]
    public void HandoffRejectsPluginRulesWithoutTheirSpecializedServiceDefinition()
    {
        var plugin = new Plugin();
        var extensions = new SleepProxyExtensionRegistry([plugin], [plugin], [], []);
        var protocol = new SleepProxyProtocol(extensions);
        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(SleepProxyWriterTests.Registration(), SleepProxyWriterTests.Proxy(), extensions);
        var service = Assert.Single(message.Options.OfType<EdnsNetworkServiceInfoOption>());
        Assert.Single(message.AdditionalRecords.OfType<OPTRecord>()).Options.Add(new EdnsNetworkServiceFilterOption
        {
            ServiceInstance = service.ServiceInstance,
            Filters = protocol.WriteFilters([new TestFilter { Type = FilterRuleType.Must, Value = "FILTER" }])
        });

        var error = Assert.Throws<FormatException>(() => SleepProxyRegistrationFormat.ParseUpdateMessage(SleepProxyWriterTests.RoundTrip(message), extensions));

        Assert.IsType<ArgumentException>(error.InnerException);
        Assert.Contains(nameof(TestFilter), error.Message);
        Assert.Contains(nameof(WatchedServiceInfo), error.Message);
    }

    [Fact]
    public void PluginsOwnAllFourPayloadFamiliesAndTheirEquality()
    {
        var plugin = new Plugin();
        var builder = new ContainerBuilder();

        NetworkContext.RegisterServices(builder);
        builder.RegisterInstance(plugin).AsImplementedInterfaces();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        builder.RegisterNetworkServiceType();
        builder.RegisterNetworkServiceType<TestServiceContext, TestService>();
        builder.RegisterType<SleepProxyExtensionRegistry>().SingleInstance();

        using var container = builder.Build();
        var extensions = container.Resolve<SleepProxyExtensionRegistry>();
        var reg = SleepProxyWriterTests.Registration();

        reg.Services.Clear();
        reg.Services.Add(new TestService
        {
            Name = "Test",
            ServiceName = "test",
            Port = 1234,
            Value = "SERVICE",
            TestFilterRule = [new() { Type = FilterRuleType.Must, Value = "FILTER" }]
        });
        reg.FilterHosts.Add(new TestHost { Name = "allowed", Value = "HOST" });
        reg.FilterRanges.Add(new TestRange { Name = "group", Value = "RANGE" });

        var proxy = SleepProxyWriterTests.Proxy(configure: properties =>
        {
            foreach (var pair in extensions.Capabilities.ToProperties())
                properties[pair.Key] = pair.Value;
        });

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(reg, proxy, extensions);
        var received = SleepProxyRegistrationFormat.ParseUpdateMessage(SleepProxyWriterTests.RoundTrip(message), extensions);

        Assert.Equal("SERVICE", Assert.IsType<TestService>(received.Services[0]).Value);
        Assert.Equal("FILTER", Assert.IsType<TestFilter>(Assert.Single(received.Services[0])).Value);
        Assert.Same(Assert.Single(received.Services[0]), Assert.Single(((TestService)received.Services[0]).TestFilterRule));
        Assert.Equal("HOST", Assert.IsType<TestHost>(Assert.Single(received.FilterHosts)).Value);
        Assert.Equal("RANGE", Assert.IsType<TestRange>(Assert.Single(received.FilterRanges)).Value);
        Assert.True(reg.Matches(received, extensions));

        using (var service = container.Resolve<NetworkServiceContext>(TypedParameter.From(received.Services[0])))
        {
            Assert.IsType<TestServiceContext>(service);
            Assert.IsType<TestParser>(service.Scope.Resolve<IFilterContextParser>());
            var rule = Assert.IsType<TestRuntimeRule>(Assert.Single(service.Scope.Resolve<IEnumerable<FilterRule>>()));
            Assert.Equal("FILTER", rule.Value);
            Assert.Equal(FilterRuleType.Must, rule.Type);
        }

        ((TestRange)received.FilterRanges[0]).Value = "range";

        Assert.True(reg.Matches(received, extensions)); // semantic equality belongs to the plugin

        ((TestRange)received.FilterRanges[0]).Value = "different";

        Assert.False(reg.Matches(received, extensions));
        Assert.Throws<FormatException>(() => SleepProxyRegistrationFormat.ParseUpdateMessage(message));

        proxy = SleepProxyWriterTests.Proxy(configure: properties =>
        {
            foreach (var pair in extensions.Capabilities.ToProperties().Where(pair => pair.Key != "ext:host:test"))
                properties[pair.Key] = pair.Value;
        });

        Assert.Throws<NotSupportedException>(() => SleepProxyRegistrationFormat.BuildUpdateMessage(reg, proxy, extensions));
    }

    [Fact]
    public void HostStartupResolvesStaticWildcardAgainstRegisteredPlugins()
    {
        var plugin = new Plugin();
        var builder = new ContainerBuilder();

        NetworkContext.RegisterServices(builder);
        NetworkContext.RegisterSleepProxy(builder, new());
        builder.RegisterInstance(plugin).AsImplementedInterfaces();
        builder.RegisterType<SleepProxyExtensionRegistry>().SingleInstance();

        using var container = builder.Build();
        var extensions = container.Resolve<SleepProxyExtensionRegistry>();
        var info = new SleepProxyServiceInfo
        {
            Name = "proxy",
            Capabilities = (SleepProxyCapabilities)TypeDescriptor.GetConverter(typeof(SleepProxyCapabilities))
                .ConvertFromInvariantString("*")!
        };

        using var hostScope = container.BeginLifetimeScope(builder =>
        {
            builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
            builder.RegisterInstance(new NetworkSegment()
            {
                Logger = NullLogger<NetworkSegment>.Instance,
                Device = null!,
                LocalRange = null!
            });
        });
        using var context = new NetworkHostContext(hostScope, new NetworkMonitorConfig(), new ProxyHostInfo(info) { Name = "proxy" });

        var service = Assert.IsType<SleepProxyService>(Assert.Single(context.Host.Services));

        Assert.True(info.Capabilities.RequiresResolution);
        Assert.False(service.Capabilities.RequiresResolution);
        Assert.Empty(service.Properties);

        foreach (string family in new[] { "service", "filter", "host", "range" })
        {
            Assert.True(service.Capabilities.Supports($"ext:{family}:test", 2));
            Assert.False(service.Capabilities.Supports($"ext:{family}:test", 1));
        }
    }

    [Fact]
    public void UnknownVersionsTrailingBytesAndMixedModuleVersionsAreRejected()
    {
        var plugin = new Plugin();
        var extensions = new SleepProxyExtensionRegistry([plugin], [plugin], [plugin], [plugin]);
        var protocol = new SleepProxyProtocol(extensions);
        var writer = new SleepProxyPayloadWriter();

        writer.Byte(1);
        writer.Text("hello");

        var entry = new EdnsFilterEntry(1, 0, FilterRuleType.May, new("test", 2, writer.ToArray()));

        Assert.IsType<TestFilter>(Assert.Single(protocol.ReadFilters([entry])));
        Assert.Throws<FormatException>(() => protocol.ReadFilters([entry with { Payload = entry.Payload with { Data = [.. entry.Payload.Data, 0] } }]));
        Assert.Throws<FormatException>(() => protocol.ReadFilters([entry with { Payload = entry.Payload with { Version = 3 } }]));
        Assert.Throws<FormatException>(() => protocol.ReadFilters([entry with { Payload = entry.Payload with { Version = 1 } }]));
    }

    [Fact]
    public void PayloadBoundariesRejectTruncationInvalidUtf8AndNamePointers()
    {
        Assert.Throws<FormatException>(() => new SleepProxyPayloadReader(new byte[] { 0, 5, 1 }).Text());
        Assert.Throws<FormatException>(() => new SleepProxyPayloadReader(new byte[] { 0, 1, 255 }).Text());
        Assert.Throws<FormatException>(() => new SleepProxyPayloadReader(new byte[] { 0xc0, 0 }).Name());
        Assert.Throws<FormatException>(() => new SleepProxyPayloadReader(new byte[] { 2 }).Boolean());
        Assert.Throws<NotSupportedException>(() => new SleepProxyPayloadWriter().Duration(TimeSpan.FromTicks(1)));
        Assert.Throws<FormatException>(() => new EdnsNetworkHostInfoOption().ReadData(new Makaretu.Dns.WireReader(new MemoryStream(new byte[] { 0, 1, 0, 2 })), 4));
    }

    [Fact]
    public void RangePluginsCannotIntroducePayloadDependencies()
    {
        var extensions = new SleepProxyExtensionRegistry([], [], [], [new Plugin()]);
        var protocol = new SleepProxyProtocol(extensions);
        NetworkHostRangeInfo definition = new TestRange
        {
            Name = "custom",
            Value = "CUSTOM",
            HostReference = "client",
            RangeReference = "source"
        };
        var payload = protocol.Write("range", definition, extensions.Ranges);
        var received = protocol.Read("range", new NetworkHostRangeInfo { Name = "custom" }, payload, extensions.Ranges);
        protocol.Ranges.Add(received.Name, received);

        Assert.True(protocol.RangesMatch(definition, received));
        protocol.ValidateReferences([]);
        Assert.Empty(protocol.Hosts);
        Assert.Single(protocol.Ranges);

        // Plugin ranges can still reference hosts through the built-in membership definition.
        received.Host.Add(new() { Name = "member" });
        Assert.Contains("Unknown host reference 'member'", Assert.Throws<FormatException>(() => protocol.ValidateReferences([])).Message);
        protocol.Hosts.Add("member", new() { Name = "member" });
        protocol.ValidateReferences([]);
    }

    private sealed class ProxyHostInfo(SleepProxyServiceInfo proxy) : NetworkHostInfo
    {
        public override IEnumerable<ServiceInfo> Services => [proxy];
    }

    private sealed class TestService : WatchedServiceInfo
    {
        public string Value { get; set; } = "";

        public IList<TestFilter> TestFilterRule { get; set; } = [];

        public override void Add(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException();

            if (rule is TestFilter filter)
                TestFilterRule.Add(filter);
            else
                base.Add(rule);
        }

        public override bool Remove(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException();

            return rule is TestFilter filter ? TestFilterRule.Remove(filter) : base.Remove(rule);
        }

        public override IEnumerator<IFilterRuleInfo> GetEnumerator()
        {
            using (var rules = base.GetEnumerator())
                while (rules.MoveNext())
                    yield return rules.Current;

            foreach (var rule in TestFilterRule)
                yield return rule;
        }
    }

    private sealed class TestHost : NetworkHostInfo { public string Value { get; set; } = ""; }

    private sealed class TestRange : NetworkHostRangeInfo
    {
        public string Value { get; set; } = "";
        public string? HostReference { get; set; }
        public string? RangeReference { get; set; }
    }

    private sealed class TestFilter : IFilterRuleInfo
    {
        public string Value { get; set; } = "";

        public FilterRuleType Type { get; set; }
    }

    private sealed class TestParser : DefaultFilterContextParser { }

    private sealed class TestRuntimeRule : FilterRule<IFilterContext>
    {
        public required string Value { get; init; }
        public override bool Matches(IFilterContext context) => Value == "FILTER";
    }

    private sealed class TestServiceContext(ILifetimeScope parent, TestService info) : NetworkServiceContext(parent, info)
    {
        protected override bool RegisterFilters(ContainerBuilder builder, WatchedServiceInfo info)
        {
            builder.RegisterType<TestParser>().As<IFilterContextParser>();

            return base.RegisterFilters(builder, info);
        }

        protected override bool RegisterFilterRule(ContainerBuilder builder, IFilterRuleInfo info)
        {
            if (info is TestFilter filter)
            {
                RegisterRule<TestRuntimeRule>(builder, filter)
                    .WithProperty(nameof(TestRuntimeRule.Value), filter.Value);

                return true;
            }

            return base.RegisterFilterRule(builder, info);
        }
    }

    private sealed class Plugin : ISleepProxyServiceExtension, ISleepProxyFilterExtension, ISleepProxyHostExtension, ISleepProxyRangeExtension
    {
        public string Name => "test";
        public IReadOnlyCollection<ushort> Versions => [1, 2];

        public bool CanWrite(WatchedServiceInfo value) => value is TestService;

        public bool CanWrite(IFilterRuleInfo value) => value is TestFilter;

        public bool CanWrite(NetworkHostInfo value) => value is TestHost;

        public bool CanWrite(NetworkHostRangeInfo value) => value is TestRange;

        public bool TryDescribe(NetworkServiceWatch watch, WatchedServiceInfo basis, SleepProxyProtocol protocol, out WatchedServiceInfo? definition)
        {
            definition = null;

            return false;
        }

        public bool TryDescribe(FilterRule rule, SleepProxyProtocol protocol, out IFilterRuleInfo? definition)
        {
            definition = null;

            return false;
        }

        public bool TryDescribe(NetworkHost host, SleepProxyProtocol protocol, out NetworkHostInfo? definition)
        {
            definition = null;

            return false;
        }

        public bool TryDescribe(NetworkHostRange range, SleepProxyProtocol protocol, out NetworkHostRangeInfo? definition)
        {
            definition = null;

            return false;
        }

        public void Write(SleepProxyPayloadWriter writer, WatchedServiceInfo value, ushort version, SleepProxyProtocol protocol) => writer.Text(((TestService)value).Value);

        public void Write(SleepProxyPayloadWriter writer, NetworkHostInfo value, ushort version, SleepProxyProtocol protocol) => writer.Text(((TestHost)value).Value);

        public void Write(SleepProxyPayloadWriter writer, NetworkHostRangeInfo value, ushort version, SleepProxyProtocol protocol)
        {
            var range = (TestRange)value;

            writer.Text(range.Value);
            writer.OptionalText(range.HostReference);
            writer.OptionalText(range.RangeReference);
        }

        public void Write(SleepProxyPayloadWriter writer, IFilterRuleInfo value, ushort version, SleepProxyProtocol protocol)
        {
            writer.Byte(1);
            writer.Text(((TestFilter)value).Value);
        }

        public WatchedServiceInfo Read(SleepProxyPayloadReader reader, WatchedServiceInfo basis, ushort version, SleepProxyProtocol protocol) => new TestService
        {
            Name = basis.Name,
            ServiceName = basis.ServiceName,
            InstanceName = basis.InstanceName,
            Protocol = basis.Protocol,
            Port = basis.Port,
            Priority = basis.Priority,
            Weight = basis.Weight,
            Properties = basis.Properties,
            Value = reader.Text()
        };

        public NetworkHostInfo Read(SleepProxyPayloadReader reader, NetworkHostInfo basis, ushort version, SleepProxyProtocol protocol) => new TestHost
        {
            Name = basis.Name,
            HostName = basis.HostName,
            AutoDetect = basis.AutoDetect,
            Addresses = basis.Addresses,
            Value = reader.Text()
        };

        public NetworkHostRangeInfo Read(SleepProxyPayloadReader reader, NetworkHostRangeInfo basis, ushort version, SleepProxyProtocol protocol) => new TestRange
        {
            Name = basis.Name,

            Value = reader.Text(),
            HostReference = reader.OptionalText(),
            RangeReference = reader.OptionalText()
        };

        public IFilterRuleInfo Read(SleepProxyPayloadReader reader, IFilterRuleInfo basis, ushort version, SleepProxyProtocol protocol)
        {
            if (reader.Byte() != 1)
                throw new FormatException();

            return new TestFilter { Value = reader.Text() };
        }

        public bool Matches(WatchedServiceInfo a, WatchedServiceInfo b, SleepProxyProtocol protocol) => Same(((TestService)a).Value, ((TestService)b).Value);

        public bool Matches(IFilterRuleInfo a, IFilterRuleInfo b, SleepProxyProtocol protocol) => a.Type == b.Type && Same(((TestFilter)a).Value, ((TestFilter)b).Value);

        public bool Matches(NetworkHostInfo a, NetworkHostInfo b, SleepProxyProtocol protocol) => Same(((TestHost)a).Value, ((TestHost)b).Value);

        public bool Matches(NetworkHostRangeInfo a, NetworkHostRangeInfo b, SleepProxyProtocol protocol) =>
            Same(((TestRange)a).Value, ((TestRange)b).Value)
            && ((TestRange)a).HostReference == ((TestRange)b).HostReference
            && ((TestRange)a).RangeReference == ((TestRange)b).RangeReference;

        private static bool Same(string a, string b) => StringComparer.OrdinalIgnoreCase.Equals(a, b);
    }
}
