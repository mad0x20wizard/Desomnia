namespace MadWizard.Desomnia.Network.SleepProxy
{
    public class DesomniaSleepProxyService(ushort port, string name = "SleepProxy") : SleepProxyService(port, name)
    {
        public Version? Version
        {
            get
            {
                if (Properties.TryGetValue("ver", out var value))
                {
                    // System.Version represents the numeric release, without prerelease or build metadata.
                    if (Version.TryParse(value.Split('-', '+')[0], out var version))
                        return version;
                }

                return null;
            }
        }
    }
}
