using System.Globalization;

namespace LineupCapturePlugin;

// Logique pure (aucune dépendance CounterStrikeSharp) derrière le point d'impact,
// `.last` et les stats de grenade sur bot — testée par LineupCapturePlugin.Tests.
// LineupCapturePlugin.cs ne fait que brancher les événements du jeu dessus.

public readonly record struct Vec3(float X, float Y, float Z);

public sealed record Detonation(long Sequence, string GrenadeType, Vec3 Position);

public sealed record LastThrow(Vec3 Position, float Pitch, float Yaw);

public enum DamageKind
{
    None,
    He,
    Fire,
    Weapon, // balle, couteau, impact direct d'une grenade...
}

public class GrenadeTracker
{
    // Délai max entre le saut et le lâcher pour qu'un lancer en l'air soit considéré
    // comme un jumpthrow (y compris course + saut) — au-delà, le joueur était en l'air
    // pour une autre raison (chute) et la position du saut n'a plus de sens.
    public const double JumpWindowSeconds = 1.5;

    private long _sequence;
    private (Vec3 Position, double Time)? _lastJump;

    // Dernière détonation du joueur humain. Sequence augmente à chaque détonation :
    // l'app s'en sert pour distinguer un nouveau lancer d'un ancien (voir
    // app/core/impact.py), le même résultat étant renvoyé à chaque sondage.
    public Detonation? LastDetonation { get; private set; }

    // Position où `.last` ramène le joueur : la dernière position au sol avant le
    // lancer (avant le saut pour un jumpthrow), avec l'angle au moment du lâcher.
    public LastThrow? LastThrow { get; private set; }

    public void RecordDetonation(string grenadeType, Vec3 position)
    {
        _sequence++;
        LastDetonation = new Detonation(_sequence, grenadeType, position);
    }

    public void RecordJump(Vec3 position, double time) => _lastJump = (position, time);

    public void RecordThrow(Vec3 currentPosition, float pitch, float yaw, bool onGround, double time)
    {
        var position = currentPosition;
        if (!onGround && _lastJump is { } jump && time - jump.Time <= JumpWindowSeconds)
            position = jump.Position;

        _lastJump = null;
        LastThrow = new LastThrow(position, pitch, yaw);
    }

    // `weapon` de l'événement player_hurt : "hegrenade" pour une HE ; "inferno" pour
    // le feu d'un molotov/incendiaire ("molotov"/"incgrenade" gardés par précaution
    // pour l'impact direct de la bouteille) ; sinon le nom de l'arme (balles, couteau).
    public static DamageKind ClassifyDamageWeapon(string weapon) => weapon switch
    {
        "" => DamageKind.None,
        "hegrenade" => DamageKind.He,
        "inferno" or "molotov" or "incgrenade" => DamageKind.Fire,
        _ => DamageKind.Weapon,
    };
}

// Le feu d'un molotov inflige des dégâts par petits paquets répétés : on les cumule
// par bot et on ne rapporte le total qu'une fois le bot sorti du feu (aucun dégât
// pendant QuietSeconds).
public class FireDamageAggregator
{
    public const double QuietSeconds = 1.0;

    private readonly Dictionary<int, (int Total, double LastTime)> _byVictim = new();

    public void Add(int victim, int damage, double time)
    {
        var total = _byVictim.TryGetValue(victim, out var current) ? current.Total : 0;
        _byVictim[victim] = (total + damage, time);
    }

    public List<(int Victim, int Total)> Flush(double now)
    {
        var released = _byVictim
            .Where(kv => now - kv.Value.LastTime >= QuietSeconds)
            .Select(kv => (Victim: kv.Key, Total: kv.Value.Total))
            .ToList();
        foreach (var (victim, _) in released)
            _byVictim.Remove(victim);
        return released;
    }
}

// Couleurs des messages chat : codes de couleur CS2 (ChatColors) fournis par le plugin,
// chaînes vides par défaut (texte brut, utilisé par les tests). Chaque segment coloré
// est refermé par Default pour que la suite du message reprenne la couleur normale.
public sealed record ChatStyle(string Default, string Label, string Value, string Part, string Name, string Lethal)
{
    public static readonly ChatStyle Plain = new("", "", "", "", "", "");
}

public static class BotStatsMessages
{
    // Un ennemi a 100 PV : à partir de 100 dégâts, le coup l'aurait tué. Le bot, lui,
    // survit toujours (PV très élevés en interne, voir LineupCapturePlugin.BotHealth).
    public const int EnemyHealth = 100;

    public static string Flash(string botName, float duration, ChatStyle? style = null)
    {
        var c = style ?? ChatStyle.Plain;
        var seconds = duration.ToString("0.00", CultureInfo.InvariantCulture);
        return $"{c.Label}Flash{c.Default} : {c.Name}{botName}{c.Default} aveuglé {c.Value}{seconds} s{c.Default}";
    }

