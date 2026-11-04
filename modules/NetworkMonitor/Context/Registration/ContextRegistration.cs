using Autofac;
using Autofac.Builder;
using Autofac.Core;
using Autofac.Core.Activators.Reflection;
using Autofac.Core.Registration;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Services;

namespace MadWizard.Desomnia.Network.Context
{
    public static class ContextRegistration
    {
        private sealed record BaseRegistration(IComponentRegistryBuilder Owner, IComponentRegistration Registration);

        private static string BaseRegistrationKey<TContext>() => $"Desomnia.BaseContext:{typeof(TContext).AssemblyQualifiedName}";

        private static IRegistrationBuilder<TContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
            Register<TContext>(ContainerBuilder builder) where TContext : Context =>
                builder.RegisterType<TContext>().AsSelf().InstancePerDependency().ExternallyOwned();

        private static IRegistrationBuilder<TContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
            RegisterBase<TContext, TInfo>(ContainerBuilder builder)
            where TContext : Context
            where TInfo : class
        {
            return Register<TContext>(builder)
                .OnRegistered(args => args.ComponentRegistryBuilder.Properties[BaseRegistrationKey<TContext>()] =
                    new BaseRegistration(args.ComponentRegistryBuilder, args.ComponentRegistration))
                .ConfigurePipeline(pipeline =>
                {
                    pipeline.Use(PipelinePhase.Activation, (context, next) =>
                    {
                        // Specializations run at the start of this phase. Reaching this point means
                        // the ordinary context is about to be constructed.
                        var info = context.FirstParameterOfType<TInfo>();

                        if (info != null && info.GetType() != typeof(TInfo))
                            throw new NotSupportedException($"No {typeof(TContext).Name} is registered for '{info.GetType().FullName}'.");

                        next(context);
                    });
                });
        }

        private static IRegistrationBuilder<TContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
            RegisterSpecialization<TBaseContext, TContext, TInfo>(ContainerBuilder builder)
            where TBaseContext : Context
            where TContext : TBaseContext
            where TInfo : class
        {
            if (typeof(TContext) == typeof(TBaseContext))
                throw new ArgumentException("A specialized context must derive from the base context.");

            // Properties are shared by module builders and inherited by child scopes. Store each
            // mapping separately so a child cannot change its parent's registration bookkeeping.
            var key = $"Desomnia.ContextType:{typeof(TBaseContext).AssemblyQualifiedName}:{typeof(TInfo).AssemblyQualifiedName}";

            if (builder.Properties.TryGetValue(key, out var existing))
                throw new InvalidOperationException($"A {typeof(TBaseContext).Name} is already registered for '{typeof(TInfo).FullName}': '{existing}'.");

            builder.Properties[key] = typeof(TContext);

            var middleware = new ContextSpecialization<TContext, TInfo>();

            void Attach(IComponentRegistration registration)
            {
                // Do not attach to derived contexts: resolving the specialization must not
                // enter this selection pipeline again. Imported registrations belong to their parent.
                if (registration.Target == registration &&
                    registration.Activator is ReflectionActivator activator && activator.LimitType == typeof(TBaseContext) &&
                    registration.Metadata.TryAdd(key, typeof(TContext)))
                    registration.PipelineBuilding += (_, pipeline) =>
                        pipeline.Use(middleware, MiddlewareInsertionMode.StartOfPhase);
            }

            builder.ComponentRegistryBuilder.Registered += (_, args) => Attach(args.ComponentRegistration);

            // A module may load after the base registration's callback has already run.
            builder.RegisterCallback(registry =>
            {
                if (registry.Properties.TryGetValue(BaseRegistrationKey<TBaseContext>(), out var value) &&
                    value is BaseRegistration registered && registered.Owner == registry)
                    Attach(registered.Registration);
            });

            return Register<TContext>(builder);
        }

        extension(ContainerBuilder builder)
        {
            #region NetworkHostRange
            /// <summary>Registers the ordinary range context and rejects unsupported configuration subtypes.</summary>
            public IRegistrationBuilder<NetworkRangeContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
                RegisterNetworkRangeType() =>
                    RegisterBase<NetworkRangeContext, NetworkHostRangeInfo>(builder);

            /// <summary>Associates an exact configuration type with its range context.</summary>
            public IRegistrationBuilder<TContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
                RegisterNetworkRangeType<TContext, TInfo>()
                where TContext : NetworkRangeContext
                where TInfo : NetworkHostRangeInfo =>
                    RegisterSpecialization<NetworkRangeContext, TContext, TInfo>(builder);
            #endregion

            #region NetworkServiceContext
            /// <summary>Registers the ordinary service context and rejects unsupported configuration subtypes.</summary>
            public IRegistrationBuilder<NetworkServiceContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
                RegisterNetworkServiceType() =>
                    RegisterBase<NetworkServiceContext, WatchedServiceInfo>(builder);

            /// <summary>Associates an exact configuration type with its service context.</summary>
            public IRegistrationBuilder<TContext, ConcreteReflectionActivatorData, SingleRegistrationStyle>
                RegisterNetworkServiceType<TContext, TInfo>()
                where TContext : NetworkServiceContext
                where TInfo : WatchedServiceInfo =>
                    RegisterSpecialization<NetworkServiceContext, TContext, TInfo>(builder);
            #endregion
        }
    }
}
