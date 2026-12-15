using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class GrenadeWeaponTests
{
    [Theory]
    [InlineData("smoke", "weapon_smokegrenade")]
    [InlineData("flash", "weapon_flashbang")]
    [InlineData("he", "weapon_hegrenade")]
    [InlineData("decoy", "weapon_decoy")]
    public void DesignerName_SameForBothSides(string grenade, string expected)
    {
        Assert.Equal(expected, GrenadeWeapon.DesignerName(grenade, isCounterTerrorist: false));
        Assert.Equal(expected, GrenadeWeapon.DesignerName(grenade, isCounterTerrorist: true));
    }

    [Fact]
    public void DesignerName_Molotov_IsIncendiaryForCt()
    {
        Assert.Equal("weapon_molotov", GrenadeWeapon.DesignerName("molotov", isCounterTerrorist: false));
        Assert.Equal("weapon_incgrenade", GrenadeWeapon.DesignerName("molotov", isCounterTerrorist: true));
    }

    [Fact]
    public void DesignerName_Unknown_ReturnsNull()
    {
        Assert.Null(GrenadeWeapon.DesignerName("rocket", isCounterTerrorist: false));
    }

    [Fact]
    public void PlanEquip_AlreadyOwned_NothingToChange()
    {
        var plan = GrenadeWeapon.PlanEquip(new[] { "weapon_knife", "weapon_molotov" }, "weapon_molotov");

        Assert.Equal(new EquipPlan(Remove: null, Give: false), plan);
    }

    [Fact]
    public void PlanEquip_Missing_Gives()
    {
        var plan = GrenadeWeapon.PlanEquip(new[] { "weapon_knife" }, "weapon_smokegrenade");

        Assert.Equal(new EquipPlan(Remove: null, Give: true), plan);
    }

    [Theory]
    [InlineData("weapon_incgrenade", "weapon_molotov")]
    [InlineData("weapon_molotov", "weapon_incgrenade")]
    public void PlanEquip_OtherFireGrenade_IsReplaced(string owned, string wanted)
    {
        // Une seule grenade de feu à la fois : l'autre variante est retirée avant de
        // donner celle du lineup.
        var plan = GrenadeWeapon.PlanEquip(new[] { "weapon_knife", owned }, wanted);

        Assert.Equal(new EquipPlan(Remove: owned, Give: true), plan);
    }
}
