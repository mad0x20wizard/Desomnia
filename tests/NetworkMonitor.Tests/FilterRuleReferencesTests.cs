using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Knocking;
using MadWizard.Desomnia.Network.Filter.Rules;
using NetTools;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class FilterRuleReferencesTests
{
    [Fact]
    public void TraversalIncludesACompoundsOwnReferenceAndItsNestedReferences()
    {
        var host = new CompoundHost { Name = "outer" };
        var nested = new HTTPRequestFilterRuleInfo
        {
            HostFilterRule = [new("inner")],
            HostRangeFilterRule = [new DerivedRange { Name = "trusted" }]
        };
        host.Add(nested);
        host.Add(new CustomRule());

        Assert.Equal(new[] { "outer", "inner" }, FilterRuleReferences.GetHostReferences([host]));
        Assert.Equal(new[] { "trusted" }, FilterRuleReferences.GetRangeReferences([host]));
        Assert.Equal(5, FilterRuleReferences.Flatten([host]).Count());
    }

    [Fact]
    public void StaticUnnamedAndLocalPredicatesDoNotCreateNamedReferences()
    {
        IFilterRuleInfo[] rules =
        [
            new HostFilterRuleInfo(IPAddress.Loopback) { Name = "static-host" },
            new HostRangeFilterRuleInfo(IPAddressRange.Parse("192.0.2.0/24")) { Name = "static-range" },
            new HostFilterRuleInfo { Name = " " },
            new HostRangeFilterRuleInfo(),
            new LocalRangeFilterRuleInfo(),
            new CustomRule()
        ];

        Assert.Empty(FilterRuleReferences.GetHostReferences(rules));
        Assert.Empty(FilterRuleReferences.GetRangeReferences(rules));
    }

    [Fact]
    public void RangeDefinitionsCombineBuiltInMembersAndDynamicPolicies()
    {
        NetworkHostRangeInfo range = new DerivedDynamicRange
        {
            Name = "dynamic",
            Host = { new() { Name = "member" } },
            HostFilterRule = [new("source")],
            ServiceFilterRule = [new() { HostRangeFilterRule = [new("trusted")] }]
        };

        Assert.Equal(new[] { "member", "source" }, FilterRuleReferences.GetHostReferencesForRange(range));
        Assert.Equal(new[] { "trusted" }, FilterRuleReferences.GetRangeReferencesForRange(range));
    }

    private sealed class CompoundHost : HostFilterRuleInfo, IFilterRuleInfoCollection
    {
        private readonly List<IFilterRuleInfo> _children = [];

        public void Add(IFilterRuleInfo rule) => _children.Add(rule);
        public bool Remove(IFilterRuleInfo rule) => _children.Remove(rule);
        public IEnumerator<IFilterRuleInfo> GetEnumerator() => _children.GetEnumerator();
    }

    private sealed class DerivedRange : HostRangeFilterRuleInfo { }
    private sealed class DerivedDynamicRange : DynamicHostRangeInfo { }

    private sealed class CustomRule : IFilterRuleInfo
    {
        public FilterRuleType Type { get; set; }

        // Similar-looking plugin properties are not a dependency extension point.
        public IEnumerable<string> HostReferences => throw new InvalidOperationException();
        public IEnumerable<string> RangeReferences => throw new InvalidOperationException();
    }
}
