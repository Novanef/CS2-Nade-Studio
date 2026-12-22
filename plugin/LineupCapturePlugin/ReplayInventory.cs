namespace LineupCapturePlugin;

// Inventaire du bot de replay (page Replay). CS2-Bot-Controller rejoue les changements et
// lâchers d'arme par identifiant d'arme (m_iItemDefinitionIndex) : le bot doit avoir une
// arme au même identifiant que celle du joueur, et au moment où le joueur l'a prise en main
// (le changement n'est tenté qu'au tick où l'arme change dans l'enregistrement). Il ne gère
// pas l'inventaire : armes ramassées/achetées et couteau sont à notre charge. Logique pure,
// testée par LineupCapturePlugin.Tests.
public enum ReplayWeaponSlot { Primary, Pistol, Other }

public readonly record struct PickupPlan(IReadOnlyList<string> Remove, bool Give);

public static class ReplayInventory
{
    // Avance du don d'une arme ramassée sur l'instant enregistré : nos timers et le replay
    // ne sont pas calés au tick près, l'arme doit déjà être là quand le replay la sélectionne.
    public const double PickupLeadSeconds = 0.25;

    private static readonly HashSet<string> Pistols = new(StringComparer.Ordinal)
    {
        "weapon_glock", "weapon_hkp2000", "weapon_usp_silencer", "weapon_p250", "weapon_fiveseven",
        "weapon_tec9", "weapon_cz75a", "weapon_deagle", "weapon_revolver", "weapon_elite",
    };

    private static readonly HashSet<string> NotPrimary = new(StringComparer.Ordinal)
    {
        "weapon_flashbang", "weapon_smokegrenade", "weapon_hegrenade", "weapon_molotov",
        "weapon_incgrenade", "weapon_decoy", "weapon_taser", "weapon_c4", "weapon_healthshot",
    };

    public static ReplayWeaponSlot SlotOf(string weapon)
    {
        if (Pistols.Contains(weapon))
            return ReplayWeaponSlot.Pistol;
        if (IsKnife(weapon) || NotPrimary.Contains(weapon))
            return ReplayWeaponSlot.Other;
        return ReplayWeaponSlot.Primary;
    }

    public static bool IsKnife(string weapon) =>
        weapon.StartsWith("weapon_knife", StringComparison.Ordinal) || weapon == "weapon_bayonet";

    // Une arme principale (ou un pistolet) donnée au bot alors qu'il en a déjà une tombait
    // par terre : on retire d'abord l'ancienne (le jeu l'avait lâchée pour le joueur ; le
    // lâcher rejoué ne trouvera plus rien). Rien à faire si le bot l'a déjà.
    public static PickupPlan PlanPickup(IEnumerable<string> botWeapons, string weapon)
    {
        var owned = botWeapons.ToList();
        if (owned.Contains(weapon))
            return new PickupPlan(Array.Empty<string>(), false);
        var slot = SlotOf(weapon);
        var remove = slot == ReplayWeaponSlot.Other
            ? new List<string>()
            : owned.Where(w => SlotOf(w) == slot).ToList();
        return new PickupPlan(remove, true);
    }

    public static double GiveDelay(double offset) => Math.Max(0, offset - PickupLeadSeconds);

    // Identifiant à poser sur une arme du bot : celui enregistré pour la même arme, ou, pour
    // un couteau, celui du couteau du joueur (couteau de base donné à défaut du sien).
    public static ushort? WantedDefIndex(string botWeapon, IReadOnlyDictionary<string, ushort> recorded)
    {
        if (recorded.TryGetValue(botWeapon, out var def))
            return def;
        if (IsKnife(botWeapon))
            foreach (var (name, knifeDef) in recorded)
                if (IsKnife(name))
                    return knifeDef;
        return null;
    }
}
