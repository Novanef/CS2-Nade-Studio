using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class ReplayGroundTests
{
    private static GroundWeapon Ground(uint entity, string name, float x = 0) =>
        new(entity, name, new Vec3(x, 0, 0), new Vec3(0, 0, 0));

    [Fact]
    public void WeaponPickedUpFromGround_IsRestoredAndLeftToTheBot()
    {
        // Arrange : une AK au sol au début, plus là à la fin (ramassée avec E).
        var atStart = new[] { Ground(100, "weapon_ak47", x: 50) };
        var atStop = Array.Empty<GroundWeapon>();
        var pickups = new[] { new ReplayPickup(2.0, "weapon_ak47") };

        // Act
        var plan = ReplayGround.Plan(atStart, atStop, pickups);

        // Assert
        Assert.Equal(new[] { Ground(100, "weapon_ak47", x: 50) }, plan.Restore);
        Assert.Empty(plan.Gives);
        Assert.Equal(new[] { new ReplayPickup(2.0, "weapon_ak47") }, plan.Fallbacks);
    }

    [Fact]
    public void WeaponDroppedDuringRecording_IsRemovedBeforeReplay()
    {
        // L'AWP lâchée par l'échange avec E gênerait le ramassage du bot.
        var atStart = new[] { Ground(100, "weapon_ak47") };
        var atStop = new[] { Ground(200, "weapon_awp") };

        var plan = ReplayGround.Plan(atStart, atStop, new[] { new ReplayPickup(2.0, "weapon_ak47") });

        Assert.Equal(new[] { Ground(200, "weapon_awp") }, plan.Remove);
    }

    [Fact]
    public void WeaponUntouched_NeitherRestoredNorRemoved()
    {
        var atStart = new[] { Ground(100, "weapon_ak47") };
        var atStop = new[] { Ground(100, "weapon_ak47") };

        var plan = ReplayGround.Plan(atStart, atStop, Array.Empty<ReplayPickup>());

        Assert.Empty(plan.Restore);
        Assert.Empty(plan.Remove);
    }

    [Fact]
    public void ReusedEntityIndex_WithAnotherWeapon_CountsAsPickedAndDropped()
    {
        var atStart = new[] { Ground(100, "weapon_ak47") };
        var atStop = new[] { Ground(100, "weapon_awp") };

        var plan = ReplayGround.Plan(atStart, atStop, new[] { new ReplayPickup(1, "weapon_ak47") });

        Assert.Equal(new[] { Ground(100, "weapon_ak47") }, plan.Restore);
        Assert.Equal(new[] { Ground(100, "weapon_awp") }, plan.Remove);
    }

    [Fact]
    public void PurchasedWeapon_IsGivenDirectly()
    {
        // Aucune arme de ce nom n'a quitté le sol : achat (ou arme relâchée puis reprise).
        var plan = ReplayGround.Plan(
            Array.Empty<GroundWeapon>(), Array.Empty<GroundWeapon>(), new[] { new ReplayPickup(1.5, "weapon_m4a1") });

        Assert.Equal(new[] { new ReplayPickup(1.5, "weapon_m4a1") }, plan.Gives);
        Assert.Empty(plan.Fallbacks);
    }

    [Fact]
    public void TwoPickupsOfSameName_OnlyAsManyFallbacksAsWeaponsLeftTheGround()
    {
        var atStart = new[] { Ground(100, "weapon_ak47") };
        var pickups = new[] { new ReplayPickup(1, "weapon_ak47"), new ReplayPickup(3, "weapon_ak47") };

        var plan = ReplayGround.Plan(atStart, Array.Empty<GroundWeapon>(), pickups);

        Assert.Equal(new[] { new ReplayPickup(1, "weapon_ak47") }, plan.Fallbacks);
        Assert.Equal(new[] { new ReplayPickup(3, "weapon_ak47") }, plan.Gives);
    }

    [Fact]
    public void Session_ComputesGroundPlanFromBothSnapshots()
    {
        var session = new ReplaySession();
        session.StartRecording(new Vec3(0, 0, 0), 0, 0, 10, ground: new[] { Ground(100, "weapon_ak47") });
        session.RecordPickup("weapon_ak47", 12);
        session.StopRecording(15, ground: new[] { Ground(200, "weapon_awp") });

        var plan = session.Replay(loop: false).Plan!.Value;

        Assert.Equal(new[] { Ground(100, "weapon_ak47") }, plan.Ground.Restore);
        Assert.Equal(new[] { Ground(200, "weapon_awp") }, plan.Ground.Remove);
        Assert.Equal(new[] { new ReplayPickup(2, "weapon_ak47") }, plan.Ground.Fallbacks);
    }
}
