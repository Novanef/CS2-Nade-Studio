namespace LineupCapturePlugin.Models;

// POST /hud/status : état de l'app affiché par le HUD en jeu (voir AppStatus).
public class HudStatusRequest
{
    public string State { get; set; } = "";
    public string Message { get; set; } = "";
    public string Lineup { get; set; } = "";
    public string LineupDetail { get; set; } = "";
    public string Grenade { get; set; } = "";
}
