using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;

namespace LineupCapturePlugin;

public sealed record HudState(
    string Map,
    string Status,
    string StatusClass,
    string Lineup,
    string LineupDetail,
    string LineupGrenade,
    string Bots,
    string LastThrow,
    string LastThrowGrenade,
    string MenuTitle,
    IReadOnlyList<MenuEntry> MenuEntries,
    bool MenuOpen);

// HUD en jeu : entité custom_hud_layout créée à la volée sur la carte, qui affiche la
// mise en page Panorama de hud-addon/ (compilée par les Workshop Tools, fournie au client
// par l'addon Workshop via MultiAddonManager). Pièges connus (nvmxre/cs2-ui-kit,
// docs/GOTCHAS.md) :
// - `layout` = chemin du fichier SOURCE, extension .xml comprise (ni .vxml ni .vxml_c :
//   le client n'affiche rien, sans erreur) ;
// - créer l'entité au début d'un round, pas au chargement du plugin ;
// - l'état par joueur envoyé avant que le client ait chargé la mise en page est perdu :
//   tout renvoyer quelques secondes après le spawn (voir RefreshHud).
public class HudLayout
{
    public const string LayoutPath = "panorama/layout/custom_game/nadestudio_hud.xml";

    private CCSCustomHudLayout? _entity;

    // Classes de couleur de la ligne d'état (AppStatus.StatusClass).
    private static readonly string[] StatusClasses = { "Ok", "Error", "Info" };

    public void EnsureSpawned()
    {
        if (_entity is { IsValid: true })
            return;

        foreach (var old in OurLayouts())
            old.Remove();

        var entity = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
        if (entity is null || !entity.IsValid)
        {
            Console.WriteLine("[LineupCapturePlugin] HUD : impossible de créer custom_hud_layout");
            return;
        }
        entity.StrLayout = LayoutPath;
        entity.DispatchSpawn();
        _entity = entity;
        Console.WriteLine("[LineupCapturePlugin] HUD : custom_hud_layout créé");
    }

    // Entité utilisable, en reprenant celle d'une instance précédente du plugin s'il le
    // faut : après un rechargement à chaud, _entity est vide alors que l'entité HUD créée
    // avant reste affichée chez le client — sans ça, Show/SetVisible ne faisaient rien
    // jusqu'au round suivant (ou `.hud`), sans erreur.
    private CCSCustomHudLayout? Current()
    {
        if (_entity is { IsValid: true })
            return _entity;
        _entity = OurLayouts().FirstOrDefault();
        return _entity;
    }

    // Un seul parcours des entités : FindAllEntitiesByDesignerName est très lent ici (le
    // même appel a déjà coûté 458 ms à .clearnades, voir RemoveAllGrenadeEffects) et
    // provoquait des pics d'image dans le traitement des commandes du joueur.
    private static List<CCSCustomHudLayout> OurLayouts()
        => Utilities.GetAllEntities()
            .Where(e => e.IsValid && e.DesignerName == "custom_hud_layout")
            .Select(e => new CCSCustomHudLayout(e.Handle))
            .Where(e => e.StrLayout == LayoutPath)
            .ToList();

    public void Respawn()
    {
        if (_entity is { IsValid: true })
            _entity.Remove();
        _entity = null;
        EnsureSpawned();
    }

    // Identifiants de panneaux et noms de variables : voir
    // hud-addon/panorama/layout/custom_game/nadestudio_hud.xml.
    public void Show(CCSPlayerController player, HudState state)
    {
        if (Current() is null || !player.IsValid)
            return;

        Set(player, "ns_map", "map", state.Map);
        Set(player, "ns_status", "status", state.Status);
        foreach (var cls in StatusClasses)
            _entity!.SetHasClassForPlayer(player, "ns_status", cls, cls == state.StatusClass);
        Set(player, "ns_lineup_name", "lineup", state.Lineup);
        Set(player, "ns_lineup_detail", "detail", state.LineupDetail);
        _entity!.SetHasClassForPlayer(player, "ns_lineup", "Hidden", state.Lineup.Length == 0);
        SetGrenadeIcon(player, "ns_lineup_icon", state.LineupGrenade);
        SetGrenadeIcon(player, "ns_last_icon", state.LastThrowGrenade);
        Set(player, "ns_bots", "bots", state.Bots);
        Set(player, "ns_last", "last", state.LastThrow);
        Set(player, "ns_menu_title", "title", state.MenuTitle);
        Set(player, "ns_hint", "hint", state.MenuOpen
            ? "1-4 armes comme d'habitude · 0 ou Échap ferme le menu"
            : "Appuie sur ta touche radio pour ouvrir le menu");
        _entity!.SetHasClassForPlayer(player, "ns_hint", "Alert", !state.MenuOpen);
        foreach (var entry in state.MenuEntries)
        {
            Set(player, $"ns_label{entry.Key}", "label", entry.Label);
            // État d'une bascule : « ✔ ON » vert ou « ✘ OFF » rouge (feuille de style).
            Set(player, $"ns_toggle{entry.Key}", "toggle", RadioMenu.ToggleText(entry.On));
            _entity.SetHasClassForPlayer(player, $"ns_toggle{entry.Key}", "On", entry.On == true);
            _entity.SetHasClassForPlayer(player, $"ns_toggle{entry.Key}", "Off", entry.On == false);
            _entity.SetHasClassForPlayer(player, $"ns_row{entry.Key}", "Off", entry.Kind == MenuActionKind.None);
        }
    }

    // false : aucune entité HUD (ni créée, ni reprise).
    public bool SetVisible(CCSPlayerController player, bool visible)
    {
        if (Current() is not { } entity || !player.IsValid)
            return false;
        entity.SetHasClassForPlayer(player, "ns_panel", "Hidden", !visible);
        return true;
    }

    // Une seule classe G_<type> active sur le panneau d'icône (image : feuille de style).
    private void SetGrenadeIcon(CCSPlayerController player, string panelId, string grenadeType)
    {
        var active = AppStatus.GrenadeClass(grenadeType);
        foreach (var type in AppStatus.GrenadeTypes)
        {
            var cls = AppStatus.GrenadeClass(type);
            _entity!.SetHasClassForPlayer(player, panelId, cls, cls == active);
        }
    }

    private void Set(CCSPlayerController player, string panelId, string variable, string value)
        => _entity!.SetDialogVariableStringForPlayer(player, panelId, variable, value);
}
