namespace LineupCapturePlugin;

// Logique pure (sans CounterStrikeSharp), testée par LineupCapturePlugin.Tests : retrouve,
// pour une position de spawn connue de l'app (app/data/seed/spawnpoints.json), l'entité de
// spawn de la carte (info_player_terrorist / info_player_counterterrorist) afin de
// téléporter le joueur avec l'angle d'apparition du jeu — l'app ne stocke pas d'angle.

public readonly record struct SpawnInfo(Vec3 Position, float Yaw);

public static class SpawnLocator
{
    // Les positions de l'app ont été relevées sur les joueurs (pieds), proches mais pas
    // identiques à l'origine de l'entité : tolérance de quelques dizaines d'unités, assez
    // faible pour ne jamais prendre le spawn voisin (espacés d'environ 100 unités).
    public const float MaxDistance = 64f;

    public static SpawnInfo? Nearest(IEnumerable<SpawnInfo> spawns, Vec3 target)
    {
        SpawnInfo? best = null;
        var bestDistance = MaxDistance * MaxDistance;
        foreach (var spawn in spawns)
        {
            var dx = spawn.Position.X - target.X;
            var dy = spawn.Position.Y - target.Y;
            var dz = spawn.Position.Z - target.Z;
            var distance = dx * dx + dy * dy + dz * dz;
            if (distance <= bestDistance)
            {
                best = spawn;
                bestDistance = distance;
            }
        }
        return best;
    }
}
