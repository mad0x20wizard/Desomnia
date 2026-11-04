using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using System.Text.RegularExpressions;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class HTTPRequestPatternInfoTests
{
    [Fact]
    public void CopyPreservesEveryPredicateAndRegexConfiguration()
    {
        var pattern = new HTTPRequestPattern
        {
            Method = "GET",
            Version = "HTTP/1.1",
            Host = "example.test",
            Path = "/Private",
            PathPrefix = "/Pri",
            HostRegex = new Regex("^EXAMPLE[.]TEST$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)),
            PathRegex = new Regex("^/Private$", RegexOptions.NonBacktracking, TimeSpan.FromSeconds(2)),
            Header = new(StringComparer.OrdinalIgnoreCase) { ["User-Agent"] = "test-client", ["X-Access"] = null },
            Cookie = new(StringComparer.Ordinal) { ["session"] = "valid", ["present"] = null }
        };

        var info = new HTTPRequestPatternInfo(pattern);
        HTTPRequestPattern copy = info;

        Assert.False(info.IsEmpty);
        Assert.Equal(pattern.Method, copy.Method);
        Assert.Equal(pattern.Version, copy.Version);
        Assert.Equal(pattern.Host, copy.Host);
        Assert.Equal(pattern.Path, copy.Path);
        Assert.Equal(pattern.PathPrefix, copy.PathPrefix);
        Assert.Same(pattern.HostRegex, copy.HostRegex);
        Assert.Same(pattern.PathRegex, copy.PathRegex);
        Assert.Equal(pattern.Header, copy.Header);
        Assert.Equal(pattern.Cookie, copy.Cookie);
        Assert.True(copy.Header.ContainsKey("user-agent"));
        Assert.False(copy.Cookie.ContainsKey("Session"));

        Assert.Null(info.UserAgent);
        Assert.Equal("test-client", Assert.Single(info.Header, header => header.Name == "User-Agent").Text);
        Assert.Null(Assert.Single(info.Header, header => header.Name == "X-Access").Text);
        Assert.Null(Assert.Single(info.Cookie, cookie => cookie.Name == "present").Value);

        Assert.Matches(copy.HostRegex!, "example.test");
        Assert.Equal(RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, copy.HostRegex!.Options);
        Assert.Equal(TimeSpan.FromSeconds(1), copy.HostRegex.MatchTimeout);
        Assert.Equal(RegexOptions.NonBacktracking, copy.PathRegex!.Options);
        Assert.Equal(TimeSpan.FromSeconds(2), copy.PathRegex.MatchTimeout);
    }

    [Fact]
    public void CopiesHaveIndependentHeaderAndCookieEntries()
    {
        var pattern = new HTTPRequestPattern
        {
            Header = new() { ["X-Access"] = "original" },
            Cookie = new() { ["session"] = "original" }
        };
        var first = new HTTPRequestPatternInfo(pattern);
        var second = new HTTPRequestPatternInfo(pattern);

        first.Header[0].Text = "changed";
        first.Cookie[0].Value = "changed";
        first.Header.Add(new() { Name = "X-New" });
        first.Cookie.Clear();

        Assert.Equal("original", pattern.Header["X-Access"]);
        Assert.Equal("original", pattern.Cookie["session"]);
        Assert.Equal("original", Assert.Single(second.Header).Text);
        Assert.Equal("original", Assert.Single(second.Cookie).Value);

        HTTPRequestPattern copy = second;
        copy.Header.Clear();
        copy.Cookie.Clear();

        Assert.Single(second.Header);
        Assert.Single(second.Cookie);
    }

    [Fact]
    public void DefaultAndEmptyPatternsProduceEmptyDefinitions()
    {
        foreach (var pattern in new[] { default(HTTPRequestPattern), new HTTPRequestPattern() })
        {
            var info = new HTTPRequestPatternInfo(pattern);
            HTTPRequestPattern copy = info;

            Assert.True(info.IsEmpty);
            Assert.Empty(info.Header);
            Assert.Empty(info.Cookie);
            Assert.Empty(copy.Header);
            Assert.Empty(copy.Cookie);
        }
    }
}
