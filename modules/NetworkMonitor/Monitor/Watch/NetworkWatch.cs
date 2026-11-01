using MadWizard.Desomnia.Configuration;
using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Demand;
using MadWizard.Desomnia.Network.Filter;

namespace MadWizard.Desomnia.Network.Watch
{
    public abstract class NetworkWatch<T> : ResourceMonitor<T> where T : IInspectable
    {
        private bool _cancelIdleActions;

        private long _countBytesIn,  _countPacketsIn;
        private long _countBytesOut, _countPacketsOut;

        public required Lazy<IFilter>           Filter { get; init; }
        public required IFilterContextParser    Parser { get; init; }

        public abstract bool CanTriggerDemand(INetworkCapture capture);

        protected internal virtual IFilterContext CreateContext(ReadOnlySpan<INetworkCapture> captures, FlowDirection direction = FlowDirection.Inbound)
        {
            return Parser.CreateContext(captures, direction);
        }

        public TransmissionThreshold? Threshold { get; set; }

        public bool IsWatching { get; private set; }

        internal protected virtual async Task StartWatch()
        {
            if (IsWatching)
                throw new InvalidOperationException($"Watch has already been started.");

            IsWatching = true;
        }

        public virtual bool Verify(IFilterContext context)
        {
            return !Filter.Value.ShouldFilter(context);
        }

        protected void ReportNetworkTraffic(long? bytes = null, FlowDirection direction = FlowDirection.Inbound)
        {
            if (direction == FlowDirection.Inbound)
            {
                _countBytesIn += bytes ?? 0;
                _countPacketsIn += 1;
            }
            else
            {
                _countBytesOut += bytes ?? 0;
                _countPacketsOut += 1;
            }

            if (_cancelIdleActions)
            {
                ((IEventSystem)this)[nameof(Idle)].CancelActions();

                _cancelIdleActions = false;
            }
        }

        protected internal virtual void ReportNetworkTraffic(IFilterContext context)
        {
            switch (context)
            {
                case IIPServicePayloadFilterContext service:
                    ReportNetworkTraffic(service.PayloadLength, context.Direction);
                    break;

                case IIPServiceFilterContext:
                    ReportNetworkTraffic(0, context.Direction);
                    break;
            }
        }

        protected internal virtual async Task TriggerDemandAsync(DemandEvent @event)
        {
            await base.TriggerDemandAsync(@event);
        }

        protected bool HadThresholdTraffic(TimeSpan since, out long bytes)
        {
            try
            {
                // the threshold judges the COMBINED transfer volume — inbound and
                // outbound are tracked separately, but count as one activity signal
                bytes = _countBytesIn + _countBytesOut;

                long packets = _countPacketsIn + _countPacketsOut;

                if (Threshold is TransmissionThreshold speed)
                {
                    double value, minValue;
                    if (speed.ByteUnit is long traffic)
                    {
                        value = bytes;
                        minValue = speed.Amount * traffic;
                    }
                    else
                    {
                        value = packets;
                        minValue = speed.Amount;
                    }

                    if (speed.TimeUnit is TimeSpan time)
                    {
                        value /= since.TotalMilliseconds;
                        minValue /= time.TotalMilliseconds;
                    }

                    return value >= minValue;
                }

                return packets > 0;
            }
            finally
            {
                _countBytesIn = _countBytesOut = 0;
                _countPacketsIn = _countPacketsOut = 0;

                _cancelIdleActions = true;
            }
        }

        internal protected virtual async Task StopWatch(bool gracefully)
        {
            if (!IsWatching)
                throw new InvalidOperationException($"Watch has not been started.");

            IsWatching = false;
        }
    }
}
