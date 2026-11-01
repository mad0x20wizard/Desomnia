using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Firewall.Manager;
using NetTools;
using System.Net;
using System.Numerics;

namespace MadWizard.Desomnia.Firewall
{
    /// <summary>Projects static service policy, preserving conjunction, alternatives and nested vetoes.</summary>
    internal static class FirewallRuleCompiler
    {
        internal static FirewallRule[] Compile(IEnumerable<IPAddress> localAddresses, IPService service,
            FilterRule[] rules)
        {
            if (service.Protocol == (IPProtocol.TCP | IPProtocol.UDP))
            {
                var addresses = localAddresses.ToArray();
                return [.. Compile(addresses, new(IPProtocol.TCP, service.Port), rules),
                    .. Compile(addresses, new(IPProtocol.UDP, service.Port), rules)];
            }
            if (service.Protocol is not (IPProtocol.TCP or IPProtocol.UDP))
                throw new NotSupportedException($"Unsupported service protocol {service.Protocol}.");

            List<IPAddressRange> ranges = [];
            var policy = CompileGroup(rules, service, ranges);
            bool positive = policy.Any(r => r.Type is FilterRuleType.Must or FilterRuleType.May);
            List<FirewallRule> result = [];

            foreach (var local in localAddresses.Distinct())
            {
                int bytes = local.GetAddressBytes().Length;
                BigInteger end = BigInteger.One << (bytes * 8);
                if (positive)
                    result.Add(new(local, service, new(Address(0, bytes), Address(end - 1, bytes)),
                        FirewallAction.Block, FirewallPriority.Default));

                SortedSet<BigInteger> boundaries = [BigInteger.Zero, end];
                foreach (var range in ranges.Where(r => r.Begin.AddressFamily == local.AddressFamily))
                {
                    boundaries.Add(Number(range.Begin));
                    boundaries.Add(Number(range.End) + 1);
                }
                var points = boundaries.ToArray();

                // A selected service with no predicates still supplies an allowance.
                if (positive || policy.Length == 0)
                    foreach (var range in SelectRanges(points, bytes, ip => Includes(policy, ip)))
                        result.Add(new(local, service, range, FirewallAction.Permit, FirewallPriority.Permit));

                foreach (var range in SelectRanges(points, bytes, ip =>
                    policy.Any(r => r.Type == FilterRuleType.MustNot && r.Matches(ip))
                    || positive && Includes(policy, ip) && !Matches(policy, ip)))
                    result.Add(new(local, service, range, FirewallAction.Block, FirewallPriority.Deny));
            }
            return [.. result.Distinct()];
        }

        private sealed record SourceRule(FilterRuleType Type, Func<IPAddress, bool> Includes, Func<IPAddress, bool> Matches);

        private static SourceRule[] CompileGroup(FilterRule[] rules, IPService service, List<IPAddressRange> ranges)
            => rules.Select(rule => CompileSource(rule, service, ranges)).OfType<SourceRule>().ToArray();

        private static SourceRule? CompileSource(FilterRule rule, IPService service, List<IPAddressRange> ranges)
        {
            if (!Enum.IsDefined(rule.Type))
                throw new NotSupportedException($"Unknown filter operator {rule.Type}.");

            // Payload policy remains in the application filter, not the system firewall.
            if (rule.Needs<IIPServicePayloadFilterContext>())
                return null;
            if (rule.Needs<IICMPFilterContext>())
                return new(rule.Type, _ => false, _ => false);

            IPAddressRange[] sources;
            switch (rule)
            {
                case StaticHostFilterRule host:
                    sources = host.Addresses.Select(ip => new IPAddressRange(ip)).ToArray();
                    break;
                case StaticHostRangeFilterRule range:
                    sources = [range.Range];
                    break;
                case ServiceFilterRule transport:
                    var children = CompileGroup(transport.HostRules, service, ranges);
                    bool applies = transport.Service == service;
                    return new(rule.Type, ip => applies && Includes(children, ip), ip => applies && Matches(children, ip));
                case EveryHostFilterRule every when every.GetType() == typeof(EveryHostFilterRule):
                    var hosts = CompileGroup(every.HostRules, service, ranges);
                    return new(rule.Type, ip => Includes(hosts, ip), ip => Matches(hosts, ip));
                default:
                    throw new NotSupportedException($"Firewall prototype requires static address/service predicates, not {rule.GetType().Name}.");
            }
            ranges.AddRange(sources);
            bool Contains(IPAddress ip) => sources.Any(range => range.Contains(ip));
            return new(rule.Type, Contains, Contains);
        }

        private static bool Includes(SourceRule[] rules, IPAddress ip)
            => rules.Where(r => r.Type == FilterRuleType.Must).All(r => r.Includes(ip))
                && (!rules.Any(r => r.Type == FilterRuleType.May) || rules.Any(r => r.Type == FilterRuleType.May && r.Includes(ip)));

        private static bool Matches(SourceRule[] rules, IPAddress ip)
            => rules.Where(r => r.Type == FilterRuleType.Must).All(r => r.Matches(ip))
                && (!rules.Any(r => r.Type == FilterRuleType.May) || rules.Any(r => r.Type == FilterRuleType.May && r.Matches(ip)))
                && !rules.Any(r => r.Type == FilterRuleType.MustNot && r.Matches(ip));

        private static IEnumerable<IPAddressRange> SelectRanges(BigInteger[] points, int bytes, Func<IPAddress, bool> matches)
        {
            BigInteger? start = null;
            for (int i = 0; i < points.Length - 1; i++)
            {
                bool selected = matches(Address(points[i], bytes));
                if (selected) start ??= points[i];
                if (start is BigInteger first && (!selected || i == points.Length - 2))
                {
                    var last = (selected ? points[i + 1] : points[i]) - 1;
                    yield return new(Address(first, bytes), Address(last, bytes));
                    start = null;
                }
            }
        }

        private static BigInteger Number(IPAddress ip) => new(ip.GetAddressBytes(), isUnsigned: true, isBigEndian: true);

        private static IPAddress Address(BigInteger value, int length)
        {
            var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
            byte[] address = new byte[length];
            bytes.CopyTo(address, length - bytes.Length);
            return new(address);
        }
    }
}
