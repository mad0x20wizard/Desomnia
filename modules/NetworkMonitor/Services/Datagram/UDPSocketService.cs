using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;

namespace MadWizard.Desomnia.Network.Datagram
{
    /// <summary>
    /// Keeps UDP ports bound while their network scopes use them. Holding the socket prevents
    /// port-unreachable responses; received datagrams are discarded and processed through capture.
    /// </summary>
    public class UDPSocketService(ILoggerFactory loggers) : IDisposable
    {
        private readonly object _lock = new();
        private readonly Dictionary<ushort, Entry> _sockets = [];
        private bool _disposed;

        /// <summary>
        /// Reserves an explicit or OS-assigned port until the returned reservation is disposed.
        /// Explicit ports share an existing reservation with the same sharing mode.
        /// </summary>
        public Reservation Reserve(ushort? port = null, bool shared = false)
        {
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                var entry = ReserveEntry(port, shared);
                entry.References++;

                return new Reservation(entry.Socket.Port, () => Release(entry));
            }
        }

        private Entry ReserveEntry(ushort? port, bool shared)
        {
            if (port is ushort existing && _sockets.TryGetValue(existing, out var entry))
            {
                if (entry.Shared != shared)
                    throw new InvalidOperationException($"UDP port {existing} is already allocated {(entry.Shared ? "shared" : "exclusively")}.");

                return entry;
            }

            UDPSocket socket = shared && port is ushort preferred
                ? new SharedUDPSocket(preferred, loggers.CreateLogger<UDPSocketService>())
                : new UDPSocket(port ?? 0, loggers.CreateLogger<UDPSocketService>());

            return _sockets[socket.Port] = new Entry(socket, shared);
        }

        private void Release(Entry entry)
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                if (--entry.References == 0)
                {
                    entry.Socket.Dispose();
                    _sockets.Remove(entry.Socket.Port);
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                _disposed = true;

                foreach (var entry in _sockets.Values)
                    entry.Socket.Dispose();

                _sockets.Clear();
            }
        }

        private sealed class Entry(UDPSocket socket, bool shared)
        {
            public UDPSocket Socket => socket;
            public bool Shared => shared;
            public int References { get; set; }
        }

        public sealed class Reservation : IDisposable
        {
            public ushort Port { get; }

            private Action? _release;

            internal Reservation(ushort port, Action release)
            {
                Port = port;
                _release = release;
            }

            public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
        }

        private class UDPSocket : IDisposable
        {
            private readonly ILogger _logger;
            private readonly Socket _socket;

            public ushort Port { get; }

            public UDPSocket(ushort port, ILogger logger)
            {
                _logger = logger;
                _socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };

                try
                {
                    Configure(_socket);
                    _socket.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                    Port = (ushort)((IPEndPoint)_socket.LocalEndPoint!).Port;
                }
                catch
                {
                    _socket.Dispose();
                    throw;
                }

                _logger.LogDebug("UDP socket bound to port {Port}", Port);
                _ = ReceiveLoop();
            }

            protected virtual void Configure(Socket socket) => socket.ExclusiveAddressUse = true;

            private async Task ReceiveLoop()
            {
                var buffer = new byte[ushort.MaxValue];

                while (true)
                {
                    try
                    {
                        // Drain the kernel queue without delivering a second copy to the resolver.
                        await _socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted)
                    {
                        return;
                    }
                    catch (SocketException ex)
                    {
                        _logger.LogTrace("UDP receive failed: {Error}", ex.SocketErrorCode);
                    }
                }
            }

            public void Dispose() => _socket.Dispose();
        }

        private sealed class SharedUDPSocket(ushort port, ILogger logger) : UDPSocket(port, logger)
        {
            protected override void Configure(Socket socket)
            {
                // Explicit ports may coexist with other reusable binders, such as an OS mDNS responder.
                socket.ExclusiveAddressUse = false;
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            }
        }
    }
}
