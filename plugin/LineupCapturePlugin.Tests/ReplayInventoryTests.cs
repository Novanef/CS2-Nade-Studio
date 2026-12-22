using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class ReplayInventoryTests
{
    [Theory]
    [InlineData("weapon_ak47", ReplayWeaponSlot.Primary)]
    [InlineData("weapon_awp", ReplayWeaponSlot.Primary)]
    [InlineData("weapon_m4a1_silencer", ReplayWeaponSlot.Primary)]
    [InlineData("weapon_glock", ReplayWeaponSlot.Pistol)]
    [InlineData("weapon_usp_silencer", ReplayWeaponSlot.Pistol)]
    [InlineData("weapon_deagle", ReplayWeaponSlot.Pistol)]
    [InlineData("weapon_revolver", ReplayWeaponSlot.Pistol)]
    [InlineData("weapon_elite", ReplayWeaponSlot.Pistol)]
    [InlineData("weapon_knife", ReplayWeaponSlot.Other)]
    [InlineData("weapon_knife_tactical", ReplayWeaponSlot.Other)]
    [InlineData("weapon_bayonet", ReplayWeaponSlot.Other)]
    [InlineData("weapon_flashbang", ReplayWeaponSlot.Other)]
    [InlineData("weapon_molotov", ReplayWeaponSlot.Other)]
    [InlineData("weapon_taser", ReplayWeaponSlot.Other)]
    [InlineData("weapon_c4", ReplayWeaponSlot.Other)]
    public void SlotOf_ClassifiesWeapons(string weapon, ReplayWeaponSlot expected)
    {
        Assert.Equal(expected, ReplayInventory.SlotOf(weapon));
    }

    [Fact]
    public void PlanPickup_PrimaryWhileHoldingPrimary_RemovesOldOneFirst()
    {
        // Arrange : le joueur a acheté une AK en ayant une AWP (le jeu a lâché l'AWP).
        var bot = new[] { "weapon_knife", "weapon_glock", "weapon_awp" };

        // Act
        var plan = ReplayInventory.PlanPickup(bot, "weapon_ak47");

        // Assert
        Assert.Equal(new[] { "weapon_awp" }, plan.Remove);
        Assert.True(plan.Give);
    }

    [Fact]
    public void PlanPickup_PistolReplacesOnlyThePistol()
    {
        var bot = new[] { "weapon_knife", "weapon_glock", "weapon_awp" };

        var plan = ReplayInventory.PlanPickup(bot, "weapon_deagle");

        Assert.Equal(new[] { "weapon_glock" }, plan.Remove);
        Assert.True(plan.Give);
    }

    [Fact]
    public void PlanPickup_WeaponAlreadyOwned_NothingToDo()
    {
        // Le bot a lâché puis ramassé sa propre arme pendant le replay.
        var bot = new[] { "weapon_knife", "weapon_ak47" };

        var plan = ReplayInventory.PlanPickup(bot, "weapon_ak47");

        Assert.Empty(plan.Remove);
        Assert.False(plan.Give);
    }

    [Fact]
    public void PlanPickup_GrenadeKeepsOtherGrenades()
    {
        var bot = new[] { "weapon_knife", "weapon_flashbang", "weapon_ak47" };

        var plan = ReplayInventory.PlanPickup(bot, "weapon_smokegrenade");

        Assert.Empty(plan.Remove);
        Assert.True(plan.Give);
    }

    [Theory]
    [InlineData(2.5, 2.25)]
    [InlineData(0.1, 0)]
    public void GiveDelay_GivesSlightlyBeforeTheRecordedInstant(double offset, double expected)
    {
        Assert.Equal(expected, ReplayInventory.GiveDelay(offset), precision: 3);
    }

    [Fact]
    public void WantedDefIndex_SameWeapon_UsesRecordedIndex()
    {
        var recorded = new Dictionary<string, ushort> { ["weapon_knife_tactical"] = 509, ["weapon_ak47"] = 7 };

        Assert.Equal((ushort)509, ReplayInventory.WantedDefIndex("weapon_knife_tactical", recorded));
        Assert.Equal((ushort)7, ReplayInventory.WantedDefIndex("weapon_ak47", recorded));
    }

    [Fact]
    public void WantedDefIndex_DefaultKnifeOnBot_TakesPlayersKnifeIndex()
    {
        // Le couteau du joueur n'a pas pu être donné : le bot a le couteau de base, aligné
        // sur l'identifiant du couteau du joueur pour que le replay le sélectionne.
        var recorded = new Dictionary<string, ushort> { ["weapon_knife_tactical"] = 509 };

        Assert.Equal((ushort)509, ReplayInventory.WantedDefIndex("weapon_knife", recorded));
    }

    [Fact]
    public void WantedDefIndex_UnrecordedWeapon_LeftAlone()
    {
        var recorded = new Dictionary<string, ushort> { ["weapon_knife_tactical"] = 509 };

        Assert.Null(ReplayInventory.WantedDefIndex("weapon_glock", recorded));
    }

    [Theory]
    [InlineData("weapon_knife", true)]
    [InlineData("weapon_knife_t", true)]
    [InlineData("weapon_knife_karambit", true)]
    [InlineData("weapon_bayonet", true)]
    [InlineData("weapon_ak47", false)]
    public void IsKnife(string weapon, bool expected)
    {
        Assert.Equal(expected, ReplayInventory.IsKnife(weapon));
    }

    [Fact]
    public void Replay_CarriesRecordedDefIndexes()
    {
        var session = new ReplaySession();
        session.StartRecording(new Vec3(0, 0, 0), 0, 0, 1, new[] { "weapon_knife_tactical" },
            defIndexes: new Dictionary<string, ushort> { ["weapon_knife_tactical"] = 509 });
        session.StopRecording(5);

        var plan = session.Replay(loop: false).Plan!.Value;

        Assert.Equal((ushort)509, plan.DefIndexes["weapon_knife_tactical"]);
    }
}
