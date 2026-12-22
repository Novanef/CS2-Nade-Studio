namespace LineupCapturePlugin;

// Armes au sol pour le replay (page Replay). Ramasser une arme avec E l'échange avec l'arme
// en main, lâchée sur place : donner l'arme au bot ne marchait pas (il rejouait l'échange
// avec l'arme lâchée là par le joueur et perdait celle donnée). On remet donc le sol dans
// l'état du début de l'enregistrement et le bot ramasse vraiment l'arme :
// - Restore : armes au sol au début, plus là à la fin (ramassées) → recréées à leur place ;
// - Remove : armes au sol à la fin, absentes au début (lâchées par le joueur) → retirées ;
// - Fallbacks : ramassages au sol, laissés au bot ; arme donnée en secours s'il ne l'a pas
//   (un joueur l'a prise avant lui) ;
// - Gives : les autres ramassages (achats...), arme donnée directement (ReplayInventory).
// Une arme est identifiée par son entité et son nom (un index d'entité peut être réutilisé).
// Logique pure, testée par LineupCapturePlugin.Tests.
public readonly record struct GroundWeapon(uint Entity, string Name, Vec3 Position, Vec3 Angles);

public readonly record struct GroundPlan(
    IReadOnlyList<GroundWeapon> Restore, IReadOnlyList<GroundWeapon> Remove,
    IReadOnlyList<ReplayPickup> Gives, IReadOnlyList<ReplayPickup> Fallbacks)
{
    public static readonly GroundPlan Empty = new(
        Array.Empty<GroundWeapon>(), Array.Empty<GroundWeapon>(), Array.Empty<ReplayPickup>(), Array.Empty<ReplayPickup>());
}

public static class ReplayGround
{
    // Délai après l'instant enregistré avant le don de secours d'une arme ramassée au sol.
    public const double FallbackDelaySeconds = 0.5;

    public static GroundPlan Plan(
        IEnumerable<GroundWeapon> atStart, IEnumerable<GroundWeapon> atStop, IEnumerable<ReplayPickup> pickups)
    {
        var start = atStart.ToList();
        var stop = atStop.ToList();
        static (uint, string) Key(GroundWeapon w) => (w.Entity, w.Name);
        var stopKeys = stop.Select(Key).ToHashSet();
        var startKeys = start.Select(Key).ToHashSet();

        var restore = start.Where(w => !stopKeys.Contains(Key(w))).ToList();
        var remove = stop.Where(w => !startKeys.Contains(Key(w))).ToList();

        var leftGround = restore.GroupBy(w => w.Name).ToDictionary(g => g.Key, g => g.Count());
        var gives = new List<ReplayPickup>();
        var fallbacks = new List<ReplayPickup>();
        foreach (var pickup in pickups.OrderBy(p => p.Offset))
        {
            if (leftGround.TryGetValue(pickup.Weapon, out var left) && left > 0)
            {
                leftGround[pickup.Weapon] = left - 1;
                fallbacks.Add(pickup);
            }
            else
            {
                gives.Add(pickup);
            }
        }
        return new GroundPlan(restore, remove, gives, fallbacks);
    }
}
