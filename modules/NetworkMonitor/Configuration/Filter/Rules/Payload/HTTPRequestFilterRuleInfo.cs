using MadWizard.Desomnia.Network.Filter.Rules;

namespace MadWizard.Desomnia.Network.Configuration.Filter
{
    public class HTTPRequestFilterRuleInfo : HTTPRequestPatternInfo, IFilterRuleInfo, IFilterRuleInfoCollection
    {
        public FilterRuleType Type { get; set; } = FilterRuleType.MustNot;

        public IList<HostFilterRuleInfo>        HostFilterRule      { get; set; } = [];
        public IList<HostRangeFilterRuleInfo>   HostRangeFilterRule { get; set; } = [];
        public IList<HTTPRequestFilterRuleInfo> RequestFilterRule   { get; set; } = [];

        public HTTPRequestFilterRuleInfo()
        {

        }

        public HTTPRequestFilterRuleInfo(HTTPRequestPattern pattern) : base(pattern)
        {

        }

        #region IFilterRuleInfoCollection
        public virtual void Add(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            switch (rule)
            {
                case HostFilterRuleInfo host:           HostFilterRule.Add(host);       break;
                case HostRangeFilterRuleInfo range:     HostRangeFilterRule.Add(range); break;
                case HTTPRequestFilterRuleInfo request: RequestFilterRule.Add(request); break;

                default:
                    throw new ArgumentException("HTTP request children must be host or request rules.", nameof(rule));
            }
        }

        public virtual bool Remove(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            switch (rule)
            {
                case HostFilterRuleInfo host:           return HostFilterRule.Remove(host);
                case HostRangeFilterRuleInfo range:     return HostRangeFilterRule.Remove(range);
                case HTTPRequestFilterRuleInfo request: return RequestFilterRule.Remove(request);
            }

            return false;
        }

        public virtual IEnumerator<IFilterRuleInfo> GetEnumerator()
        {
            foreach (var rule in HostFilterRule)
                yield return rule;
            foreach (var rule in HostRangeFilterRule)
                yield return rule;
            foreach (var rule in RequestFilterRule)
                yield return rule;
        }
        #endregion
    }
}
