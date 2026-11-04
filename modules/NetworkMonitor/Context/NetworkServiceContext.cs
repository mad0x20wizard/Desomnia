using Autofac;
using Autofac.Builder;
using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Neighborhood.Options;
using MadWizard.Desomnia.Network.Watch;

namespace MadWizard.Desomnia.Network.Context
{
    public class NetworkServiceContext : FilterContext
    {
        public NetworkService       Service     => field ??= Scope.Resolve<NetworkService>();
        public NetworkServiceWatch  Watch       => field ??= Scope.Resolve<NetworkServiceWatch>();

        public ServiceOptions Options { get; init; }

        protected NetworkServiceContext(ILifetimeScope parent, ServiceOptions options = default) : base(parent) { Options = options; }

        public NetworkServiceContext(ILifetimeScope parent, WatchedServiceInfo info, ServiceOptions options = default) : this(parent, options)
        {
            Scope = parent.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkServiceLifetimeScopeTag, builder =>
            {
                RegisterService<NetworkService>(builder, info);

                RegisterServiceWatch(builder, info);

                bool needsPayload = RegisterFilters(builder, info);

                RegisterServiceTrafficFilter(builder, [info], needsPayload);
            });
        }

        protected virtual void RegisterService<T>(ContainerBuilder builder, WatchedServiceInfo info) where T : NetworkService
        {
            builder.RegisterType<T>().As<NetworkService>()
                .OnPreparing(args => args.Parameters = [TypedParameter.From<ServiceInfo>(info)])
                .SingleInstance()
                .AsSelf();
        }

        protected virtual void RegisterServiceWatch(ContainerBuilder builder, WatchedServiceInfo info) =>
            RegisterServiceWatch<NetworkServiceWatch>(builder, info);

        protected IRegistrationBuilder<T, ConcreteReflectionActivatorData, SingleRegistrationStyle> RegisterServiceWatch<T>(
            ContainerBuilder builder, WatchedServiceInfo info) where T : NetworkServiceWatch
        {
            var watch = builder.RegisterType<T>().As<NetworkServiceWatch>()
                .WithProperty(TypedParameter.From(info.MakeAdvertiseOptions()))
                .WithProperty(TypedParameter.From(info.MakeKnockOptions()))
                .WithProperty(TypedParameter.From(info.MinTraffic))
                .SingleInstance()
                .AsSelf();

            watch.OnActivated(args =>
            {
                args.Instance.ShouldHandoffToSleepProxy = info.Handoff;

                ((IEventSystem)args.Instance)[nameof(NetworkServiceWatch.Usage)].AddAction(info.OnUsage);
                ((IEventSystem)args.Instance)[nameof(NetworkServiceWatch.Demand)].AddAction(info.OnDemand);
                ((IEventSystem)args.Instance)[nameof(NetworkServiceWatch.Idle)].AddAction(info.OnIdle);
            });

            return watch;
        }

        protected virtual bool RegisterFilters(ContainerBuilder builder, WatchedServiceInfo info)
        {
            var rules = info.ToArray();

            if (rules.Any(rule => rule is ServiceFilterRuleInfo or PingFilterRuleInfo))
                throw new ArgumentException("A selected service cannot declare transport or ping predicates.", nameof(info));

            return RegisterFilterRules(builder, rules);
        }
    }
}
