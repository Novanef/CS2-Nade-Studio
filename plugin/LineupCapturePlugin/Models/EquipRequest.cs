namespace LineupCapturePlugin.Models;

public class EquipRequest
{
    public string Grenade { get; set; } = "";

    // Camp du lineup ("T"/"CT") : choisit molotov ou incendiaire. Absent (ancienne app) :
    // camp du joueur.
    public string? Side { get; set; }
}
