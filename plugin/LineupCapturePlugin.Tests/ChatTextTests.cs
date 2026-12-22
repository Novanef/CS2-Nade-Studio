using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class ChatTextTests
{
    [Fact]
    public void TypedInChat_SingleQuotedArgument_ReturnsMessage()
    {
        // Message tapé dans le chat : le client envoie `say ".changelevel de_cache"`.
        var text = ChatText.FromSayArgs("\".changelevel de_cache\"");

        Assert.Equal(".changelevel de_cache", text);
    }

    [Fact]
    public void FromRadioMenu_UnquotedArguments_KeepsEveryWord()
    {
        // Entrée du menu radio : `say .changelevel de_cache` arrive en deux arguments.
        var text = ChatText.FromSayArgs(".changelevel de_cache");

        Assert.Equal(".changelevel de_cache", text);
    }

    [Fact]
    public void SingleWordCommand_SurroundingSpacesTrimmed()
    {
        var text = ChatText.FromSayArgs("  .botadd  ");

        Assert.Equal(".botadd", text);
    }

    [Fact]
    public void EmptyArgs_ReturnsEmpty()
    {
        Assert.Equal("", ChatText.FromSayArgs(""));
    }

    [Fact]
    public void OpenRadioMenuReminder_RepeatedFiveTimes()
    {
        var lines = ChatText.OpenRadioMenuReminder(ChatStyle.Plain);

        Assert.Equal(5, lines.Count);
        Assert.All(lines, l => Assert.Equal("► Ouvre ton menu radio (touche radio) pour utiliser Nade Studio ◄", l));
    }

    [Fact]
    public void OpenRadioMenuReminder_EmphasisInColor()
    {
        var style = new ChatStyle("<d>", "<l>", "<v>", "<p>", "<n>", "<x>");

        var line = ChatText.OpenRadioMenuReminder(style)[0];

        Assert.Equal("<x>► <d>Ouvre ton <v>menu radio<d> (touche radio) pour utiliser <l>Nade Studio<d> <x>◄<d>", line);
    }
}
