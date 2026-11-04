using MadWizard.Desomnia.Network.Device;
using NetTools;
using System.Net;
using System.Net.NetworkInformation;

namespace MadWizard.Desomnia.Network.Neighborhood
{
    public class LocalNetworkRange : IIEnumerable<IPAddressRange>
    {
        public required NetworkDevice Device { private get; init; }

        public virtual bool Contains(IPAddress ip)
        {
            foreach (var unicast in Device.Interface.Addresses)
            {
                if (unicast.Address.AddressFamily != ip.AddressFamily)
                    continue;

                if (ip.IsInSameSubnet(unicast.Address, unicast.PrefixLength))
                    return true;
            }

            return false;
        }

        public virtual IEnumerator<IPAddressRange> GetEnumerator()
        {
            return Device.Interface.Addresses
                .Select(u => new IPAddressRange(u.Address, u.PrefixLength))
                .Distinct().GetEnumerator();
        }
    }
}
