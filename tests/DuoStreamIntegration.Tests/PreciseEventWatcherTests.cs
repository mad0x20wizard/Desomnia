using MadWizard.Desomnia.Service.Duo;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static DuoStreamIntegration.Tests.DuoTestSupport;

namespace DuoStreamIntegration.Tests;

public sealed class PreciseEventWatcherTests
{
    private static PreciseWatcherProbe Watcher(ControlledManager? manager = null) =>
        new() { Manager = manager ?? new(), Logger = NullLogger.Instance };

    [Fact, Trait("Issue", "5")]
    public void Second_data_field_is_authoritative_even_when_message_names_another_instance()
    {
        using var first = Instance("Player");
        using var second = Instance("Player Two");
        using var watcher = Watcher();
        Assert.Same(second, watcher.Resolve([first, second], "\"Player\" has stopped", "Player Two", "Player"));
        Assert.Same(first, watcher.Resolve([first, second], "Player has been stopped", "Player"));
    }

    public static IEnumerable<object[]> InvalidProperties()
    {
        yield return [Array.Empty<string>()];
        yield return [new[] { "\"Player\" has been stopped" }];
        yield return [new[] { "Player", "" }];
        yield return [new[] { "Player", " " }];
        yield return [new[] { "Player", null! }];
        yield return [new[] { "Player", "Unknown" }];
        yield return [new[] { "Player", "player" }];
        yield return [new[] { "Player", "Player Two" }];
        yield return [new[] { "Player", "\"Player\"" }];
        yield return [new[] { "Player", "Display name" }];
        yield return [new[] { "Player", "Unknown", "Player" }];
    }

    [Theory, MemberData(nameof(InvalidProperties)), Trait("Issue", "5")]
    public void Missing_or_unknown_identity_does_not_fall_back_to_message_or_display_name(string[] properties)
    {
        using var instance = new DuoInstance("Player", Settings() with { DisplayName = "Display name" }, new() { Name = "Player" });
        using var watcher = Watcher();
        Assert.Throws<KeyNotFoundException>(() => watcher.Resolve([instance], properties));
    }

    [Theory]
    [InlineData("Player \"One\"")]
    [InlineData("Spiele 🎮")]
    public void Names_are_matched_literally(string name)
    {
        using var instance = Instance(name);
        using var watcher = Watcher();
        Assert.Same(instance, watcher.Resolve([instance], "Unrelated message", name));
    }

    [Fact]
    public void Duplicate_instance_names_are_rejected()
    {
        using var first = Instance();
        using var second = Instance();
        using var watcher = Watcher();
        var error = Assert.ThrowsAny<Exception>(() => watcher.Resolve([first, second], "Player has started", "Player"));
        Assert.Equal("AmbiguousInstanceNameException", error.GetType().Name);
    }

    [Theory, Trait("Issue", "5")]
    [InlineData(1004)]
    [InlineData(1005)]
    public async Task Start_stop_and_error_events_complete_requests_without_polling(int stopEvent)
    {
        using var instance = Instance("MyInstance");
        var manager = new ControlledManager();
        using var watcher = Watcher(manager);
        manager.OnChange = (target, running, _) =>
        {
            watcher.Publish(running ? 1003 : stopEvent, target.Name + (running ? " has started" : " has been stopped"), target.Name);
            return Task.CompletedTask;
        };
        using (var context = Context(manager, watcher, instance))
        {
            context.StartWatching(TestTimeout);
            await context.Start(instance, TestTimeout);
            Assert.True(instance.IsRunning);
            await context.Stop(instance, TestTimeout);
            Assert.False(instance.IsRunning);
            await context.Start(instance, TestTimeout);
            Assert.True(instance.IsRunning);
            Assert.Equal(1, manager.Queries); // Initial state only; no polling fallback.
            Assert.Equal(2, manager.Starts);
            Assert.Equal(1, manager.Stops);
        }
        Assert.False(watcher.Enabled);
    }
}
