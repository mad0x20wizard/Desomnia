using MadWizard.Desomnia.Network.SleepProxy;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using Microsoft.Extensions.Configuration;
using System.Net;

namespace MadWizard.Desomnia.Network.Configuration.Services
{
    internal class SleepProxyServiceInfo : ServiceInfo
    {
        public SleepProxyServiceInfo(ushort port = 5353)
        {
            Name = "SleepProxy";
            ServiceName = "sleep-proxy";
            Protocol = IPProtocol.UDP;
            Port = port;
        }

        internal SleepProxyMetrics Metrics { get; set; } = SleepProxyMetrics.Best;

        [ConfigurationKeyName("ext")]
        internal SleepProxyCapabilities? Capabilities { get; set; }
    }
}
