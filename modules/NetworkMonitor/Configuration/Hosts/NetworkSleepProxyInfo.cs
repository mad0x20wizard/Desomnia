using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using Microsoft.Extensions.Configuration;

namespace MadWizard.Desomnia.Network.Configuration.Hosts
{
    public class NetworkSleepProxyInfo : NetworkHostInfo
    {
        private ushort Port { get; set; } = 5353;

        private SleepProxyMetrics Metrics { get; set; } = SleepProxyMetrics.Best;

        [ConfigurationKeyName("ext")]
        private SleepProxyCapabilities? Capabilities { get; set; }

        public override IEnumerable<ServiceInfo> Services
        {
            get
            {
                yield return new SleepProxyServiceInfo(Port) { Name = "SleepProxy", Metrics = Metrics, Capabilities = Capabilities };
            }
        }
    }
}
