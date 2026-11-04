using MadWizard.Desomnia.Configuration;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Options;
using MadWizard.Desomnia.Network.Knocking.Secrets;
using System.Net;
using System.Text;

namespace MadWizard.Desomnia.Network.Configuration.Services
{
    public class WatchedServiceInfo() : ServiceInfo(), IFilterRuleInfoCollection
    {
        public TransmissionThreshold? MinTraffic { get; set; }

        // Options
        #region                 AdvertiseOptions
        internal AdvertiseType? Advertise           { get; set; }

        internal TimeSpan?      AdvertiseTimeout    { get; set; }

        internal TimeSpan?      AdvertiseHostTTL    { get; set; }
        internal TimeSpan?      AdvertiseServiceTTL { get; set; }

        public virtual AdvertiseOptions MakeAdvertiseOptions()
        {
            if (Advertise != null)
            {
                return new() // wird von network -> host -> service übertragen
                {
                    Type = Advertise ?? throw new NullReferenceException("Advertise"),
                    Timeout = AdvertiseTimeout ?? throw new NullReferenceException("AdvertiseTimeout"),

                    HostTTL = AdvertiseHostTTL,
                    ServiceTTL = AdvertiseServiceTTL,
                };
            }

            return default;
        }
        #endregion

        #region HandoffOptions
        internal bool           Handoff             { get; set; } = true;
        #endregion

        #region                 KnockOptions
        internal string?        KnockMethod         { get; set; }

        internal IPProtocol?    KnockProtocol       { get; set; }
        internal ushort?        KnockPort           { get; set; }

        internal TimeSpan?      KnockDelay          { get; set; }
        internal TimeSpan?      KnockRepeat         { get; set; }
        internal TimeSpan?      KnockTimeout        { get; set; }

        //                      KnockSecret
        internal string?        KnockSecret         { get; set; }
        internal string?        KnockSecretAuth     { get; set; }
        internal DigestType?    KnockSecretAuthType { get; set; }
        internal Encoding?      KnockSecretEncoding { get; set; }

        public KnockOptions? MakeKnockOptions()
        {
            if (KnockMethod != null)
                return new() // wird von network -> remote host -> service übertragen
                {
                    Method = KnockMethod    ?? throw new NullReferenceException("knockMethod"),

                    Port = new(
                        KnockProtocol       ?? throw new NullReferenceException("knockProtocol"),
                        KnockPort           ?? throw new NullReferenceException("knockPort")),

                    Delay = KnockDelay      ?? throw new NullReferenceException("knockDelay"),
                    Repeat = KnockRepeat,
                    Timeout = KnockTimeout  ?? throw new NullReferenceException("knockTimeout"),

                    Secret = new(
                        KnockSecret, 
                        KnockSecretAuth,
                        KnockSecretAuthType ?? throw new NullReferenceException("knockSecretAuthType"),
                        KnockSecretEncoding ?? throw new NullReferenceException("knockSecretEncoding"))
                };

            return null; // ist kein remote service
        }
        #endregion

        // Events
        public ActionInfo? OnDemand { get; set; }
        public DelayedActionInfo? OnUsage { get; set; }
        public DelayedActionInfo? OnIdle { get; set; }

        // Filter-Rules
        public IList<HostFilterRuleInfo> HostFilterRule { get; set; } = [];
        public IList<HostRangeFilterRuleInfo> HostRangeFilterRule { get; init; } = [];
        public IList<ForeignHostFilterRuleInfo> ForeignHostFilterRule { get; set; } = [];
        public IList<EveryHostFilterRuleInfo> EveryHostFilterRule { get; set; } = [];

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

                case ForeignHostFilterRuleInfo foreign:
                    ForeignHostFilterRule.Add(foreign);
                    break;

                case EveryHostFilterRuleInfo every:
                    EveryHostFilterRule.Add(every);
                    break;

                case ServiceFilterRuleInfo or PingFilterRuleInfo:
                    throw new ArgumentException("A selected service accepts host and payload policies, not transport predicates.", nameof(rule));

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

                case ForeignHostFilterRuleInfo foreign:
                    return ForeignHostFilterRule.Remove(foreign);

                case EveryHostFilterRuleInfo every:
                    return EveryHostFilterRule.Remove(every);
            }

            return false;
        }

        public virtual IEnumerator<IFilterRuleInfo> GetEnumerator()
        {
            foreach (var rule in HostFilterRule)
                yield return rule;
            foreach (var rule in HostRangeFilterRule)
                yield return rule;
            foreach (var rule in EveryHostFilterRule)
                yield return rule;
            foreach (var rule in ForeignHostFilterRule)
                yield return rule;
        }
        #endregion
    }
}
