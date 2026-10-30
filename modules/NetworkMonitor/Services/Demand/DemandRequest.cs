using Autofac;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Neighborhood;
using PacketDotNet;
using System.Diagnostics;
using System.Net;

namespace MadWizard.Desomnia.Network.Demand
{
    public class DemandRequest : DemandRequestBuffer, IDisposable
    {
        public required ILifetimeScope Scope { private get; init; }

        public int Number { get; internal set; }

        public required NetworkHost Host { get; init; }

        public NetworkService? Service => TargetEndPoint is IPServiceEndPoint ip ? Host[ip] : null;

        public NetworkHost? SourceHost => Host.Network[SourceAddress];

        public IPEndPoint SourceEndPoint { get; private set; }
        public IPEndPoint TargetEndPoint { get; private set; }
        public IPAddress SourceAddress => SourceEndPoint.Address;
        public IPAddress TargetAddress => TargetEndPoint.Address;

        internal bool IsProvisional { get; private set; }
        internal uint? InitialSequence { get; private set; }

        private Stopwatch _stopwatch = Stopwatch.StartNew();

        public TimeSpan Duration => _stopwatch.Elapsed;

        internal DemandResult? Result { get; set; }

        public DemandRequest(INetworkCapture trigger)
        {
            SourceEndPoint = trigger.SourceEndPoint ?? throw new ArgumentException("Trigger packet does not contain a source IP address.");
            TargetEndPoint = trigger.TargetEndPoint ?? throw new ArgumentException("Trigger packet does not contain a target IP address.");
            IsProvisional = trigger.HasPacket<ArpPacket>() || trigger.HasPacket<NdpPacket>();
            InitialSequence = trigger.FindPacket<TcpPacket>() is { Synchronize: true } tcp ? tcp.SequenceNumber : null;

            EnqueuePacket(trigger);
        }

        internal bool Matches(INetworkCapture capture)
        {
            if (!SourceAddress.Equals(capture.SourceAddress) || !TargetAddress.Equals(capture.TargetAddress))
                return false;

            if (IsProvisional)
                return capture.FindPacket<TcpPacket>() is not { Synchronize: false };

            return SourceEndPoint.Equals(capture.SourceEndPoint) && TargetEndPoint.Equals(capture.TargetEndPoint);
        }

        public override bool EnqueuePacket(INetworkCapture capture)
        {
            if (base.EnqueuePacket(capture))
            {
                if (IsProvisional && !capture.HasPacket<ArpPacket>() && !capture.HasPacket<NdpPacket>())
                {
                    SourceEndPoint = capture.SourceEndPoint!;
                    TargetEndPoint = capture.TargetEndPoint!;
                    InitialSequence = capture.FindPacket<TcpPacket>() is { Synchronize: true } tcp ? tcp.SequenceNumber : null;
                    IsProvisional = false;
                }

                return true;
            }

            return false;
        }

        void IDisposable.Dispose()
        {
            Result ??= DemandResult.Cancelled;

            try
            {
                Complete();
            }
            finally
            {
                Scope.Dispose();
            }
        }

        public override string ToString()
        {
            return $"DemandRequest#{Number}";
        }
    }

    public enum DemandResult
    {
        Valid,
        Filtered,
        Timeout,
        Error,
        Cancelled
    }
}
