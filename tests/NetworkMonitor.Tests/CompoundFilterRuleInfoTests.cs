using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using System.Collections;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class CompoundFilterRuleInfoTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectionDefaultsOperateOnTheTypedChildren(bool http)
    {
        IFilterRuleInfoCollection rule = http ? new HTTPRequestFilterRuleInfo() : new EveryHostFilterRuleInfo();
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        var range = new HostRangeFilterRuleInfo("trusted");

        rule.Add(host);
        rule.Add(range);
        rule.Add(host);

        Assert.False(rule.IsReadOnly);
        Assert.Equal(3, rule.Count);
        Assert.True(rule.Contains(host));
        Assert.False(rule.Contains(new HostFilterRuleInfo(IPAddress.Loopback)));
        Assert.Equal(rule.ToArray(), ((IEnumerable)rule).Cast<IFilterRuleInfo>().ToArray());

        var destination = new IFilterRuleInfo[5];
        rule.CopyTo(destination, 1);

        Assert.Null(destination[0]);
        Assert.Equal(rule.ToArray(), destination[1..4]);
        Assert.Null(destination[4]);

        Assert.True(rule.Remove(host));
        Assert.True(rule.Contains(host)); // the duplicate remains
        Assert.False(rule.Remove(new ServiceFilterRuleInfo()));
        rule.Clear();

        Assert.Empty(rule);
        Assert.False(rule.Remove(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnsupportedChildrenDoNotModifyTheCollection(bool http)
    {
        IFilterRuleInfoCollection rule = http ? new HTTPRequestFilterRuleInfo() : new EveryHostFilterRuleInfo();
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        rule.Add(host);

        Assert.Throws<ArgumentException>(() => rule.Add(new ServiceFilterRuleInfo()));
        Assert.Same(host, Assert.Single(rule));
    }

    [Fact]
    public void CopyToValidatesBeforeWriting()
    {
        IFilterRuleInfoCollection rule = new HTTPRequestFilterRuleInfo();
        var child = new HTTPRequestFilterRuleInfo { Path = "/private" };
        rule.Add(child);
        var destination = new IFilterRuleInfo[1];

        Assert.Throws<ArgumentNullException>(() => rule.CopyTo(null!, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => rule.CopyTo(destination, -1));
        Assert.Throws<ArgumentException>(() => rule.CopyTo(destination, 1));
        Assert.Throws<ArgumentException>(() => rule.CopyTo(destination, 2));
        Assert.Null(destination[0]);

        rule.CopyTo(destination, 0);
        Assert.Same(child, destination[0]);

        rule.Clear();
        rule.CopyTo([], 0);
    }

    [Fact]
    public void ReadOnlyOverridePreventsMutations()
    {
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        IFilterRuleInfoCollection rule = new ReadOnlyRequestRule { HostFilterRule = [host] };

        Assert.True(rule.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => rule.Add(new HTTPRequestFilterRuleInfo()));
        Assert.Throws<NotSupportedException>(() => rule.Remove(host));
        Assert.Throws<NotSupportedException>(() => rule.Clear());
        Assert.Same(host, Assert.Single(rule));
    }

    [Fact]
    public void ServiceValuesAndChildRulesHaveSeparateEnumeration()
    {
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        var rule = new ServiceFilterRuleInfo
        {
            Type = FilterRuleType.May,
            Protocol = IPProtocol.TCP | IPProtocol.UDP,
            Port = 53,
            HostFilterRule = [host]
        };

        Assert.Same(host, Assert.Single(rule));
        Assert.Equal(new[] { new IPService(IPProtocol.TCP, 53), new IPService(IPProtocol.UDP, 53) }, rule.Service);
        Assert.False((IFilterRuleInfo)host is IFilterRuleInfoCollection);

        rule.Type = FilterRuleType.Must;
        Assert.Throws<FormatException>(() => rule.Service.ToArray());
    }

    private sealed class ReadOnlyRequestRule : HTTPRequestFilterRuleInfo, IFilterRuleInfoCollection
    {
        public bool IsReadOnly => true;
    }
}
