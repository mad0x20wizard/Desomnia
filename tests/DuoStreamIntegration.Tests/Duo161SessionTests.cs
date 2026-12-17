using Autofac.Features.OwnedInstances;
using MadWizard.Desomnia.Service.Duo;
using MadWizard.Desomnia.Service.Duo.Sunshine.Watch;
using MadWizard.Desomnia.Session;
using MadWizard.Desomnia.Session.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static DuoStreamIntegration.Tests.DuoTestSupport;

namespace DuoStreamIntegration.Tests;

public sealed class Duo161SessionTests
{
    [Theory, Trait("Issue", "5")]
    [InlineData(true, "Headless", "player", null, false, true)]
    [InlineData(false, "Headless", "player", null, false, true)]
    [InlineData(true, "Headless", "player", null, true, false)]
    [InlineData(false, "Headless", "player", null, true, false)]
    [InlineData(true, "Headless", "someoneElse", null, false, false)]
    [InlineData(false, "Headless", "someoneElse", null, false, false)]
    [InlineData(true, "Console", "player", null, false, false)]
    [InlineData(false, "Disconnected", "player", null, false, false)]
    [InlineData(true, "RDP-Tcp#1", "player", "Player", true, true)]
    [InlineData(false, "RDP-Tcp#1", "player", "Player", true, true)]
    [InlineData(false, "RDP-Tcp#1", "player", "OtherClient", false, false)]
    [InlineData(false, "RDP-Tcp#1", "someoneElse", "Player", false, false)]
    public void Sessions_are_claimed_only_when_the_instance_is_identifiable(
        bool sessionFirst, string station, string user, string? client, bool sharedUser, bool expected)
    {
        using var session = Duo161Transport.Session(station, user, client);
        using var watch = new SessionWatch(session)
        {
            Session = session,
            CreateAnyProcessWatch = _ => throw new InvalidOperationException("No process metrics configured."),
            CreateProcessWatch = _ => throw new InvalidOperationException("No process watches configured.")
        };
        using var first = Instance();
        using var second = new DuoInstance("Other", Settings("Other", sharedUser ? "player" : "other"), new() { Name = "Other" });
        var manager = new ControlledManager();
        var watcher = Watcher(manager);
        var context = Context(manager, watcher, first, second);
        using var duo = Monitor(new FakeDuoService(), _ => new Owned<DuoServiceContext>(context, context));
        using var sessions = new SessionMonitor(new(), null!) { Logger = NullLogger<SessionMonitor>.Instance, Scope = null! };
        using var adapter = new SessionWatchAdapter(new()) { DuoSessionMonitor = duo, SessionMonitor = sessions };
        adapter.Attach();

        if (sessionFirst) sessions.StartTracking(watch);
        duo.Startup();
        if (!sessionFirst) sessions.StartTracking(watch);

        Assert.Equal(expected, first.Contains(watch));
        Assert.DoesNotContain(watch, second);
        if (expected) Assert.True(watch.Watch.IsYield);

        sessions.StopTracking(watch);
        Assert.DoesNotContain(watch, first);
    }

    [Fact, Trait("Issue", "5")]
    public void Headless_session_keeps_stop_notification_deferred_until_logoff()
    {
        using var session = Duo161Transport.Session();
        using var watch = new SessionWatch(session)
        {
            Session = session,
            CreateAnyProcessWatch = _ => throw new InvalidOperationException(),
            CreateProcessWatch = _ => throw new InvalidOperationException()
        };
        using var instance = Instance();
        var manager = new ControlledManager { OnQuery = (_, _) => Task.FromResult(true) };
        var watcher = Watcher(manager);
        var context = Context(manager, watcher, instance);
        using var duo = Monitor(new FakeDuoService(), _ => new Owned<DuoServiceContext>(context, context));
        using var sessions = new SessionMonitor(new(), null!) { Logger = NullLogger<SessionMonitor>.Instance, Scope = null! };
        using var adapter = new SessionWatchAdapter(new()) { DuoSessionMonitor = duo, SessionMonitor = sessions };
        adapter.Attach();
        duo.Startup();
        sessions.StartTracking(watch);
        Assert.Contains(watch, instance);
        var stops = 0;
        watcher.StatusChanged += (_, args) => { if (!args.Status) stops++; };

        watcher.Publish(instance, false);
        Assert.False(instance.IsRunning);
        Assert.Equal(0, stops);

        sessions.StopTracking(watch);
        Assert.Equal(1, stops);
    }
}
