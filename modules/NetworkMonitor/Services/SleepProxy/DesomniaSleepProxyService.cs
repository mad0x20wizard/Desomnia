namespace MadWizard.Desomnia.Network.SleepProxy
{
    public class DesomniaSleepProxyService(ushort port, uint? level = null) : SleepProxyService(port)
    {
        public uint FeatureLevel
        {
            get
            {
                if (level is null)
                {
                    if (Properties.FirstOrDefault(pair => pair.Key.Equals("ver", StringComparison.OrdinalIgnoreCase)).Value is string value)
                    {
                        // Prereleases have the features of their numeric release. An absent or
                        // unreadable version only establishes support for the original protocol.

                        if (Version.TryParse(value.Split('-', '+')[0], out var version))
                        {
                            if (version >= new Version(3, 4, 0))
                                return 2;
                        }
                    }

                    return 1;
                }

                return level.Value;
            }
        }
    }
}
