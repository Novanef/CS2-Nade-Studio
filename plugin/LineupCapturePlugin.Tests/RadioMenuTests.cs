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
    public void StartsOnCentralMenuPageOne()
    {
        var menu = new RadioMenu();

        Assert.Equal("MENU 1 / 2", menu.Title);
        Assert.Equal(new[] { 5, 6, 7, 8, 9 }, menu.Entries.Select(e => e.Key));
        Assert.Equal(new[] { "Lineups", "Practice", "Bots", "Mouvement", "Plus…" }, Labels(menu));
    }

    [Fact]
    public void CentralMenuPageTwo_MapsAndSpawns()
    {
        var menu = OnPage(9);

        Assert.Equal("MENU 2 / 2", menu.Title);
        Assert.Equal(new[] { "Cartes", "Spawns", "Replay", "", "← Menu" }, Labels(menu));
    }

    [Fact]
    public void CentralMenu_OpensEachPage()
    {
        Assert.Equal("LINEUPS", OnPage(5).Title);
        Assert.Equal("PRACTICE", OnPage(6).Title);
        Assert.Equal("BOTS", OnPage(7).Title);
        Assert.Equal("MOUVEMENT", OnPage(8).Title);
        Assert.Equal("CARTES 1 / 4", OnPage(9, 5).Title);
        Assert.Equal("SPAWNS", OnPage(9, 6).Title);
        Assert.Equal("REPLAY", OnPage(9, 7).Title);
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
    public void PagesOfMenuOne_Nine_ReturnToMenuOne()
    {
        foreach (var keys in new[] { new[] { 5 }, new[] { 6 }, new[] { 7 }, new[] { 8 }, new[] { 9 } })
        {
            var menu = OnPage(keys);

            menu.Press(9);

            Assert.Equal("MENU 1 / 2", menu.Title);
        }
    }

    [Fact]
    public void PagesOfMenuTwo_Nine_ReturnToMenuTwo()
    {
        foreach (var keys in new[] { new[] { 9, 5 }, new[] { 9, 5, 8 }, new[] { 9, 6 }, new[] { 9, 7 } })
        {
            var menu = OnPage(keys);

            menu.Press(9);

            Assert.Equal("MENU 2 / 2", menu.Title);
        }
    }

    [Fact]
    public void Replay_RecordingIsOneToggle()
    {
        var menu = OnPage(9, 7);

        Assert.Equal(new[] { "Enregistrement", "Rejouer", "Rejouer en boucle", "", "← Menu" }, Labels(menu));
        Assert.Equal(new MenuEntry(5, "Enregistrement", MenuActionKind.Chat, ".rec", On: false), menu.Press(5));
        Assert.Equal(new MenuEntry(6, "Rejouer", MenuActionKind.Chat, ".replay"), menu.Press(6));
        Assert.Equal(new MenuEntry(7, "Rejouer en boucle", MenuActionKind.Chat, ".replayloop", On: false), menu.Press(7));
        Assert.Equal("REPLAY", menu.Title);
    }

    [Fact]
    public void Toggles_ShowCurrentState()
    {
        // Arrange
        var menu = new RadioMenu { Toggles = new MenuToggles(Wallhack: true, Recording: true, ReplayLoop: true, Noclip: true) };

        // Act
        menu.Press(6); // Practice
        var wallhack = menu.Entries[3];
        menu.Press(9);
        menu.Press(8); // Mouvement
        var noclip = menu.Entries[2];
        menu.Press(9);
        menu.Press(9);
        menu.Press(7); // Replay
        var recording = menu.Entries[0];
        var loop = menu.Entries[2];

        // Assert
        Assert.True(wallhack.On);
        Assert.True(noclip.On);
        Assert.True(recording.On);
        Assert.True(loop.On);
    }

    [Theory]
    [InlineData(true, "✔ ON")]
    [InlineData(false, "✘ OFF")]
    [InlineData(null, "")]
    public void ToggleText_ForHud(bool? on, string expected)
    {
        Assert.Equal(expected, RadioMenu.ToggleText(on));
    }

    [Fact]
    public void PlainActions_AreNotToggles()
    {
        var menu = OnPage(6);

        Assert.Null(menu.Entries[0].On);
        Assert.Null(menu.Entries[4].On);
    }

    [Fact]
    public void Spawns_EntriesAreAppActions()
    {
        var menu = OnPage(9, 6);

        Assert.Equal(new[] { "Spawn T suivant", "Spawn CT suivant", "Lineup suivant (ce spawn)", "Spawn précédent", "← Menu" }, Labels(menu));
        Assert.Equal(new MenuEntry(5, "Spawn T suivant", MenuActionKind.App, "spawn-t-next"), menu.Press(5));
        Assert.Equal("spawn-ct-next", menu.Press(6)!.Value.Argument);
        Assert.Equal("spawn-lineup-next", menu.Press(7)!.Value.Argument);
        Assert.Equal("spawn-previous", menu.Press(8)!.Value.Argument);
        Assert.Equal("SPAWNS", menu.Title);
    }

    [Fact]
    public void Practice_EntriesAreChatCommands()
    {
        var menu = OnPage(6);

        Assert.Equal("PRACTICE", menu.Title);
        Assert.Equal(new MenuEntry(5, "Relancer la grenade", MenuActionKind.Chat, ".rethrow"), menu.Press(5));
        Assert.Equal(new MenuEntry(6, "Dernier lancer", MenuActionKind.Chat, ".last"), menu.Press(6));
        Assert.Equal(new MenuEntry(7, "Effacer les grenades", MenuActionKind.Chat, ".clearnades"), menu.Press(7));
        Assert.Equal(new MenuEntry(8, "Wallhack", MenuActionKind.Chat, ".wh", On: false), menu.Press(8));
        Assert.Equal("PRACTICE", menu.Title);
    }

    [Fact]
    public void Movement_CheckpointAndNoclip()
    {
        var menu = OnPage(8);

        Assert.Equal(new[] { "Placer un checkpoint", "Aller au checkpoint", "Noclip", "", "← Menu" }, Labels(menu));
        Assert.Equal(new MenuEntry(5, "Placer un checkpoint", MenuActionKind.Chat, ".cp"), menu.Press(5));
        Assert.Equal(new MenuEntry(6, "Aller au checkpoint", MenuActionKind.Chat, ".tp"), menu.Press(6));
        Assert.Equal(new MenuEntry(7, "Noclip", MenuActionKind.Chat, ".noclip", On: false), menu.Press(7));
        Assert.Equal("MOUVEMENT", menu.Title);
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
        var menu = OnPage(9, 5);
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
        var menu = OnPage(9, 5);

        Assert.Equal(new MenuEntry(5, "de_dust2", MenuActionKind.Chat, ".changelevel de_dust2"), menu.Entries[0]);
        Assert.Equal("Cartes suivantes", menu.Entries[3].Label);
    }

    [Fact]
    public void EmptyEntry_DoesNothing()
    {
        var menu = OnPage(9, 5, 8, 8, 8); // dernière page des cartes : de_overpass seul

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
        Assert.Equal("MENU 1 / 2", menu.Title);
    }

    [Fact]
    public void Reset_ReturnsHome()
    {
        var menu = OnPage(9, 5, 8);

        menu.Reset();

        Assert.Equal("MENU 1 / 2", menu.Title);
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
