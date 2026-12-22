using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace LineupCapturePlugin;

// Wallhack de practice (.wh, page Practice du menu radio) : contour des autres joueurs
// (bots compris) visible à travers les murs. Le jeu n'en a pas pour un joueur vivant
// (le X-ray, spec_show_xray, est réservé aux spectateurs) : chaque joueur reçoit une
// copie de son modèle qui le suit, dotée d'un glow. Deux props : un relais invisible
// accroché au pawn (FollowEntity), et le prop au glow accroché au relais — la technique
// courante des plugins CS# pour un glow qui suit l'animation du squelette. Spawnflag
// 256 : collision désactivée (balles et grenades touchent toujours le vrai joueur).
// Serveur local uniquement, un seul joueur humain (voir CLAUDE.md).
public sealed class Wallhack
{
    private const uint NoCollision = 256;

    private readonly Dictionary<int, (CDynamicProp Relay, CDynamicProp Glow)> _glows = new();

    // Activé par défaut : les bots reçoivent leur contour dès leur apparition.
    public bool Enabled { get; private set; } = true;

    // Vu par HttpApiServer (/debug/wallhack) pour le diagnostic.
    public static Wallhack? Current { get; private set; }

    public Wallhack() => Current = this;

    // Diagnostic : état et props de chaque joueur suivi.
    public object Describe() => new
    {
        enabled = Enabled,
        props = _glows.Select(kv => new
        {
            slot = kv.Key,
            relayValid = kv.Value.Relay.IsValid,
            glowValid = kv.Value.Glow.IsValid,
            model = kv.Value.Glow.IsValid ? kv.Value.Glow.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName : null,
            origin = kv.Value.Glow.IsValid ? kv.Value.Glow.AbsOrigin?.ToString() : null,
            glowType = kv.Value.Glow.IsValid ? kv.Value.Glow.Glow.GlowType : -1,
            glowColor = kv.Value.Glow.IsValid ? kv.Value.Glow.Glow.GlowColorOverride.ToString() : null,
            render = kv.Value.Glow.IsValid ? kv.Value.Glow.RenderMode.ToString() : null,
        }).ToList(),
        lastSkip = LastSkip,
    };

    public string? LastSkip { get; private set; }

    public bool Toggle()
    {
        Enabled = !Enabled;
        if (Enabled)
            RefreshAll();
        else
            RemoveAll();
        return Enabled;
    }

    // Glow de chaque autre joueur vivant qui n'en a pas (ou plus : un redémarrage de
    // round supprime les entités créées à la volée).
    public void RefreshAll()
    {
        if (!Enabled)
            return;
        foreach (var player in Utilities.GetPlayers())
            Attach(player);
    }

    public void Attach(CCSPlayerController player)
    {
        if (!Enabled || !player.IsValid || !player.IsBot || _hidden.Contains(player.Slot))
            return;
        var pawn = player.PlayerPawn.Value;
        if (pawn is null || !pawn.IsValid || pawn.LifeState != (byte)LifeState_t.LIFE_ALIVE)
            return;
        if (_glows.TryGetValue(player.Slot, out var existing) && existing.Glow.IsValid && existing.Relay.IsValid)
            return;
        Detach(player.Slot);

        var model = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName;
        if (string.IsNullOrEmpty(model))
        {
            LastSkip = $"slot {player.Slot} : modèle vide";
            return;
        }

        // Séquence reprise du plugin serveur cs2-esp-players-goldkingz (oqyh, à jour
        // 2026-09), seule variante qui marche ici : retirer le bit EF_IN_STAGING_LIST
        // (1 << 2) de l'entité tout juste créée avant SetModel — sans ça, assertion moteur
        // et minidump à chaque appel (~1,6 s figé, joueur déconnecté) — puis SetModel,
        // DispatchSpawn, et le glow réglé après le spawn. Testé en jeu : un modèle passé
        // en keyvalue au spawn n'est pas accroché par FollowEntity, et SetParent fait
        // disparaître le glow.
        var relay = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        var glow = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        if (relay is null || glow is null)
        {
            LastSkip = "CreateEntityByName a renvoyé null";
            return;
        }

        LeaveStagingList(relay);
        relay.SetModel(model);
        relay.DispatchSpawn();
        relay.Spawnflags = NoCollision;
        relay.RenderMode = RenderMode_t.kRenderNone;

        LeaveStagingList(glow);
        glow.Render = Color.FromArgb(1, 0, 0, 0); // modèle quasi invisible, seul le contour se voit
        glow.SetModel(model);
        glow.DispatchSpawn();
        glow.Spawnflags = NoCollision;
        glow.Glow.GlowColorOverride = TeamColor(player.TeamNum);
        glow.Glow.GlowRange = 5000;
        glow.Glow.GlowRangeMin = 0;
        glow.Glow.GlowTeam = -1;
        glow.Glow.GlowType = 3;

        relay.AcceptInput("FollowEntity", pawn, relay, "!activator");
        glow.AcceptInput("FollowEntity", relay, glow, "!activator");
        _glows[player.Slot] = (relay, glow);
    }

    public void Detach(int slot)
    {
        if (!_glows.Remove(slot, out var props))
            return;
        if (props.Glow.IsValid)
            props.Glow.Remove();
        if (props.Relay.IsValid)
            props.Relay.Remove();
    }

    private const uint EfInStagingList = 1u << 2;

    private static void LeaveStagingList(CBaseEntity entity)
    {
        if (entity.CBodyComponent?.SceneNode?.Owner?.Entity is { } identity)
            identity.Flags &= ~EfInStagingList;
    }

    // Nouvelle carte : les entités n'existent plus, rien à supprimer.
    public void Forget()
    {
        _glows.Clear();
        _hidden.Clear();
    }

    // Joueurs sans contour (bot de replay rangé sous la carte). true si l'état a changé.
    private readonly HashSet<int> _hidden = new();

    public bool SetHidden(int slot, bool hidden)
    {
        if (!hidden)
            return _hidden.Remove(slot);
        Detach(slot);
        return _hidden.Add(slot);
    }

    // Index des props, à retirer de la transmission pendant une capture d'écran.
    public IEnumerable<uint> EntityIndexes() =>
        _glows.Values.SelectMany(p => new[] { p.Relay, p.Glow }).Where(e => e.IsValid).Select(e => e.Index);

    private void RemoveAll()
    {
        foreach (var slot in _glows.Keys.ToList())
            Detach(slot);
    }

    // Rouge pour les T, bleu pour les CT (pas de jaune/orange, illisible sur les cartes
    // sableuses).
    private static Color TeamColor(int team) =>
        team == 2 ? Color.FromArgb(255, 255, 60, 60) : Color.FromArgb(255, 70, 150, 255);
}
