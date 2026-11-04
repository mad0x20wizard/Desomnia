using MadWizard.Desomnia.Network.Filter.Rules;

namespace MadWizard.Desomnia.Network.Configuration.Filter
{
    public abstract class IPFilterRuleInfo : IFilterRuleInfo, IFilterRuleInfoCollection
    {
        public FilterRuleType Type { get; set; } = FilterRuleType.MustNot;

        public IList<HostFilterRuleInfo>        HostFilterRule      { get; set; } = [];
        public IList<HostRangeFilterRuleInfo>   HostRangeFilterRule { get; init; } = [];

        #region IFilterRuleInfoCollection
        public virtual void Add(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            switch (rule)
            {
                case HostFilterRuleInfo host:
                    HostFilterRule.Add(host);
                    break;

                case HostRangeFilterRuleInfo range:
                    HostRangeFilterRule.Add(range);
                    break;

                default:
                    throw new ArgumentException($"{GetType().Name} requires host or host-range children.", nameof(rule));
            }
        }

        public virtual bool Remove(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            switch (rule)
            {
                case HostFilterRuleInfo host:
                    return HostFilterRule.Remove(host);

                case HostRangeFilterRuleInfo range:
                    return HostRangeFilterRule.Remove(range);
            }

            return false;
        }

        public virtual IEnumerator<IFilterRuleInfo> GetEnumerator()
        {
            foreach (var rule in HostFilterRule)
                yield return rule;
            foreach (var rule in HostRangeFilterRule)
                yield return rule;
        }
        #endregion
    }
}
