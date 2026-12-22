using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class BotRosterTests
{
    private static readonly Vec3 Player = new(0, 0, 0);

    [Fact]
    public void BotToAdd_NoBots_ReturnsNull()
    {
        var roster = new BotRoster();

        var chosen = roster.ChooseBotToAdd(Array.Empty<BotInfo>());

        Assert.Null(chosen);
    }

    [Fact]
    public void BotToAdd_SkipsBotsAlreadyPlaced()
    {
        var roster = new BotRoster();
        roster.MarkPlaced(1, pitch: 0f, yaw: 0f);

        var chosen = roster.ChooseBotToAdd(new[] { new BotInfo(1, Player), new BotInfo(2, Player) });

        Assert.Equal(2, chosen);
    }

    [Fact]
    public void BotToAdd_AllPlaced_ReturnsNull()
    {
        var roster = new BotRoster();
        roster.MarkPlaced(1, pitch: 0f, yaw: 0f);
        roster.MarkPlaced(2, pitch: 0f, yaw: 0f);

        var chosen = roster.ChooseBotToAdd(new[] { new BotInfo(1, Player), new BotInfo(2, Player) });

        Assert.Null(chosen);
    }

    [Fact]
    public void BotToAdd_RespawnedBot_IsAvailableAgain()
    {
        var roster = new BotRoster();
        roster.MarkPlaced(1, pitch: 0f, yaw: 0f);

        roster.Forget(1); // réapparition (nouveau round) ou nouveau bot sur le même slot
        var chosen = roster.ChooseBotToAdd(new[] { new BotInfo(1, Player) });

        Assert.Equal(1, chosen);
    }

    [Fact]
    public void PlacedAngles_RememberedPerBot()
    {
        var roster = new BotRoster();
        roster.MarkPlaced(1, pitch: 5.5f, yaw: 90f);
        roster.MarkPlaced(2, pitch: -10f, yaw: -45f);

        Assert.Equal((5.5f, 90f), roster.PlacedAngles(1));
        Assert.Equal((-10f, -45f), roster.PlacedAngles(2));
    }

    [Fact]
    public void PlacedAngles_UnplacedOrForgottenBot_ReturnsNull()
    {
        var roster = new BotRoster();
        roster.MarkPlaced(1, pitch: 0f, yaw: 0f);

        roster.Forget(1);

        Assert.Null(roster.PlacedAngles(1));
        Assert.Null(roster.PlacedAngles(2));
    }

    [Fact]
    public void BotToKick_NoBots_ReturnsNull()
    {
        var chosen = BotRoster.ChooseBotToKick(Array.Empty<BotInfo>(), Player);

        Assert.Null(chosen);
    }

    [Fact]
    public void BotToKick_ReturnsNearestBot()
    {
        var bots = new[]
        {
            new BotInfo(1, new Vec3(500, 0, 0)),
            new BotInfo(2, new Vec3(0, 50, 10)),
            new BotInfo(3, new Vec3(-300, -300, 0)),
        };

        var chosen = BotRoster.ChooseBotToKick(bots, Player);

        Assert.Equal(2, chosen);
    }

    [Fact]
    public void Help_ListsEveryChatCommand()
    {
        var commands = ChatHelp.Commands.Select(c => c.Command).ToList();

        Assert.Equal(
            new[] { ".help", ".rethrow", ".last", ".clearnades", ".wh", ".botplace", ".botadd", ".botkick", ".botclear", ".cp", ".tp", ".noclip", ".rec", ".replay", ".replayloop", ".changelevel <map>" },
            commands);
        Assert.All(ChatHelp.Commands, c => Assert.False(string.IsNullOrWhiteSpace(c.Description)));
    }
}
