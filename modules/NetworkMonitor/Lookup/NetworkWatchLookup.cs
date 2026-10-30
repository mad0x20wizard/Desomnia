using MadWizard.Desomnia.Network.Watch;
using System.Net;

namespace MadWizard.Desomnia.Network
{
    internal static class NetworkWatchLookup
    {
        extension (NetworkHostWatch watch)
        {
            internal NetworkServiceWatch? FindServiceWatch(IPService service) => watch.FirstOrDefault(watch => watch.Service.Contains(service));
        }
    }
}
