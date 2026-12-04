using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;

namespace LineupCapturePlugin;

// HUD en jeu (PROTOTYPE) : entité custom_hud_layout créée à la volée sur la carte, qui
// affiche la mise en page Panorama de hud-addon/ (compilée par les Workshop Tools et
// fournie au client par l'addon). Pièges connus (nvmxre/cs2-ui-kit, docs/GOTCHAS.md) :
// - `layout` = chemin du fichier SOURCE, extension .xml comprise (ni .vxml ni .vxml_c :
//   le client n'affiche rien, sans erreur) ;
// - créer l'entité au début d'un round, pas au chargement du plugin ;
// - l'état par joueur envoyé avant que le client ait chargé la mise en page est perdu :
//   le renvoyer quelques secondes après le spawn.
public class HudLayout
{
    public const string LayoutPath = "panorama/layout/custom_game/nadestudio_hud.xml";
    private const string LinePanel = "ns_line1";

    private CCSCustomHudLayout? _entity;

    public void EnsureSpawned()
    {
        if (_entity is { IsValid: true })
            return;

        foreach (var old in Utilities.FindAllEntitiesByDesignerName<CCSCustomHudLayout>("custom_hud_layout"))
        {
            if (old.IsValid && old.StrLayout == LayoutPath)
                old.Remove();
        }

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

    public void Respawn()
    {
        if (_entity is { IsValid: true })
            _entity.Remove();
        _entity = null;
        EnsureSpawned();
    }

    public void SetLine(CCSPlayerController player, string text)
    {
        if (_entity is { IsValid: true } && player.IsValid)
            _entity.SetDialogVariableStringForPlayer(player, LinePanel, "line", text);
    }
}
