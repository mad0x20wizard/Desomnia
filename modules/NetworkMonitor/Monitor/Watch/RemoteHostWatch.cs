using Autofac;
using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network.Address;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration.Options;
using MadWizard.Desomnia.Network.Demand;
using MadWizard.Desomnia.Network.Knocking;
using MadWizard.Desomnia.Network.Reachability;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nito.AsyncEx;
using PacketDotNet;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Timers;

using PingOptions = MadWizard.Desomnia.Network.Configuration.Options.PingOptions;
using Timer = System.Timers.Timer;

namespace MadWizard.Desomnia.Network.Watch
{
    public class RemoteHostWatch : NetworkHostWatch
    {
        public required ReachabilityService Reachability { protected get; init; }
        public required ReachabilityCache ReachabilityCache { protected get; init; }
        public required AddressMappingService AddressMapping { private get; init; }
        public required KnockService Knocking { private get; init; }

        public required PingOptions     PingOptions     { get; init; }
        public required WakeOptions     WakeOptions     { get; init; }

        public bool IsSuspended { get; private set; } = false;

        public DateTime? LastSeen   { get; internal set { Seen?.Invoke(this,    value ?? throw new ArgumentNullException(nameof(LastSeen)));     field = value; } }
        public DateTime? LastUnseen { get; internal set { Unseen?.Invoke(this,  value ?? throw new ArgumentNullException(nameof(LastUnseen)));   field = value; } }
        public DateTime? LastWoken  { get; internal set { Woken?.Invoke(this,   value ?? throw new ArgumentNullException(nameof(LastWoken)));    field = value; } }

        public event EventHandler<DateTime>? Seen;
        public event EventHandler<DateTime>? Unseen;
        public event EventHandler<DateTime>? Woken;

        public event EventInvocation? UnMagicPacket;

        private Timer? _pingTimer;
        private readonly AsyncLock _pingLock = new();

        public RemoteHostWatch()
        {
            Seen += RemoteHostWatch_Seen;
            Unseen += RemoteHostWatch_Unseen;

            UnMagicPacket += async (@event) => await ValidateHandoff();

            Suspended += async (@event) => HandleOffline(true);
            Stopped += async (@event) => HandleOffline(false);
        }

        public override bool IsOnline => this.HasBeenSeen(PingOptions.Timeout);

        protected internal override bool MayStartRequest(INetworkCapture capture)
        {
            if (!this.HasBeenWokenSince(WakeOptions.Timeout))
            {
                return base.MayStartRequest(capture);
            }

            return false;
        }

        internal async Task<bool> ValidateHandoff()
        {
            using var scope = Logger.BeginHostScope(Host);

            Logger.LogDebug("Try to validate handoff from '{Host}'...", Host.Name);

            var stopwatch = Stopwatch.StartNew();

            var tries = 0;

            do
            {
                _pingTimer?.Stop();

                await Task.Delay(HandoffOptions.Timeout);

                if (await DetermineIfHostCanBeSeen(true))
                {
                    Logger.LogDebug("Could not validate handoff from '{Host}'; host is still alive after {Timeout} seconds", Host.Name, Math.Floor(stopwatch.Elapsed.TotalSeconds));
                }
            } while (!IsSuspended && tries++ < HandoffOptions.Retry);

            return IsSuspended;
        }

        private async Task<bool> DetermineIfHostCanBeSeen(bool hasSuspended = false)
        {
            using var mutex = await _pingLock.LockAsync();

            _pingTimer?.Stop(); // stop timer to reduce concurrency

            try
            {
                if (await Reachability.Test(this, useCache: false, label: "remote host"))
                {
                    LastSeen = DateTime.Now;

                    return true;
                }
                else
                {
                    if (hasSuspended)
                    {
                        IsSuspended = true;
                    }

                    LastUnseen = DateTime.Now;

                    return false;
                }
            }
            finally
            {
                _pingTimer?.Start();
            }
        }

        protected internal override void HandleMagicPacket(INetworkCapture packet)
        {
            if (packet.IsUnMagicPacket())
            {
                Logger.LogDebug($"Received UnMagic Packet from \"{Host.Name}\", " +
                    $"triggered by {packet.SourcePhysicalAddress.ToHexString()}");

                _ = UnMagicPacket.TriggerEventAsync();
            }
            else
            {
                LastWoken = DateTime.Now; // was woken up by an external Magic Packet

                base.HandleMagicPacket(packet);

                if (!WakeOptions.Silent)
                {
                    /**
                    * Sometimes, if we do WakeOnLAN via Layer 3, it can happen,
                    * that we get the Magic Packet replayed back to us.
                    */
                    if (!HasOngoingRequests)
                    {
                        _ = Logger.LogEvent(LogLevel.Information, "Observed", Host, packet);
                    }
                    else
                    {
                        _ = Logger.LogEvent(LogLevel.Debug, "Observed", Host, packet);
                    }
                }
            }
        }

