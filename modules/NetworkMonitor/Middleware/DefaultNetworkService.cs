using Autofac;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Neighborhood;
using System.Collections.ObjectModel;
using System.Net;

namespace MadWizard.Desomnia.Network.Middleware
{
    internal sealed class DefaultNetworkService : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.ParameterSelection;

        internal static object? FindSource(ResolveRequestContext context)
        {
            var info = context.FirstParameterOfType<ServiceInfo>();
            var instance = context.FirstParameterOfType<ServiceInstance>();

            if (info != null && instance != null)
            {
                throw new InvalidOperationException("Supply either ServiceInstance or ServiceInfo - not both.");
            }

            return instance as object ?? info;
        }

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            var finish = FindSource(context) switch
            {
                ServiceInfo info        => ApplyServiceInfo(context, info),
                ServiceInstance info    => ApplyServiceInstance(context, info),
                _                       => ApplyServiceProperties(context)
            };

            next(context);

            if (context.IsSameType && context.Instance is NetworkService service)
            {
                finish(service);
            }
        }

        private Action<NetworkService> ApplyServiceInfo(ResolveRequestContext ctx, ServiceInfo info)
        {
            ctx.AddParameter(new NamedParameter("name", info.Name));
            ctx.AddTypedParameter<IPService>(info);

            ApplyServiceProperties(ctx, new ReadOnlyDictionary<string, string>(info.Properties.ToDictionary(StringComparer.OrdinalIgnoreCase))); // make a copy

            return service =>
            {
                if (info.ServiceName is string name)
                {
                    service.ServiceName = name;
                }

                service.InstanceName    = info.InstanceName;
                service.Priority        = info.Priority;
                service.Weight          = info.Weight;
            };
        }

        private Action<NetworkService> ApplyServiceInstance(ResolveRequestContext ctx, ServiceInstance instance)
        {
            ctx.AddParameter(new NamedParameter("name", instance.ServiceName));
            ctx.AddTypedParameter<IPService>(instance.Service);

            ApplyServiceProperties(ctx, instance.Properties); // share the instance properties

            return service =>
            {
                if (instance.ServiceName is string name)
                {
                    service.ServiceName = name;
                }

                service.InstanceName    = instance.Name;
                service.Priority        = instance.Priority;
                service.Weight          = instance.Weight;
            };
        }

        private Action<NetworkService> ApplyServiceProperties(ResolveRequestContext ctx, IReadOnlyDictionary<string, string>? properties = null)
        {
            if (!ctx.HasParameterOfType<IReadOnlyDictionary<string, string>>())
            {
                ctx.AddTypedParameter(properties ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            }

            return (service) => { };
        }

    }

    static file class ResolveRequestContextExt
    {
        extension (ResolveRequestContext ctx)
        {
            internal bool IsSameType => ctx.Instance?.GetType() == ctx.Registration.Activator.LimitType;
        }
    }
}
