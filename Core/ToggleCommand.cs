namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class ToggleCommand
{
    internal static bool TryParse(string term, string command, out bool? requested)
    {
        requested = null;
        var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || !words[0].Equals(command, StringComparison.OrdinalIgnoreCase)) return false;
        if (words.Length == 1) return true;
        if (words.Length != 2) return false;
        if (words[1].Equals("on", StringComparison.OrdinalIgnoreCase)) { requested = true; return true; }
        if (words[1].Equals("off", StringComparison.OrdinalIgnoreCase)) { requested = false; return true; }
        return false;
    }

    internal static bool Resolve(bool current, bool? requested) => requested ?? !current;
}
