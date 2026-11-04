using Autofac;
using Autofac.Core.Resolving.Pipeline;
using Autofac.Features.Metadata;
using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Options;
using MadWizard.Desomnia.Network.Context.Parameters;
using MadWizard.Desomnia.Network.Device;
using MadWizard.Desomnia.Network.Device.Filter;
using MadWizard.Desomnia.Network.Discovery;
using MadWizard.Desomnia.Network.Discovery.BuiltIn;
using MadWizard.Desomnia.Network.Interface.Configuration;
using MadWizard.Desomnia.Network.Logging;
using MadWizard.Desomnia.Network.Manager;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Naming.Resolver;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Middleware;
using MadWizard.Desomnia.Network.SleepProxy.Middleware.Registration;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using MadWizard.Desomnia.Network.Trace;
using Microsoft.Extensions.Logging;
using Nito.Disposables;

namespace MadWizard.Desomnia.Network.Context
{
    public partial class NetworkContext : FilterContext, IIEnumerable<NetworkHostContext>
    {
        public required IVirtualMachineManager VMManager { private get; init; }

        public string Name { get; private init; }

        public NetworkMonitorConfig Config { get; init; }

        public IEnumerable<PluginModule> Plugins { get; private init; }

        public IEnumerable<NetworkRangeContext> Ranges => _rangeContexts;

        public NetworkDevice    Device      { get => field ??= Scope.Resolve<NetworkDevice>();  }
        public NetworkSegment   Network     { get => field ??= Scope.Resolve<NetworkSegment>(); }
        public NetworkMonitor   Monitor     { get => field ??= Scope.Resolve<NetworkMonitor>(); }

        public INetworkInterface Interface => Device.Interface;

        private int _protectionCount;
        private IDisposable? _suspension;

        internal bool IsProtected => _protectionCount > 0;
        internal bool IsSuspended => _suspension is not null;

        /// <summary>
        /// Preserves this context against observed interface changes. Acquire and release
        /// under the observer's lifecycle mutex; protection does not alter capture or services.
        /// </summary>
        internal IDisposable Protect()
        {
            _protectionCount++;
            return Disposable.Create(() => _protectionCount--);
        }

        internal async Task Suspend()
        {
            if (IsSuspended) return;
            _suspension = Protect();
            await Monitor.SuspendMonitoring();
        }

        /// <summary>Resumes a suspended context on its still-present interface.</summary>
        internal async Task Resume()
        {
            if (!IsSuspended) return;
            try { await Monitor.ResumeMonitoring(); }
            finally { EndSuspension(); }
        }

        /// <summary>
        /// Lifts the suspension WITHOUT restarting capture — for a context whose interface
        /// did not survive the sleep: the following configuration pass shuts it down, and
        /// resuming capture on the dead device first would only trip the restart-on-error loop.
        /// </summary>
        internal void EndSuspension()
        {
            _suspension?.Dispose();
            _suspension = null;
        }

        private readonly IList<NetworkHostContext> _hostContexts = [];
        private readonly IList<NetworkRangeContext> _rangeContexts = [];

        public NetworkContext(ILifetimeScope parent, NetworkMonitorConfig config, INetworkInterface @interface) : base(parent)
        {
            Config = config;

            Name = Config.Name ?? @interface.Name;

            Plugins = parent.Resolve<IEnumerable<Meta<PluginModule, PluginModule.Metadata>>>()
                .Where(x => x.Metadata.Network is not int ordinal || ordinal == config.Ordinal)
                .Select(x => x.Value);

            Scope = parent.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkLifetimeScopeTag, builder =>
            {
                builder.RegisterInstance(this); // dirty little hack, to make the Network available during the construction of the child scope

                RegisterContextAwareLogger(parent, builder);

                builder.RegisterType<NetworkMonitor>()
                    .WithParameter(TypedParameter.From(Name))
                    .WithParameter(TypedParameter.From(config.MakeWatchOptions()))
                    .PropertiesAutowired(PropertyWiringOptions.AllowCircularDependencies)
                    .OnActivated(args =>
                    {
                        ((IEventSystem)args.Instance)[nameof(NetworkMonitor.Idle)].AddAction(config.OnIdle);
                        ((IEventSystem)args.Instance)[nameof(NetworkMonitor.Usage)].AddAction(config.OnUsage);
                        ((IEventSystem)args.Instance)[nameof(NetworkMonitor.Connected)].AddAction(config.OnConnect);
                        ((IEventSystem)args.Instance)[nameof(NetworkMonitor.Disconnected)].AddAction(config.OnDisconnect);
                    })
                    .SingleInstance()
                    .AsSelf();

                RegisterDevice(builder, @interface);
                RegisterDeviceConfigurators(builder, config);

                builder.Register(_ => config.MakeReassemblyOptions()).AsSelf().SingleInstance();

                if (config.MakeBPFOptions() is BPFOptions bpf)
                {
                    RegisterBerkeleyPacketFilter(builder, bpf);
                }

                RegisterContexts(builder, config);
                RegisterServices(builder);

                RegisterMulticastDNS(builder, config.AdvertiseUnicast);
                RegisterSleepProxy(builder, config);

                RegisterHostRangeDiscovery(builder, config);
                RegisterRouterDiscovery(builder, config);
                RegisterAddressDiscovery(builder, config);
                RegisterServiceDiscovery(builder);

                RegisterFilters(builder, config);
                RegisterTrafficFilters(builder, config);


                RegisterTraceService(builder, config);

                RegisterPlugins(builder);
            });
        }

