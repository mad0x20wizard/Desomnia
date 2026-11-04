using MadWizard.Desomnia.Network.Configuration.Filter;
using System.Net;
using System.Text.RegularExpressions;
using static MadWizard.Desomnia.Network.Configuration.Filter.HTTPRequestPatternInfo;

namespace MadWizard.Desomnia.Network.Configuration.Services
{
    public class WatchedHTTPServiceInfo : WatchedServiceInfo
    {
        public WatchedHTTPServiceInfo()
        {
            Name = "HTTP";
            Protocol = IPProtocol.TCP;
            Port = 80;
        }

        #region Root Pattern
        public HTTPRequestPatternInfo Pattern   { get; private init; } = new(); // root pattern

        public string? Method                   { get => Pattern.Method;       set => Pattern.Method = value; }
        public string? Path                     { get => Pattern.Path;         set => Pattern.Path = value; }
        public string? PathPrefix               { get => Pattern.PathPrefix;   set => Pattern.PathPrefix = value; }
        public Regex?  PathRegex                { get => Pattern.PathRegex;    set => Pattern.PathRegex = value; }
        public string? Version                  { get => Pattern.Version;      set => Pattern.Version = value; }
        public string? Host                     { get => Pattern.Host;         set => Pattern.Host = value; }
        public Regex?  HostRegex                { get => Pattern.HostRegex;    set => Pattern.HostRegex = value; }

        public HTTPUserAgentInfo? UserAgent     { get => Pattern.UserAgent;    set => Pattern.UserAgent = value; }
        public IList<HTTPHeaderInfo> Header     { get => Pattern.Header;       set => Pattern.Header = value; }
        public IList<HTTPCookieInfo> Cookie     { get => Pattern.Cookie;       set => Pattern.Cookie = value; }
        #endregion

        public IList<HTTPRequestFilterRuleInfo> RequestFilterRule { get; set; } = [];

        #region IFilterRuleInfoCollection
        public override void Add(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            switch (rule)
            {
                case HTTPRequestFilterRuleInfo request:
                    RequestFilterRule.Add(request);
                    break;

                default:
                    base.Add(rule);
                    break;
            }
        }

        public override bool Remove(IFilterRuleInfo rule)
        {
            if (((IFilterRuleInfoCollection)this).IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            switch (rule)
            {
                case HTTPRequestFilterRuleInfo request:
                    return RequestFilterRule.Remove(request);

                default:
                    return base.Remove(rule);
            }
        }

        public override IEnumerator<IFilterRuleInfo> GetEnumerator()
        {
            using (var rules = base.GetEnumerator())
                while (rules.MoveNext())
                    yield return rules.Current;

            foreach (var rule in RequestFilterRule)
                yield return rule;
        }
        #endregion
    }
}
