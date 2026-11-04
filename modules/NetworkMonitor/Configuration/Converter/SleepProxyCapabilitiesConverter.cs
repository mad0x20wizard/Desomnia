using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using System.ComponentModel;
using System.Globalization;

namespace MadWizard.Desomnia.Network.Configuration.Converter
{
    public sealed class SleepProxyCapabilitiesConverter : TypeConverter
    {
        public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType)
            => sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        {
            if (value is not string text)
                return base.ConvertFrom(context, culture, value);

            text = text.Trim();

            if (text.Length == 0)
                return null;

            if (text.EndsWith(';'))
                text = text[..^1].TrimEnd();

            if (text == "*")
            {
                return SleepProxyCapabilities.FromConfiguration(new Dictionary<string, ushort?>(), wildcard: true);
            }

            Dictionary<string, ushort?> versions = [with(StringComparer.OrdinalIgnoreCase)];

            foreach (string entry in text.Split(';', StringSplitOptions.TrimEntries))
            {
                string key = "ext";

                foreach (string segment in entry.Split(':', StringSplitOptions.TrimEntries))
                {
                    var parts = segment.Split('=', 2, StringSplitOptions.TrimEntries);
                    string name = parts[0];

                    if (name.Length == 0 || name.Any(character => character < 0x21 || character > 0x7e || character is '*' or ';'))
                        throw new FormatException("Expected a Sleep Proxy extension name.");

                    ushort? version = null;

                    if (parts.Length == 2)
                    {
                        if (!ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort number) || number == 0)
                            throw new FormatException($"Expected one positive version for Sleep Proxy extension '{name}'.");

                        version = number;
                    }

                    // An optional ext=version entry pins the framework itself. Other names
                    // are relative to it; each colon adds another level to the same path.
                    if (!name.Equals("ext", StringComparison.OrdinalIgnoreCase) || key != "ext")
                        key += ":" + name;

                    if (versions.TryGetValue(key, out var previous) && previous != null && version != null && previous != version)
                        throw new FormatException($"Conflicting versions for Sleep Proxy extension '{key}'.");

                    // Repeated parents can share a path. An explicit version takes precedence
                    // over an omitted version, regardless of the order of the declarations.
                    if (version != null || !versions.ContainsKey(key))
                        versions[key] = version;
                }
            }

            versions.TryAdd("ext", null);

            return SleepProxyCapabilities.FromConfiguration(versions);
        }
    }
}
