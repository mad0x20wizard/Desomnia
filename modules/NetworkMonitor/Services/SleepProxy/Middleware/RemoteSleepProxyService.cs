using Autofac;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using System.Net;

namespace MadWizard.Desomnia.Network.SleepProxy.Middleware
{
    internal sealed class RemoteSleepProxyService : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.ParameterSelection;

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            var type = context.Registration.Activator.LimitType;

            if (type != typeof(NetworkService) && type != typeof(SleepProxyService) && type != typeof(DesomniaSleepProxyService))
            {
                next(context); return; // skip resolution
            }

            var source = DefaultNetworkService.FindSource(context);

            if (SelectServiceType(type, source) is { } serviceType && serviceType != type)
            {
                context.Instance = context.Resolve(serviceType, context.Parameters); // resolve specialized type
            }
            else
            {
                var finish = source switch
                {
                    SleepProxyServiceInfo info                          => ApplyServiceInfo(context, info),
                    ServiceInstance instance when instance.IsSleepProxy => ApplyServiceInstance(context, instance),

                    _                                                   => (service) => { }
                };

                next(context);

                if (context.Instance is SleepProxyService service)
                {
                    finish(service);
                }
            }
        }

        private static Type SelectServiceType(Type requestedType, object? source)
        {
            var serviceType = source switch
            {
                ServiceInstance instance when instance.IsDesomniaSleepProxy => typeof(DesomniaSleepProxyService),
                ServiceInstance instance when instance.IsSleepProxy         => typeof(SleepProxyService),

                SleepProxyServiceInfo                                       => typeof(SleepProxyService),

                null                                                        => requestedType,
                _                                                           => typeof(NetworkService)
            };

            if (!requestedType.IsAssignableFrom(serviceType))
                throw new ArgumentException($"The supplied service does not describe a {requestedType.Name}.");

            // Keep the intermediate registration so its preparation hooks still run.
            if (requestedType == typeof(NetworkService) && serviceType == typeof(DesomniaSleepProxyService))
                return typeof(SleepProxyService);

            return serviceType;
        }

        private static Action<SleepProxyService> ApplyServiceInfo(ResolveRequestContext ctx, SleepProxyServiceInfo info)
        {
            var transport = (IPService)info;

            if (transport.Protocol != IPProtocol.UDP)
                throw new FormatException("A Sleep Proxy service must use UDP.");

            ctx.AddTypedParameter(transport.Port);
            ctx.AddTypedParameter(info.Metrics);

            if (info.Capabilities is { } capabilities)
            {
                if (capabilities is { RequiresResolution: true })
                {
                    capabilities = capabilities.Resolve(ctx.Resolve<SleepProxyExtensionRegistry>().Capabilities);
                }

                ctx.AddTypedParameter(capabilities);
            }

            return (service) => { };
        }

        private static Action<SleepProxyService> ApplyServiceInstance(ResolveRequestContext ctx, ServiceInstance instance)
        {
            ctx.AddTypedParameter(instance.Service.Port);

            if (!ctx.Parameters.OfType<TypedParameter>().Any(parameter => parameter.Type == typeof(SleepProxyMetrics)))
            {
                ctx.AddTypedParameter(SleepProxyMetrics.ParseInstanceName(instance.Name, out _));
            }

            return (service) => { };
        }
    }

    file static class ServiceInstanceExt
    {
        extension(ServiceInstance instance)
        {
            public bool IsSleepProxy
            {
                get
                {
                    if (instance.Service.Protocol == IPProtocol.UDP)
                    {
                        return string.Equals(instance.ServiceName, "sleep-proxy", StringComparison.OrdinalIgnoreCase);
                    }

                    return false;
                }
            }

            public bool IsDesomniaSleepProxy
            {
                get
                {
                    if (instance.IsSleepProxy && instance.Properties.TryGetValue("impl", out var impl))
                    {
                        return string.Equals(impl, ProductInfo.Name, StringComparison.OrdinalIgnoreCase);
                    }

                    return false;
                }
            }
        }
    }
}
