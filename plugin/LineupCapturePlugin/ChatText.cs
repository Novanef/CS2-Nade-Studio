namespace LineupCapturePlugin;

// Logique pure (sans CounterStrikeSharp), testée par LineupCapturePlugin.Tests.
public static class ChatText
{
    // Texte d'une commande `say`, à partir de tous ses arguments (CommandInfo.ArgString).
    // Tapé dans le chat, le message arrive en un seul argument entre guillemets
    // (`say ".changelevel de_cache"`) ; envoyé par une entrée du menu radio
    // (`say .changelevel de_cache`), il arrive découpé en plusieurs arguments — lire
    // seulement le premier perdait le nom de la carte.
    public static string FromSayArgs(string argString)
    {
        var text = argString.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            text = text[1..^1].Trim();
        return text;
    }

    public const int RadioMenuReminderCount = 5;

    // Rappel affiché à la connexion du joueur, répété pour ne pas passer inaperçu : le
    // serveur ne peut pas ouvrir le menu radio lui-même (voir CLAUDE.md).
    public static IReadOnlyList<string> OpenRadioMenuReminder(ChatStyle c)
    {
        // Triangles en rouge (couleur « Lethal » du style), le reste comme les stats.
        var line = $"{c.Lethal}► {c.Default}Ouvre ton {c.Value}menu radio{c.Default} (touche radio) pour utiliser {c.Label}Nade Studio{c.Default} {c.Lethal}◄{c.Default}";
        return Enumerable.Repeat(line, RadioMenuReminderCount).ToList();
    }
}
