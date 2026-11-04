using NetTools;

namespace MadWizard.Desomnia.Network.Configuration.Hosts
{
    public class NetworkHostRangeInfo : IPAddressRangeInfo
    {
        public required string Name { get; init; }

        // or combine multiple ranges into one:
        public IList<NetworkHostInfo> Host { get; private set; } = [];
        public IList<IPAddressRangeInfo> HostRange { get; private set; } = [];

        public override IEnumerable<IPAddressRange> AddressRanges
        {
            get
            {
                foreach (var range in base.AddressRanges)
                    yield return range;

                foreach (var ip in Host.SelectMany(host => host.IPAddresses).Distinct())
                    yield return new IPAddressRange(ip);

                foreach (var range in HostRange.SelectMany(range => range.AddressRanges))
                    yield return range;
            }
        }
    }
}
