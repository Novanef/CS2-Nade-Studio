namespace LineupCapturePlugin;

// Temps de vol des grenades du joueur : du lancer (apparition du projectile, ce qui
// couvre aussi .rethrow, sans événement grenade_thrown) à la détonation (smoke qui
// commence à fumer, flash/HE qui explosent, molotov qui prend feu, decoy qui démarre).
// Les événements de détonation n'indiquant pas toujours le projectile, chaque détonation
// est appariée au plus ancien lancer en attente du même type. Logique pure, testée.
public sealed class FlightTimer
{
    // Au-delà, un lancer en attente n'a jamais détoné (grenade effacée par .clearnades,
    // molotov tombée dans le vide...) : il ne doit pas être apparié à un lancer suivant.
    public const double MaxFlightSeconds = 20.0;

    private readonly Dictionary<string, Queue<double>> _pending = new();

    public void Launched(string type, double time)
    {
        if (!_pending.TryGetValue(type, out var queue))
            _pending[type] = queue = new Queue<double>();
        queue.Enqueue(time);
    }

    // Durée de vol en secondes, ou null sans lancer en attente de ce type.
    public double? Detonated(string type, double time)
    {
        if (!_pending.TryGetValue(type, out var queue))
            return null;
        while (queue.Count > 0)
        {
            var launched = queue.Dequeue();
            if (time - launched <= MaxFlightSeconds)
                return time - launched;
        }
        return null;
    }

    public void Clear() => _pending.Clear();

    // Type de grenade (vocabulaire de l'app) d'une entité projectile, ou null. Une
    // incendiaire CT est aussi un molotov_projectile.
    public static string? ProjectileType(string designerName) => designerName switch
    {
        "smokegrenade_projectile" => "smoke",
        "flashbang_projectile" => "flash",
        "hegrenade_projectile" => "he",
        "molotov_projectile" => "molotov",
        "decoy_projectile" => "decoy",
        _ => null,
    };
}
