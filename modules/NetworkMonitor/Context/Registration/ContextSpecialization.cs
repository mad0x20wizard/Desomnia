using Autofac;
using Autofac.Core.Resolving.Pipeline;

namespace MadWizard.Desomnia.Network.Context
{
    internal sealed class ContextSpecialization<TContext, TInfo> : IResolveMiddleware
        where TContext : class
        where TInfo : class
    {
        public PipelinePhase Phase => PipelinePhase.Activation;

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            try
            {
                // The parameter is commonly declared as the base info type. Match its value's
                // exact type so overlapping configuration hierarchies do not depend on registration order.
                var info = context.Parameters.OfType<TypedParameter>()
                    .Select(parameter => parameter.Value).OfType<TInfo>()
                    .First(info => info.GetType() == typeof(TInfo));

                context.Instance = context.Resolve<TContext>([.. context.Parameters, TypedParameter.From(info)]);
            }
            catch (InvalidOperationException)
            {
                next(context);
            }
        }
    }
}
