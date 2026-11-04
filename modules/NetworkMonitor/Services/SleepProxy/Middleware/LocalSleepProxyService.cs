using Autofac;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Datagram;
using MadWizard.Desomnia.Network.Device.Filter;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using System.Collections.ObjectModel;
using System.Net;

namespace MadWizard.Desomnia.Network.SleepProxy.Middleware
{
    public sealed class LocalSleepProxyService(ushort? port) : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.RegistrationPipelineStart;

        public void Execute(ResolveRequestContext ctx, Action<ResolveRequestContext> next)
        {
            var socket      = ctx.Resolve<UDPSocketService>();
            var registry    = ctx.Resolve<SleepProxyExtensionRegistry>();

            var reservation = socket.Reserve(port, port is not null);

            try
            {
                ctx.AddTypedParameter(reservation.Port);
                ctx.AddTypedParameter(CreateProperties(registry.Capabilities));

                next(ctx);

                if (ctx.Instance is LocalDesomniaSleepProxyService service)
                {
                    ctx.UseTrafficType(new UDPTrafficType(((IPService)service).Port));
                }

                ctx.ActivationScope.Disposer.AddInstanceForDisposal(reservation);
            }
            catch
            {
                reservation.Dispose();
                throw;
            }
        }

        private static IReadOnlyDictionary<string, string> CreateProperties(SleepProxyCapabilities capabilities)
        {
            var properties  = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["impl"]    = ProductInfo.Name,
                ["ver"]     = ProductInfo.Version
            };

            foreach (var (key, value) in capabilities.ToProperties())
            {
                properties[key] = value;
            }

            return new ReadOnlyDictionary<string, string>(properties);
        }
    }
}
