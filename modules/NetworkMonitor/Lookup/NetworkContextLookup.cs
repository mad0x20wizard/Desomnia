using MadWizard.Desomnia.Network;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Neighborhood;
using Nito.Disposables.Internals;
using System.Net;
using System.Net.NetworkInformation;

namespace MadWizard.Desomnia.Network
{
    internal static class NetworkContextLookup
    {
        extension (NetworkContext context)
        {
            internal NetworkHostContext? FindHostContextBy(string? name)                    => context.FirstOrDefault(ctx => ctx.Host.Name.Equals(name));
            internal NetworkHostContext? FindHostContextBy(PhysicalAddress? physical)       => context.FirstOrDefault(ctx => physical?.Equals(ctx.Host.PhysicalAddress) ?? false);

            internal NetworkHost? FindHostBy(string? name)                                  => context.FindHostContextBy(name)?.Host;

            internal IEnumerable<NetworkHost> FindHostsByName(IEnumerable<string?> names)   => names.Select(context.FindHostBy).WhereNotNull();

            public NetworkRangeContext? FindRangeContextBy(string? name)                    => context.Ranges.FirstOrDefault(context => context.Range.Name.Equals(name, StringComparison.Ordinal));
            public NetworkHostRange?    FindRangeBy(string? name)                           => context.FindRangeContextBy(name)?.Range;
        }

        extension (NetworkHostContext context)
        {
            internal NetworkServiceContext? FindServiceContextBy(IPService service) => context.FirstOrDefault(ctx => ctx.Service.Contains(service));
        }
    }
}
