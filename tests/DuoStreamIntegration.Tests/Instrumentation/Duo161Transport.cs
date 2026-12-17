using HarmonyLib;
using MadWizard.Desomnia.Service.Duo.Manager.Watcher;
using MadWizard.Desomnia.Session.Manager;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.CompilerServices;

namespace DuoStreamIntegration.Tests;

// Replace only native event-log/WTS I/O for registered test objects.
internal static class Duo161Transport
{
    internal static readonly ConditionalWeakTable<EventLogWatcher, EventLogState> EventLogs = new();
    internal static readonly ConditionalWeakTable<TerminalServicesSession, SessionData> Sessions = new();

    static Duo161Transport()
    {
        var harmony = new Harmony("Desomnia.Duo.Tests.Duo161Transport");
        void Patch(Type type, string property, string prefix, bool setter = false) =>
            harmony.Patch(setter ? AccessTools.PropertySetter(type, property) : AccessTools.PropertyGetter(type, property),
                prefix: new HarmonyMethod(typeof(Duo161Transport), prefix));

        Patch(typeof(EventLogWatcher), nameof(EventLogWatcher.Enabled), nameof(SetEnabled), setter: true);
        harmony.Patch(AccessTools.Method(typeof(EventLogWatcher), "Dispose", [typeof(bool)]),
            prefix: new HarmonyMethod(typeof(Duo161Transport), nameof(DisposeEventLog)));
        Patch(typeof(TerminalServicesSession), nameof(TerminalServicesSession.SessionName), nameof(GetSessionName));
        Patch(typeof(TerminalServicesSession), nameof(TerminalServicesSession.UserName), nameof(GetUserName));
        Patch(typeof(TerminalServicesSession), nameof(TerminalServicesSession.ClientName), nameof(GetClientName));
        Patch(typeof(TerminalServicesSession), nameof(TerminalServicesSession.IsRemoteConnected), nameof(GetRemoteConnected));
        Patch(typeof(TerminalServicesSession), nameof(TerminalServicesSession.IsConsoleConnected), nameof(GetConsoleConnected));
    }

    internal static TerminalServicesSession Session(string station = "Headless", string user = "player", string? client = null)
    {
        var session = new TerminalServicesSession { Id = 42, Manager = null! };
        Sessions.Add(session, new(station, user, client));
        return session;
    }

    internal static EventLogRecord Record(int id, params string[] properties)
    {
        var record = (EventLogRecord)RuntimeHelpers.GetUninitializedObject(typeof(EventLogRecord));
        GC.SuppressFinalize(record);
        WindowsMocks.Records.Add(record, new(id, properties));
        return record;
    }

    private static bool SetEnabled(EventLogWatcher __instance, bool __0)
    {
        if (!EventLogs.TryGetValue(__instance, out var state)) return true;
        state.Enabled = __0;
        return false;
    }

    private static bool DisposeEventLog(EventLogWatcher __instance)
    {
        if (!EventLogs.TryGetValue(__instance, out var state)) return true;
        state.Enabled = false;
        return false;
    }

    private static bool GetSessionName(TerminalServicesSession __instance, ref string __result)
    {
        if (!Sessions.TryGetValue(__instance, out var data)) return true;
        __result = data.Station;
        return false;
    }

    private static bool GetUserName(TerminalServicesSession __instance, ref string __result)
    {
        if (!Sessions.TryGetValue(__instance, out var data)) return true;
        __result = data.User;
        return false;
    }

    private static bool GetClientName(TerminalServicesSession __instance, ref string? __result)
    {
        if (!Sessions.TryGetValue(__instance, out var data)) return true;
        __result = data.Client;
        return false;
    }

    private static bool GetRemoteConnected(TerminalServicesSession __instance, ref bool __result)
    {
        if (!Sessions.TryGetValue(__instance, out var data)) return true;
        __result = data.Client is not null;
        return false;
    }

    private static bool GetConsoleConnected(TerminalServicesSession __instance, ref bool __result)
    {
        if (!Sessions.TryGetValue(__instance, out var data)) return true;
        __result = data.Station == "Console";
        return false;
    }

    internal sealed record SessionData(string Station, string User, string? Client);
    internal sealed class EventLogState { public bool Enabled { get; set; } }
}

internal sealed class PreciseWatcherProbe : PreciseEventWatcher
{
    private readonly EventLogWatcher _native;
    private readonly Duo161Transport.EventLogState _state = new();

    public PreciseWatcherProbe()
    {
        _native = (EventLogWatcher)AccessTools.Field(typeof(EventWatcher), "_watcher").GetValue(this)!;
        Duo161Transport.EventLogs.Add(_native, _state);
    }

    public bool Enabled => _state.Enabled;
    public MadWizard.Desomnia.Service.Duo.DuoInstance Resolve(
        IEnumerable<MadWizard.Desomnia.Service.Duo.DuoInstance> instances, params string[] properties)
    {
        using var record = Duo161Transport.Record(1003, properties);
        return FindInstance(instances, record);
    }

    public void Publish(int id, params string[] properties)
    {
        if (!Enabled) throw new InvalidOperationException("The event watcher is not subscribed.");
        var record = Duo161Transport.Record(id, properties);
        var args = (EventRecordWrittenEventArgs)AccessTools.Constructor(typeof(EventRecordWrittenEventArgs),
            [typeof(EventLogRecord)]).Invoke([record]);
        var handlers = (EventHandler<EventRecordWrittenEventArgs>?)AccessTools.Field(typeof(EventLogWatcher),
            "EventRecordWritten").GetValue(_native);
        handlers?.Invoke(_native, args);
    }
}
