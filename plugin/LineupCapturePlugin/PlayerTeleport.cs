using CounterStrikeSharp.API.Core;

namespace LineupCapturePlugin;

public static class PlayerTeleport
{
    // setpos/setang via une commande client (comme si le joueur les tapait lui-même
    // dans sa console), plutôt que Teleport(). Passer un pitch non nul à Teleport()
    // fait pencher tout le corps du joueur — confirmé comme une limitation du moteur
    // CS2 actuel lui-même (reproduit à l'identique avec SharpTimer, plugin de
    // référence en production ; bug ouvert et non résolu :
    // github.com/Letaryat/poor-sharptimer/issues/133). setpos/setang passe par un
    // chemin de code natif différent qui n'a pas ce problème. Nécessite sv_cheats 1
    // sur le serveur (voir cfg/gamemode_competitive_server.cfg). Marche aussi pour un
    // bot (fake client, FL_FAKECLIENT) — voir PlaceBotOnPlayer.
    public static void SetPosAng(CCSPlayerController player, float x, float y, float z, float pitch, float yaw)
    {
        var pos = FormattableString.Invariant($"{x} {y} {z}");
        var ang = FormattableString.Invariant($"{pitch} {yaw} 0");
        player.ExecuteClientCommandFromServer($"setpos {pos}");
        player.ExecuteClientCommandFromServer($"setang {ang}");
    }
}
