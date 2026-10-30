using Autofac;
using ConcurrentCollections;
using MadWizard.Desomnia.Network.Address;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Watch;
using Microsoft.Extensions.Logging;
using PacketDotNet;
using System.Net;
using System.Net.NetworkInformation;

namespace MadWizard.Desomnia.Network.Demand
{
    public class DemandRequestCoordinator : IDisposable
    {
        public required ILogger<DemandRequestCoordinator> Logger { private get; init; }

        public required ILifetimeScope          Scope           { private get; init; }

        public required NetworkHostWatch        Watch           { private get; init; }
        public required AddressMappingService   AddressMapping  { private get; init; }

        private int _requestNr = 1;

        readonly ConcurrentHashSet<DemandRequest> _ongoingRequests = [];

        internal int Count => _ongoingRequests.Count;

        private bool _disposed;

        internal void Process(INetworkCapture capture, FlowDirection direction)
        {
            if (_disposed)
                return;

            switch (direction)
            {
                // Handle literal Magic Packets
                case FlowDirection.Inbound when capture.IsMagicPacket():
                    Watch.HandleMagicPacket(capture);
                    break;

                // enqueue packets to an existing DemandRequest
                case FlowDirection.Inbound when FindMatchingRequest(capture) is DemandRequest ongoing:
                    if (capture.FindPacket<TcpPacket>() is { Synchronize: true } tcp
                        && ongoing.InitialSequence is uint initial && initial != tcp.SequenceNumber)
                    {
                        Logger.LogWarning("Ignoring SYN with sequence {Sequence}; {Request} already tracks {Source} -> {Target} from sequence {Initial}",
                            tcp.SequenceNumber, ongoing, ongoing.SourceEndPoint, ongoing.TargetEndPoint, initial);
                    }
                    else
                    {
                        ongoing.EnqueuePacket(capture);
                    }
                    break;

                // optionally start a new DemandRequst
                case FlowDirection.Inbound when MaybeStartRequest(capture) is DemandRequest request:
                    using (ExecutionContext.SuppressFlow()) // we want to establish a new request context
                    {
                        Task.Run(async () =>
                        {
                            try
                            {
                                await ExecuteDemandRequest(request);
                            }
                            catch (Exception exception)
                            {
                                Logger.LogError(exception, "Failed to process demand for {Host}", Watch.Host.Name);
                            }
                        });
                    } break;

                // This filters and accounts traffic.
                // TODO: Maybe allow outbound demand requests for HTTP later...
                case FlowDirection.Outbound when ShallTriggerDemand(capture, FlowDirection.Outbound):
                    throw new NotSupportedException("Outbound demand requests are not supported, yet.");
            }
        }

        private DemandRequest? FindMatchingRequest(INetworkCapture capture)
        {
            // Prefer an established identity over a provisional address-resolution request.
            var ongoing = _ongoingRequests.FirstOrDefault(request => !request.IsProvisional && request.Matches(capture))
                ?? _ongoingRequests.FirstOrDefault(request => request.IsProvisional && request.Matches(capture));

            return ongoing;
        }

        private DemandRequest? MaybeStartRequest(INetworkCapture trigger)
        {
            if (ShallTriggerDemand(trigger) && Watch.MayStartRequest(trigger))
            {
                if (_ongoingRequests.Count < Watch.MaxConcurrentRequests)
                {
                    return CreateRequest(trigger);
                }
            }

            return null;
        }

        private bool ShallTriggerDemand(INetworkCapture capture, FlowDirection direction = FlowDirection.Inbound)
        {
            bool canTriggerDemand = false;
            if (direction == FlowDirection.Inbound) // no outbound demand requests
                if (Watch.CanTriggerDemand(capture))
                    canTriggerDemand = true;

            try
            {
                var context = CreateContext(new(ref capture), direction);

                if (Watch.Verify(context))
                {
                    if (canTriggerDemand)
                        return true;

                    Watch.ReportNetworkTraffic(context);

                    return false;
                }

                return false; // shortcut successfully taken
            }
            catch (AdditionalDataNeededException)
            {
                return canTriggerDemand;
            }
            catch (MalformedPayloadException)
            {
                return false;
            }
        }

