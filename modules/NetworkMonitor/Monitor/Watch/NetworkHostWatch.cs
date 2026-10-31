using Autofac;
using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration.Options;
using MadWizard.Desomnia.Network.Demand;
using MadWizard.Desomnia.Network.Device;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Neighborhood;
using Microsoft.Extensions.Logging;
using PacketDotNet;
using System.Net;
using System.Net.NetworkInformation;

namespace MadWizard.Desomnia.Network.Watch
{
    public abstract class NetworkHostWatch : NetworkWatch<NetworkServiceWatch>
    {
        public required ILogger<NetworkHostWatch> Logger { protected get; init; }

        public required ILifetimeScope          Scope                   { protected get; init; }

        public required NetworkHost             Host                    { get; init; }
        public required NetworkDevice           Device                  { protected get; init; }
        public required NetworkSegment          Network                 { protected internal get; init; }

        public required AdvertiseOptions        AdvertiseOptions        { get; init; }
        public required HandoffOptions          HandoffOptions          { get; init; }
        public required DemandOptions           DemandOptions           { get; init; }

        public abstract bool IsOnline   { get; }

        public bool AwaitServices { get => TrackingCount == 0 && field; set; }
        public virtual bool WatchServices { get => TrackingCount > 0 || AwaitServices; }

        protected internal virtual int MaxConcurrentRequests => DemandOptions.Parallel;

        private DemandRequestCoordinator? _coordinator;
        protected internal DemandRequestCoordinator Coordinator
            => _coordinator ??= Scope.Resolve<DemandRequestCoordinator>(TypedParameter.From<NetworkHostWatch>(this));
        protected internal bool HasOngoingRequests => _coordinator?.Count > 0;

        public event EventInvocation? Started;
        public event EventInvocation? Suspended;
        public event EventInvocation? Stopped;

        public event EventInvocation? MagicPacket;

        public void TriggerStarted()    { Logger.LogDebug($"'{Host.Name}' changed state to: running");      Started.TriggerEvent(); }
        public void TriggerSuspended()  { Logger.LogDebug($"'{Host.Name}' changed state to: suspended");    Suspended.TriggerEvent(); }
        public void TriggerStopped()    { Logger.LogDebug($"'{Host.Name}' changed state to: stopped");      Stopped.TriggerEvent(); }

        public NetworkServiceWatch? this[NetworkService? service] => this.FirstOrDefault(watch => watch.Service == service);

        internal protected override async Task StartWatch()
        {
            foreach (var service in this.Where(s => !s.IsWatching))
                await service.StartWatch();

            await base.StartWatch();
        }

        protected internal virtual void HandleMagicPacket(INetworkCapture packet)
        {
            _ = Event(nameof(MagicPacket)).TriggerEventAsync(new DemandEvent(Host, packets: [packet])
            {
                // TODO: is something missing?
            });
        }

        public override bool CanTriggerDemand(INetworkCapture capture)
        {
            if (capture.HasPacket(out TransportPacket? transport))
            {
                if (transport is TcpPacket { Synchronize: false })
                {
                    return false; // ongoing TCP connections never trigger demand requests
                }
                else
                {
                    return !IsOnline || this.Any(service => service.CanTriggerDemand(capture));
                }
            }

            return !IsOnline;
        }

        protected internal virtual bool MayStartRequest(INetworkCapture capture)
        {
            return true;
        }

        protected internal override IFilterContext CreateContext(ReadOnlySpan<INetworkCapture> captures, FlowDirection direction = FlowDirection.Inbound)
        {
            if (WatchServices)
            {
                foreach (var capture in captures)
                {
                    if (capture.LocalEndPoint(direction) is IPServiceEndPoint endpoint)
                    {
                        if (this.FindServiceWatch(endpoint) is { } watch)
                        {
                            return watch.CreateContext(captures, direction);
                        }
                    }
                }
            }

            return base.CreateContext(captures, direction);
        }

