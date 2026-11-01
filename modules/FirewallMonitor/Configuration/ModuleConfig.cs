namespace MadWizard.Desomnia.Firewall.Configuration
{
    public class ModuleConfig
    {
        public FirewallMonitorConfig? FirewallMonitor { get; set; }
    }

    public class FirewallMonitorConfig
    {
        public bool Enabled { get; set; } = true;
    }
}
