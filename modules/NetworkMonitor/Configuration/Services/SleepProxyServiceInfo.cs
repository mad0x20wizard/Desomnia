using MadWizard.Desomnia.Network.SleepProxy;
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

        internal uint FeatureLevel { get; set; }

        public override SleepProxyService Service
        {
            get
            {
                if (FeatureLevel > 0)
                {
                    return new DesomniaSleepProxyService(Port, FeatureLevel)
                    {
                        Name = Name,
                        Metrics = Metrics,
                        Properties = Properties,
                    };
                }

                return new SleepProxyService(Port)
                {
                    Name = Name,
                    Metrics = Metrics,
                    Properties = Properties
                };
            }
        }
    }
}
