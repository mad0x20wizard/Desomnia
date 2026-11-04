using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using System.Net;

namespace MadWizard.Desomnia.Network.SleepProxy
{
    public class SleepProxyService(ushort port, string name = "SleepProxy") : NetworkService(name, new IPService(IPProtocol.UDP, port))
    {
        public override string ServiceName => "sleep-proxy";

        public required SleepProxyMetrics Metrics { get; set; }

        public SleepProxyCapabilities Capabilities
        {
            get => field ?? SleepProxyCapabilities.Parse(Properties); init; // use static Capabilities, otherwise derive from Properties
        }
    }
}
