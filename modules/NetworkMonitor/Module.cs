using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Configuration.Xml;
using MadWizard.Desomnia.Environments;
using MadWizard.Desomnia.Network.Address;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Interfaces;
using MadWizard.Desomnia.Network.Configuration.Knocking;
using MadWizard.Desomnia.Network.Configuration.Migration;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Context.Bridges;
using MadWizard.Desomnia.Network.Datagram;
using MadWizard.Desomnia.Network.Demand;
using MadWizard.Desomnia.Network.Demand.Detector;
using MadWizard.Desomnia.Network.Device.Filter;
using MadWizard.Desomnia.Network.Environments;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Handoff;
using MadWizard.Desomnia.Network.Interface;
using MadWizard.Desomnia.Network.Knocking;
using MadWizard.Desomnia.Network.Knocking.Methods;
using MadWizard.Desomnia.Network.Logging;
using MadWizard.Desomnia.Network.Manager;
using MadWizard.Desomnia.Network.Manager.Guard;
using MadWizard.Desomnia.Network.Middleware;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Reachability;
using Microsoft.Extensions.Configuration;
using NLog;
using NLog.Config;
using System.ComponentModel;
using System.Xml.Linq;

namespace MadWizard.Desomnia.Network
{
    public class Module : ConfigurableModule<ModuleConfig<NetworkMonitorConfig>>, IXConfigurationMigration
    {
        #region Versioning
        protected override uint MinVersion => 4;

        void IXConfigurationMigration.Run(XDocument configuration, uint version)
        {
            switch (version)
            {
                case 2: V2.Run(configuration); break;
                case 3: V3.Run(configuration); break;
                case 4: V4.Run(configuration); break;
            }
        }
        #endregion

        protected override void ConfigureLogging(ISetupExtensionsBuilder builder)
        {
            builder.RegisterLayoutRenderer<NetworkHostLayoutRenderer>();
            builder.RegisterLayoutRenderer<NetworkLayoutRenderer>(); 
            builder.RegisterLayoutRenderer<NetworkRealmLayoutRenderer>();
        }

        protected override void LoadOnce(ContainerBuilder builder, IConfiguration configuration)
        {
            // The platform-neutral interface matcher, registered as a fallback: the platform hosts
            // load BEFORE this module (see the RegisterModule order in their Program), so a host
            // that brings its own matcher has already claimed the default, and
            // PreserveExistingDefaults leaves it that claim. Persistent, because the environment
            // conditions below consume it before any application container exists; the application
            // resolves it through the bridge, a fresh instance per request.
            builder.RegisterType<InterfaceMatcher>()
                .PreserveExistingDefaults()
                .InstancePerDependency()
                .AsSelf();

            // the environment conditions of this module, keyed by their attribute; a platform
            // host may take these over the same way (its LoadOnce ran first), and the injected
            // matcher is the default one - i.e. the platform's, where one exists
            builder.RegisterType<NetworkCondition>()
                .Named<IEnvironmentCondition>("network")
                .PreserveExistingDefaults();
            builder.RegisterType<InterfaceCondition>()
                .Named<IEnvironmentCondition>("interface")
                .PreserveExistingDefaults();
            builder.RegisterType<SSIDCondition>()
                .Named<IEnvironmentCondition>("ssid")
                .PreserveExistingDefaults();
        }

        protected override void Load(ContainerBuilder builder, ModuleConfig<NetworkMonitorConfig> config)
        {
            builder.RegisterType<NetworkInterfaceMonitor>()
                .OnlyIf(reg => reg.IsRegistered(new TypedService(typeof(INetworkInterfaceManager))))
                .WithParameter(new TypedParameter(typeof(IEnumerable<NetworkInterfaceWatchInfo>), config.NetworkInterface))
                .SingleInstance()
                .AsSelf();

            builder.RegisterType<NetworkConfigSelector>()
                .WithParameter(new TypedParameter(typeof(IEnumerable<NetworkMonitorConfig>), config.NetworkMonitor))
                .SingleInstance()
                .AsSelf();

            builder.RegisterType<DynamicNetworkObserver>()
                .OnlyIf(reg => reg.IsRegistered(new TypedService(typeof(NetworkInterfaceMonitor))))
                .AsImplementedInterfaces()
                .SingleInstance()
                .AsSelf();

            builder.RegisterType<InterfaceConfigurator>()
                .As<INetworkService>().WithPriority(-1)
                .InstancePerNetwork();

            builder.RegisterType<NetworkContext>()
                .InstancePerOwned<NetworkContext>()
                .AsSelf();

            builder.RegisterType<NetworkJanitor>()
                .InstancePerNetwork()
                .AsSelf();
            builder.RegisterType<NetworkSegment>()
                .InstancePerNetwork()
                .AsSelf();

            RegisterVirtualMachineSupport(builder);

            RegisterAuxiliaryServices(builder);

            // THE pipeline
            RegisterCapturePipeline(builder);
            RegisterFilterPipeline(builder);
            RegisterDemandPipeline(builder);

            // Core Network Context Extensions //

            RegisterDynamicRangeSupport(builder);
            RegisterHTTPServiceSupport(builder);

            RegisterBridges(builder);
        }

        private static void RegisterVirtualMachineSupport(ContainerBuilder builder)
        {
            builder.RegisterComposite<CompositeVirtualMachineManager, IVirtualMachineManager>();
        }

