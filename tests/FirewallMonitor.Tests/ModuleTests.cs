using MadWizard.Desomnia.Network.Capture;
using Autofac;
using MadWizard.Desomnia.Firewall.Configuration;
using MadWizard.Desomnia.Firewall.Manager;
using MadWizard.Desomnia.Network;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Configuration.Binding;
using MadWizard.Desomnia.Configuration.Model;
using MadWizard.Desomnia.Configuration.Xml;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MadWizard.Desomnia.Firewall.Tests
{
    public class ModuleTests
    {
        [Theory]
        [InlineData("<FirewallMonitor />", true)]
        [InlineData("<FirewallMonitor enabled=\"false\" />", false)]
        [InlineData("<NetworkMonitor><FirewallMonitor /></NetworkMonitor>", null)]
        [InlineData("", null)]
        public void OnlyTheRootConfigurationNodeEnablesTheFirewall(string contents, bool? expected)
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, $"<SystemMonitor>{contents}</SystemMonitor>");
                using var config = (ConfigurationRoot)new ConfigurationBuilder().Add(new ExtendedXmlConfigurationSource(path)
                {
                    Collections = CollectionElements.Derive([typeof(ModuleConfig)])
                }).Build();
                Assert.Equal(expected, StrictConfigurationBinder.Get<ModuleConfig>(config)?.FirewallMonitor?.Enabled);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void NoBackendLeavesNetworkServicesUnchanged()
        {
            var builder = new ContainerBuilder();
            new TestModule().Register(builder, true);
            using var container = builder.Build();
            using var network = container.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkLifetimeScopeTag);

            Assert.False(network.IsRegistered<FirewallMonitor>());
            Assert.Empty(network.Resolve<IEnumerable<INetworkService>>());
        }

        [Fact]
        public void ConfiguredBackendEnablesOneMonitorPerNetwork()
        {
            using var monitor = new NetworkMonitor
            {
                Name = "test", Options = default, Device = null!, Network = null!, Janitor = null!, Pipeline = null!,
                Logger = NullLogger<NetworkMonitor>.Instance
            };
            var builder = new ContainerBuilder();
            builder.RegisterInstance(new TestFirewall()).As<IFirewallManager>();
            builder.RegisterInstance(monitor).ExternallyOwned();
            builder.RegisterInstance(NullLogger<FirewallMonitor>.Instance).As<ILogger<FirewallMonitor>>();
            // Application hosts load the core module after platform plugins supply their backend.
            new TestModule().Register(builder, true);
            using var container = builder.Build();
            using var first = container.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkLifetimeScopeTag);
            using var second = container.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkLifetimeScopeTag);

            var firewall = first.Resolve<FirewallMonitor>();
            Assert.Same(firewall, Assert.Single(first.Resolve<IEnumerable<INetworkService>>()));
            Assert.NotSame(firewall, second.Resolve<FirewallMonitor>());
        }


        private sealed class TestModule : Module
        {
            public void Register(ContainerBuilder builder, bool? enabled) => Load(builder, new ModuleConfig
            {
                FirewallMonitor = enabled is bool value ? new FirewallMonitorConfig { Enabled = value } : null
            });
        }

        [Theory]
        [InlineData(null)]
        [InlineData(false)]
        public void AbsentOrDisabledConfigurationDoesNotEnableTheBackend(bool? enabled)
        {
            var builder = new ContainerBuilder();
            builder.RegisterInstance(new TestFirewall()).As<IFirewallManager>();
            new TestModule().Register(builder, enabled);
            using var container = builder.Build();
            using var network = container.BeginLifetimeScope(MatchingScopeLifetimeTags.NetworkLifetimeScopeTag);
            Assert.False(network.IsRegistered<FirewallMonitor>());
            Assert.Empty(network.Resolve<IEnumerable<INetworkService>>());
        }

        private sealed class TestFirewall : IFirewallManager
        {
            public IDisposable Install(NetworkHost host, IReadOnlyCollection<FirewallRule> rules) =>
                throw new InvalidOperationException("Container activation must not install firewall rules.");
        }
    }
}
