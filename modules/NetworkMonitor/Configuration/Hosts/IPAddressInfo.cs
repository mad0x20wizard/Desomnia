using System.Net;
using System.Net.Sockets;

namespace MadWizard.Desomnia.Network.Configuration.Hosts
{
    public class IPAddressInfo
    {
        public IList<IPAddress> Addresses { get; init; } = [];

        public IPAddress? IPv4 { get; set { SetAddress(field, field = value); } }
        public IPAddress? IPv6 { get; set { SetAddress(field, field = value); } }

        public IPAddressInfo() { }

        public IPAddressInfo(IEnumerable<IPAddress> addresses)
        {
            Addresses = [.. addresses];
        }

        internal IPAddressInfo(IPAddress ip)
        {
            switch (ip.AddressFamily)
            {
                case AddressFamily.InterNetwork:
                    IPv4 = ip;
                    break;
                case AddressFamily.InterNetworkV6:
                    IPv6 = ip;
                    break;
            }
        }

        private void SetAddress(IPAddress? previous, IPAddress? value)
        {
            if (previous != null)   Addresses.Remove(previous);
            if (value != null)      Addresses.Add(value);
        }

        public virtual IEnumerable<IPAddress> IPAddresses => Addresses;
    }
}