        private DemandRequest CreateRequest(INetworkCapture trigger)
        {
            ILifetimeScope scope = Scope.BeginLifetimeScope(MatchingScopeLifetimeTags.RequestLifetimeScopeTag);

            try
            {
                var request = scope.Resolve<DemandRequest>(TypedParameter.From(trigger), TypedParameter.From(this));

                request.Number = _requestNr++;

                scope.CurrentScopeEnding += (sender, args) => EndRequest(request);

                _ongoingRequests.Add(request);

                return request;
            }
            catch (Exception)
            {
                scope.Dispose();

                throw;
            }
        }

        private IFilterContext CreateContext(ReadOnlySpan<INetworkCapture> captures, FlowDirection direction = FlowDirection.Inbound)
        {
            if (Watch.WatchServices)
            {
                foreach (var capture in captures)
                {
                    var endpoint = direction == FlowDirection.Inbound ? capture.TargetEndPoint : capture.SourceEndPoint;

                    if (endpoint is IPServiceEndPoint service && Watch.FindServiceWatch(service) is { } watch)
                    {
                        return watch.CreateContext(captures, direction);
                    }
                }
            }

            return Watch.CreateContext(captures, direction);
        }

        internal async Task ExecuteDemandRequest(DemandRequest request)
        {
            using var scope = Logger.BeginRequestScope(Watch, request);

            using (request)
            {
                bool forward = true;

                await foreach (var packet in request.ReadPackets(Watch.DemandOptions.Timeout))
                {
                    if (request.Result is not null)
                        break;

                    using var scopePacket = Logger.BeginRequestPacketScope(packet);

                    try
                    {
                        var context = CreateContext(request.ToArray());

                        if (Watch.Verify(context))
                        {
                            request.Complete();

                            await ReportDemand(new(request) { CanBeForwarded = forward });

                            request.Result ??= DemandResult.Valid;
                        }
                    }
                    catch (IPTrafficNeededException)
                    {
                        if (Watch.IsOnline || !request.IsProvisional)
                            continue; // The transport packet may already be on its way or queued.
                        if (!Watch.IsOnline && packet.TargetAddress is IPAddress address)
                        {
                            if (Watch.AdvertiseOptions.ShouldAdvertiseOnRemoteHostDemand(address))
                            {
                                Logger.LogTrace($"More information needed; try to request IP unicast traffic");

                                if (await Watch.RequestIPUnicastTrafficTo(address) is PhysicalAddress mac)
                                {
                                    if (request.Result is not null)
                                        break;
                                    AddressMapping.Advertise(new(address, mac), respondTo: packet);

                                    continue;
                                }
                            }
                        }
                    }
                    catch (IPServicePayloadNeededException needed)
                    {
                        if (Watch.IsOnline)
                        {
                            continue; // the host will accept the connection by itself
                        }
                        else
                        {
                            if (needed.Service.Protocol.HasFlag(IPProtocol.TCP)) // we need to answer on behalf of the watched host
                            {
                                forward = false;

                                // TODO: ConnectionService: send SYN and watch in active mode

                                throw new NotImplementedException(); // LATER: Implement payload filters
                            }

                        }
                    }

                    catch (MalformedPayloadException exception)
                    {
                        Logger.LogTrace(exception, "Malformed demand payload; rejecting request");

                        request.Result ??= DemandResult.Error;
                    }

                    request.Result ??= DemandResult.Filtered;

                    break;
                }

                request.Result ??= DemandResult.Timeout;
            }
        }

        internal Task ReportDemand(DemandEvent demand)
        {
            Watch.ReportNetworkTraffic(CreateContext(demand.ToArray(), FlowDirection.Inbound));

            return Watch.TriggerDemandAsync(demand);
        }

        private void EndRequest(DemandRequest request)
        {
            _ongoingRequests.TryRemove(request);
        }

        internal void CancelRequests(NetworkService? service = null)
        {
            foreach (var request in _ongoingRequests.ToArray())
                if (service is null || request.Service is { } endpoint && service.Contains(endpoint))
                    ((IDisposable)request).Dispose();
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;

                CancelRequests();
            }
        }
    }
}
