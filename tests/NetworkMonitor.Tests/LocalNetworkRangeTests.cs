using Autofac;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Device;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetTools;
using SharpPcap;
using System.Collections;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class LocalNetworkRangeTests
{
    [Fact]
    public void ResolvesWithoutANetworkAndFollowsInterfaceAddressChanges()
    {
        var adapter = new FakeNetworkInterface("test")
        {
            Addresses = [new AddressInfo("192.0.2.1", 24), new AddressInfo("2001:db8::1", 64)]
        };
        using var container = CreateContainer(adapter);
        var range = container.Resolve<LocalNetworkRange>();

        Assert.False(container.IsRegistered<NetworkSegment>());
        Assert.True(range.Contains(IPAddress.Parse("192.0.2.50")));
        Assert.True(range.Contains(IPAddress.Parse("2001:db8::50")));
        Assert.False(range.Contains(IPAddress.Parse("198.51.100.50")));
        Assert.False(range.Contains(IPAddress.Parse("2001:db8:1::50")));
        var expected = new[] { IPAddressRange.Parse("192.0.2.0/24"), IPAddressRange.Parse("2001:db8::/64") };
        Assert.Equal(expected.Select(r => (r.Begin, r.End)), range.Select(r => (r.Begin, r.End)));
        Assert.Equal(expected.Select(r => (r.Begin, r.End)), ((IEnumerable)range).Cast<IPAddressRange>().Select(r => (r.Begin, r.End)));

        adapter.Addresses = [new AddressInfo("198.51.100.1", 24)];

        Assert.False(range.Contains(IPAddress.Parse("192.0.2.50")));
        Assert.False(range.Contains(IPAddress.Parse("2001:db8::50")));
        Assert.True(range.Contains(IPAddress.Parse("198.51.100.50")));
        var subnet = Assert.Single(range);
        Assert.Equal(IPAddress.Parse("198.51.100.0"), subnet.Begin);
        Assert.Equal(IPAddress.Parse("198.51.100.255"), subnet.End);
    }

    [Theory]
    [InlineData(FilterRuleType.Must)]
    [InlineData(FilterRuleType.May)]
    [InlineData(FilterRuleType.MustNot)]
    public void HandoffPreservesLocalPolicyAndUsesTheReceivingInterface(FilterRuleType type)
    {
        using var sender = CreateContainer(new FakeNetworkInterface("sender")
        {
            Addresses = [new AddressInfo("192.0.2.1", 24)]
        });
        using var source = new PolicyScope(sender, [new LocalRangeFilterRuleInfo { Type = type }]);
        var protocol = new SleepProxyProtocol(SleepProxyExtensionRegistry.Default);
        var registration = SleepProxyWriterTests.Registration();

        foreach (var rule in protocol.DescribeServiceFilters(source.Rules, new(IPProtocol.TCP, 80)))
            registration.Services[0].Add(rule);

        Assert.Empty(protocol.Hosts);
        Assert.Empty(protocol.Ranges);

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(registration, SleepProxyWriterTests.Proxy());
        var received = (SleepProxyRegistration)SleepProxyWriterTests.RoundTrip(message);
        Assert.Equal(type, Assert.IsType<LocalRangeFilterRuleInfo>(Assert.Single(received.Services[0])).Type);

        using var receiver = CreateContainer(new FakeNetworkInterface("receiver")
        {
            Addresses = [new AddressInfo("198.51.100.1", 24)]
        });
        using var target = new PolicyScope(receiver, received.Services[0]);
        var local = Assert.IsType<LocalRangeFilterRule>(Assert.Single(target.Rules));
        Assert.Same(receiver.Resolve<LocalNetworkRange>(), local.LocalRange);
        var filter = new RuleFilter(target.Rules);

        Assert.Equal(type == FilterRuleType.MustNot, filter.ShouldFilter(new CaptureFilterContext(IPAddress.Parse("198.51.100.50")) { Direction = FlowDirection.Inbound }));
        Assert.Equal(type != FilterRuleType.MustNot, filter.ShouldFilter(new CaptureFilterContext(IPAddress.Parse("192.0.2.50")) { Direction = FlowDirection.Inbound }));
    }

    private static IContainer CreateContainer(FakeNetworkInterface adapter)
    {
        var builder = new ContainerBuilder();
        var device = new NetworkDevice(NullLogger<NetworkDevice>.Instance, adapter,
            DispatchProxy.Create<ILiveDevice, ReconfigurationLifecycleTests.NativeDevice>());

        builder.RegisterInstance(device);
        builder.RegisterType<LocalNetworkRange>().SingleInstance();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));

        return builder.Build();
    }

    private sealed class PolicyScope : FilterContext
    {
        public PolicyScope(ILifetimeScope parent, IEnumerable<IFilterRuleInfo> rules) : base(parent)
        {
            Scope = parent.BeginLifetimeScope(builder => RegisterFilterRules(builder, rules));
        }

        public FilterRule[] Rules => Scope.Resolve<IEnumerable<FilterRule>>().ToArray();
    }

    private sealed class AddressInfo(string address, int prefixLength) : UnicastIPAddressInformation
    {
        public override IPAddress Address { get; } = IPAddress.Parse(address);
        public override int PrefixLength => prefixLength;
        public override bool IsDnsEligible => false;
        public override bool IsTransient => false;
        public override long AddressPreferredLifetime => long.MaxValue;
        public override long AddressValidLifetime => long.MaxValue;
        public override long DhcpLeaseLifetime => long.MaxValue;
        public override DuplicateAddressDetectionState DuplicateAddressDetectionState => DuplicateAddressDetectionState.Preferred;
        public override IPAddress IPv4Mask => IPAddress.Any;
        public override PrefixOrigin PrefixOrigin => PrefixOrigin.Manual;
        public override SuffixOrigin SuffixOrigin => SuffixOrigin.Manual;
    }
}
