using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Neighborhood;

namespace MadWizard.Desomnia.Network.Watch
{
    public class HTTPServiceWatch(NetworkService service) : NetworkServiceWatch(service)
    {
        public HTTPRequestPattern? RootPattern { get; init; }
    }
}
