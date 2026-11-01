using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Firewall.Manager;
using MadWizard.Desomnia.Firewall.Configuration;
using MadWizard.Desomnia.Network;

namespace MadWizard.Desomnia.Firewall
{
    public class Module : ConfigurableModule<ModuleConfig>
    {
        protected override void Load(ContainerBuilder builder, ModuleConfig config)
        {
            if (config.FirewallMonitor is not { Enabled: true })
                return;

            builder.RegisterType<FirewallMonitor>()
                .OnlyIf(reg => reg.IsRegistered(new TypedService(typeof(IFirewallManager))))
                .As<INetworkService>()
                .InstancePerNetwork()
                .AsSelf();
        }
    }
}
