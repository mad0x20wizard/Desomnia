namespace MadWizard.Desomnia.Network.Filter.Rules
{
    public class HTTPRequestFilterRule : CompoundFilterRule<IHTTPFilterContext>
    {
        protected override FilterRule[] Rules => field ??= [.. HostRules, .. RequestRules];

        public required HostFilterRule[]        HostRules       { get; init; }
        public required HTTPRequestFilterRule[] RequestRules    { get; init; }
        public required HTTPRequestPattern      Pattern         { get; init; }

        public override bool Matches(IHTTPFilterContext context)
        {
            if (Pattern.Matches(context))
            {
                return base.Matches(context);
            }

            return false;
        }
    }
}
