using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class AppActionsTests
{
    [Fact]
    public void Empty_NothingSinceZero_LastIsZero()
    {
        var queue = new AppActionQueue();

        Assert.Empty(queue.Since(0));
        Assert.Equal(0, queue.Last);
    }

    [Fact]
    public void Enqueue_GivesIncreasingSequences()
    {
        var queue = new AppActionQueue();

        var first = queue.Enqueue("capture");
        var second = queue.Enqueue("next");

        Assert.True(second > first);
        Assert.Equal(second, queue.Last);
    }

    [Fact]
    public void Since_ReturnsOnlyNewerActions_InOrder()
    {
        var queue = new AppActionQueue();
        var first = queue.Enqueue("capture");
        queue.Enqueue("test");
        queue.Enqueue("next");

        var newer = queue.Since(first);

        Assert.Equal(new[] { "test", "next" }, newer.Select(a => a.Action));
    }

    [Fact]
    public void KeepsOnlyTheMostRecentActions()
    {
        var queue = new AppActionQueue();
        for (var i = 0; i < AppActionQueue.Capacity + 10; i++)
            queue.Enqueue($"a{i}");

        var all = queue.Since(0);

        Assert.Equal(AppActionQueue.Capacity, all.Count);
        Assert.Equal($"a{AppActionQueue.Capacity + 9}", all[^1].Action);
    }

    [Theory]
    [InlineData("error", "Error")]
    [InlineData("captured", "Ok")]
    [InlineData("capturing", "Info")]
    [InlineData("ready", "Info")]
    [InlineData("idle", "")]
    [InlineData("inconnu", "")]
    public void StatusClass_FromAppState(string state, string expected)
    {
        Assert.Equal(expected, AppStatus.StatusClass(state));
    }

    [Theory]
    [InlineData("smoke", "G_smoke")]
    [InlineData("flash", "G_flash")]
    [InlineData("he", "G_he")]
    [InlineData("molotov", "G_molotov")]
    [InlineData("decoy", "G_decoy")]
    [InlineData("", "")]
    [InlineData("inconnu", "")]
    public void GrenadeClass_OnlyKnownTypes(string type, string expected)
    {
        Assert.Equal(expected, AppStatus.GrenadeClass(type));
    }

    [Fact]
    public void AppNeverPolled_IsNotConnected()
    {
        var queue = new AppActionQueue();

        Assert.False(queue.IsAppConnected(now: 100));
    }

    [Fact]
    public void AppPolledRecently_IsConnected()
    {
        var queue = new AppActionQueue();

        queue.MarkPolled(now: 100);

        Assert.True(queue.IsAppConnected(now: 100 + AppActionQueue.AppTimeoutSeconds - 0.1));
    }

    [Fact]
    public void AppSilentTooLong_IsNotConnected()
    {
        var queue = new AppActionQueue();

        queue.MarkPolled(now: 100);

        Assert.False(queue.IsAppConnected(now: 100 + AppActionQueue.AppTimeoutSeconds + 0.1));
    }
}
