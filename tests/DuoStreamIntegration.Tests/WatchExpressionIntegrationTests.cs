using Autofac.Features.OwnedInstances;
using MadWizard.Desomnia;
using MadWizard.Desomnia.Configuration;
using MadWizard.Desomnia.Events;
using MadWizard.Desomnia.Network;
using MadWizard.Desomnia.Network.Watch;
using MadWizard.Desomnia.Processes;
using MadWizard.Desomnia.Processes.Configuration;
using MadWizard.Desomnia.Processes.Manager;
using MadWizard.Desomnia.Service.Duo;
using MadWizard.Desomnia.Service.Duo.Configuration;
using MadWizard.Desomnia.Service.Duo.Session.Strategy;
using MadWizard.Desomnia.Service.Duo.Sunshine;
using MadWizard.Desomnia.Session;
using MadWizard.Desomnia.Session.Configuration;
using MadWizard.Desomnia.Session.Manager;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections;
using System.Diagnostics;
using Xunit;

namespace DuoStreamIntegration.Tests;

public sealed class WatchExpressionIntegrationTests
{
    [Fact]
    public async Task SessionWatcher_reports_detachment_without_changing_running_state()
    {
        using var instance = Instance("Input");
        instance.IsRunning = true;
        using var watch = Session(new TestSession());
        instance.StartTracking(watch);
        await using var run = new WatchRun(new MadWizard.Desomnia.Service.Duo.Manager.Watcher.SessionWatcher(), instance);

        instance.StopTracking(watch);
        var detached = await run.Next();
        Assert.Same(instance, detached.Instance);
        Assert.Null(detached.IsRunning);
        Assert.True(instance.IsRunning);
    }

    [Fact]
    public async Task Session_restart_does_not_repeat_started_actions()
    {
        using var instance = Instance("Input");
        var manager = new ControlledManager();
        manager.SetState(instance, true);
        var watcher = DuoTestSupport.Watcher(manager);
        using var context = DuoTestSupport.Context(manager, watcher, instance);
        await DuoTestSupport.StartContext(context);
        var started = 0;
        var stopped = 0;
        instance.Started += _ => { started++; return Task.CompletedTask; };
        instance.Stopped += _ => { stopped++; return Task.CompletedTask; };

        ControlledWatcher.SetSession(instance, new TestSession());
        await watcher.SignalAsync(instance);
        ControlledWatcher.SetSession(instance, null);
        await watcher.SignalAsync(instance);
        ControlledWatcher.SetSession(instance, new TestSession());
        await watcher.SignalAsync(instance);

        Assert.True(instance.IsRunning);
        Assert.Equal(0, started);
        Assert.Equal(0, stopped);
    }

