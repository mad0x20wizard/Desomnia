using Autofac;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using MadWizard.Desomnia.Network.Watch;
using System.Net;

namespace MadWizard.Desomnia.Network.SleepProxy.Middleware.Registration
{
    public sealed class DefaultSleepProxyRegistration : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.ParameterSelection;

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            if (context.FirstParameterOfType<LocalHostWatch>() is LocalHostWatch watch)
            {
                context.ChangeParameters(
                [
                    .. context.Parameters,
                    TypedParameter.From(watch.Host),
                    TypedParameter.From(watch.HandoffOptions),
                    TypedParameter.From(watch.SleepProxyRegistrationCycle)
                ]);
                next(context);

                if (context.Instance is SleepProxyRegistration reg)
                {
                    var network = context.Resolve<NetworkContext>();
                    var protocol = new SleepProxyProtocol(context.Resolve<SleepProxyExtensionRegistry>(), context: network);

                    foreach (var watchService in watch.Where(w => w.ShouldHandoffToSleepProxy))
                    {
                        if (watchService.Service is not NetworkService service)
                            continue;

                        var info = new WatchedServiceInfo
                        {
                            Name = service.Name,
                            ServiceName = service.ServiceName,
                            InstanceName = service.InstanceName,

                            Protocol = ((IPService)service).Protocol,
                            Port = ((IPService)service).Port,

                            Priority = service.Priority,
                            Weight = service.Weight,

                            Properties = new Dictionary<string, string>(service.Properties, StringComparer.OrdinalIgnoreCase),

                            AdvertiseTimeout = TimeSpan.Zero,
                            AdvertiseHostTTL = watch.AdvertiseOptions.HostTTL,
                            AdvertiseServiceTTL = watch.AdvertiseOptions.ServiceTTL,
                        };

                        bool specializedService = false;

                        foreach (var codec in protocol.Extensions.Services)
                            if (codec.TryDescribe(watchService, info, protocol, out var specialized))
                            {
                                info = specialized!;
                                specializedService = true;
                                break;
                            }

                        if (watchService is HTTPServiceWatch && !specializedService)
                            throw new NotSupportedException("HTTP service handoff requires a Sleep Proxy HTTP plugin.");

                        foreach (var rule in protocol.DescribeServiceFilters(watchService.Filter.Value.Rules, service))
                            info.Add(rule);

                        reg.Services.Add(info);
                    }

                    protocol.IncludeDependencies(reg.Services.SelectMany(service => service));
                    reg.FilterHosts.AddRange(protocol.Hosts.Values);
                    reg.FilterRanges.AddRange(protocol.Ranges.Values);
                }
            }
        }

    }
}
