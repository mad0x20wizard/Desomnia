using Autofac;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Naming.Options;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Makaretu.Dns;
using NetTools;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class ServiceFilterExportTests
{
    private static StaticHostFilterRule Host(FilterRuleType type, params string[] addresses) => new() { Type = type, Addresses = addresses.Select(IPAddress.Parse).ToArray() };

    private static bool Accepts(FilterRule[] rules, string address, ushort port = 80) => !new RuleFilter(rules).ShouldFilter(
        new ServiceCaptureFilterContext(new(IPAddress.Parse(address), IPProtocol.TCP, 50000), new(IPProtocol.TCP, port)) { Direction = FlowDirection.Inbound });

    private static FilterRule[] Transfer(params FilterRule[] rules)
    {
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);
        var reg = SleepProxyWriterTests.Registration();

        foreach (var rule in protocol.DescribeServiceFilters(rules, new(IPProtocol.TCP, 80)))
            reg.Services[0].Add(rule);

        var received = (SleepProxyRegistration)SleepProxyWriterTests.RoundTrip(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, SleepProxyWriterTests.Proxy()));

        var builder = new ContainerBuilder();
        builder.RegisterGeneric(typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>)).As(typeof(Microsoft.Extensions.Logging.ILogger<>));
        builder.RegisterType<StaticHostFilterRule>();
        builder.RegisterType<StaticHostRangeFilterRule>();
        using var root = builder.Build();
        using var scope = new PolicyScope(root, received.Services[0]);

        return scope.Rules;
    }

    [Fact]
    public void NestedMandatoryAndAlternativeGroupsKeepTheirMeaning()
    {
        FilterRule[] rules =
        [
            new ServiceFilterRule
            {
                Type = FilterRuleType.Must,
                Service = new(IPProtocol.TCP, 80),
                HostRules = [Host(FilterRuleType.May, "192.0.2.1", "192.0.2.2"), Host(FilterRuleType.May, "192.0.2.3")]
            },
            new StaticHostRangeFilterRule { Type = FilterRuleType.Must, Range = IPAddressRange.Parse("192.0.2.0/24") },
            Host(FilterRuleType.May, "192.0.2.2", "192.0.2.3"),
            Host(FilterRuleType.MustNot, "192.0.2.3")
        ];

        var copy = Transfer(rules);

        foreach (var address in new[] { "192.0.2.1", "192.0.2.2", "192.0.2.3", "192.0.2.4", "198.51.100.2", "::1" })
            Assert.Equal(Accepts(rules, address), Accepts(copy, address));

        Assert.True(Accepts(copy, "192.0.2.2"));
        Assert.False(Accepts(copy, "192.0.2.1"));
        Assert.Equal(4, copy.Length);
        Assert.Equal(2, Assert.Single(copy.OfType<EveryHostFilterRule>()).HostRules.Length);
    }

    [Theory]
    [InlineData(FilterRuleType.MustNot, 0)]
    [InlineData(FilterRuleType.May, 1)]
    [InlineData(FilterRuleType.Must, 2)]
    public void OperatorsAndAddressAlternativesSurviveWireRoundTrip(FilterRuleType type, byte wire)
    {
        Assert.Equal(wire, (byte)type);

        var copy = Assert.IsType<StaticHostFilterRule>(Assert.Single(Transfer(Host(type, "192.0.2.1", "2001:db8::1"))));

        Assert.Equal(type, copy.Type);
        Assert.Equal(2, copy.Addresses.Count());
    }

    [Theory]
    [InlineData(FilterRuleType.Must, true)]
    [InlineData(FilterRuleType.Must, false)]
    [InlineData(FilterRuleType.May, true)]
    [InlineData(FilterRuleType.May, false)]
    [InlineData(FilterRuleType.MustNot, true)]
    [InlineData(FilterRuleType.MustNot, false)]
    public void SelectedServicePreservesGroupsAndNonmatchingPredicates(FilterRuleType type, bool matches)
    {
        foreach (bool children in new[] { false, true })
        {
            FilterRule[] rules =
            [
                new ServiceFilterRule
                {
                    Type = type,
                    Service = new(IPProtocol.TCP, matches ? (ushort)80 : (ushort)81),
                    HostRules = children ?
                    [
                        Host(FilterRuleType.May, "192.0.2.1", "192.0.2.2"),
                        Host(FilterRuleType.MustNot, "192.0.2.2")
                    ] : []
                },
                Host(FilterRuleType.Must, "192.0.2.1", "192.0.2.2", "192.0.2.3"),
                Host(FilterRuleType.May, "192.0.2.3")
            ];
            var copy = Transfer(rules);

            Assert.Empty(copy.OfType<ServiceFilterRule>());

            foreach (var address in new[] { "192.0.2.1", "192.0.2.2", "192.0.2.3", "192.0.2.4" })
                Assert.Equal(Accepts(rules, address), Accepts(copy, address));
        }
    }

    [Fact]
    public void SeveralAddressesOfTheSameFamilyRemainOneMandatoryPredicate()
    {
        var rule = Host(FilterRuleType.Must, "192.0.2.1", "192.0.2.2", "2001:db8::1", "2001:db8::2");
        var copy = Transfer(rule);

        Assert.Single(copy);
        Assert.True(Accepts(copy, "192.0.2.2"));
        Assert.True(Accepts(copy, "2001:db8::2"));
        Assert.False(Accepts(copy, "192.0.2.3"));
    }

    [Fact]
    public void ReaderMergesCompleteFilterRecordsBeforeResolvingParents()
    {
        var reg = SleepProxyWriterTests.Registration();
        var root = new EveryHostFilterRuleInfo { Type = FilterRuleType.Must };

        root.Add(new HostFilterRuleInfo
        {
            Addresses = [IPAddress.Loopback],
            Type = FilterRuleType.Must
        });
        reg.Services[0].Add(root);

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(reg, SleepProxyWriterTests.Proxy());
        var option = message.Options.OfType<EdnsNetworkServiceFilterOption>().Single();
        var child = option.Filters[1];

        option.Filters.RemoveAt(1);
        message.AdditionalRecords.OfType<OPTRecord>().Single().Options.Insert(0, new EdnsNetworkServiceFilterOption
        {
            ServiceInstance = option.ServiceInstance,
            Filters = [child]
        });

        var received = (SleepProxyRegistration)SleepProxyWriterTests.RoundTrip(message);

        Assert.Single(Assert.IsAssignableFrom<IFilterRuleInfoCollection>(Assert.Single(received.Services[0])));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    public void InvalidOrMissingParentIndicesFail(ushort index, ushort parent)
    {
        var entry = new EdnsFilterEntry(index, parent, FilterRuleType.May, new("", 1, [(byte)SleepProxyFilterKind.EveryHost]));

        Assert.Throws<FormatException>(() => new SleepProxyProtocol(SleepProxyExtensionRegistry.Default).ReadFilters([entry]));
    }

    [Fact]
    public void DuplicateIndicesUnknownKindsAndUnsupportedChildrenFail()
    {
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);
        var entry = new EdnsFilterEntry(1, 0, FilterRuleType.May, new("", 1, [(byte)SleepProxyFilterKind.EveryHost]));

        Assert.Throws<FormatException>(() => protocol.ReadFilters([entry, entry]));
        Assert.Throws<FormatException>(() => protocol.ReadFilters([entry with { Payload = new("", 1, [255]) }]));

        var error = Assert.Throws<FormatException>(() => protocol.ReadFilters([entry, entry with { Index = 2, ParentIndex = 1 }]));

        Assert.IsType<ArgumentException>(error.InnerException);
    }

    [Fact]
    public void LeafRulesCannotBecomeParentsInTheWireFormat()
    {
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);
        var entries = protocol.WriteFilters([new HostFilterRuleInfo(IPAddress.Loopback), new HostFilterRuleInfo(IPAddress.IPv6Loopback)]);
        entries[1] = entries[1] with { ParentIndex = entries[0].Index };

        Assert.Throws<FormatException>(() => protocol.ReadFilters(entries));
    }

    [Fact]
    public void ServiceOptionsRejectTransportPredicatesWhileRangePoliciesCanEncodeThem()
    {
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);
        var entries = protocol.WriteFilters([new ServiceFilterRuleInfo { Type = FilterRuleType.Must, Port = 80 }]);
        Assert.IsType<ServiceFilterRuleInfo>(Assert.Single(protocol.ReadFilters(entries)));

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(SleepProxyWriterTests.Registration(), SleepProxyWriterTests.Proxy());
        var service = message.Options.OfType<EdnsNetworkServiceInfoOption>().Single();
        message.AdditionalRecords.OfType<OPTRecord>().Single().Options.Add(new EdnsNetworkServiceFilterOption
        {
            ServiceInstance = service.ServiceInstance,
            Filters = entries
        });

        Assert.Throws<FormatException>(() => SleepProxyRegistrationFormat.ParseUpdateMessage(SleepProxyWriterTests.RoundTrip(message)));
    }

    [Theory]
    [InlineData(SleepProxyFilterKind.NamedHost)]
    [InlineData(SleepProxyFilterKind.NamedRange)]
    public void EmptyNamesCannotTurnIntoAnEmptyStaticPredicate(SleepProxyFilterKind kind)
    {
        var entry = new EdnsFilterEntry(1, 0, FilterRuleType.Must, new("", 1, [(byte)kind, 0, 0]));
        Assert.Throws<FormatException>(() => new SleepProxyProtocol(SleepProxyExtensionRegistry.Default).ReadFilters([entry]));
    }

    [Fact]
    public void UnknownPayloadRulesCannotBeSilentlyOmitted()
    {
        Assert.Throws<NotSupportedException>(() => Transfer(new UnknownRule { Type = FilterRuleType.May }));
    }

    private sealed class PolicyScope : FilterContext
    {
        public PolicyScope(ILifetimeScope parent, IEnumerable<IFilterRuleInfo> rules) : base(parent)
        {
            Scope = parent.BeginLifetimeScope(builder => RegisterFilterRules(builder, rules));
        }

        public FilterRule[] Rules => Scope.Resolve<IEnumerable<FilterRule>>().ToArray();
    }

    private sealed class UnknownRule : FilterRule<IIPServicePayloadFilterContext>
    {
        public override bool Matches(IIPServicePayloadFilterContext context) => true;
    }
}
