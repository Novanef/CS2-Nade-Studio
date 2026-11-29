namespace LineupCapturePlugin.Models;

// Réponse de GET /grenades/last-detonation — voir GrenadeTracker.LastDetonation.
public class DetonationResponse
{
    public bool Found { get; set; }
    public long Sequence { get; set; }
    public string GrenadeType { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}
