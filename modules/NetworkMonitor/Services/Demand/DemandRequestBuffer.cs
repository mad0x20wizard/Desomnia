using MadWizard.Desomnia.Network.Capture;
using System.Threading.Channels;

namespace MadWizard.Desomnia.Network.Demand
{
    public partial class DemandRequestBuffer : IIEnumerable<INetworkCapture>
    {
        private Channel<INetworkCapture>    IncomingQueue { get => field ??= Channel.CreateUnbounded<INetworkCapture>(); } = null!;
        private Queue<INetworkCapture>      OutgoingQueue { get => field ??= new Queue<INetworkCapture>(); } = null!;

        public async IAsyncEnumerable<INetworkCapture> ReadPackets(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);

            while (await DequeuePacket(cts.Token) is INetworkCapture packet)
            {
                OutgoingQueue.Enqueue(packet);

                // Evaluate each capture before later packets can change the decision.
                yield return packet;
            }
        }

        public virtual bool EnqueuePacket(INetworkCapture packet)
        {
            return IncomingQueue.Writer.TryWrite(packet);
        }

        internal void Complete() => IncomingQueue.Writer.TryComplete();

        private async Task<INetworkCapture?> DequeuePacket(CancellationToken token)
        {
            try
            {
                var packet = await IncomingQueue.Reader.ReadAsync(token);

                return packet;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        public IEnumerator<INetworkCapture> GetEnumerator()
        {
            return OutgoingQueue.GetEnumerator();
        }
    }
}
