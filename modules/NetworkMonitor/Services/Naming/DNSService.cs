using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Device;
using MadWizard.Desomnia.Network.Naming.Options;
using MadWizard.Desomnia.Network.Neighborhood;
using Makaretu.Dns;
using Microsoft.Extensions.Logging;
using PacketDotNet;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace MadWizard.Desomnia.Network.Naming
{
    public abstract class DNSService(ushort port, string? realm = null) : INetworkService
    {
        public required ILogger<DNSService> WireLogger { protected get; init; }

        public required NetworkDevice   Device  { internal get; init; }
        public required NetworkSegment  Network { protected get; init; }

        protected ushort  Port  => port;
        protected string? Realm => realm;

        public virtual Task Startup() => Task.CompletedTask;
        public virtual Task Resume() => Task.CompletedTask;
        public virtual Task Shutdown(NetworkShutdownReason reason) => Task.CompletedTask;

        void INetworkService.ProcessCapture(INetworkCapture capture)
        {
            using var scope = WireLogger.BeginRealmScope(realm);

            if (!Device.HasSentPacket(capture.SourcePhysicalAddress))
            {
                if (capture.TargetEndPoint is IPServiceEndPoint { Protocol: IPProtocol.UDP, Port: var targetPort })
                    if (targetPort == port && capture.PayloadLength > 0)
                        ProcessDatagram(capture);
            }
        }

        private void ProcessDatagram(INetworkCapture capture)
        {
            var payload = capture.PayloadData;

            try
            {
                var message = (Message)new Message().Read(payload);

                ProcessMessage(capture, message);
            }
            catch (FormatException ex) when (payload.Length >= 12 && (payload[2] & 0xF8) == 0x28)
            {
                // A private option can reject its version while DNS is still being decoded.
                // The header is sufficient to send the ordinary UPDATE format-error response.
                var request = new Message { Id = BinaryPrimitives.ReadUInt16BigEndian(payload), Opcode = MessageOperation.Update };
                var update = new DNSUpdate(capture, request);
                update.AnswerWithError(MessageStatus.FormatError);
                WireLogger.LogDebug(ex, "Rejected malformed DNS UPDATE on port {Port}.", Port);
                RespondTo(update);
            }
            catch (Exception ex)
            {
                WireLogger.LogTrace(ex, "Failed to parse a datagram on port {Port} as a DNS message.", Port);
            }
        }

        protected virtual void ProcessMessage(INetworkCapture source, Message message)
        {
            try
            {
                if (message.IsQuery)
                {
                    switch (message.Opcode)
                    {
                        case MessageOperation.Query:
                            DNSQuery query = new(source, message);
                            ProcessQuery(query);
                            break;

                        case MessageOperation.Update:
                            DNSUpdate update = new(source, message);
                            ProcessUpdate(update);
                            break;
                    }
                }
                else
                {
                    ProcessResponse(message);
                }
            }
            catch (Exception ex)
            {
                WireLogger.LogTrace(ex, "Failed to process a DNS message on port {Port} [{ID}]", Port, message.Id);
            }
        }

        protected virtual void ProcessQuery(DNSQuery query)     { }
        protected virtual void ProcessUpdate(DNSUpdate update)  { }
        protected virtual void ProcessResponse(Message message) { }

        /// <summary>
        /// Sends the accumulated answers back to the querier as a crafted frame.
        /// Multicast DNS adjusts the destination in <see cref="RespondWith"/> when required.
        /// </summary>
        protected void RespondTo(DNSQuery query)
        {
            using var scope = WireLogger.BeginRealmScope(Realm);

            try
            {
                IPPacket ip = query.SourceIPAddress.AddressFamily == AddressFamily.InterNetwork
                    ? new IPv4Packet(query.TargetIPAddress, query.SourceIPAddress) { TimeToLive = 255 }
                    : new IPv6Packet(query.TargetIPAddress, query.SourceIPAddress) { HopLimit = 255 };

                ip.PayloadPacket = new UdpPacket(Port, query.SourcePort)
                {
                    PayloadData = query.Response.ToByteArray()
                };

                EthernetPacket packet = new(Device.PhysicalAddress, query.SourcePhysicalAddress, EthernetType.None) // EtherType = auto
                {
                    PayloadPacket = ip
                };

                RespondWith(query, packet);
            }
            catch (Exception ex)
            {
                WireLogger.LogTrace(ex, "Failed to send a DNS response from port {Port} [{ID}]", Port, query.Request.Id);
            }
        }

        protected virtual void RespondWith(DNSQuery query, EthernetPacket packet)
        {
            Device.SendPacket(packet, true);
        }

        /// <summary>Register the sleep-proxy EDNS0 options codes used by the Bonjour Sleep Proxy registration that Makaretu doesn't know about.</summary>
        static DNSService()
        {
            EdnsOptionRegistry.Register<EdnsPagingOption>();

            EdnsOptionRegistry.Register<EdnsLeaseOption>();
            EdnsOptionRegistry.Register<EdnsOwnerOption>();

            EdnsOptionRegistry.Register<EdnsNetworkHostInfoOption>();
            EdnsOptionRegistry.Register<EdnsNetworkRangeInfoOption>();
            EdnsOptionRegistry.Register<EdnsNetworkServiceInfoOption>();
            EdnsOptionRegistry.Register<EdnsNetworkServiceFilterOption>();
        }
    }
}
