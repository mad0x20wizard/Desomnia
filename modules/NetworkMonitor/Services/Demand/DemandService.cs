using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration.Options;
using MadWizard.Desomnia.Network.Device;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Watch;
using Microsoft.Extensions.Logging;
using PacketDotNet;

namespace MadWizard.Desomnia.Network.Demand
{
    internal class DemandService : INetworkService
    {
        public required ILogger<DemandService> Logger { private get; init; }

        public required NetworkDevice   Device  { private get; init; }
        public required NetworkMonitor  Monitor { private get; init; }
        public required NetworkSegment  Network { private get; init; }

        public required IEnumerable<IDemandDetector> Detectors { private get; init; }

        private bool IsWatchedBy<T>(INetworkCapture packet) where T : NetworkHostWatch
        {
            if ((Network[packet.TargetAddress] ?? Network[packet.TargetPhysicalAddress]) is NetworkHost host)
            {
                return Monitor[host] is T;
            }

            return false;
        }

        private bool ShouldProcess(INetworkCapture packet)
        {
            switch (Monitor.Options.Mode)
            {
                default:
                case WatchMode.Normal:
                    return Device.HasSentPacket(packet.SourcePhysicalAddress) || IsWatchedBy<LocalHostWatch>(packet);

                case WatchMode.Promiscuous:
                    return true;
            }
        }

        void INetworkService.ProcessCapture(INetworkCapture capture)
        {
            if (ShouldProcess(capture))
            {
                ProcessInboundTraffic(capture);

                ProcessOutboundTraffic(capture);
            }
        }

        private void ProcessInboundTraffic(INetworkCapture capture)
        {
            foreach (var detector in Detectors)
            {
                if (detector.Examine(capture) is NetworkHost host)
                {
                    if (Monitor[host] is NetworkHostWatch watch)
                    {
                        watch.Coordinator.Process(capture, FlowDirection.Inbound); break;
                    }
                }
            }
        }

        /**
         * Attributes the packet to the watch of its SOURCE host — outbound accounting
         * for the local host and any other host whose traffic passes our capture point
         * (bridged VMs). A counting-only lane: demand evaluation stays strictly
         * destination-keyed, so wake/verify/forward logic never sees a packet from
         * the watched host's own side.
         */
        private void ProcessOutboundTraffic(INetworkCapture capture)
        {
            if (capture.HasPacket<IPPacket>())
            {
                if (Network[capture.SourceAddress] is NetworkHost host)
                {
                    if (Monitor[host] is LocalHostWatch watch)
                    {
                        watch.Coordinator.Process(capture, FlowDirection.Outbound);
                    }
                }
            }
        }
    }
}
