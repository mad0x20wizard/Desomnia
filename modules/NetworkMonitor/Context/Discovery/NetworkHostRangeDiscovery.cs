using Autofac;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Neighborhood.Options;
using Microsoft.Extensions.Logging;
using NetTools;

namespace MadWizard.Desomnia.Network.Context
{
    public partial class NetworkContext
    {
        private static void RegisterHostRangeDiscovery(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            builder.RegisterType<LocalNetworkRange>().SingleInstance();
        }

        internal async Task DiscoverHostRanges()
        {
            Logger.LogDebug("Discovering network host ranges...");

            var contexts = Config.Ranges.Select(CreateRangeContext).ToArray();

            foreach (var context in contexts)
            {
                var config = context.Config;
                var range = context.Range;

                foreach (IPAddressRange address in config.AddressRanges)
                {
                    range.AddAddressRange(address, new IPAddressRangeOptions(IPAddressRangeFlags.Static)); // add static adress ranges
                }

                foreach (var host in this.FindHostsByName(config.Host.Select(c => c.Name)))
                {
                    range.AddHostAddressRange(host); // add dynamic host address ranges
                }
            }

            // Providers may reference other ranges, so populate all memberships first.
            foreach (var context in contexts)
            {
                try
                {
                    context.Activate(this);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, $"HostRange '{context.Range.Name}' could not be initialized.");
                }
            }
        }

        internal NetworkRangeContext CreateRangeContext(NetworkHostRangeInfo config)
        {
            if (this.FindRangeBy(config.Name) != null)
                throw new ArgumentException($"Host range '{config.Name}' already exists on network '{Name}'.", nameof(config));

            var context = Scope.Resolve<NetworkRangeContext>(TypedParameter.From(config));

            _rangeContexts.Add(context);

            context.Scope.CurrentScopeEnding += (sender, args) =>
            {
                _rangeContexts.Remove(context);

                Logger.LogDebug("Removed host range '{Name}'", config.Name);
            };

            try
            {
                Scope.Resolve<NetworkJanitor>().WatchRange(context.Range);

                Logger.LogDebug("Created host range '{Name}'", config.Name);

                return context;
            }
            catch
            {
                context.Dispose();
                throw;
            }
        }
    }
}
