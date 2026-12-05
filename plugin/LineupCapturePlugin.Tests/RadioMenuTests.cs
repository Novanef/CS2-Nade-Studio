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
    public void StartsOnLineupsHome()
    {
        var menu = new RadioMenu();

        Assert.Equal("LINEUPS", menu.Title);
        Assert.Equal(new[] { 5, 6, 7, 8, 9 }, menu.Entries.Select(e => e.Key));
        Assert.Equal(new[] { "Capturer un waypoint", "Tester le lineup", "Lineup précédent", "Lineup suivant", "Menu…" }, Labels(menu));
    }

    [Fact]
    public void Lineups_AppActions_AreReturnedWithoutChangingPage()
    {
        var menu = new RadioMenu();

        var capture = menu.Press(5);
        var next = menu.Press(8);

        Assert.Equal(new MenuEntry(5, "Capturer un waypoint", MenuActionKind.App, "capture"), capture);
        Assert.Equal(MenuActionKind.App, next!.Value.Kind);
        Assert.Equal("next", next.Value.Argument);
        Assert.Equal("LINEUPS", menu.Title);
    }

    [Fact]
    public void Lineups_Nine_OpensMenuPage()
    {
        var menu = OnPage(9);

        Assert.Equal("MENU", menu.Title);
        Assert.Equal(new[] { "Practice", "Bots", "Cartes", "", "← Lineups" }, Labels(menu));
    }

    [Fact]
    public void EveryOtherPage_Nine_ReturnsHome()
    {
        foreach (var keys in new[] { new[] { 9 }, new[] { 9, 5 }, new[] { 9, 6 }, new[] { 9, 7 }, new[] { 9, 7, 8 } })
        {
            var menu = OnPage(keys);

            menu.Press(9);

            Assert.Equal("LINEUPS", menu.Title);
        }
    }

    [Fact]
    public void Practice_EntriesAreChatAndAppCommands()
    {
        var menu = OnPage(9, 5);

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
        var menu = OnPage(9, 6);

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
        var menu = OnPage(9, 7);
        var seen = new List<string>();

        for (var page = 1; page <= 4; page++)
        {
            Assert.Equal($"CARTES {page} / 4", menu.Title);
            seen.AddRange(menu.Entries.Where(e => e.Kind == MenuActionKind.Chat).Select(e => e.Argument));
            menu.Press(8);
        }

        Assert.Equal("CARTES 1 / 4", menu.Title);
        Assert.Equal(
            new[] { "mirage", "ancient", "inferno", "dust2", "nuke", "anubis", "overpass", "train", "vertigo", "cache" }
                .Select(m => $".changelevel de_{m}"),
            seen);
    }

    [Fact]
    public void Maps_EntryLabel_IsMapName()
    {
        var menu = OnPage(9, 7);

        Assert.Equal(new MenuEntry(5, "de_mirage", MenuActionKind.Chat, ".changelevel de_mirage"), menu.Entries[0]);
        Assert.Equal("Cartes suivantes", menu.Entries[3].Label);
    }

    [Fact]
    public void EmptyEntry_DoesNothing()
    {
        var menu = OnPage(9, 7, 8, 8, 8); // dernière page des cartes : de_cache seul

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
        Assert.Equal("LINEUPS", menu.Title);
    }

    [Fact]
    public void Reset_ReturnsHome()
    {
        var menu = OnPage(9, 7, 8);

        menu.Reset();

        Assert.Equal("LINEUPS", menu.Title);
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

    [Theory]
    [InlineData("smoke", "Smoke")]
    [InlineData("flash", "Flash")]
    [InlineData("he", "HE")]
    [InlineData("molotov", "Molotov")]
    [InlineData("decoy", "Decoy")]
    public void GrenadeLabel(string type, string expected)
    {
        Assert.Equal(expected, RadioMenu.GrenadeLabel(type));
    }
}