    // Temps de vol d'une grenade du joueur (FlightTimer), point décimal comme Flash.
    public static string Flight(string grenadeType, double seconds, ChatStyle? style = null)
    {
        var c = style ?? ChatStyle.Plain;
        var label = grenadeType switch
        {
            "smoke" => "Smoke",
            "flash" => "Flash",
            "he" => "HE",
            "molotov" => "Molotov",
            "decoy" => "Decoy",
            _ => grenadeType,
        };
        var value = seconds.ToString("0.00", CultureInfo.InvariantCulture);
        return $"{c.Label}{label}{c.Default} : vol {c.Value}{value} s{c.Default}";
    }

    public static string He(string botName, int damage, ChatStyle? style = null) =>
        Damage("HE", null, botName, damage, style ?? ChatStyle.Plain);

    public static string Fire(string botName, int damage, ChatStyle? style = null) =>
        Damage("Molotov", null, botName, damage, style ?? ChatStyle.Plain);

    public static string Shot(string weapon, int hitGroup, string botName, int damage, ChatStyle? style = null) =>
        Damage(WeaponName(weapon), HitGroupLabel(hitGroup), botName, damage, style ?? ChatStyle.Plain);

    private static string Damage(string label, string? part, string botName, int damage, ChatStyle c)
    {
        var where = part is null ? "" : $" ({c.Part}{part}{c.Default})";
        var lethal = damage >= EnemyHealth ? $"{c.Lethal} — mortel{c.Default}" : "";
        return $"{c.Label}{label}{c.Default} : {c.Value}{damage}{c.Default} dégâts{where} sur {c.Name}{botName}{c.Default}{lethal}";
    }

    // Valeurs de `hitgroup` de player_hurt (HITGROUP_* du moteur Source).
    public static string? HitGroupLabel(int hitGroup) => hitGroup switch
    {
        1 => "tête",
        2 => "torse",
        3 => "ventre",
        4 => "bras gauche",
        5 => "bras droit",
        6 => "jambe gauche",
        7 => "jambe droite",
        8 => "cou",
        _ => null,
    };

    private static readonly Dictionary<string, string> WeaponNames = new()
    {
        ["ak47"] = "AK-47", ["m4a1"] = "M4A4", ["m4a1_silencer"] = "M4A1-S", ["awp"] = "AWP",
        ["ssg08"] = "SSG 08", ["sg556"] = "SG 553", ["aug"] = "AUG", ["famas"] = "FAMAS",
        ["galilar"] = "Galil AR", ["scar20"] = "SCAR-20", ["g3sg1"] = "G3SG1",
        ["glock"] = "Glock-18", ["hkp2000"] = "P2000", ["usp_silencer"] = "USP-S", ["p250"] = "P250",
        ["elite"] = "Dual Berettas", ["fiveseven"] = "Five-SeveN", ["tec9"] = "Tec-9", ["cz75a"] = "CZ75-Auto",
        ["deagle"] = "Desert Eagle", ["revolver"] = "R8 Revolver",
        ["mac10"] = "MAC-10", ["mp9"] = "MP9", ["mp7"] = "MP7", ["mp5sd"] = "MP5-SD", ["ump45"] = "UMP-45",
        ["p90"] = "P90", ["bizon"] = "PP-Bizon", ["nova"] = "Nova", ["xm1014"] = "XM1014",
        ["sawedoff"] = "Sawed-Off", ["mag7"] = "MAG-7", ["m249"] = "M249", ["negev"] = "Negev",
        ["taser"] = "Zeus x27", ["smokegrenade"] = "Smoke", ["flashbang"] = "Flash", ["decoy"] = "Decoy",
    };

    // Arme à afficher pour un tir. Le `weapon` de player_hurt est le nom fusionné par le
    // moteur après spawn (hkp2000 pour l'USP-S, m4a1 pour la M4A1-S, deagle pour le R8 —
    // voir GetSpawnDesignerName) ; si l'arme en main du tireur porte ce même nom fusionné,
    // son nom d'origine (VData) est le vrai.
    public static string ShotWeapon(string eventWeapon, string? activeDesignerName, string? activeSpawnName)
    {
        if (activeDesignerName is null || activeSpawnName is null)
            return eventWeapon;
        if (StripWeaponPrefix(activeDesignerName) != StripWeaponPrefix(eventWeapon))
            return eventWeapon;
        return activeSpawnName == activeDesignerName ? eventWeapon : activeSpawnName;
    }

    private static string StripWeaponPrefix(string raw) =>
        raw.StartsWith("weapon_", StringComparison.Ordinal) ? raw["weapon_".Length..] : raw;

    // Le nom brut peut arriver avec ou sans préfixe "weapon_" ; tous les couteaux
    // ("knife", "knife_t", "bayonet"...) sont regroupés sous « Couteau ».
    public static string WeaponName(string raw)
    {
        var name = StripWeaponPrefix(raw);
        if (WeaponNames.TryGetValue(name, out var display))
            return display;
        if (name.StartsWith("knife", StringComparison.Ordinal) || name == "bayonet")
            return "Couteau";
        return raw;
    }
}
