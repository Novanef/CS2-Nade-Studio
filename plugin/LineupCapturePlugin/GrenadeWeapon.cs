namespace LineupCapturePlugin;

// Arme correspondant au type de grenade d'un lineup (app : smoke, flash, molotov, he,
// decoy). Logique pure, testée par LineupCapturePlugin.Tests.
public static class GrenadeWeapon
{
    // Un lineup « molotov » se lance avec l'incendiaire côté CT (même trajectoire).
    public static string? DesignerName(string grenade, bool isCounterTerrorist) => grenade switch
    {
        "smoke" => "weapon_smokegrenade",
        "flash" => "weapon_flashbang",
        "he" => "weapon_hegrenade",
        "decoy" => "weapon_decoy",
        "molotov" => isCounterTerrorist ? "weapon_incgrenade" : "weapon_molotov",
        _ => null,
    };

    // Ce qu'il faut changer à l'inventaire pour avoir `wanted` : rien si elle est déjà
    // portée ; sinon la donner, en retirant d'abord l'autre grenade de feu (on n'en porte
    // qu'une : sans ça, une incendiaire en poche bloquerait la molotov d'un lineup T).
    public static EquipPlan PlanEquip(IEnumerable<string> owned, string wanted)
    {
        var list = owned.ToList();
        if (list.Contains(wanted))
            return new EquipPlan(Remove: null, Give: false);
        var otherFire = IsFire(wanted) ? list.FirstOrDefault(IsFire) : null;
        return new EquipPlan(Remove: otherFire, Give: true);
    }

    private static bool IsFire(string name) => name is "weapon_molotov" or "weapon_incgrenade";
}

public readonly record struct EquipPlan(string? Remove, bool Give);
