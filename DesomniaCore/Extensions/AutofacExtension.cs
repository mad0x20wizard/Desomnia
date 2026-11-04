using Autofac.Core;
using Autofac.Core.Activators.Reflection;
using Autofac.Core.Registration;
using Autofac.Core.Resolving.Pipeline;

namespace Autofac
{
    public static class AutofacExtension
    {
        /// <summary>Attaches shared middleware to reflection-based registrations of <typeparamref name="T"/> and its derived types.</summary>
        public static void RegisterMiddleware<T>(this ContainerBuilder builder, IResolveMiddleware middleware,
            MiddlewareInsertionMode insertionMode = MiddlewareInsertionMode.EndOfPhase)
        {
            // Module hooks cover existing registrations as well as future ones.
            builder.RegisterModule(new MiddlewareModule<T>(middleware, insertionMode));
        }

        public static bool HasParameterOfType<T>(this ResolveRequestContext context)
        {
            return FirstParameterOfType<T>(context) != null;
        }

        public static T? FirstParameterOfType<T>(this ResolveRequestContext context)
        {
            return (T?)context.Parameters.OfType<TypedParameter>().FirstOrDefault(p => p.Type.IsAssignableTo<T>())?.Value;
        }

        public static void AddParameter<T>(this PreparingEventArgs args, T value)
        {
            args.Parameters = [.. args.Parameters, new TypedParameter(typeof(T), value)];
        }

        public static void AddParameter(this ResolveRequestContext context, Parameter parameter)
        {
            context.ChangeParameters([.. context.Parameters, parameter]);
        }

        public static void AddTypedParameter<T>(this ResolveRequestContext context, T value)
        {
            context.AddParameter(new TypedParameter(typeof(T), value));
        }

        public static void ChangeParameterByType<T>(this ResolveRequestContext context, T value)
        {
            if (context.Parameters.OfType<TypedParameter>().FirstOrDefault(p => p.Type == typeof(T)) is TypedParameter param)
            {
                context.ChangeParameters([.. context.Parameters.Except([param]), new TypedParameter(typeof(T), value)]);
            }
        }

        public static bool IsLimitedTo<T>(this IComponentRegistration registration)
        {
            return registration.Activator is ReflectionActivator activator && activator.LimitType.IsAssignableTo<T>();
        }

        private sealed class MiddlewareModule<T>(IResolveMiddleware middleware, MiddlewareInsertionMode insertionMode) : Module
        {
            protected override void AttachToComponentRegistration(IComponentRegistryBuilder registry, IComponentRegistration registration)
            {
                if (registration.IsLimitedTo<T>())
                    registration.PipelineBuilding += (_, pipeline) =>
                        pipeline.Use(middleware, insertionMode);
            }
        }
    }
}
