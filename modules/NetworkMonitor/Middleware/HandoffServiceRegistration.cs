using Autofac;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using MadWizard.Desomnia.Network.Watch;

namespace MadWizard.Desomnia.Network.Middleware
{
    public abstract class HandoffServiceRegistration : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.ParameterSelection;

        protected abstract IEnumerable<WatchedServiceInfo> HandoffServices(ResolveRequestContext context, LocalHostWatch watch);

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            next(context);

            if (context.FirstParameterOfType<LocalHostWatch>() is LocalHostWatch watch)
            {
                if (context.Instance is SleepProxyRegistration reg)
                {
                    foreach (var service in HandoffServices(context, watch))
                    {
                        if (!reg.Contains(service))
                        {
                            service.AdvertiseTimeout    = TimeSpan.Zero;

                            service.AdvertiseHostTTL    = watch.AdvertiseOptions.HostTTL;
                            service.AdvertiseServiceTTL = watch.AdvertiseOptions.ServiceTTL;

                            reg.Services.Add(service);
                        }
                    }
                }
            }
        }

    }
}
