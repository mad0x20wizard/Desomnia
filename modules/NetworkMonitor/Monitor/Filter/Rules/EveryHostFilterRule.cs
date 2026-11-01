namespace MadWizard.Desomnia.Network.Filter.Rules
{
    public class EveryHostFilterRule : CompoundFilterRule<IFilterContext>
    {
        public required HostFilterRule[] HostRules { get; init; }

        protected override FilterRule[] Rules => HostRules;
    }
}
