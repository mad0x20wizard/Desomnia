using MadWizard.Desomnia.Network.Neighborhood;
using System.Net;

namespace MadWizard.Desomnia.Network.Filter.Rules
{
    internal class LocalRangeFilterRule : HostRangeFilterRule
    {
        public required LocalNetworkRange LocalRange { get; init; }

        public override bool MatchesAddress(IPAddress ip)
        {
            return LocalRange.Contains(ip);
        }
    }
}