        private static void RegisterDevice(ContainerBuilder builder, INetworkInterface @interface)
        {
            builder.RegisterType<NetworkDevice>()
                .OnPreparing(e => e.Parameters = [TypedParameter.From(@interface)])
                .ConfigurePipeline(p => p.Use(new DefaultDeviceSelector()))
                .SingleInstance()
                .AsSelf();

            builder.RegisterType<DroppedPacketReporter>().AutoActivate()
                .WithParameter(TypedParameter.From(TimeSpan.FromSeconds(5)))
                .SingleInstance()
                .AsSelf();
        }

        private static void RegisterDeviceConfigurators(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            if ((config.AllowOffload ?? config.DefaultProtocolOffload()) is OffloadProtocol offload)
            {
                builder.RegisterType<OffloadConfigurator>()
                    .WithParameter(TypedParameter.From(offload))
                    .As<Configurator>()
                    .SingleInstance();
            }

            if ((config.AllowWakeOnLAN ?? config.DefaultWakeOnLANMode()) is WakeOnLANMode wol)
            {
                builder.RegisterType<WakeOnLANConfigurator>()
                     .WithParameter(TypedParameter.From(wol))
                     .As<Configurator>()
                     .SingleInstance();
            }
        }

        private static void RegisterContexts(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            builder.RegisterType<NetworkHostContext>()
                .WithParameter(TypedParameter.From(config))
                .InstancePerDependency()
                .ExternallyOwned()
                .AsSelf();

            builder.RegisterType<NetworkRouterContext>()
                .WithParameter(TypedParameter.From(config))
                .InstancePerDependency()
                .ExternallyOwned()
                .AsSelf();

            builder.RegisterNetworkRangeType();
            builder.RegisterNetworkServiceType()
                .ConfigurePipeline(p => p.Use(new DefaultNetworkServiceOptions(config)));
        }

        internal static void RegisterServices(ContainerBuilder builder)
        {
            builder.RegisterMiddleware<NetworkService>(new DefaultNetworkService(), MiddlewareInsertionMode.EndOfPhase);

            builder.RegisterType<NetworkService>()
                .InstancePerDependency()
                .AsSelf();
        }

        private static void RegisterTraceService(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            if (config.Where(h => h.Trace) is var tracedHosts && tracedHosts.Any())
            {
                string[] hosts = [.. tracedHosts.Select(h => h.Name)];

                builder.RegisterType<TraceService>()
                    .WithParameter(TypedParameter.From(new TraceService.Options() { Hosts = hosts }))
                    .AsImplementedInterfaces()
                    .InstancePerNetwork();
            }
        }

        private static void RegisterBerkeleyPacketFilter(ContainerBuilder builder, BPFOptions options)
        {
            // maybe add TrafficRequest here too

            builder.RegisterType<BerkeleyPacketFilter>()
                .OnPreparing(e => e.Parameters = [.. e.Parameters, TypedParameter.From(options)])
                .ConfigurePipeline(p => p.Use(new DefaultBPFLimit()))
                .WithPriority(1)
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();
        }

        private void RegisterMulticastDNS(ContainerBuilder builder, bool unicast)
        {
            var mdns = builder.RegisterType<MulticastDNSService>()
                .AsImplementedInterfaces()
                .SingleInstance()
                .AsSelf();

            mdns.OnActivated(args =>
            {
                args.Instance.ForceUnicast = unicast;
            });

            builder.RegisterType<MulticastServiceBrowser>()
                .AsImplementedInterfaces() // IMulticastDNSListener
                .SingleInstance()
                .AsSelf();

            // Individual Resolvers
            builder.RegisterType<HostnameResolver>()
                .AsImplementedInterfaces()
                .SingleInstance();
            builder.RegisterType<ServiceResolver>()
                .AsImplementedInterfaces()
                .SingleInstance();

            RegisterTrafficFilter(builder, new UDPTrafficType(MulticastDNSService.MulticastPort));
        }

