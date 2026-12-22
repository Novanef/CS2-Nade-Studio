namespace LineupCapturePlugin;

// Logique pure (sans CounterStrikeSharp) du menu radio paginé, testée par
// LineupCapturePlugin.Tests. Le menu radio du client (hud-addon/resource/ui/radiopanel.txt)
// est fixe : 1-4 changent d'arme, 5-9 envoient `say .r5`…`.r9` sans libellé. Le plugin
// décide ici de l'action selon la page courante — qu'il connaît, puisque toute navigation
// passe par lui — et le HUD (HudLayout) affiche les libellés de cette page.

public enum MenuActionKind
{
    None,     // emplacement vide
    Navigate, // changement de page, géré ici
    Chat,     // commande chat du plugin (.botadd, .changelevel de_x…)
    App,      // action de l'application (capture, test, navigation entre lineups…)
}

public readonly record struct MenuEntry(int Key, string Label, MenuActionKind Kind, string Argument);

public class RadioMenu
{
    public const int FirstKey = 5;
    public const int LastKey = 9;
    private const int MapsPerPage = 3;

    // Ordre de app/data/maps.json.
    private static readonly string[] Maps =
        { "dust2", "mirage", "inferno", "cache", "ancient", "nuke", "anubis", "train", "vertigo", "overpass" };

    private static readonly int MapPageCount = (Maps.Length + MapsPerPage - 1) / MapsPerPage;

    private enum Page { Menu, Menu2, Lineups, Practice, Bots, Movement, Maps, Spawns }

    private Page _page = Page.Menu;
    private int _mapPage; // 0-based

    public string Title => _page switch
    {
        Page.Lineups => "LINEUPS",
        Page.Menu => "MENU 1 / 2",
        Page.Menu2 => "MENU 2 / 2",
        Page.Movement => "MOUVEMENT",
        Page.Practice => "PRACTICE",
        Page.Bots => "BOTS",
        Page.Spawns => "SPAWNS",
        _ => $"CARTES {_mapPage + 1} / {MapPageCount}",
    };

    public IReadOnlyList<MenuEntry> Entries => _page switch
    {
        Page.Lineups => new[]
        {
            App(5, "Capturer un waypoint", "capture"),
            App(6, "Tester le lineup", "test"),
            App(7, "Lineup précédent", "previous"),
            App(8, "Lineup suivant", "next"),
            Go(9, "← Menu", "menu"),
        },
        // Menu central (accueil) sur deux pages : chaque page y revient par 9, sur la page
        // du menu central d'où elle s'ouvre.
        Page.Menu => new[]
        {
            Go(5, "Lineups", "lineups"),
            Go(6, "Practice", "practice"),
            Go(7, "Bots", "bots"),
            Go(8, "Mouvement", "movement"),
            Go(9, "Plus…", "menu2"),
        },
        Page.Menu2 => new[]
        {
            Go(5, "Cartes", "maps"),
            Go(6, "Spawns", "spawns"),
            Empty(7),
            Empty(8),
            Go(9, "← Menu", "menu"),
        },
        Page.Practice => new[]
        {
            Chat(5, "Relancer la grenade", ".rethrow"),
            Chat(6, "Dernier lancer", ".last"),
            Chat(7, "Effacer les grenades", ".clearnades"),
            Chat(8, "Wallhack", ".wh"),
            Go(9, "← Menu", "menu"),
        },
        Page.Bots => new[]
        {
            Chat(5, "Placer un bot", ".botplace"),
            Chat(6, "Ajouter un bot", ".botadd"),
            Chat(7, "Retirer le plus proche", ".botkick"),
            Chat(8, "Retirer tous les bots", ".botclear"),
            Go(9, "← Menu", "menu"),
        },
        // Entraînement aux sauts et mouvements : checkpoint (position, angle) et noclip.
        Page.Movement => new[]
        {
            Chat(5, "Placer un checkpoint", ".cp"),
            Chat(6, "Aller au checkpoint", ".tp"),
            Chat(7, "Noclip", ".noclip"),
            Empty(8),
            Go(9, "← Menu", "menu"),
        },
        // Téléportation aux spawns (instant lineups) : parcours exécuté par l'app, qui
        // connaît les spawns de chaque carte et les lineups qui en partent.
        Page.Spawns => new[]
        {
            App(5, "Spawn T suivant", "spawn-t-next"),
            App(6, "Spawn CT suivant", "spawn-ct-next"),
            App(7, "Lineup suivant (ce spawn)", "spawn-lineup-next"),
            App(8, "Spawn précédent", "spawn-previous"),
            Go(9, "← Menu", "menu2"),
        },
        _ => MapEntries(),
    };

    // Applique la touche : change de page pour une navigation, et renvoie l'entrée pour
    // que l'appelant exécute une action Chat ou App. null : touche hors 5-9 ou vide.
    public MenuEntry? Press(int key)
    {
        if (key < FirstKey || key > LastKey)
            return null;

        IsOpen = true;

        var entry = Entries[key - FirstKey];
        switch (entry.Kind)
        {
            case MenuActionKind.None:
                return null;
            case MenuActionKind.Navigate:
                Navigate(entry.Argument);
                break;
        }
        return entry;
    }

    // Le serveur ne voit pas le menu radio du client : on le sait fermé à la connexion et
    // après un changement de carte (MarkClosed/Reset), ouvert dès qu'une touche 5-9 arrive.
    // Une fermeture par Échap ou 0 reste invisible.
    public bool IsOpen { get; private set; }

    public void MarkClosed() => IsOpen = false;

    public void Reset()
    {
        _page = Page.Menu;
        _mapPage = 0;
        IsOpen = false;
    }

    // `.r5`…`.r9` (texte chat envoyé par une entrée du menu radio) → touche, sinon null.
    public static int? ParseKey(string text)
    {
        if (text.Length != 3 || text[0] != '.' || char.ToLowerInvariant(text[1]) != 'r')
            return null;
        var key = text[2] - '0';
        return key >= FirstKey && key <= LastKey ? key : null;
    }

    private void Navigate(string target)
    {
        switch (target)
        {
            case "lineups": _page = Page.Lineups; break;
            case "menu": _page = Page.Menu; break;
            case "menu2": _page = Page.Menu2; break;
            case "movement": _page = Page.Movement; break;
            case "practice": _page = Page.Practice; break;
            case "bots": _page = Page.Bots; break;
            case "spawns": _page = Page.Spawns; break;
            case "maps": _page = Page.Maps; _mapPage = 0; break;
            case "maps-next": _mapPage = (_mapPage + 1) % MapPageCount; break;
        }
    }

    private MenuEntry[] MapEntries()
    {
        var entries = new MenuEntry[5];
        for (var i = 0; i < MapsPerPage; i++)
        {
            var index = _mapPage * MapsPerPage + i;
            entries[i] = index < Maps.Length
                ? Chat(FirstKey + i, $"de_{Maps[index]}", $".changelevel de_{Maps[index]}")
                : Empty(FirstKey + i);
        }
        entries[3] = Go(8, "Cartes suivantes", "maps-next");
        entries[4] = Go(9, "← Menu", "menu2");
        return entries;
    }

    private static MenuEntry App(int key, string label, string action) => new(key, label, MenuActionKind.App, action);
    private static MenuEntry Chat(int key, string label, string command) => new(key, label, MenuActionKind.Chat, command);
    private static MenuEntry Go(int key, string label, string target) => new(key, label, MenuActionKind.Navigate, target);
    private static MenuEntry Empty(int key) => new(key, "", MenuActionKind.None, "");
}
