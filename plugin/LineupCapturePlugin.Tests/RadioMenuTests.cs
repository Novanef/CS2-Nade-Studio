using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class RadioMenuTests
{
    private static RadioMenu OnPage(params int[] keys)
    {
        var menu = new RadioMenu();
        foreach (var key in keys)
            menu.Press(key);
        return menu;
    }

    private static string[] Labels(RadioMenu menu) => menu.Entries.Select(e => e.Label).ToArray();

    [Fact]
    public void StartsOnCentralMenu()
    {
        var menu = new RadioMenu();

        Assert.Equal("MENU", menu.Title);
        Assert.Equal(new[] { 5, 6, 7, 8, 9 }, menu.Entries.Select(e => e.Key));
        Assert.Equal(new[] { "Lineups", "Practice", "Bots", "Cartes", "Spawns" }, Labels(menu));
    }

    [Fact]
    public void CentralMenu_OpensEachPage()
    {
        Assert.Equal("LINEUPS", OnPage(5).Title);
        Assert.Equal("PRACTICE", OnPage(6).Title);
        Assert.Equal("BOTS", OnPage(7).Title);
        Assert.Equal("CARTES 1 / 4", OnPage(8).Title);
        Assert.Equal("SPAWNS", OnPage(9).Title);
    }

    [Fact]
    public void Lineups_EntriesAndBackToMenu()
    {
        var menu = OnPage(5);

        Assert.Equal(new[] { "Capturer un waypoint", "Tester le lineup", "Lineup précédent", "Lineup suivant", "← Menu" }, Labels(menu));
    }

    [Fact]
    public void Lineups_AppActions_AreReturnedWithoutChangingPage()
    {
        var menu = OnPage(5);

        var capture = menu.Press(5);
        var next = menu.Press(8);

        Assert.Equal(new MenuEntry(5, "Capturer un waypoint", MenuActionKind.App, "capture"), capture);
        Assert.Equal(MenuActionKind.App, next!.Value.Kind);
        Assert.Equal("next", next.Value.Argument);
        Assert.Equal("LINEUPS", menu.Title);
    }

    [Fact]
    public void EveryPage_Nine_ReturnsToCentralMenu()
    {
        foreach (var keys in new[] { new[] { 5 }, new[] { 6 }, new[] { 7 }, new[] { 8 }, new[] { 8, 8 }, new[] { 9 } })
        {
            var menu = OnPage(keys);

            menu.Press(9);

            Assert.Equal("MENU", menu.Title);
        }
    }

    [Fact]
    public void Spawns_EntriesAreAppActions()
    {
        var menu = OnPage(9);

        Assert.Equal(new[] { "Spawn T suivant", "Spawn CT suivant", "Lineup suivant (ce spawn)", "Spawn précédent", "← Menu" }, Labels(menu));
        Assert.Equal(new MenuEntry(5, "Spawn T suivant", MenuActionKind.App, "spawn-t-next"), menu.Press(5));
        Assert.Equal("spawn-ct-next", menu.Press(6)!.Value.Argument);
        Assert.Equal("spawn-lineup-next", menu.Press(7)!.Value.Argument);
        Assert.Equal("spawn-previous", menu.Press(8)!.Value.Argument);
        Assert.Equal("SPAWNS", menu.Title);
    }

    [Fact]
    public void Practice_EntriesAreChatAndAppCommands()
    {
        var menu = OnPage(6);

        Assert.Equal("PRACTICE", menu.Title);
        Assert.Equal(new MenuEntry(5, "Relancer la grenade", MenuActionKind.Chat, ".rethrow"), menu.Press(5));
        Assert.Equal(new MenuEntry(6, "Dernier lancer", MenuActionKind.Chat, ".last"), menu.Press(6));
        Assert.Equal(new MenuEntry(7, "Effacer les grenades", MenuActionKind.Chat, ".clearnades"), menu.Press(7));
        Assert.Equal(new MenuEntry(8, "Carte du lineup", MenuActionKind.App, "fixmap"), menu.Press(8));
        Assert.Equal("PRACTICE", menu.Title);
    }

    [Fact]
    public void Bots_EntriesAreBotChatCommands()
    {
        var menu = OnPage(7);

        Assert.Equal("BOTS", menu.Title);
        Assert.Equal(".botplace", menu.Press(5)!.Value.Argument);
        Assert.Equal(".botadd", menu.Press(6)!.Value.Argument);
        Assert.Equal(".botkick", menu.Press(7)!.Value.Argument);
        Assert.Equal(".botclear", menu.Press(8)!.Value.Argument);
        Assert.Equal("BOTS", menu.Title);
    }

    [Fact]
    public void Maps_ThreeMapsPerPage_EightCyclesThroughFourPages()
    {
        var menu = OnPage(8);
        var seen = new List<string>();

        for (var page = 1; page <= 4; page++)
        {
            Assert.Equal($"CARTES {page} / 4", menu.Title);
            seen.AddRange(menu.Entries.Where(e => e.Kind == MenuActionKind.Chat).Select(e => e.Argument));
            menu.Press(8);
        }

        Assert.Equal("CARTES 1 / 4", menu.Title);
        Assert.Equal(
            new[] { "dust2", "mirage", "inferno", "cache", "ancient", "nuke", "anubis", "train", "vertigo", "overpass" }
                .Select(m => $".changelevel de_{m}"),
            seen);
    }

    [Fact]
    public void Maps_EntryLabel_IsMapName()
    {
        var menu = OnPage(8);

        Assert.Equal(new MenuEntry(5, "de_dust2", MenuActionKind.Chat, ".changelevel de_dust2"), menu.Entries[0]);
        Assert.Equal("Cartes suivantes", menu.Entries[3].Label);
    }

    [Fact]
    public void EmptyEntry_DoesNothing()
    {
        var menu = OnPage(8, 8, 8, 8); // dernière page des cartes : de_overpass seul

        Assert.Equal("CARTES 4 / 4", menu.Title);
        Assert.Equal(MenuActionKind.None, menu.Entries[1].Kind);
        Assert.Null(menu.Press(6));
        Assert.Equal("CARTES 4 / 4", menu.Title);
    }

    [Fact]
    public void KeysOutsideFiveToNine_AreIgnored()
    {
        var menu = new RadioMenu();

        Assert.Null(menu.Press(4));
        Assert.Null(menu.Press(0));
        Assert.Equal("MENU", menu.Title);
    }

    [Fact]
    public void Reset_ReturnsHome()
    {
        var menu = OnPage(8, 8);

        menu.Reset();

        Assert.Equal("MENU", menu.Title);
    }

    [Theory]
    [InlineData(".r5", 5)]
    [InlineData(".r9", 9)]
    [InlineData(".R7", 7)]
    public void ParseKey_RadioCommand(string text, int expected)
    {
        Assert.Equal(expected, RadioMenu.ParseKey(text));
    }

    [Theory]
    [InlineData(".r4")]
    [InlineData(".r10")]
    [InlineData(".rethrow")]
    [InlineData(".r")]
    public void ParseKey_NotARadioCommand(string text)
    {
        Assert.Null(RadioMenu.ParseKey(text));
    }

    [Fact]
    public void MenuIsClosed_UntilAKeyArrives()
    {
        var menu = new RadioMenu();

        Assert.False(menu.IsOpen);
        menu.Press(9); // même une touche sans action prouve que le menu est ouvert
        Assert.True(menu.IsOpen);
    }

    [Fact]
    public void MarkClosed_AfterConnectionOrMapChange()
    {
        var menu = OnPage(5);

        menu.MarkClosed();

        Assert.False(menu.IsOpen);
        Assert.Equal("LINEUPS", menu.Title); // la page courante est conservée
    }

    [Fact]
    public void Reset_AlsoMarksClosed()
    {
        var menu = OnPage(5);

        menu.Reset();

        Assert.False(menu.IsOpen);
    }
}