        protected void HandleOffline(bool suspended)
        {
            var ips = Host.IPAddresses.Where(suspended ? AdvertiseOptions.ShouldAdvertiseOnRemoteHostSuspended : AdvertiseOptions.ShouldAdvertiseOnRemoteHostStopped);
            
            if (ips.Any())
            {
                Logger.LogDebug($"Taking ownership of remote IP addresses...");

                foreach (var ip in ips)
                {
                    AddressMapping.Advertise(new(ip, Device.PhysicalAddress)); // no need to recheck reachability here
                }
            }
        }

        internal protected override async Task<PhysicalAddress?> RequestIPUnicastTrafficTo(IPAddress ip)
        {
            if (!await Reachability.Test(this, ip, label: "remote host"))
            {
                return Device.PhysicalAddress;
            }

            return null;
        }

        #region Waking
        [ActionHandler("wake")]
        public virtual async Task Wake(DemandEvent @event, CancellationToken token)
        {
            using var scope = Logger.BeginHostScope(Host);

            if (WakeOptions.Type == WakeType.None)
            {
                Logger.LogDebug($"Did not try to wake '{Host.Name}', because waking is disabled."); return;
            }

            LastWoken = DateTime.Now;

            if (!await Reachability.Test(this, @event.TargetEndPoint?.Address)) // is host sleeping at all?
            {
                var stopwatch = Stopwatch.StartNew();

                try
                {
                    await WakeUp(@event.TargetEndPoint?.Address);

                    if (DemandOptions.ShouldForward(@event))
                    {
                        ForwardPackets(@event);
                    }

                    if (!WakeOptions.Silent) await Logger.LogWake(@event, stopwatch.Elapsed);
                }
                catch (HostTimeoutException)
                {
                    await Logger.LogWakeTimeout(@event, stopwatch.Elapsed);
                }
            }
        }

        protected internal virtual async Task WakeUp(IPAddress? ip = null)
        {
            using PeriodicTimer timer = new(WakeOptions.Repeat ?? WakeOptions.Timeout * 2);

            async void PeriodicSendMagicPacket()
            {
                do SendMagicPacket(ip); while (await timer.WaitForNextTickAsync());
            }

            PeriodicSendMagicPacket();

            await Reachability.MaybePingUntil(this, WakeOptions.Timeout);
        }

        protected virtual int SendMagicPacket(IPAddress? hint = null)
        {
            var wol = new WakeOnLanPacket(Host.PhysicalAddress ?? throw new HostAbortedException($"Host '{Host.Name}' has no PhysicalAddress configured."));

            if (WakeOptions.Password is byte[] password)
            {
                wol.Password = password;
            }

            int countPackets = 0;
            HashSet<IPAddress> wokenIPs = [];
            foreach (var ip in (hint != null ? [hint] : Host.IPAddresses.ToArray()))
            {
                WakeType wakeType = WakeOptions.Type;
                if (WakeOptions.Type == WakeType.Auto && !Host.Network.LocalRange.Contains(ip))
                    wakeType = WakeType.Network | WakeType.Unicast;

                if (wakeType.HasFlag(WakeType.Network))
                {
                    using UdpClient udp = new(ip.AddressFamily);

                    IPAddress wakeIP = ip;
                    if (!wakeType.HasFlag(WakeType.Unicast))
                    {
                        switch (ip.AddressFamily)
                        {
                            case AddressFamily.InterNetwork:
                                wakeIP = IPAddress.Broadcast;
                                udp.EnableBroadcast = true;
                                break;

                            case AddressFamily.InterNetworkV6 when Device.IPv6LinkLocalMulticastAddress is IPAddress multicast:
                                wakeIP = multicast;
                                break;

                            default:
                                throw new NotImplementedException(ip.AddressFamily.ToString());
                        }
                    }

                    if (wokenIPs.Contains(wakeIP)) // don't wake the same IP more than once
                        continue;

                    Logger.LogTrace($"Wake up \"{Host.Name}\" at {Host.PhysicalAddress.ToHexString()} via {wakeIP}:{WakeOptions.Port}/udp");

                    var bytes = udp.Send(wol.Bytes, new IPEndPoint(wakeIP, WakeOptions.Port));

                    LastWoken = DateTime.Now;

                    wokenIPs.Add(wakeIP);

                    countPackets++;
                }
            }

            if (WakeOptions.Type == WakeType.Auto && countPackets == 0 || WakeOptions.Type.HasFlag(WakeType.Link))
            {
                var sourceMAC = Device.PhysicalAddress;
                var targetMAC = WakeOptions.Type.HasFlag(WakeType.Unicast) ? Host.PhysicalAddress : PhysicalAddressExt.Broadcast;

                Logger.LogTrace($"Wake up '{Host.Name}' at {Host.PhysicalAddress.ToHexString()}");

                Device.SendPacket(new EthernetPacket(sourceMAC, targetMAC, EthernetType.WakeOnLan)
                {
                    PayloadPacket = wol
                });

                LastWoken = DateTime.Now;

                countPackets++;
            }

            return countPackets;
        }
        #endregion

