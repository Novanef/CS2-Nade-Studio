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
}
