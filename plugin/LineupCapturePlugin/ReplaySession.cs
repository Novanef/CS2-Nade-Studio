namespace LineupCapturePlugin;

// Enregistrement et replay d'une séquence par un bot dédié (page Replay du menu radio).
// L'enregistrement des inputs eux-mêmes et leur rejeu sont faits par CS2-Bot-Controller
// (plugin natif installé à côté, piloté par ses commandes css_record/css_replay) ; cette
// classe garde le point de départ, la durée, le mode boucle et le bot dédié. Logique pure,
// testée par LineupCapturePlugin.Tests.
// Loadout / DefIndexes : armes du joueur au début de l'enregistrement (noms d'origine,
// VData, et identifiants d'arme). Le bot rejoue les changements d'arme par identifiant
// d'arme : avec son propre inventaire (P2000 au lieu de l'USP-S...), il ne trouvait pas
// l'arme et restait au couteau (voir ReplayInventory).
// Pickups : armes ramassées ou achetées pendant l'enregistrement, avec leur instant dans la
// séquence ; Ground : sol à remettre en état et ramassages triés (voir ReplayGround).
public readonly record struct ReplayPlan(
    Vec3 Start, float Pitch, float Yaw, double Duration, bool Loop,
    IReadOnlyList<string> Loadout, IReadOnlyList<ReplayPickup> Pickups,
    IReadOnlyDictionary<string, ushort> DefIndexes, GroundPlan Ground);

public readonly record struct ReplayPickup(double Offset, string Weapon);

public readonly record struct ReplayRequest(ReplayPlan? Plan, string? Error, bool StopLoop);

public sealed class ReplaySession
{
    private Vec3 _start;
    private float _pitch;
    private float _yaw;
    private double _startedAt;
    private double? _duration;
    private IReadOnlyList<string> _loadout = Array.Empty<string>();
    private IReadOnlyList<GroundWeapon> _groundAtStart = Array.Empty<GroundWeapon>();
    private GroundPlan _ground = GroundPlan.Empty;
    private IReadOnlyDictionary<string, ushort> _defIndexes = new Dictionary<string, ushort>();
    private readonly List<ReplayPickup> _pickups = new();

    public bool Recording { get; private set; }
    public bool Looping { get; private set; }
    public int? BotSlot { get; private set; }

    // null si accepté, sinon le message d'erreur pour le joueur.
    public string? StartRecording(
        Vec3 start, float pitch, float yaw, double now,
        IEnumerable<string>? loadout = null,
        IReadOnlyDictionary<string, ushort>? defIndexes = null,
        IEnumerable<GroundWeapon>? ground = null)
    {
        if (Recording)
            return "Enregistrement déjà en cours : « Fin d'enregistrement » pour l'arrêter.";
        Recording = true;
        Looping = false;
        (_start, _pitch, _yaw, _startedAt) = (start, pitch, yaw, now);
        _loadout = BotLoadout(loadout ?? Array.Empty<string>());
        _groundAtStart = (ground ?? Array.Empty<GroundWeapon>()).ToList();
        _defIndexes = new Dictionary<string, ushort>(defIndexes ?? new Dictionary<string, ushort>());
        _pickups.Clear();
        return null;
    }

    public string? StopRecording(double now, IEnumerable<GroundWeapon>? ground = null)
    {
        if (!Recording)
            return "Aucun enregistrement en cours.";
        Recording = false;
        _duration = now - _startedAt;
        _ground = ReplayGround.Plan(_groundAtStart, ground ?? Array.Empty<GroundWeapon>(), _pickups);
        return null;
    }

    // « Rejouer » (loop = false) joue une fois et arrête une boucle en cours ; « en boucle »
    // démarre une boucle, ou l'arrête si elle tourne déjà.
    public ReplayRequest Replay(bool loop)
    {
        if (Recording)
            return new ReplayRequest(null, "Enregistrement en cours : termine-le d'abord.", false);
        if (_duration is not { } duration)
            return new ReplayRequest(null, "Aucun enregistrement : commence par « Début d'enregistrement ».", false);
        if (loop && Looping)
        {
            Looping = false;
            return new ReplayRequest(null, null, true);
        }
        Looping = loop;
        return new ReplayRequest(
            new ReplayPlan(_start, _pitch, _yaw, duration, loop, _loadout, _pickups.ToList(), _defIndexes, _ground), null, false);
    }

    // Armes à donner au bot : une fois chacune (une 2e flash n'est qu'une munition de plus),
    // sans la bombe.
    public static IReadOnlyList<string> BotLoadout(IEnumerable<string> weapons) =>
        weapons.Where(w => !string.IsNullOrEmpty(w) && w != "weapon_c4").Distinct().ToList();

    public void RecordPickup(string weapon, double now)
    {
        if (Recording)
            _pickups.Add(new ReplayPickup(now - _startedAt, weapon));
    }

    // team : équipe du joueur à l'ajout du bot (équipe d'origine, celle du replay).
    public void AssignBot(int slot, int team)
    {
        BotSlot = slot;
        BotTeam = team;
    }

    public int BotTeam { get; private set; }

    // Entre deux replays, le bot n'est pas retiré mais rangé (maintenu en vol, endormi, sans
    // armes) très haut au-dessus de la carte, dans l'équipe adverse : le replay suivant
    // démarre sans attendre l'arrivée d'un bot. Pas dessous : le jeu tue ce qui descend sous
    // une certaine altitude. Pas loin à l'horizontale : le radar (zoom automatique selon les
    // coéquipiers) se dézoomait pour l'inclure. Équipe adverse : un coéquipier est toujours
    // au radar (le client garde sa dernière position reçue), un ennemi non repéré jamais.
    public static readonly Vec3 ParkPosition = new(0, 0, 12000);

    public static int ParkTeam(int team) => team == 2 ? 3 : 2;

    // Délai avant de ne plus envoyer le bot rangé au client : le temps qu'il reçoive son
    // changement d'équipe et sa nouvelle position.
    public const double HideDelaySeconds = 0.3;

    private double _parkedAt;

    public bool Playing { get; private set; }

    public void MarkPlaying() => Playing = true;

    public void MarkParked(double now)
    {
        Playing = false;
        _parkedAt = now;
    }

    public bool HidesFromClient(int slot, double now) => ShouldPark(slot) && now - _parkedAt >= HideDelaySeconds;

    // Le bot rangé réapparaît au spawn à un redémarrage de round : à ranger de nouveau.
    public bool ShouldPark(int slot) => BotSlot == slot && !Playing;

    public bool CanReuseBot(int playerTeam) => BotTeam == playerTeam;

    public void ForgetBot(int slot)
    {
        if (BotSlot == slot)
        {
            BotSlot = null;
            Looping = false;
            Playing = false;
        }
    }

    // Nouvelle carte : l'enregistrement ne vaut plus rien, le bot n'existe plus.
    public void Reset()
    {
        Recording = false;
        Looping = false;
        BotSlot = null;
        Playing = false;
        _duration = null;
    }
}