        public bool Verify(IFilterContext context)
        {
            // A selected service owns its policy, including inherited host rules.
            // Address resolution can request transport information after host-only vetoes.
            if (WatchServices)
            {
                if (context is IIPServiceFilterContext ips)
                {
                    if (this.FindServiceWatch(ips.Service) is NetworkServiceWatch watch)
                    {
                        return !watch.Filter.Value.ShouldFilter(context);
                    }

                    return false; // does not match any tracked service
                }

                // can we decline the request by host rules only?
                if (context is not IIPFilterContext && context.IsInbound && !Filter.Value.ShouldFilter(context))
                {
                    throw new IPTrafficNeededException();
                }

                return false;
            }
            else // Host-only monitoring
            {
                return !Filter.Value.ShouldFilter(context);
            }
        }

        internal protected virtual async Task<PhysicalAddress?> RequestIPUnicastTrafficTo(IPAddress ip)
        {
            return null;
        }

        protected internal override void ReportNetworkTraffic(IFilterContext context)
        {
            foreach (var watch in this)
            {
                watch.ReportNetworkTraffic(context);
            }

            base.ReportNetworkTraffic(context);
        }

        protected internal override async Task TriggerDemandAsync(DemandEvent @event)
        {
            await base.TriggerDemandAsync(@event);

            if (this[@event.Service] is NetworkServiceWatch watch)
            {
                await watch.TriggerDemandAsync(@event);
            }
        }

        protected internal void ForwardPackets(IEnumerable<INetworkCapture> packets, bool onlyIPUnicast = true)
        {
            if (onlyIPUnicast)
            {
                packets = packets.Where(packet => packet.IsIPUnicast);
            }

            Logger.LogTrace($"FORWARD {packets.Count()} packet(s) to '{Host.Name}':");

            foreach (EthernetPacket packet in packets.SelectMany(capture => capture))
            {
                var copy = packet.MakeCapturedCopy();

                /**
                 * Some VPN network interfaces (like OpenVPN) don't reveal their own MAC address.
                 * In any other case, we should always use our own MAC address as source address.
                 *
                 * During promiscuous mode, packets that were sent to us,
                 * should regain the destination MAC address of the watched host.
                 */
                if (!Device.PhysicalAddress.Equals(PhysicalAddress.None))
                {
                    copy.SourceHardwareAddress = Device.PhysicalAddress; // always use own MAC address as source

                    if (copy.DestinationHardwareAddress?.Equals(Device.PhysicalAddress) ?? false)
                    {
                        copy.DestinationHardwareAddress = Host.PhysicalAddress; // replace the spoofed MAC address
                    }
                }

                Device.SendPacket(copy);
            }
        }

        public override bool StopTracking(NetworkServiceWatch watch)
        {
            if (base.StopTracking(watch))
            {
                _coordinator?.CancelRequests(watch.Service);

                return true;
            }

            return false;
        }

        internal protected override async Task StopWatch(bool gracefully)
        {
            _coordinator?.CancelRequests();

            foreach (var service in this.Where(s => s.IsWatching))
                await service.StopWatch(gracefully);

            await base.StopWatch(gracefully);
        }

        public override void Dispose()
        {
            _coordinator?.Dispose();

            base.Dispose();
        }

        protected override IEnumerable<UsageToken> InspectResource(TimeSpan interval)
        {
            if (HadThresholdTraffic(interval, out long bytes))
            {
                var usage = new NetworkHostUsage(Host, bytes) { Rate = Threshold?.ToByteRate(bytes, interval) };

                // summarize tokens
                foreach (var serviceToken in base.InspectResource(interval).OfType<NetworkServiceUsage>())
                {
                    usage.Tokens.Add(serviceToken);
                }

                if (usage.Tokens.Any() || Host is not LocalHost)
                {
                    yield return usage;
                }
            }
        }
    }
}
