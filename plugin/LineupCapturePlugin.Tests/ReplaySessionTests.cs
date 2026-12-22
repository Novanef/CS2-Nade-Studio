using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class ReplaySessionTests
{
    private static readonly Vec3 Start = new(100, 200, -160);

    private static ReplaySession Recorded(double from = 10, double to = 14.5)
    {
        var session = new ReplaySession();
        session.StartRecording(Start, -5, 90, from);
        session.StopRecording(to);
        return session;
    }

    [Fact]
    public void Replay_BeforeAnyRecording_IsRefused()
    {
        var session = new ReplaySession();

        var result = session.Replay(loop: false);

        Assert.Null(result.Plan);
        Assert.Equal("Aucun enregistrement : commence par « Début d'enregistrement ».", result.Error);
    }

    [Fact]
    public void StopRecording_WithoutStart_IsRefused()
    {
        Assert.Equal("Aucun enregistrement en cours.", new ReplaySession().StopRecording(5));
    }

    [Fact]
    public void StartRecording_Twice_IsRefused()
    {
        var session = new ReplaySession();
        session.StartRecording(Start, 0, 0, 1);

        Assert.Equal("Enregistrement déjà en cours : « Fin d'enregistrement » pour l'arrêter.", session.StartRecording(Start, 0, 0, 2));
    }

    [Fact]
    public void Replay_WhileRecording_IsRefused()
    {
        var session = new ReplaySession();
        session.StartRecording(Start, 0, 0, 1);

        Assert.Equal("Enregistrement en cours : termine-le d'abord.", session.Replay(loop: false).Error);
    }

    [Fact]
    public void Replay_StartsFromRecordedStartPoint_WithDuration()
    {
        var plan = Recorded(from: 10, to: 14.5).Replay(loop: false).Plan!.Value;

        Assert.Equal(Start, plan.Start);
        Assert.Equal(-5f, plan.Pitch);
        Assert.Equal(90f, plan.Yaw);
        Assert.Equal(4.5, plan.Duration, precision: 3);
        Assert.False(plan.Loop);
    }

    [Fact]
    public void ReplayLoop_StartsLooping_ThenSecondPressStops()
    {
        var session = Recorded();

        var first = session.Replay(loop: true);
        Assert.True(first.Plan!.Value.Loop);
        Assert.True(session.Looping);

        var second = session.Replay(loop: true);
        Assert.Null(second.Plan);
        Assert.True(second.StopLoop);
        Assert.False(session.Looping);
    }

    [Fact]
    public void ReplayOnce_EndsALoop()
    {
        var session = Recorded();
        session.Replay(loop: true);

        var once = session.Replay(loop: false);

        Assert.False(once.Plan!.Value.Loop);
        Assert.False(session.Looping);
    }

    [Fact]
    public void NewRecording_StopsLoop()
    {
        var session = Recorded();
        session.Replay(loop: true);

        session.StartRecording(Start, 0, 0, 30);

        Assert.False(session.Looping);
    }

    [Fact]
    public void BotSlot_RememberedUntilForgotten()
    {
        var session = new ReplaySession();
        session.AssignBot(7, team: 3);

        Assert.Equal(7, session.BotSlot);
        session.ForgetBot(3);
        Assert.Equal(7, session.BotSlot);
        session.ForgetBot(7);
        Assert.Null(session.BotSlot);
    }

    [Fact]
    public void Reset_ForgetsEverything()
    {
        var session = Recorded();
        session.AssignBot(4, team: 3);
        session.Replay(loop: true);

        session.Reset();

        Assert.Null(session.BotSlot);
        Assert.False(session.Looping);
        Assert.NotNull(session.Replay(loop: false).Error);
    }

    [Fact]
    public void Replay_CarriesLoadoutAtRecordingStart()
    {
        // Le bot rejoue les changements d'arme par identifiant d'arme : il doit porter
        // exactement les armes du joueur (USP-S et non son P2000 par défaut).
        var session = new ReplaySession();
        session.StartRecording(Start, 0, 0, 1, new[] { "weapon_knife", "weapon_usp_silencer", "weapon_m4a1" });
        session.StopRecording(3);

        var plan = session.Replay(loop: false).Plan!.Value;

        Assert.Equal(new[] { "weapon_knife", "weapon_usp_silencer", "weapon_m4a1" }, plan.Loadout);
    }

    [Fact]
    public void Loadout_DropsDuplicatesAndBomb()
    {
        var loadout = ReplaySession.BotLoadout(new[]
        {
            "weapon_knife", "weapon_usp_silencer", "weapon_flashbang", "weapon_flashbang", "weapon_c4", "",
        });

        Assert.Equal(new[] { "weapon_knife", "weapon_usp_silencer", "weapon_flashbang" }, loadout);
    }

    [Fact]
    public void Pickups_DuringRecording_ReplayedAtSameOffset()
    {
        // L'arme ramassée n'est plus au sol au moment du replay (le joueur l'a) : le bot
        // la reçoit au même instant de la séquence.
        var session = new ReplaySession();
        session.StartRecording(Start, 0, 0, 10);
        session.RecordPickup("weapon_awp", 12.5);
        session.RecordPickup("weapon_deagle", 13.0);
        session.StopRecording(15);

        var plan = session.Replay(loop: false).Plan!.Value;

        Assert.Equal(2, plan.Pickups.Count);
        Assert.Equal("weapon_awp", plan.Pickups[0].Weapon);
        Assert.Equal(2.5, plan.Pickups[0].Offset, precision: 3);
        Assert.Equal(3.0, plan.Pickups[1].Offset, precision: 3);
    }

    [Fact]
    public void Pickups_OutsideRecording_AreIgnored()
    {
        var session = new ReplaySession();
        session.RecordPickup("weapon_awp", 1);
        session.StartRecording(Start, 0, 0, 10);
        session.StopRecording(12);
        session.RecordPickup("weapon_awp", 13);

        Assert.Empty(session.Replay(loop: false).Plan!.Value.Pickups);
    }

    [Fact]
    public void NewRecording_ForgetsPreviousPickups()
    {
        var session = new ReplaySession();
        session.StartRecording(Start, 0, 0, 10);
        session.RecordPickup("weapon_awp", 11);
        session.StopRecording(12);

        session.StartRecording(Start, 0, 0, 20);
        session.StopRecording(22);

        Assert.Empty(session.Replay(loop: false).Plan!.Value.Pickups);
    }

    [Fact]
    public void BotAfterReplay_IsParkedNotForgotten()
    {
        // Arrange
        var session = new ReplaySession();
        session.AssignBot(4, team: 3);
        session.MarkPlaying();

        // Act
        session.MarkParked(now: 10);

        // Assert : le bot reste attribué pour le prochain replay, rangé hors de vue.
        Assert.Equal(4, session.BotSlot);
        Assert.True(session.ShouldPark(4));
    }

    [Fact]
    public void BotDuringReplay_IsNotParked()
    {
        var session = new ReplaySession();
        session.AssignBot(4, team: 3);

        session.MarkPlaying();

        Assert.False(session.ShouldPark(4));
        Assert.False(session.ShouldPark(2));
    }

    [Fact]
    public void ParkedBot_FromAnotherTeam_IsReplaced()
    {
        // Le joueur a changé d'équipe : le replay doit se faire avec un bot de son équipe.
        // L'équipe d'origine compte, pas l'équipe adverse où le bot attend, rangé.
        var session = new ReplaySession();
        session.AssignBot(4, team: 3);

        Assert.True(session.CanReuseBot(playerTeam: 3));
        Assert.False(session.CanReuseBot(playerTeam: 2));
        Assert.Equal(3, session.BotTeam);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    public void ParkedBot_WaitsInTheOtherTeam(int team, int parkTeam)
    {
        // Un ennemi non repéré n'apparaît pas au radar (un coéquipier, toujours).
        Assert.Equal(parkTeam, ReplaySession.ParkTeam(team));
    }

    [Fact]
    public void ParkPosition_IsHighAboveAnyMap()
    {
        // Pas sous la carte : le jeu tue les joueurs qui descendent sous une certaine altitude.
        Assert.True(ReplaySession.ParkPosition.Z > 8000);
    }

    [Fact]
    public void ParkedBot_HiddenFromClientOnlyAfterItsNewPositionWasSent()
    {
        // Arrange
        var session = new ReplaySession();
        session.AssignBot(4, team: 3);
        session.MarkPlaying();

        // Act
        session.MarkParked(now: 10);

        // Assert
        Assert.False(session.HidesFromClient(4, now: 10.1));
        Assert.True(session.HidesFromClient(4, now: 10 + ReplaySession.HideDelaySeconds));
        Assert.False(session.HidesFromClient(2, now: 20));
    }

    [Fact]
    public void PlayingBot_IsNeverHiddenFromClient()
    {
        var session = new ReplaySession();
        session.AssignBot(4, team: 3);
        session.MarkParked(now: 10);

        session.MarkPlaying();

        Assert.False(session.HidesFromClient(4, now: 20));
    }
}
