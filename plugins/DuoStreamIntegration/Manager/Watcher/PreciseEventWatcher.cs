using System.Diagnostics.Eventing.Reader;

namespace MadWizard.Desomnia.Service.Duo.Manager.Watcher
{
    /**
     * Since Version 1.6.1 Duo writes the name of the instance unambiguously to the EventLog.
     */
    internal class PreciseEventWatcher : EventWatcher
    {
        internal new static readonly Version MinVersion = new(1, 6, 1);

        protected override EventLogQuery CreateQuery()
        {
            var eventPaths = string.Join(" or ", Enum.GetValues<DuoEventID>().Select(id => "EventID=" + (int)id));

            var xpath = $"*[System[Provider[@Name='Duo'] and ({eventPaths})]]";

            return new EventLogQuery("Duo", PathType.LogName, xpath); // Events are now written to dedicated event log "Duo"
        }

        protected override DuoInstance FindInstance(IEnumerable<DuoInstance> instances, EventRecord record)
        {
            // Data[0] is the human-readable message; Data[1] is the instance name.
            // Do not infer identity from message text or other event properties.
            var properties = record.Properties;
            if (properties.Count < 2 || properties[1].Value is not string name || string.IsNullOrWhiteSpace(name))
                throw new KeyNotFoundException("Duo event does not identify a known instance.");

            var matches = instances.Where(instance => instance.Name == name).ToArray();

            return matches.Length switch
            {
                1 => matches[0],
                0 => throw new KeyNotFoundException("Duo event does not identify a known instance."),
                _ => throw new AmbiguousInstanceNameException([.. matches.Select(instance => instance.Name)])
            };
        }
    }
}