    [Fact]
    public async Task Logout_does_not_wait_for_the_instance_stop_action()
    {
        var info = new DuoInstanceWatchInfo
        {
            Name = "Player", Watch = new WatchExpression("Input"), WatchStreamTraffic = false,
            OnLogout = new ScheduledActionInfo("stop", null, TimeSpan.Zero)
        };
        using var instance = new DuoInstance("Player", DuoTestSupport.Settings(), info);
        var manager = new ControlledManager();
        var watcher = DuoTestSupport.Watcher(manager);
        var stopEntered = DuoTestSupport.Signal();
        var releaseStop = DuoTestSupport.Signal();
        var stateChanged = DuoTestSupport.Signal();
        using var sessions = new SessionMonitor(new SessionMonitorConfig(), new FakeSessionManager())
        {
            Logger = NullLogger<SessionMonitor>.Instance, Scope = null!
        };
        var context = DuoTestSupport.Context(manager, watcher, instance);
        using var duo = DuoTestSupport.Monitor(new FakeDuoService(), _ => new Owned<DuoServiceContext>(context, context));
        using var adapter = new MadWizard.Desomnia.Service.Duo.Session.SessionWatchAdapter(new SessionMonitorConfig())
        {
            SessionMonitor = sessions, DuoSessionMonitor = duo, Strategy = new RemoteClientStrategy()
        };
        adapter.Attach();
        var tracked = DuoTestSupport.Signal();
        duo.TrackingStarted += (_, _) => tracked.TrySetResult();
        duo.Startup();
        await tracked.Task.WaitAsync(DuoTestSupport.TestTimeout);
        using var watch = Session(new TestSession());
        sessions.StartTracking(watch);
        manager.SetState(instance, true);
        await watcher.SignalAsync(instance, true);
        manager.OnChange = async (target, running, token) =>
        {
            stopEntered.TrySetResult();
            await releaseStop.Task.WaitAsync(token);
            manager.SetState(target, running);
            sessions.StopTracking(watch);
            await watcher.SignalAsync(target, running);
            stateChanged.TrySetResult();
        };

        var logout = ((IEventSystem)watch)[nameof(SessionWatch.Logout)].TriggerEventAsync();
        try
        {
            await logout.WaitAsync(DuoTestSupport.TestTimeout);
            await stopEntered.Task.WaitAsync(DuoTestSupport.TestTimeout);
            Assert.NotNull(instance.Session);
            Assert.Equal(1, manager.Stops);
        }
        finally { releaseStop.TrySetResult(); }
        await stateChanged.Task.WaitAsync(DuoTestSupport.TestTimeout);
        Assert.Null(instance.Session);
        Assert.DoesNotContain(watch, instance);
    }

