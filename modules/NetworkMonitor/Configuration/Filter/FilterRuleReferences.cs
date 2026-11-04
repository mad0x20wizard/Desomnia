using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Knocking;

namespace MadWizard.Desomnia.Network.Configuration.Filter
{
    /// <summary>Named dependencies expressed through the built-in configuration types.</summary>
    public static class FilterRuleReferences
    {
        public static IEnumerable<IFilterRuleInfo> Flatten(IEnumerable<IFilterRuleInfo> rules)
        {
            foreach (var rule in rules)
            {
                yield return rule;

                if (rule is IFilterRuleInfoCollection compound)
                    foreach (var child in Flatten(compound))
                        yield return child;
            }
        }

        public static IEnumerable<string> GetHostReferences(IEnumerable<IFilterRuleInfo> rules) => Flatten(rules)
            .OfType<HostFilterRuleInfo>().Where(rule => rule.IsDynamic).Select(rule => rule.Name!);

        public static IEnumerable<string> GetRangeReferences(IEnumerable<IFilterRuleInfo> rules) => Flatten(rules)
            .OfType<HostRangeFilterRuleInfo>().Where(rule => rule.IsDynamic).Select(rule => rule.Name!);

        public static IEnumerable<string> GetHostReferencesForRange(NetworkHostRangeInfo range) => range.Host.Select(host => host.Name)
            .Concat(range is DynamicHostRangeInfo dynamic ? GetHostReferences(dynamic) : []);

        public static IEnumerable<string> GetRangeReferencesForRange(NetworkHostRangeInfo range) =>
            range is DynamicHostRangeInfo dynamic ? GetRangeReferences(dynamic) : [];
    }
}