        internal static void RegisterSleepProxy(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            RegisterSleepProxyServices(builder);

            builder.RegisterType<SleepProxyExtensionRegistry>().SingleInstance();

            // Shared client/server registration
            builder.RegisterType<SleepProxyRegistration>()
                .ConfigurePipeline(p => p.Use(new DefaultSleepProxyRegistration()))
                .InstancePerDependency()
                .AsSelf();
            builder.RegisterType<SleepProxyRegistrationMessageBurst>()
                .ConfigurePipeline(p => p.Use(new MTUSleepProxyMessageSplitter()))
                .InstancePerDependency()
                .AsSelf();

            if (config.AutoDetect.HasFlag(AutoDiscoveryType.SleepProxy))
            {
                RegisterSleepProxyDetector(builder, config);
            }

            if (config.ShouldAdvertiseSleepProxy)
            {
                builder.RegisterType<LocalDesomniaSleepProxyService>()
                    .WithParameter(TypedParameter.From(config.SleepProxyMetrics))
                    .ConfigurePipeline(p => p.Use(new LocalSleepProxyService(config.SleepProxyPort)))
                    .SingleInstance()
                    .AsSelf();

                builder.RegisterType<SleepProxyResolver>()
                    .WithParameter(new LocalHostParameter())
                    .AsImplementedInterfaces()
                    .SingleInstance();

                builder.RegisterType<SleepProxyRegistrar>()
                    .WithParameter(TypedParameter.From(config.MakeSleepProxyOptions()))
                    .SingleInstance()
                    .AsSelf();

                builder.RegisterType<SleepProxyLease>()
                    .InstancePerDependency()
                    .AsSelf();
            }
        }

        private static void RegisterSleepProxyServices(ContainerBuilder builder)
        {
            builder.RegisterType<SleepProxyService>()
                .PropertiesAutowired()
                .InstancePerDependency()
                .AsSelf();
            builder.RegisterType<DesomniaSleepProxyService>()
                .PropertiesAutowired()
                .InstancePerDependency()
                .AsSelf();

            builder.RegisterMiddleware<NetworkService>(new RemoteSleepProxyService(), MiddlewareInsertionMode.EndOfPhase);
        }

        private static void RegisterSleepProxyDetector(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            var reg = builder.RegisterType<SleepProxyDetector>()
                .WithParameter(TypedParameter.From(config.AutoTimeout))
                .SingleInstance()
                .AsSelf();

            if (config.SleepProxyDiscovery.HasFlag(SleepProxyDiscoveryType.Eager))
            {
                reg.As<IServiceDiscovery>();
            }

            else if (config.SleepProxyDiscovery.HasFlag(SleepProxyDiscoveryType.Lazy))
            {
                // SleepProxyDetector has to be called first, so that the HandoffService can find any proxy
                reg.As<INetworkService>().WithPriority(-1);

                if (config.SleepProxyDiscovery.HasFlag(SleepProxyDiscoveryType.Fast))
                {
                    reg.OnActivated(args => args.Instance.UseFirstSleepProxy = true);
                }
            }
        }

        private void RegisterPlugins(ContainerBuilder builder)
        {
            foreach (var plugin in Plugins)
            {
                builder.RegisterModule(plugin);
            }
        }

        private void RegisterContextAwareLogger(ILifetimeScope parent, ContainerBuilder builder)
        {
            //builder.RegisterGeneric(typeof(NetworkLogger<>))
            //   .InstancePerDependency()
            //   .AsSelf();

            builder.RegisterGeneric((context, typeArguments, parameters) =>
            {
                var t = typeArguments [0];

                var loggerServiceType = typeof(ILogger<>).MakeGenericType(t);
                var wrapperType = typeof(NetworkLogger<>).MakeGenericType(t);

                var rootLogger = parent.Resolve(loggerServiceType); // The actual ILogger implementation is root scoped and should resolve to that.

                object instance = Activator.CreateInstance(wrapperType, context, rootLogger)!;

                return instance;
            }).As(typeof(ILogger<>)).InstancePerLifetimeScope();

            //builder.RegisterGenericDecorator(typeof(LoggerContextDecorator<>), typeof(ILogger<>));
        }

        private void RegisterTrafficFilters(ContainerBuilder builder, NetworkMonitorConfig config)
        {
            HashSet<ITrafficType> shapes =
            [
                new ARPTrafficType(),
                new NDPTrafficType(),
                new WOLTrafficType()
            ];

            if (config.WatchUDPPort is ushort port)
            {
                shapes.Add(new UDPTrafficType(port));
            }

            RegisterTrafficFilter(builder, [.. shapes]);
        }

        public bool Matches(object token)
        {
            if (Device == token)
                return true;
            if (Interface == token)
                return true;
            if (Monitor == token)
                return true;

            return false;
        }

        IEnumerator<NetworkHostContext> IEnumerable<NetworkHostContext>.GetEnumerator() => _hostContexts.GetEnumerator();

        public override void Dispose()
        {
            foreach (var ctx in _hostContexts.ToArray())
                ctx.Dispose();
            foreach (var ctx in _rangeContexts.ToArray())
                ctx.Dispose();

            base.Dispose();
        }
    }
}