        #region Knocking
        [ActionHandler("knock")]
        public async Task Knock(DemandEvent @event)
        {
            if (this[@event.Service] is not NetworkServiceWatch watch || watch.KnockOptions is not KnockOptions options)
                { Logger.LogWarning($"Cannot knock at '{Host.Name}', because no NetworkService / KnockOptions is available."); return; }

            if (@event.SourceEndPoint is not IPEndPoint source)
                { Logger.LogWarning($"Cannot knock at '{Host.Name}', because no source IP endpoint is available."); return; }
            if (@event.TargetEndPoint is not IPServiceEndPoint target)
                { Logger.LogWarning($"Cannot knock at '{Host.Name}', because no target IP service endpoint is available."); return; }

            var stopwatch = Stopwatch.StartNew();

            try
            {
                if (await KnockUp(source, target, options))
                {
                    // TODO: Forward packets while knocking?
                    //if (DemandOptions.ShouldForward(@event))
                    //{
                    //    ForwardPackets(@event);
                    //}

                    await Logger.LogKnock(@event, stopwatch.Elapsed);
                }
            }
            catch (HostTimeoutException)
            {
                await Logger.LogKnockTimeout(@event, stopwatch.Elapsed);
            }
        }

        protected internal virtual async Task<bool> KnockUp(IPEndPoint source, IPServiceEndPoint target, KnockOptions options)
        {
            if (ReachabilityCache.Read(target, options.Delay) == true)
            {
                Logger.LogDebug($"Did not knock at '{Host.Name}' ({target}), because it is already reachable.");
                return false;
            }

            int knocked = 0;

            using PeriodicTimer timer = new(options.Repeat ?? options.Timeout * 2);

            async void PeriodicKnocking(CancellationToken token)
            {
                try
                {
                    await Task.Delay(options.Delay, token);

                    do
                    {
                        await Knocking.DoSinglePacketAuthorization(options.Method, source, target, options.Port, options.Secret);

                        knocked++;
                    }
                    while (await timer.WaitForNextTickAsync(token));
                }
                catch (OperationCanceledException) { }
            }

            using CancellationTokenSource cancellation = new();

            PeriodicKnocking(cancellation.Token);

            try
            {
                await Reachability.Until(new ServiceReachabilityTest(target, options.Timeout));

                return knocked > 0;
            }
            finally
            {
                cancellation.Cancel();
            }
        }
        #endregion

        #region Triggers for Ping
        internal async Task MaybeStartWatch()
        {
            if (!IsWatching)
            {
                await StartWatch();
            }
            else
            {
                foreach (var service in this.Where(s => !s.IsWatching))
                {
                    await service.StartWatch();
                }
            }
        }

        protected internal override async Task StartWatch()
        {
            if (PingOptions.Frequency is TimeSpan interval && interval > TimeSpan.Zero)
            {
                _pingTimer = new Timer(interval);
                _pingTimer.Elapsed += Timer_Elapsed;
                _pingTimer.AutoReset = true;
                _pingTimer.Start();
            }

            await base.StartWatch();
        }

        private async void Timer_Elapsed(object? sender, ElapsedEventArgs e)
        {
            if (!HasOngoingRequests)
            {
                using var scope = Logger.BeginHostScope(Host);

                Logger.LogTrace($"Time for periodic reachability check; scheduled every {PingOptions.Frequency}");

                await DetermineIfHostCanBeSeen();
            }
        }

        protected internal override async Task StopWatch(bool gracefully)
        {
            _pingTimer?.Stop();
            _pingTimer = null;

            await base.StopWatch(gracefully);
        }
        #endregion

        #region Triggers for Started/Suspended/Stopped events
        private void RemoteHostWatch_Seen(object? sender, DateTime time)
        {
            IsSuspended = false;

            if (LastUnseen != null)
            {
                if (LastSeen == null || LastSeen < LastUnseen)
                {
                    TriggerStarted();
                }
            }
        }

        private void RemoteHostWatch_Unseen(object? sender, DateTime time)
        {
            if (LastSeen != null)
            {
                if (LastUnseen == null || LastUnseen < LastSeen)
                {
                    if (IsSuspended)
                    {
                        TriggerSuspended();
                    }
                    else
                    {
                        TriggerStopped();
                    }
                }
            }
        }
        #endregion
    }
}
