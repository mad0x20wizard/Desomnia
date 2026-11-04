using MadWizard.Desomnia.Network.Filter.Rules;
using System.Text.RegularExpressions;

namespace MadWizard.Desomnia.Network.Configuration.Filter
{
    public class HTTPRequestPatternInfo
    {
        public string? Method   { get; set; } // e.g. "GET", "POST", etc.
        public string? Path     { get; set; } // /index.html
        public string? Version  { get; set; } // e.g. "HTTP/1.1", "HTTP/2.0", etc.
        public string? Host     { get; set; } // e.g. "example.com"

        public string? PathPrefix { get; set; }
        public Regex? HostRegex { get; set; }
        public Regex? PathRegex { get; set; }

        public HTTPUserAgentInfo? UserAgent { get; set; }
        public IList<HTTPHeaderInfo> Header { get; set; } = [];

        public IEnumerable<HTTPHeaderInfo>? Headers => Header.Concat(UserAgent != null ? [UserAgent] : []);

        public IList<HTTPCookieInfo> Cookie { get; set; } = [];

        public HTTPRequestPatternInfo()
        {

        }

        public HTTPRequestPatternInfo(HTTPRequestPattern pattern)
        {
            Method     = pattern.Method;
            Path       = pattern.Path;
            Version    = pattern.Version;
            Host       = pattern.Host;
            PathPrefix = pattern.PathPrefix;
            HostRegex  = pattern.HostRegex;
            PathRegex  = pattern.PathRegex;

            foreach (var header in pattern.Header ?? [])
                Header.Add(new() { Name = header.Key, Text = header.Value });

            foreach (var cookie in pattern.Cookie ?? [])
                Cookie.Add(new() { Name = cookie.Key, Value = cookie.Value });
        }

        public bool IsEmpty
        {
            get
            {
                if (Method != null)
                    return false;
                if (Path != null)
                    return false;
                if (Version != null)
                    return false;
                if (Host != null)
                    return false;

                if (PathPrefix != null)
                    return false;
                if (HostRegex != null)
                    return false;
                if (PathRegex != null)
                    return false;

                if (UserAgent != null)
                    return false;

                if (Header.Count > 0)
                    return false;

                if (Cookie.Count > 0)
                    return false;

                return true;
            }
        }

        public class HTTPHeaderInfo
        {
            public HTTPHeaderInfo() { }

            public HTTPHeaderInfo(string text) // <- XML text content
            {
                Text = text;
            }

            public required string Name { get; set; }
            public string? Text { get; set; }
        }

        public class HTTPUserAgentInfo : HTTPHeaderInfo
        {
            public HTTPUserAgentInfo()
            {
                Name = "User-Agent"; // LATER add attributes to HTTPUserAgentInfo
            }

            public HTTPUserAgentInfo(string text) : this() // <- XML text content
            {
                Text = text;
            }
        }

        public class HTTPCookieInfo
        {
            public HTTPCookieInfo() { }

            public HTTPCookieInfo(string value) // <- XML text content
            {
                Value = value;
            }

            public required string Name { get; set; }
            public string? Value { get; set; }
        }

        public static implicit operator HTTPRequestPattern(HTTPRequestPatternInfo info)
        {
            return new()
            {
                Method     = info.Method,
                Path       = info.Path,
                Version    = info.Version,
                Host       = info.Host,
                PathPrefix = info.PathPrefix,
                HostRegex  = info.HostRegex,
                PathRegex  = info.PathRegex,
                Header     = (info.Headers ?? []).ToDictionary(header => header.Name, header => header.Text, StringComparer.OrdinalIgnoreCase),
                Cookie     = info.Cookie.ToDictionary(cookie => cookie.Name, cookie => cookie.Value, StringComparer.Ordinal)
            };
        }
    }
}
