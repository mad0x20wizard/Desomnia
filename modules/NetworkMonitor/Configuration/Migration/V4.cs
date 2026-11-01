using MadWizard.Desomnia.Configuration.Xml;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Xml.Linq;

namespace MadWizard.Desomnia.Network.Configuration.Migration
{
    internal static class V4
    {
        private static readonly HashSet<string> RuleNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "HostFilterRule", "HostRangeFilterRule", "EveryHostFilterRule", "ForeignHostFilterRule",
            "ServiceFilterRule", "PingFilterRule", "HTTPFilterRule", "RequestFilterRule"
        };

        internal static void Run(XDocument configuration)
        {
            var roots = configuration.Descendants().Where(element =>
                Named(element, "NetworkMonitor") || Named(element, "DuoSessionMonitor") || Named(element, "DuoStreamMonitor")).ToArray();
            var elements = roots.SelectMany(root => root.DescendantsAndSelf()).Distinct().ToArray();

            foreach (var rule in elements.Where(element => RuleNames.Contains(element.Name.LocalName)))
                if (rule.AttributeNamed("type") is { } type &&
                    (string.Equals(type.Value.Trim(), "Must", StringComparison.OrdinalIgnoreCase) || type.Value.Trim() == "1"))
                    type.MigrateSetValue("May", reason: "Legacy Must alternatives are now called May; Must now requires every predicate to match.");

            foreach (var element in elements)
            {
                element.AttributeNamed("demandSource")?.MigrateRemove(LogLevel.Information,
                    "DemandSource is retired; demand requests now distinguish both endpoints and protocol.");

                if (Named(element, "Service") || Named(element, "HTTPService"))
                {
                    if (element.AttributeNamed("protocol") is { } protocol &&
                        Enum.TryParse<IPProtocol>(protocol.Value.Replace('|', ','), true, out var value) && value.IsMultiple)
                        protocol.AnnotateMigration(LogLevel.Error,
                            "A service requires one protocol. Split this declaration into separate TCP and UDP services with distinct names.");

                    bool inheritedAlternative = element.Ancestors().TakeWhile(parent => !Named(parent, "SystemMonitor"))
                        .SelectMany(parent => parent.Elements()).Any(rule => RuleNames.Contains(rule.Name.LocalName)
                            && string.Equals(rule.AttributeNamed("type")?.Value, "May", StringComparison.OrdinalIgnoreCase));
                    if (inheritedAlternative)
                        foreach (var exclusion in element.Elements().Where(rule => RuleNames.Contains(rule.Name.LocalName)
                            && (rule.AttributeNamed("type") is null ||
                                rule.AttributeNamed("type")?.Value.Trim() == "0" ||
                                string.Equals(rule.AttributeNamed("type")?.Value.Trim(), "MustNot", StringComparison.OrdinalIgnoreCase))))
                            exclusion.AnnotateMigration(LogLevel.Warning,
                                "This service-local exclusion is now a direct veto. Previously an inherited alternative could bypass it; the new veto semantics are retained.");
                }
            }
        }

        private static bool Named(XElement element, string name) => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);
    }
}
