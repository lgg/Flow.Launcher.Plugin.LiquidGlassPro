namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal enum CommandScope { Root, Legacy, Settings, Test }

internal readonly record struct CommandRoute(CommandScope Scope, string Term)
{
    internal static CommandRoute Parse(string? search)
    {
        string term = string.Join(" ", (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToLowerInvariant();
        if (term.Length == 0) return new(CommandScope.Root, "");
        if (term == "settings") return new(CommandScope.Settings, "");
        if (term.StartsWith("settings ", StringComparison.Ordinal)) return new(CommandScope.Settings, term[9..]);
        if (term == "test") return new(CommandScope.Test, "");
        if (term.StartsWith("test ", StringComparison.Ordinal)) return new(CommandScope.Test, term[5..]);
        return new(CommandScope.Legacy, term);
    }

    internal string SettingCommand(string command) => Scope == CommandScope.Settings ? "settings " + command : command;
}
