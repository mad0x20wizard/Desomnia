using MadWizard.Desomnia.Network.Filter.Rules;

namespace MadWizard.Desomnia.Network.Neighborhood
{
    internal class NetworkServiceHostRange(string name) : NetworkHostRange(name)
    {
        public required ServiceFilterRule[] Rules { internal get; init; }
    }
}