    [Fact]
    public void Adapter_configures_session_watches_and_detaches_when_instance_is_untracked()
    {
        using var instance = Instance("Input");
        using var sessions = new SessionMonitor(new SessionMonitorConfig(), new FakeSessionManager())
        {
            Logger = NullLogger<SessionMonitor>.Instance, Scope = null!
        };
        using var duo = DuoTestSupport.Monitor(new FakeDuoService(), _ => throw new InvalidOperationException());
        using var adapter = new MadWizard.Desomnia.Service.Duo.Session.SessionWatchAdapter(new SessionMonitorConfig())
        {
            SessionMonitor = sessions, DuoSessionMonitor = duo, Strategy = new RemoteClientStrategy()
        };
        adapter.Attach();
        duo.StartTracking(instance);
        using var watch = Session(new TestSession());
        sessions.StartTracking(watch);

        Assert.NotNull(instance.Session);
        Assert.True(watch.Watch.IsYield);
        duo.StopTracking(instance);
        Assert.Empty(instance);
        Assert.Contains(watch, sessions);
    }
    [Fact]
    public void StreamTrafficIsSuppliedOnlyByAChildNetworkServiceWatch()
    {
        var withoutWatch = Instance("StreamTraffic");
        AttachYieldingSession(withoutWatch);

        Assert.Throws<InvalidOperationException>(() => withoutWatch.Inspect(TimeSpan.FromSeconds(1)).ToArray());

        var instance = Instance("StreamTraffic");
        AttachYieldingSession(instance);
        var network = new TestNetworkServiceWatch { Filter = new(() => throw new InvalidOperationException("This test must not evaluate packet filters.")), Parser = null! };
        instance.StartTracking(network);

        Assert.Empty(instance.Inspect(TimeSpan.FromSeconds(1)));

        network.HasTraffic = true;

        Assert.Single(instance.Inspect(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task NetworkServiceDemandIsForwardedAsDemandOnly()
    {
        using var instance = Instance("Input");
        var usages = 0;
        var demands = 0;

        instance.Usage += _ => { usages++; return Task.CompletedTask; };
        instance.Demand += _ => { demands++; return Task.CompletedTask; };

        await instance.NetworkServiceWatch_Demand(new Event("Demand"));

        Assert.Equal(0, usages);
        Assert.Equal(1, demands);
        Assert.False(instance.IsIdle);
    }

    [Fact]
    public void YieldingSessionIsSynchronizedFromTheFinalDuoResult()
    {
        var session = new TestSession { CurrentIdleTime = TimeSpan.Zero };
        var watch = Session(session);
        watch.ApplyConfiguration(new SessionMonitorConfig(), new DuoInstanceWatchInfo
        {
            Name = "Player",
            Watch = WatchExpression.Yield,
            //MaxLastInputTime = TimeSpan.FromMinutes(5),
        });

        var usages = 0;
        var idles = 0;
        watch.Usage += _ => { usages++; return Task.CompletedTask; };
        watch.Idle += _ => { idles++; return Task.CompletedTask; };

        // Yield produces transport usage, but automatic SessionWatch events are suppressed.
        Assert.Single(watch.Inspect(TimeSpan.FromSeconds(1)));
        Assert.Equal(0, usages);
        Assert.Equal(0, idles);

        var instance = Instance("Input");
        instance.StartTracking(watch);

        Assert.Single(instance.Inspect(TimeSpan.FromSeconds(1)));
        Assert.False(watch.IsIdle);
        Assert.Equal(1, usages);

        session.CurrentIdleTime = TimeSpan.FromMinutes(10);

        Assert.Empty(instance.Inspect(TimeSpan.FromSeconds(1)));
        Assert.True(watch.IsIdle);
        Assert.Equal(1, idles);
    }

    [Fact]
    public void DuoEvaluatesProcessSessionAndStreamMetricsTogether()
    {
        var process = new TestProcess { Cpu = TimeSpan.Zero };
        var session = new TestSession(process) { CurrentIdleTime = TimeSpan.Zero };
        var watch = Session(session);
        var sessionConfig = new SessionMonitorConfig();

        watch.ApplyConfiguration(sessionConfig, new SessionWatchInfo
        {
            Watch = new WatchExpression("CPU and Input"),
            MinCPU = new ProcessingThreshold(TimeSpan.FromMilliseconds(10)),
            //MaxLastInputTime = TimeSpan.FromMinutes(5),
        });

        var duoConfig = new DuoInstanceWatchInfo
        {
            Name = "Player",
            Watch = new WatchExpression("and StreamTraffic"),
            WatchStreamTraffic = false,
        };
        var instance = new DuoInstance("Player", DuoTestSupport.Settings(), duoConfig);
        instance.Watch = watch.Watch << instance.Info.Watch;
        watch.ApplyConfiguration(sessionConfig, duoConfig with { Watch = WatchExpression.Yield, OnIdle = null });
        instance.StartTracking(watch);

        var network = new TestNetworkServiceWatch { HasTraffic = true, Filter = new(() => throw new InvalidOperationException("This test must not evaluate packet filters.")), Parser = null! };
        instance.StartTracking(network);

        Assert.Empty(instance.Inspect(TimeSpan.FromSeconds(1)));

        process.Cpu = TimeSpan.FromMilliseconds(100);

        var usage = Assert.IsType<DuoSessionUsage>(Assert.Single(instance.Inspect(TimeSpan.FromSeconds(1))));
        Assert.True(usage.Metrics["CPU"]);
        Assert.True(usage.Metrics["Input"]);
        Assert.True(usage.Metrics["StreamTraffic"]);

        network.HasTraffic = false;
        process.Cpu = TimeSpan.FromMilliseconds(200);

        Assert.Empty(instance.Inspect(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void SessionZeroThresholdReplacesInheritedThresholdAndStillSuppliesTheMetric()
    {
        var process = new TestProcess { Cpu = TimeSpan.Zero };
        var session = new TestSession(process) { CurrentIdleTime = TimeSpan.Zero };
        var watch = Session(session);
        var config = new SessionMonitorConfig();

        watch.ApplyConfiguration(config, new SessionWatchInfo
        {
            Watch = new WatchExpression("CPU"),
            MinCPU = new ProcessingThreshold(TimeSpan.FromMinutes(1)),
        });
        watch.ApplyConfiguration(config, new SessionWatchInfo
        {
            MinCPU = new ProcessingThreshold(TimeSpan.Zero),
        });

        var usage = Assert.IsType<SessionUsage>(Assert.Single(watch.Inspect(TimeSpan.FromSeconds(1))));

        Assert.True(usage.Metrics["CPU"]);
        Assert.Equal(TimeSpan.Zero, usage.Metrics?.Processor?.Time);
    }

    private static DuoInstance Instance(string expression)
    {
        var info = new DuoInstanceWatchInfo
        {
            Name = "Player",
            Watch = new WatchExpression(expression),
            WatchStreamTraffic = false,
        };
        return new DuoInstance("Player", DuoTestSupport.Settings(), info) { Watch = info.Watch };
    }

    private static void AttachYieldingSession(DuoInstance instance)
    {
        var session = new TestSession { CurrentIdleTime = TimeSpan.Zero };
        var watch = Session(session);

        watch.ApplyConfiguration(new SessionMonitorConfig(), new SessionWatchInfo
        {
            Watch = WatchExpression.Yield,
        });
        instance.StartTracking(watch);
    }

    private static SessionWatch Session(TestSession session) => new(session)
    {
        Session = session,
        WatchRemote = true, // DuoServiceContext enables inspection of associated remote sessions.
        CreateAnyProcessWatch = metrics => new AnySessionProcessWatch
        {
            Manager = session,
            MetricsWatch = new ProcessMetricsWatch(metrics),
        },
        CreateProcessWatch = _ => throw new InvalidOperationException("No process resources configured."),
    };

    private sealed class TestNetworkServiceWatch() : NetworkServiceWatch(new SunshineService("Player", 47989) { Properties = new Dictionary<string, string>() })
    {
        public bool HasTraffic { get; set; }

        protected override IEnumerable<UsageToken> InspectResource(TimeSpan interval)
        {
            if (HasTraffic)
                yield return new NetworkServiceUsage(Service, 1);
        }
    }

    private sealed class TestSession(params IProcess[] processes) : ISession
    {
        private readonly IReadOnlyList<IProcess> _processes = processes;

        public TimeSpan? CurrentIdleTime { get; set; }

        public uint Id => 1;
        public string UserName => "player";
        public string? ClientName => "Player";
        public bool IsConnected => true;
        public bool IsConsoleConnected => false;
        public bool IsRemoteConnected => true;
        public bool IsAdministrator => false;
        public bool IsUser => true;
        public bool? IsLocked => false;
        public TimeSpan? IdleTime => CurrentIdleTime;
        public DateTime? LastInputTime => CurrentIdleTime is TimeSpan idle ? DateTime.Now - idle : null;
        public IProcess this[int pid] => _processes.Single(process => process.Id == pid);

        public Task Disconnect() => Task.CompletedTask;
        public Task Logoff() => Task.CompletedTask;
        public Task Lock() => Task.CompletedTask;
        public IProcess LaunchProcess(ProcessStartInfo info) => throw new NotSupportedException();
        public IEnumerator<IProcess> GetEnumerator() => _processes.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public event EventHandler LoggedOff { add { } remove { } }
        public event EventHandler Locked { add { } remove { } }
        public event EventHandler Unlocked { add { } remove { } }
        public event EventHandler Connected { add { } remove { } }
        public event EventHandler Disconnected { add { } remove { } }
        public event EventHandler<IProcess> ProcessStarted { add { } remove { } }
        public event EventHandler<IProcess> ProcessStopped { add { } remove { } }
    }

    private sealed class TestProcess : IProcess
    {
        public TimeSpan? Cpu { get; set; }

        public int Id => 1;
        public int SessionId => 1;
        public string Name => "game";
        public string? ImagePath => null;
        public TimeSpan? ProcessorTime => Cpu;
        public IProcess? Parent => null;
        public bool HasStopped => false;
        public Process Native => throw new NotSupportedException();

        public Task Stop(TimeSpan timeout = default) => Task.CompletedTask;
        public event EventHandler Stopped { add { } remove { } }
        public void Dispose() { }
    }
}
