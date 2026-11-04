using Autofac;
using MadWizard.Desomnia.Configuration.Binding;
using MadWizard.Desomnia.Configuration.Model;
using MadWizard.Desomnia.Configuration.Xml;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Watch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using NetTools;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class FilterConfigurationTests
{
    [Fact]
    public void AddressPropertiesReplaceOnlyTheirOwnContribution()
    {
        var extra = IPAddress.Parse("192.0.2.9");
        var info = new IPAddressInfo([extra, IPAddress.Parse("2001:db8::9")]);
        info.IPv4 = IPAddress.Parse("192.0.2.1");
        info.IPv6 = IPAddress.Parse("2001:db8::1");
        info.IPv4 = IPAddress.Parse("192.0.2.2");
        info.IPv6 = IPAddress.Parse("2001:db8::2");
        info.IPv4 = info.IPv4;

        Assert.Equal(4, info.IPAddresses.Count());
        Assert.Contains(extra, info.IPAddresses);
        Assert.DoesNotContain(IPAddress.Parse("192.0.2.1"), info.IPAddresses);
        Assert.DoesNotContain(IPAddress.Parse("2001:db8::1"), info.IPAddresses);

        info.IPv4 = null;
        info.IPv6 = null;

        Assert.Equal(new[] { extra, IPAddress.Parse("2001:db8::9") }, info.IPAddresses);
    }

    [Fact]
    public void XmlRequestRulesBindHostRangeAndRecursiveRequestChildren()
    {
        var info = Read<WatchedHTTPServiceInfo>("""
            <HTTPService name="Web" host="example.test" method="GET">
              <RequestFilterRule path="/private" type="Must">
                <HostFilterRule ipv4="192.0.2.1" type="Must" />
                <HostRangeFilterRule network="192.0.2.0/24" type="Must" />
                <RequestFilterRule method="GET" type="May">
                  <HostFilterRule ipv4="192.0.2.1" type="Must" />
                  <RequestFilterRule path="/private" type="Must" />
                </RequestFilterRule>
              </RequestFilterRule>
            </HTTPService>
            """);

        Assert.Equal("example.test", info.Host);
        Assert.Equal(3, info.RequestFilterRule[0].Count());
        Assert.NotNull(info.RequestFilterRule[0].HostRangeFilterRule[0].AddressRange);
        Assert.Single(info);

        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var rules = service.Scope.Resolve<IEnumerable<FilterRule>>().Cast<HTTPRequestFilterRule>().ToArray();
        Assert.Equal(2, rules.Length);
        var rule = Assert.Single(rules, candidate => candidate.Pattern.Path == "/private");

        Assert.Equal(2, rule.HostRules.Length);
        var child = Assert.Single(rule.RequestRules);
        Assert.Single(child.HostRules);
        Assert.Single(child.RequestRules);
        Assert.True(rule.Matches(Http("192.0.2.1", "GET", "/private")));
        Assert.False(rule.Matches(Http("192.0.2.2", "GET", "/private")));
        Assert.False(rule.Matches(Http("192.0.2.1", "POST", "/private")));
    }

    [Fact]
    public void SingularCompoundRulesAndServiceRuleListsKeepTheirXmlShape()
    {
        var info = Read<SharedFilterRules>("""
            <Rules>
              <EveryHostFilterRule type="Must">
                <HostFilterRule ipv4="192.0.2.1" type="May" />
              </EveryHostFilterRule>
              <PingFilterRule type="May">
                <HostRangeFilterRule network="192.0.2.0/24" type="Must" />
              </PingFilterRule>
              <ServiceFilterRule protocol="TCP|UDP" port="53" type="May">
                <HostFilterRule ipv4="192.0.2.2" type="Must" />
              </ServiceFilterRule>
            </Rules>
            """);

        Assert.Equal(FilterRuleType.Must, info.EveryHostFilterRule!.Type);
        Assert.Equal(IPAddress.Parse("192.0.2.1"), Assert.Single(info.EveryHostFilterRule.HostFilterRule[0].IPAddresses));
        Assert.NotNull(Assert.Single(info.PingFilterRule!.HostRangeFilterRule).AddressRange);

        var service = Assert.Single(info.ServiceFilterRule);
        Assert.Equal(FilterRuleType.May, service.Type);
        Assert.Equal(2, service.Service.Count());
        Assert.Same(Assert.Single(service.HostFilterRule), Assert.Single(service));
    }

    [Fact]
    public void ServicesNestedUnderAHostStillBindTheirPropertiesAndTypedRules()
    {
        var host = Read<WatchedHostInfo>("""
            <Host name="server">
              <Service name="DNS" protocol="UDP" port="53">
                <HostFilterRule ipv4="192.0.2.1" type="Must" />
              </Service>
              <HTTPService name="Web" host="example.test" path="/private">
                <HostRangeFilterRule network="192.0.2.0/24" type="Must" />
                <RequestFilterRule method="GET" type="May" />
              </HTTPService>
            </Host>
            """);

        var service = Assert.Single(host.Service);
        Assert.Equal("DNS", service.Name);
        Assert.Equal(IPProtocol.UDP, service.Protocol);
        Assert.Equal(53, service.Port);
        Assert.Same(Assert.Single(service.HostFilterRule), Assert.Single(service));

        var http = Assert.Single(host.HTTPService);
        Assert.Equal("Web", http.Name);
        Assert.Equal("example.test", http.Pattern.Host);
        Assert.Equal("/private", http.Pattern.Path);
        Assert.Equal(new IFilterRuleInfo[] { Assert.Single(http.HostRangeFilterRule), Assert.Single(http.RequestFilterRule) }, http);
    }

    [Fact]
    public void DynamicRangesBindRulesAndMembershipThroughTheirTypedProperties()
    {
        var info = Read<SharedFilterRules>("""
            <Rules>
              <EveryHostFilterRule>
                <DynamicHostRange name="trusted" network="192.0.2.0/24" knockPort="62201">
                  <Host name="member" ipv4="198.51.100.7" />
                  <HostRange network="203.0.113.0/24" />
                  <HostFilterRule name="client" type="Must" />
                  <HostRangeFilterRule name="sources" type="May" />
                  <ServiceFilterRule protocol="TCP" port="443" type="May" />
                  <SharedSecret>secret</SharedSecret>
                </DynamicHostRange>
              </EveryHostFilterRule>
            </Rules>
            """);
        var range = Assert.Single(info.EveryHostFilterRule!.DynamicHostRange);

        Assert.Equal("trusted", range.Name);
        Assert.Equal((ushort)62201, range.KnockPort);
        Assert.Equal("secret", Assert.Single(range.SharedSecret).Text);
        Assert.Equal(new IFilterRuleInfo[]
        {
            Assert.Single(range.HostFilterRule),
            Assert.Single(range.HostRangeFilterRule),
            Assert.Single(range.ServiceFilterRule)
        }, range);
        Assert.Equal("client", range.HostFilterRule[0].Name);
        Assert.Equal("sources", range.HostRangeFilterRule[0].Name);
        Assert.Equal((ushort)443, range.ServiceFilterRule[0].Port);
        Assert.Equal(new[]
        {
            IPAddressRange.Parse("192.0.2.0/24"),
            new IPAddressRange(IPAddress.Parse("198.51.100.7")),
            IPAddressRange.Parse("203.0.113.0/24")
        }, range.AddressRanges);
    }

    [Fact]
    public void HostAndRequestChildrenShareOneMayRequirement()
    {
        var info = new WatchedHTTPServiceInfo
        {
            Name = "Web",
            RequestFilterRule =
            [
                new()
                {
                    Type = FilterRuleType.Must,
                    HostFilterRule = [new(IPAddress.Parse("192.0.2.1")) { Type = FilterRuleType.May }],
                    RequestFilterRule = [new() { Method = "GET", Type = FilterRuleType.May }]
                }
            ]
        };
        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var rule = Assert.IsType<HTTPRequestFilterRule>(Assert.Single(service.Scope.Resolve<IEnumerable<FilterRule>>()));

        Assert.True(rule.Matches(Http("192.0.2.1", "POST", "/")));
        Assert.True(rule.Matches(Http("192.0.2.2", "GET", "/")));
        Assert.False(rule.Matches(Http("192.0.2.2", "POST", "/")));
    }

    [Fact]
    public void RootPatternIsASiblingMustRuleAndRemainsAvailableOnTheWatch()
    {
        var info = Read<WatchedHTTPServiceInfo>("""
            <HTTPService name="Web" host="EXAMPLE.TEST" method="GET" path="/Private" />
            """);
        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var watch = Assert.IsType<HTTPServiceWatch>(service.Watch);
        var rule = Assert.IsType<HTTPRequestFilterRule>(Assert.Single(watch.Filter.Value.Rules));

        Assert.Equal("EXAMPLE.TEST", watch.RootPattern!.Value.Host);
        Assert.Equal("/Private", watch.RootPattern.Value.Path);
        Assert.Equal(FilterRuleType.Must, rule.Type);
        Assert.Empty(rule.HostRules);
        Assert.Empty(rule.RequestRules);
        Assert.True(watch.Verify(Http("192.0.2.1", "GET", "/Private")));
        Assert.False(watch.Verify(Http("192.0.2.1", "GET", "/private")));
        Assert.False(watch.Verify(Http("192.0.2.1", "get", "/Private")));
        Assert.Empty(info.RequestFilterRule);
        Assert.Empty(info); // runtime interpretation does not modify configuration
    }

    [Fact]
    public void RuleFilterRequestsRootMetadataAndDefersToDefinitiveVetoes()
    {
        var info = new WatchedHTTPServiceInfo { Name = "Web", Host = "example.test" };
        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var watch = service.Watch;
        var remote = new IPServiceEndPoint(IPAddress.Loopback, IPProtocol.TCP, 50000);
        var inbound = new ServiceCaptureFilterContext(remote, new(IPProtocol.TCP, 80)) { Direction = FlowDirection.Inbound };
        var outbound = new ServiceCaptureFilterContext(remote, new(IPProtocol.TCP, 80)) { Direction = FlowDirection.Outbound };
        var addressResolution = new CaptureFilterContext(IPAddress.Loopback) { Direction = FlowDirection.Inbound };

        Assert.Throws<IPServicePayloadNeededException>(() => watch.Filter.Value.ShouldFilter(inbound));
        Assert.Throws<IPTrafficNeededException>(() => watch.Filter.Value.ShouldFilter(addressResolution));
        Assert.Throws<IPServicePayloadNeededException>(() => watch.Verify(inbound));
        Assert.False(watch.Verify(outbound));

        info.HostFilterRule.Add(new(IPAddress.Loopback) { Type = FilterRuleType.MustNot });
        using var blocked = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));

        Assert.True(blocked.Watch.Filter.Value.ShouldFilter(inbound));
        Assert.False(blocked.Watch.Verify(inbound));
    }

    [Fact]
    public void RootMustPreservesSharedMayAlternativesWithInheritedHostRules()
    {
        using var root = Container(builder => builder.RegisterInstance<FilterRule>(new StaticHostFilterRule
        {
            Type = FilterRuleType.May,
            Addresses = [IPAddress.Parse("192.0.2.1")]
        }));
        var info = new WatchedHTTPServiceInfo
        {
            Name = "Web", Host = "example.test", Method = "GET",
            RequestFilterRule = [new() { Type = FilterRuleType.May, Path = "/admin" }]
        };
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var watch = Assert.IsType<HTTPServiceWatch>(service.Watch);

        Assert.Equal(3, watch.Filter.Value.Rules.Length);
        Assert.True(watch.Verify(Http("192.0.2.1", "GET", "/other")));
        Assert.True(watch.Verify(Http("192.0.2.2", "GET", "/admin")));
        Assert.False(watch.Verify(Http("192.0.2.2", "GET", "/other")));
        Assert.False(watch.Verify(Http("192.0.2.1", "POST", "/admin")));
        Assert.True(watch.RootPattern!.Value.Matches(Http("192.0.2.2", "GET", "/other")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnconfiguredRootDoesNotAddARule(bool hasRequestRule)
    {
        var info = new WatchedHTTPServiceInfo { Name = "Web" };

        if (hasRequestRule)
            info.RequestFilterRule.Add(new() { Type = FilterRuleType.May, Path = "/admin" });

        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var watch = Assert.IsType<HTTPServiceWatch>(service.Watch);

        Assert.True(info.Pattern.IsEmpty);
        Assert.Null(watch.RootPattern);
        Assert.Equal(hasRequestRule ? 1 : 0, watch.Filter.Value.Rules.Length);
        Assert.DoesNotContain(watch.Filter.Value.Rules, rule => rule.Type == FilterRuleType.Must);
    }

    [Theory]
    [InlineData("<Header name='X-Access'>allowed</Header>")]
    [InlineData("<Cookie name='session'>valid</Cookie>")]
    [InlineData("<UserAgent>test-client</UserAgent>")]
    public void RootCollectionsBindDirectlyUnderTheService(string criterion)
    {
        var info = Read<WatchedHTTPServiceInfo>($"<HTTPService name='Web'>{criterion}</HTTPService>");
        HTTPRequestPattern pattern = info.Pattern;
        var context = Http("192.0.2.1", "GET", "/");

        Assert.False(pattern.Matches(context));
        ((Dictionary<string, StringValues>)context.Headers)["X-Access"] = "allowed";
        ((Dictionary<string, StringValues>)context.Headers)["User-Agent"] = "test-client";
        ((Dictionary<string, StringValues>)context.Cookies)["session"] = "valid";
        Assert.True(pattern.Matches(context));
        Assert.Empty(info);

        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        Assert.Equal(FilterRuleType.Must, Assert.Single(service.Watch.Filter.Value.Rules).Type);
    }

    [Fact]
    public void HeaderAndCookiePresenceAndRepeatedValuesAreMatchedWithoutJoining()
    {
        HTTPRequestPattern pattern = new HTTPRequestPatternInfo
        {
            Header = [new() { Name = "X-Access", Text = "allowed" }],
            Cookie = [new("valid") { Name = "session" }]
        };
        var context = Http("192.0.2.1", "GET", "/");
        ((Dictionary<string, StringValues>)context.Headers)["x-access"] = new(["denied", "allowed"]);
        ((Dictionary<string, StringValues>)context.Cookies)["session"] = new(["old", "valid"]);

        Assert.True(pattern.Matches(context));
        ((Dictionary<string, StringValues>)context.Cookies).Clear();
        Assert.False(pattern.Matches(context));
    }

    [Theory]
    [InlineData("hostRegex='(?i)^EXAMPLE[.]TEST$'", "hostRegex='^other[.]test$'")]
    [InlineData("pathRegex='(?i)^/PRIVATE$'", "pathRegex='^/other$'")]
    [InlineData("pathPrefix='/Pri'", "pathPrefix='/other'")]
    public void RegexAndPrefixPredicatesBindOnServicesAndRequestRules(string matching, string rejecting)
    {
        var info = Read<WatchedHTTPServiceInfo>($"""
            <HTTPService name="Web" {matching}>
              <RequestFilterRule type="MustNot" {rejecting} />
            </HTTPService>
            """);

        Assert.False(info.Pattern.IsEmpty);
        Assert.False(Assert.Single(info.RequestFilterRule).IsEmpty);

        using var root = Container();
        using var service = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(info));
        var watch = Assert.IsType<HTTPServiceWatch>(service.Watch);
        var context = Http("192.0.2.1", "GET", "/Private");

        Assert.True(watch.RootPattern!.Value.Matches(context));
        Assert.Equal(2, watch.Filter.Value.Rules.Length);
        Assert.True(watch.Verify(context));

        var rejectedInfo = Read<WatchedHTTPServiceInfo>($"<HTTPService name='Other' {rejecting} />");
        using var rejected = root.Resolve<NetworkServiceContext>(TypedParameter.From<WatchedServiceInfo>(rejectedInfo));

        Assert.False(rejected.Watch.Verify(context));
    }

    internal static HTTPCaptureFilterContext Http(string address, string method, string path) => new(
        new StreamPayloadFilterContext(new(IPAddress.Parse(address), IPProtocol.TCP, 50000), new(IPProtocol.TCP, 80), [], 0)
        { Direction = FlowDirection.Inbound })
    {
        Direction = FlowDirection.Inbound,
        Method = method,
        Path = path,
        Host = "example.test",
        Headers = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase),
        Cookies = new Dictionary<string, StringValues>(StringComparer.Ordinal),
        Query = new Dictionary<string, StringValues>(StringComparer.Ordinal)
    };

    private static IContainer Container(Action<ContainerBuilder>? configure = null)
    {
        var builder = new ContainerBuilder();
        NetworkContext.RegisterServices(builder);
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));
        builder.RegisterType<DefaultFilterContextParser>().As<IFilterContextParser>();
        builder.RegisterType<StaticHostFilterRule>();
        builder.RegisterType<StaticHostRangeFilterRule>();
        builder.RegisterType<HTTPRequestFilterRule>();
        builder.RegisterType<RuleFilter>().As<IFilter>();
        builder.RegisterNetworkServiceType();
        builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();
        configure?.Invoke(builder);
        return builder.Build();
    }

    private static T Read<T>(string xml)
    {
        _ = new MadWizard.Desomnia.Network.Configuration.NetworkMonitorConfig();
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
