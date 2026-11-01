namespace MadWizard.Desomnia.Network.Filter.Rules
{
    public abstract class IPFilterRule<T> : CompoundFilterRule<T> where T : IIPFilterContext
    {
        public required HostFilterRule[] HostRules { get; init; }

        protected override FilterRule[] Rules => HostRules;
    }
}
