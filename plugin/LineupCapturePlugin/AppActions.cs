namespace LineupCapturePlugin;

// Logique pure (sans CounterStrikeSharp) du canal plugin ↔ app pour le menu radio,
// testée par LineupCapturePlugin.Tests.

// Une action du menu destinée à l'app (capture, test, lineups…), numérotée pour que
// l'app ne traite chacune qu'une fois.
public readonly record struct AppAction(long Seq, string Action);

// File des actions de l'app : remplie par le thread principal (touche du menu), lue par
// le thread HTTP (GET /menu/actions?after=N) — d'où le verrou. Bornée : l'app interroge
// toutes les ~150 ms, seules les plus récentes comptent.
public class AppActionQueue
{
    public const int Capacity = 32;

    private readonly object _lock = new();
    private readonly Queue<AppAction> _actions = new();
    private long _last;

    public long Last
    {
        get { lock (_lock) return _last; }
    }

    // L'app sonde la file toutes les ~150 ms (GET /menu/actions) : sans nouvelles depuis
    // plus de 2 s, elle est considérée fermée et une action qui lui est destinée est
    // signalée sur le HUD au lieu d'attendre. `now` en secondes, même horloge partout.
    public const double AppTimeoutSeconds = 2.0;

    // Horloge commune au thread HTTP (MarkPolled) et au thread du jeu (IsAppConnected).
    public static double NowSeconds() => Environment.TickCount64 / 1000.0;
    private double? _lastPolled;

    public void MarkPolled(double now)
    {
        lock (_lock) _lastPolled = now;
    }

    public bool IsAppConnected(double now)
    {
        lock (_lock) return _lastPolled is { } polled && now - polled <= AppTimeoutSeconds;
    }

    public long Enqueue(string action)
    {
        lock (_lock)
        {
            _last++;
            _actions.Enqueue(new AppAction(_last, action));
            while (_actions.Count > Capacity)
                _actions.Dequeue();
            return _last;
        }
    }

    public IReadOnlyList<AppAction> Since(long after)
    {
        lock (_lock)
            return _actions.Where(a => a.Seq > after).ToList();
    }
}

// État envoyé par l'app pour le HUD (POST /hud/status) : ce qu'affichait la petite
// fenêtre de l'app (état + message) et le lineup en cours.
public sealed record AppStatus(string State, string Message, string Lineup, string LineupDetail, string Grenade)
{
    public static readonly string[] GrenadeTypes = { "smoke", "flash", "he", "molotov", "decoy" };

    // Classe CSS de l'icône de grenade du HUD (G_smoke…, image définie dans la feuille de
    // style) ; vide pour un type inconnu : pas d'icône plutôt qu'une classe inattendue.
    public static string GrenadeClass(string grenadeType)
        => GrenadeTypes.Contains(grenadeType) ? $"G_{grenadeType}" : "";

    // Classe CSS de la ligne d'état du HUD (couleur), selon l'état de l'app.
    public static string StatusClass(string state) => state switch
    {
        "error" => "Error",
        "captured" => "Ok",
        "capturing" or "ready" => "Info",
        _ => "",
    };
}
