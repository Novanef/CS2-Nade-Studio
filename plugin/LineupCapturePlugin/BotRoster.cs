namespace LineupCapturePlugin;

// Logique pure (aucune dépendance CounterStrikeSharp) derrière `.botadd`, `.botkick` et
// `.help` — testée par LineupCapturePlugin.Tests. LineupCapturePlugin.cs ne fait que
// convertir les joueurs du jeu en BotInfo et appliquer le choix.

// Slot = CCSPlayerController.Slot, stable tant que le bot reste connecté.
public readonly record struct BotInfo(int Slot, Vec3 Position);

public class BotRoster
{
    // Bots placés par `.botplace`/`.botadd` : `.botadd` ne les reprend pas, pour pouvoir
    // en poser plusieurs. Un bot qui réapparaît (nouveau round) a quitté sa place et
    // redevient disponible — voir Forget, appelé à chaque spawn de bot.
    // L'angle de placement est gardé pour le réappliquer après chaque dégât : un dégât
    // réveille l'IA du bot, qui ramène alors sa tête vers sa visée interne (voir
    // LineupCapturePlugin.RestoreBotAngles).
    private readonly Dictionary<int, (float Pitch, float Yaw)> _placed = new();

    public void MarkPlaced(int slot, float pitch, float yaw) => _placed[slot] = (pitch, yaw);

    public void Forget(int slot) => _placed.Remove(slot);

    public (float Pitch, float Yaw)? PlacedAngles(int slot)
        => _placed.TryGetValue(slot, out var angles) ? angles : null;

    // `teamBots` : bots vivants de l'équipe du joueur. null = aucun libre, il faut en ajouter un.
    public int? ChooseBotToAdd(IEnumerable<BotInfo> teamBots)
        => teamBots.Where(b => !_placed.ContainsKey(b.Slot)).Select(b => (int?)b.Slot).FirstOrDefault();

    public static int? ChooseBotToKick(IEnumerable<BotInfo> bots, Vec3 playerPosition)
        => bots.OrderBy(b => DistanceSquared(b.Position, playerPosition)).Select(b => (int?)b.Slot).FirstOrDefault();

    private static float DistanceSquared(Vec3 a, Vec3 b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }
}

public static class ChatHelp
{
    public static readonly IReadOnlyList<(string Command, string Description)> Commands = new[]
    {
        (".help", "liste des commandes"),
        (".rethrow", "relance la dernière grenade"),
        (".last", "retour à la position du dernier lancer"),
        (".clearnades", "supprime fumées, feux et grenades en vol"),
        (".wh", "active ou désactive le wallhack (contours des joueurs à travers les murs)"),
        (".botplace", "déplace le bot le plus éloigné de ton équipe sur toi"),
        (".botadd", "place un bot de plus sur toi (sans déplacer les autres)"),
        (".botkick", "retire le bot le plus proche"),
        (".botclear", "retire tous les bots"),
        (".cp", "place un checkpoint (position et angle)"),
        (".tp", "retour au checkpoint"),
        (".noclip", "active ou désactive le noclip"),
        (".rec", "démarre ou termine l'enregistrement d'une séquence (point de départ : ta position)"),
        (".replay", "un bot rejoue la séquence une fois"),
        (".replayloop", "un bot rejoue la séquence en boucle (ou arrête la boucle)"),
        (".changelevel <map>", "change de carte"),
    };
}