        private static void RegisterAuxiliaryServices(ContainerBuilder builder)
        {
            // Share UDP port reservations between network scopes. The socket closes when
            // its last reservation is released; DNS traffic is processed through capture.
            builder.RegisterType<UDPSocketService>()
                .SingleInstance()
                .AsSelf();

            // Safeguard around the platform neighbour cache: track installed mappings, suppress
            // deletes of entries already removed, and purge any leftovers when the network
            // scope is disposed.
            builder.RegisterDecorator<GuardedLocalAddressMapping, ILocalAddressMapping>();

            builder.RegisterType<AddressMappingService>()
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();
            builder.RegisterType<ReachabilityService>()
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();
            builder.RegisterType<ReachabilityCache>()
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();
            builder.RegisterType<HandoffService>()
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();
        }

        #region THE pipeline
        private static void RegisterCapturePipeline(ContainerBuilder builder)
        {
            builder.RegisterType<CapturePipeline>().AsSelf().InstancePerNetwork();

            // add IP fragmentation support
            builder.RegisterType<IPv4Reassembly>().As<IFragmentReassembly>().InstancePerNetwork();
            builder.RegisterType<IPv6Reassembly>().As<IFragmentReassembly>().InstancePerNetwork();
        }
        private static void RegisterFilterPipeline(ContainerBuilder builder)
        {
            // low-level BPF predicates 
            builder.RegisterType<TrafficFilterRequest>()
                .InstancePerDependency()
                .AsSelf();

            // low-level PCAP Filter
            builder.RegisterType<LocalPacketFilter>()
                .As<IDevicePacketFilter>()
                .InstancePerNetwork();

            // Stateless factory; child service scopes can replace the default registration.
            // Context snapshots themselves must be recreated for every evaluation.
            builder.RegisterType<DefaultFilterContextParser>()
                .As<IFilterContextParser>()
                .SingleInstance();

            builder.RegisterComposite<CompositeFilter, IFilter>();

            builder.RegisterType<RouterFilter>()
                .As<IFilter>()
                .InstancePerNetwork();
            builder.RegisterType<RuleFilter>()
                .As<IFilter>()
                .InstancePerMatchingLifetimeScope(
                    MatchingScopeLifetimeTags.NetworkHostLifetimeScopeTag,
                    MatchingScopeLifetimeTags.NetworkServiceLifetimeScopeTag);
        }
        private static void RegisterDemandPipeline(ContainerBuilder builder)
        {
            builder.RegisterType<DemandService>()
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();

            // Demand Triggers //

            builder.RegisterType<DemandByIP>()
                .AsImplementedInterfaces()
                .InstancePerNetwork();
            builder.RegisterType<DemandByARP>()
                .AsImplementedInterfaces()
                .InstancePerNetwork();
            builder.RegisterType<DemandByNDP>()
                .AsImplementedInterfaces()
                .InstancePerNetwork();
            builder.RegisterType<DemandByWOL>()
                .AsImplementedInterfaces()
                .InstancePerNetwork();

            builder.RegisterType<DemandRequestCoordinator>()
                .InstancePerNetworkHost()
                .AsSelf();

            builder.RegisterType<DemandRequest>()
                .InstancePerRequest()
                .AsSelf();
        }
        #endregion

        private static void RegisterDynamicRangeSupport(ContainerBuilder builder)
        {
            builder.RegisterType<KnockService>()
                .AsImplementedInterfaces()
                .InstancePerNetwork()
                .AsSelf();

            // Basic Authorization
            builder.RegisterType<PlainTextKnockMethod>()
                .Named<IKnockDetector>("plain")
                .Named<IKnockMethod>("plain")
                .AsImplementedInterfaces()
                .SingleInstance();

            builder.RegisterNetworkRangeType<DynamicRangeContext, DynamicHostRangeInfo>();
        }

        private static void RegisterHTTPServiceSupport(ContainerBuilder builder)
        {
            builder.RegisterNetworkServiceType<HTTPServiceContext, WatchedHTTPServiceInfo>();
        }

        private static void RegisterBridges(ContainerBuilder builder)
        {
            // Make NetworkMonitors dynamically available. NOTE: the IInspectable
            // bridge is gone — inspection membership is handed over explicitly by
            // the NetworkInspectionBridge at MonitoringStarted/Stopped (§7.2); the
            // monitor-enumeration bridge remains for FRITZBoxOperator.
            builder.RegisterServiceMiddleware<IEnumerable<NetworkMonitor>>(new DynamicNetworkMonitors<NetworkMonitor>());

            builder.RegisterType<SystemMonitorBridge>()
                .OnlyIf(reg => reg.IsRegistered(new TypedService(typeof(INetworkInterfaceManager)))) // it injects the observer, gated the same way
                .As<IStartable>()
                .SingleInstance();
        }
    }

    public abstract class PluginModule : Autofac.Module
    {
        public class Metadata
        {
            /// <summary>
            /// The <see cref="Configuration.NetworkMonitorConfig.Ordinal"/> of the one network
            /// this module belongs to — null for a module that applies to every network. The
            /// ordinal (not the name) is the correlation identity: the plugin binds its own
            /// view of the same configuration, and a network may not be named at all.
            /// </summary>
            [DefaultValue(null)]
            public int? Network { get; set; }
        }
    }
}
