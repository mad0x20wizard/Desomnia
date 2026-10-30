using MadWizard.Desomnia.Events;
using Xunit;

namespace MadWizard.Desomnia.Tests.Engine;

public class ActionCancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Token_injection_preserves_context_arguments_and_defaults()
    {
        using var actor = new Actor();
        using var foreign = new CancellationTokenSource();
        var notification = new Event();
        notification.AddContext(foreign.Token);

        Assert.True(await actor.TryHandleEventAction(notification, new JSEventAction("capture", ["argument"])));

        Assert.Same(notification, actor.Notification);
        Assert.Equal("argument", actor.Value);
        Assert.Equal(42, actor.Number);
        Assert.True(actor.Token.CanBeCanceled);
        Assert.Equal(actor.Token, actor.OtherToken);
        Assert.NotEqual(foreign.Token, actor.Token);
        foreign.Cancel();
        Assert.False(actor.Token.IsCancellationRequested);
        actor.Dispose();
        Assert.True(actor.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Url_handlers_receive_the_executing_actors_token()
    {
        using var actor = new Actor();
        var url = new Uri("canceltest://host/path");

        Assert.True(await actor.TryHandleEventAction(new Event(), new URLEventAction(url)));

        Assert.Same(url, actor.Url);
        Assert.True(actor.Token.CanBeCanceled);
        actor.Dispose();
        Assert.True(actor.Token.IsCancellationRequested);
    }

    [Theory]
    [InlineData("wait")]
    [InlineData("detached")]
    public async Task Disposal_cancels_running_handlers_without_reporting_an_error(string action)
    {
        using var actor = new Actor();
        var dispatch = actor.TryHandleEventAction(new Event(), new JSEventAction(action));
        await actor.Started.Task.WaitAsync(Timeout);
        Assert.False(actor.Token.IsCancellationRequested);

        actor.Dispose();
        actor.Dispose();

        await dispatch.WaitAsync(Timeout);
        await actor.Finished.Task.WaitAsync(Timeout);
        Assert.True(actor.Token.IsCancellationRequested);
        Assert.Empty(actor.Errors);
    }

    [Fact]
    public async Task Cancellation_belongs_to_the_parent_handler_not_the_event_source()
    {
        using var source = new Source();
        using var actor = new Actor();
        actor.StartTracking(source);
        var demand = ((IEventSystem)source)["Demand"];
        demand.AddAction(new JSEventAction("wait"));
        var dispatch = demand.TriggerEventAsync();
        await actor.Started.Task.WaitAsync(Timeout);

        source.Dispose();
        Assert.False(actor.Token.IsCancellationRequested);
        Assert.False(dispatch.IsCompleted);

        actor.Dispose();
        await dispatch.WaitAsync(Timeout);
        Assert.True(actor.Token.IsCancellationRequested);
        Assert.Empty(actor.Errors);
    }

    [Fact]
    public async Task Disposal_cancels_all_concurrent_invocations_on_the_actor()
    {
        using var actor = new Actor();
        var first = actor.TryHandleEventAction(new Event(), new JSEventAction("wait"));
        var second = actor.TryHandleEventAction(new Event(), new JSEventAction("wait"));

        Assert.Equal(2, actor.Calls);
        actor.Dispose();

        await Task.WhenAll(first, second).WaitAsync(Timeout);
        Assert.Empty(actor.Errors);
    }

    [Fact]
    public async Task Disposal_cancels_a_handler_already_started_by_a_delayed_action()
    {
        using var actor = new Actor();
        var demand = ((IEventSystem)actor)["Demand"];
        demand.AddAction(new JSEventAction("wait") { Delay = TimeSpan.FromMilliseconds(1) });
        await demand.TriggerEventAsync();
        await actor.Started.Task.WaitAsync(Timeout);

        actor.Dispose();

        await actor.Finished.Task.WaitAsync(Timeout);
        Assert.True(actor.Token.IsCancellationRequested);
        Assert.Empty(actor.Errors);
    }

    [Fact]
    public async Task Synchronous_cancellation_is_unwrapped_and_not_reported_as_an_error()
    {
        using var actor = new Actor();

        Assert.True(await actor.TryHandleEventAction(new Event(), new JSEventAction("dispose-self")));

        Assert.True(actor.IsDisposed);
        Assert.Empty(actor.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unrelated_cancellation_still_uses_the_error_pipeline(bool dispose)
    {
        using var actor = new Actor();

        await actor.TryHandleEventAction(new Event(), new JSEventAction("unrelated", [dispose]));

        Assert.IsType<OperationCanceledException>(Assert.Single(actor.Errors).Exception);
    }

    [Fact]
    public async Task Handlers_without_a_token_keep_their_existing_lifetime()
    {
        using var actor = new Actor();
        var dispatch = actor.TryHandleEventAction(new Event(), new JSEventAction("without-token"));
        await actor.Started.Task.WaitAsync(Timeout);

        actor.Dispose();
        Assert.False(dispatch.IsCompleted);

        actor.Continue.TrySetResult();
        await dispatch.WaitAsync(Timeout);
        Assert.Empty(actor.Errors);
    }

    [Fact]
    public async Task Disposed_actors_do_not_start_new_token_aware_handlers()
    {
        using var actor = new Actor();
        actor.Dispose();

        Assert.True(await actor.TryHandleEventAction(new Event(), new JSEventAction("wait")));

        Assert.Equal(0, actor.Calls);
        Assert.Empty(actor.Errors);
    }

    private class Source : Resource
    {
        protected override IEnumerable<UsageToken> InspectResource(TimeSpan interval) => [];
    }

    private class Actor : ResourceMonitor<Resource>
    {
        public CancellationToken Token, OtherToken;
        public Event? Notification;
        public string? Value;
        public int Number, Calls;
        public Uri? Url;
        public readonly List<ActionError> Errors = [];
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);

        [ActionHandler("capture")]
        private void Capture(CancellationToken token, Event notification, string value, int number = 42, CancellationToken other = default)
        {
            (Token, OtherToken, Notification, Value, Number) = (token, other, notification, value, number);
        }

        [URLActionHandler("canceltest")]
        private void CaptureUrl(CancellationToken token, Uri url) => (Token, Url) = (token, url);

        [ActionHandler("wait", Concurrent = true)]
        private async Task Wait(CancellationToken token)
        {
            Token = token;
            Calls++;
            Started.TrySetResult();
            try
            {
                await Task.Delay(System.Threading.Timeout.Infinite, token);
            }
            finally
            {
                Finished.TrySetResult();
            }
        }

        [ActionHandler("detached", Detached = true)]
        private Task Detached(CancellationToken token) => Wait(token);

        [ActionHandler("dispose-self")]
        private void DisposeSelf(CancellationToken token)
        {
            Dispose();
            token.ThrowIfCancellationRequested();
        }

        [ActionHandler("unrelated")]
        private void Unrelated(CancellationToken token, bool dispose)
        {
            if (dispose)
                Dispose();
            throw new OperationCanceledException(new CancellationToken(canceled: true));
        }

        [ActionHandler("without-token")]
        private async Task WithoutToken()
        {
            Started.TrySetResult();
            await Continue.Task;
        }

        protected override bool OnActionError(ActionError error)
        {
            Errors.Add(error);
            return true;
        }
    }
}
