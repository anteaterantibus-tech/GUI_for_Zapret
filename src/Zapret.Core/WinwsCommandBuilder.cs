using System.Text;

namespace Zapret.Core;

/// <summary>
/// Builds the engine command line. Values keep their original text; only the
/// cmd variables (%BIN%, %LISTS%, %LUA%, %~dp0, %GameFilterTCP%, %GameFilterUDP%)
/// and the 2.x YouTube WS placeholders are expanded, so a strategy runs exactly
/// as the matching .bat would run it.
/// </summary>
public static class WinwsCommandBuilder
{
    public static IReadOnlyList<string> BuildArgs(Strategy strategy, GameFilter gameFilter, ZapretPaths paths)
    {
        var youtube = paths.IsZapret2 ? YouTubeWs.Load(paths) : null;
        var args = new List<string>();
        foreach (var arg in EnumerateArgs(strategy))
        {
            args.AddRange(ExpandArg(arg, gameFilter, paths, youtube));
        }
        return args;
    }

    public static string BuildCommandLine(Strategy strategy, GameFilter gameFilter, ZapretPaths paths) =>
        Join(BuildArgs(strategy, gameFilter, paths));

    private static IEnumerable<WinwsArg> EnumerateArgs(Strategy strategy)
    {
        for (var i = 0; i < strategy.Segments.Count; i++)
        {
            if (i > 0) yield return new WinwsArg("--new");
            foreach (var arg in strategy.Segments[i].Args) yield return arg;
        }
    }

    private static IEnumerable<string> ExpandArg(WinwsArg arg, GameFilter gameFilter, ZapretPaths paths, YouTubeWs? youtube)
    {
        var name = arg.Name;
        var value = arg.Value;

        // These placeholders stand for a whole group of arguments, not for one value.
        if (name.Equals("%YoutubeWSOptions%", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var token in BatStrategyParser.Tokenize(youtube?.Options ?? ""))
                yield return token;
            yield break;
        }

        if (name.Equals("%YoutubeWSProfile%", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var token in BatStrategyParser.Tokenize(youtube?.Profile ?? ""))
                yield return token;
            yield break;
        }

        if (value is null)
        {
            yield return name;
            yield break;
        }

        value = value
            .Replace("%BIN%", EnsureTrailingSeparator(paths.BinDir), StringComparison.OrdinalIgnoreCase)
            .Replace("%LISTS%", EnsureTrailingSeparator(paths.ListsDir), StringComparison.OrdinalIgnoreCase)
            .Replace("%LUA%", EnsureTrailingSeparator(paths.LuaDir), StringComparison.OrdinalIgnoreCase)
            .Replace("%~dp0", EnsureTrailingSeparator(paths.Root), StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterTCP%", gameFilter.EffectiveTcpPorts, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterUDP%", gameFilter.EffectiveUdpPorts, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilter%", gameFilter.EffectiveTcpPorts, StringComparison.OrdinalIgnoreCase)
            .Replace("%YoutubeWSOptions%", youtube?.Options ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("%YoutubeWSProfile%", youtube?.Profile ?? "", StringComparison.OrdinalIgnoreCase);

        yield return $"{name}={value}";
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    /// <summary>Quotes arguments for CreateProcess / sc.exe binPath.</summary>
    public static string Join(IEnumerable<string> args)
    {
        var sb = new StringBuilder();
        foreach (var arg in args)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Quote(arg));
        }
        return sb.ToString();
    }

    public static string Quote(string arg)
    {
        if (arg.Length == 0) return "\"\"";
        if (!arg.Any(char.IsWhiteSpace) && !arg.Contains('"')) return arg;
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
