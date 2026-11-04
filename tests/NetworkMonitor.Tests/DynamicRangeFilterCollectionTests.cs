using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Knocking;
using NetTools;
using System.Collections;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class DynamicRangeFilterCollectionTests
{
    [Fact]
    public void RulesCanBeMutatedWithoutChangingRangeMembershipOrKnockConfiguration()
    {
        var info = new DynamicHostRangeInfo { Name = "dynamic", KnockPort = 62201 };
        info.Host.Add(new() { Name = "member", IPv4 = IPAddress.Loopback });
        info.HostRange.Add(new(IPAddressRange.Parse("192.0.2.0/24")));
        info.SharedSecret.Add(new("secret"));
        var addresses = info.AddressRanges.ToArray();
        IFilterRuleInfoCollection rules = info;
        var host = new HostFilterRuleInfo("client");
        var range = new HostRangeFilterRuleInfo("trusted");
        var service = new ServiceFilterRuleInfo { Protocol = IPProtocol.TCP, Port = 443 };

        rules.Add(host);
        rules.Add(range);
        rules.Add(service);

        Assert.False(rules.IsReadOnly);
        Assert.Equal(3, rules.Count);
        Assert.True(rules.Contains(service));
        Assert.Same(host, Assert.Single(info.HostFilterRule));
        Assert.Same(range, Assert.Single(info.HostRangeFilterRule));
        Assert.Same(service, Assert.Single(info.ServiceFilterRule));
        Assert.Equal(new IFilterRuleInfo[] { host, range, service }, info);
        Assert.Equal(info.ToArray(), ((IEnumerable)info).Cast<IFilterRuleInfo>());

        var copy = new IFilterRuleInfo[3];
        rules.CopyTo(copy, 0);
        Assert.Equal(info.ToArray(), copy);

        Assert.True(rules.Remove(service));
        Assert.False(rules.Remove(service));
        Assert.Empty(info.ServiceFilterRule);
        Assert.Throws<ArgumentException>(() => rules.Add(new HTTPRequestFilterRuleInfo()));
        Assert.Throws<ArgumentException>(() => rules.Add(new EveryHostFilterRuleInfo()));
        Assert.False(rules.Remove(new PingFilterRuleInfo()));
        Assert.Equal(2, rules.Count);

        rules.Clear();

        Assert.Empty(info);
        Assert.Empty(info.HostFilterRule);
        Assert.Empty(info.HostRangeFilterRule);
        Assert.Equal(addresses, info.AddressRanges);
        Assert.Single(info.Host);
        Assert.Single(info.HostRange);
        Assert.Single(info.SharedSecret);
        Assert.Equal((ushort)62201, info.KnockPort);
    }

    [Fact]
    public void ReadOnlyRangeRejectsCollectionMutations()
    {
        var host = new HostFilterRuleInfo("client");
        IFilterRuleInfoCollection rules = new ReadOnlyRange { Name = "dynamic", HostFilterRule = [host] };

        Assert.True(rules.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => rules.Add(host));
        Assert.Throws<NotSupportedException>(() => rules.Remove(host));
        Assert.Throws<NotSupportedException>(() => rules.Clear());
        Assert.Same(host, Assert.Single(rules));
    }

    private sealed class ReadOnlyRange : DynamicHostRangeInfo, IFilterRuleInfoCollection
    {
        public bool IsReadOnly => true;
    }
}
