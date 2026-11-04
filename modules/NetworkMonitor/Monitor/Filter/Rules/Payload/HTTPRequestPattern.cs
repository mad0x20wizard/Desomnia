using System.Text.RegularExpressions;

namespace MadWizard.Desomnia.Network.Filter.Rules
{
    public readonly struct HTTPRequestPattern
    {
        public string? Version { get; init; }

        public string? Method { get; init; }

        public string? Host { get; init; }
        public Regex? HostRegex { get; init; }

        public string? Path { get; init; }
        public string? PathPrefix { get; init; }
        public Regex? PathRegex { get; init; }

        public Dictionary<string, string?> Header { get; init; } = [];
        public Dictionary<string, string?> Cookie { get; init; } = [];

        public HTTPRequestPattern()
        {

        }

        public bool Matches(IHTTPFilterContext context)
        {
            if (Method != null && !StringComparer.Ordinal.Equals(Method, context.Method)) return false;
            if (Version != null && !StringComparer.Ordinal.Equals(Version, context.Version)) return false;
            if (Host != null && !StringComparer.OrdinalIgnoreCase.Equals(Host, context.Host)) return false;
            if (HostRegex != null && (context.Host == null || !HostRegex.IsMatch(context.Host))) return false;
            if (Path != null && !StringComparer.Ordinal.Equals(Path, context.Path)) return false;
            if (PathPrefix != null && !context.Path.StartsWith(PathPrefix, StringComparison.Ordinal)) return false;
            if (PathRegex != null && !PathRegex.IsMatch(context.Path)) return false;

            foreach (var header in Header)
                if (!context.Headers.TryGetValue(header.Key, out var values)
                    || header.Value != null && !values.Any(value => StringComparer.Ordinal.Equals(value, header.Value)))
                    return false;

            foreach (var cookie in Cookie)
                if (!context.Cookies.TryGetValue(cookie.Key, out var values)
                    || cookie.Value != null && !values.Any(value => StringComparer.Ordinal.Equals(value, cookie.Value)))
                    return false;

            return true;
        }
    }
}
