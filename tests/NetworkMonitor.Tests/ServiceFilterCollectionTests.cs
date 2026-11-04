using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Services;
using System.Collections;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class ServiceFilterCollectionTests
{
    [Fact]
    public void ServiceCollectionKeepsTheTypedHostGroupsSeparate()
    {
        var service = new WatchedServiceInfo { Name = "service" };
        IFilterRuleInfoCollection rules = service;
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        var range = new HostRangeFilterRuleInfo("trusted");
        var every = new EveryHostFilterRuleInfo();
        var foreign = new ForeignHostFilterRuleInfo();

        rules.Add(host);
        rules.Add(range);
        rules.Add(every);
        rules.Add(foreign);

        Assert.False(rules.IsReadOnly);
        Assert.Equal(4, rules.Count);
        Assert.True(rules.Contains(foreign));
        Assert.Same(every, Assert.Single(service.EveryHostFilterRule));
        Assert.Same(foreign, Assert.Single(service.ForeignHostFilterRule));
        Assert.Equal(new IFilterRuleInfo[] { host, range, every, foreign }, ((IEnumerable)service).Cast<IFilterRuleInfo>());

        var copy = new IFilterRuleInfo[4];
        rules.CopyTo(copy, 0);
        Assert.Equal(service.ToArray(), copy);

        Assert.True(rules.Remove(foreign));
        Assert.False(rules.Remove(foreign));
        Assert.Empty(service.ForeignHostFilterRule);
        Assert.Same(every, Assert.Single(service.EveryHostFilterRule));
        Assert.Throws<ArgumentException>(() => rules.Add(new ServiceFilterRuleInfo()));
        Assert.Throws<ArgumentException>(() => rules.Add(new PingFilterRuleInfo()));
        Assert.Throws<ArgumentException>(() => rules.Add(new HTTPRequestFilterRuleInfo()));

        rules.Clear();
        Assert.Empty(service);
    }

    [Fact]
    public void HttpClearRemovesAllExplicitRulesAndPreservesTheRootPattern()
    {
        var service = new WatchedHTTPServiceInfo { Name = "web", Host = "example.test", Path = "/private" };
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        var request = new HTTPRequestFilterRuleInfo { Method = "GET" };
        IFilterRuleInfoCollection rules = service;

        rules.Add(host);
        rules.Add(request);

        Assert.Equal(new IFilterRuleInfo[] { host, request }, service);
        Assert.Same(request, Assert.Single(service.RequestFilterRule));

        rules.Clear();

        Assert.Empty(service.HostFilterRule);
        Assert.Empty(service.RequestFilterRule);
        Assert.Empty(service);
        Assert.Equal("example.test", service.Pattern.Host);
        Assert.Equal("/private", service.Pattern.Path);
        Assert.False(rules.Remove(request));
    }

    [Fact]
    public void ReadOnlyServiceRejectsBothInheritedAndSpecializedMutations()
    {
        var host = new HostFilterRuleInfo(IPAddress.Loopback);
        var request = new HTTPRequestFilterRuleInfo { Method = "GET" };
        IFilterRuleInfoCollection rules = new ReadOnlyHttpService
        {
            Name = "web", HostFilterRule = [host], RequestFilterRule = [request]
        };

        Assert.True(rules.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => rules.Add(host));
        Assert.Throws<NotSupportedException>(() => rules.Add(request));
        Assert.Throws<NotSupportedException>(() => rules.Remove(host));
        Assert.Throws<NotSupportedException>(() => rules.Remove(request));
        Assert.Throws<NotSupportedException>(() => rules.Clear());
        Assert.Equal(new IFilterRuleInfo[] { host, request }, rules);
    }

    private sealed class ReadOnlyHttpService : WatchedHTTPServiceInfo, IFilterRuleInfoCollection
    {
        public bool IsReadOnly => true;
    }
}
