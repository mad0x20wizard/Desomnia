using MadWizard.Desomnia.Configuration.Xml;
using MadWizard.Desomnia.Network.Configuration.Migration;
using Microsoft.Extensions.Logging;
using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class FilterMigrationTests
{
    [Fact]
    public void LegacyAlternativesMigrateOnlyWithinNetworkAndDuoConfiguration()
    {
        var document = XDocument.Parse("""
            <SystemMonitor xmlns="urn:test">
              <HostFilterRule type="Must" />
              <NetworkMonitor demandSource="Host">
                <HostFilterRule type="Must" />
                <RemoteHost demandSource="Service">
                  <ServiceFilterRule type="1" protocol="TCP|UDP" />
                  <Service name="HTTP" protocol="TCP" demandSource="Endpoint">
                    <HTTPFilterRule type="mUsT"><RequestFilterRule type="Must" /></HTTPFilterRule>
                    <HostFilterRule type="MustNot" />
                    <HostFilterRule />
                  </Service>
                </RemoteHost>
              </NetworkMonitor>
              <DuoSessionMonitor><Instance><HostFilterRule type="Must" /></Instance></DuoSessionMonitor>
              <DuoStreamMonitor><Instance><HostFilterRule type="Must" /></Instance></DuoStreamMonitor>
            </SystemMonitor>
            """);
        V4.Run(document);
        Assert.Equal("Must", document.Root!.Elements().First().Attribute("type")!.Value);
        Assert.Equal(6, document.Descendants().Attributes("type").Count(a => a.Value == "May"));
        Assert.Empty(document.Descendants().Attributes("demandSource"));
        var notes = Notes(document);
        Assert.Equal(3, notes.Count(n => n.Level == LogLevel.Information && n.Message.Contains("DemandSource")));
        Assert.DoesNotContain(notes, n => n.Level >= LogLevel.Error);
        var migrated = document.ToString();
        V4.Run(document);
        Assert.Equal(migrated, document.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("MustNot")]
    [InlineData("0")]
    public void AmbiguousServiceExclusionWarnsAndRetainsTheVeto(string? type)
    {
        var document = XDocument.Parse("""
            <SystemMonitor><NetworkMonitor>
              <HostFilterRule type="Must" />
              <LocalHost><Service name="SSH" protocol="TCP"><HostFilterRule /></Service></LocalHost>
            </NetworkMonitor></SystemMonitor>
            """);
        var exclusion = document.Descendants("Service").Single().Element("HostFilterRule")!;
        if (type is not null) exclusion.SetAttributeValue("type", type);
        V4.Run(document);
        Assert.Equal(type, exclusion.Attribute("type")?.Value);
        var warning = Assert.Single(Notes(document), n => n.Level == LogLevel.Warning);
        Assert.Contains("direct veto", warning.Message);
    }

    [Theory]
    [InlineData("Service", "TCP|UDP")]
    [InlineData("HTTPService", "TCP, UDP")]
    public void CombinedWatchedProtocolsRequireManualCorrection(string element, string protocol)
    {
        var document = XDocument.Parse($"""
            <SystemMonitor><NetworkMonitor><LocalHost>
              <{element} name="Both" protocol="{protocol}" />
              <ServiceFilterRule type="Must" protocol="TCP|UDP" />
            </LocalHost></NetworkMonitor></SystemMonitor>
            """);
        V4.Run(document);
        var error = Assert.Single(Notes(document), n => n.Level == LogLevel.Error);
        Assert.Contains("separate TCP and UDP services", error.Message);
        Assert.Equal("May", document.Descendants("ServiceFilterRule").Single().Attribute("type")!.Value);
    }

    // The core intentionally keeps migration reporting internal; inspect its existing
    // test seam here without extending the production API for another test assembly.
    private static (LogLevel Level, string Message)[] Notes(XDocument document)
    {
        var take = typeof(XMigrationExtensions).GetMethod("TakeMigrationAnnotations", BindingFlags.NonPublic | BindingFlags.Static)!;
        return ((IEnumerable)take.Invoke(null, [document])!).Cast<object>().Select(note =>
            ((LogLevel)note.GetType().GetProperty("Level")!.GetValue(note)!,
             (string)note.GetType().GetProperty("Message")!.GetValue(note)!)).ToArray();
    }
}
