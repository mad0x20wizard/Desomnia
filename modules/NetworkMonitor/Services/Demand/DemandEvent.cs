using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Neighborhood;
using System.Net;

namespace MadWizard.Desomnia.Network.Demand
{
    public class DemandEvent : Event, IIEnumerable<INetworkCapture>
    {
        private readonly INetworkCapture[] _packets;

        public NetworkHost      Host            { get; private init; } = null!;
        public NetworkService?  Service         { get; private init; }

        public IPEndPoint?      SourceEndPoint  { get; private init; }
        public IPEndPoint?      TargetEndPoint  { get; private init; }

        public bool             CanBeForwarded  { get; set; } = true;

        private DemandEvent(params INetworkCapture[] packets) : base("Demand")
        {
            foreach (var packet in (_packets = packets))
            {
                SourceEndPoint = packet.SourceEndPoint;
                TargetEndPoint = packet.TargetEndPoint;
            }
        }

        public DemandEvent(NetworkHost host, params INetworkCapture[] packets) : this(packets)
        {
            Host    = host;

            Service = TargetEndPoint is IPServiceEndPoint ip ? Host[ip] : null;
        }

        public DemandEvent(DemandRequest request) : this([.. request])
        {
            Host    = request.Host;
            Service = request.Service;
        }

        public IEnumerator<INetworkCapture> GetEnumerator()
        {
            foreach (var capture in _packets)
            {
                yield return capture;
            }
        }
    }
}
