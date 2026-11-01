using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;

namespace MadWizard.Desomnia.Network.Monitor.Filter.Rules
{
    public struct FilterRuleNeeds
    {
        public int  Must            { get; set; }
        public bool May             { get; set; }

        public bool IPTraffic       { get; }
        public bool ServicePayload  { get; }

        public FilterRuleNeeds(ReadOnlySpan<FilterRule> rules)
        {
            foreach (var rule in rules)
            {
                May |= rule.Type == FilterRuleType.May;
                if (rule.Type == FilterRuleType.Must)
                    Must++;

                IPTraffic |= rule.Needs<IIPFilterContext>();
                ServicePayload |= rule.Needs<IIPServicePayloadFilterContext>();
            }
        }
    }
}
