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

        public required int Number { get; init; }

        public required NetworkHost Host { get; init; }

        public NetworkService? Service { get; private set; }

        public IPEndPoint SourceEndPoint { get; private set; }
        public IPEndPoint TargetEndPoint { get; private set; }

        internal bool InAddressResolution { get; private set; }
        internal uint? InitialSequence { get; private set; }

        readonly Stopwatch _stopwatch = Stopwatch.StartNew();

        public TimeSpan Duration => _stopwatch.Elapsed;

        internal DemandResult? Result { get; set; }

        public DemandRequest(INetworkCapture trigger)
        {
            InAddressResolution = trigger.IsAddressResolution;

            SourceEndPoint      = trigger.SourceEndPoint ?? throw new ArgumentException("Trigger packet does not contain a source IP address.");
            TargetEndPoint      = trigger.TargetEndPoint ?? throw new ArgumentException("Trigger packet does not contain a target IP address.");
        }

        internal bool Matches(INetworkCapture capture)
        {
            if (InAddressResolution)
            {
                if (capture.FindPacket<TcpPacket>() is { Synchronize: false })
                    return false;

                return SourceEndPoint.Address.Equals(capture.SourceAddress) 
                    && TargetEndPoint.Address.Equals(capture.TargetAddress);
            }
            else
            {
                return SourceEndPoint.Equals(capture.SourceEndPoint)
                    && TargetEndPoint.Equals(capture.TargetEndPoint);
            }
        }

        public override bool EnqueuePacket(INetworkCapture capture)
        {
            if (Validate(capture))
            {
                InitialSequence ??= capture.FindPacket<TcpPacket>() is { Synchronize: true } tcp ? tcp.SequenceNumber : null;

                if (InAddressResolution && !capture.IsAddressResolution)
                {
                    SourceEndPoint = capture.SourceEndPoint!;
                    TargetEndPoint = capture.TargetEndPoint!;

                    InAddressResolution = false;
                }

                Service ??= TargetEndPoint is IPServiceEndPoint ip ? Host[ip] : null;

                return base.EnqueuePacket(capture);
            }

            return false;
        }

        private bool Validate(INetworkCapture capture)
        {
            if (capture.FindPacket<TcpPacket>() is { Synchronize: true } tcp)
            {
                // if the connection has already synchronized, ignore further SYNs
                if (InitialSequence is uint initial && initial != tcp.SequenceNumber)
                {
                    return false;
                }
            }

            return true;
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
