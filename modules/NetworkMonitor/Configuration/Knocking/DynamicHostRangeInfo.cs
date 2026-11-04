using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Knocking.Secrets;
using System.Net;
using System.Text;

namespace MadWizard.Desomnia.Network.Configuration.Knocking
{
    public class DynamicHostRangeInfo : NetworkHostRangeInfo, IFilterRuleInfoCollection
    {
        public string?                  KnockMethod     { get; set; }

        public ushort?                  KnockPort       { get; set; }
        public IPProtocol?              KnockProtocol   { get; set; }
        public TimeSpan?                KnockTimeout    { get; set; }

        // Cryptographic validation

        public bool                     ProofIP         { get; set; } = false;
        public TimeSpan?                ProofTime       { get; set; } = null;

        public IList<SharedSecretData>  SharedSecret    { get; set; } = [];

        // Filter rules
        public IList<HostFilterRuleInfo> HostFilterRule { get; set; } = [];
        public IList<HostRangeFilterRuleInfo> HostRangeFilterRule { get; set; } = [];
        public IList<ServiceFilterRuleInfo> ServiceFilterRule { get; set; } = [];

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

                case ServiceFilterRuleInfo service:
                    ServiceFilterRule.Add(service);
                    break;

                default:
                    throw new ArgumentException($"Filter rule '{rule.GetType().Name}' is not supported by '{GetType().Name}'.", nameof(rule));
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

                case ServiceFilterRuleInfo service:
                    return ServiceFilterRule.Remove(service);
            }

            return false;
        }

        public virtual IEnumerator<IFilterRuleInfo> GetEnumerator()
        {
            foreach (var rule in HostFilterRule)
                yield return rule;
            foreach (var rule in HostRangeFilterRule)
                yield return rule;
            foreach (var rule in ServiceFilterRule)
                yield return rule;
        }
        #endregion
    }

    public class SharedSecretData : KeyData
    {
        public SharedSecretData() { }
        public SharedSecretData(string text) : base(text) { } // <- XML text content

        public string?  Label { get; init; }

        public KeyData? Key { get; set; }
        public AuthKeyData? AuthKey { get; set; }

        public bool Passthrough { get; set; } = false;
    }

    public class KeyData
    {
        public KeyData() { }

        public KeyData(string text) // <- XML text content
        {
            Text = text;
        }

        public Encoding? Encoding { get; set; }

        public string? Text { get; set; }
    }

    public class AuthKeyData : KeyData
    {
        public AuthKeyData() { }
        public AuthKeyData(string text) : base(text) { } // <- XML text content

        public DigestType Type { get; set; } = DigestType.Default;
    }
}
