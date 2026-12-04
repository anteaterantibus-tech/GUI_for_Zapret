namespace Zapret.Core;

/// <summary>Which upstream engine the folder contains.</summary>
public enum ZapretEngine
{
    /// <summary>zapret-discord-youtube 1.x: bin\winws.exe, no lua folder.</summary>
    Legacy,

    /// <summary>zapret-discord-youtube 2.x: bin\winws2.exe with lua scripts.</summary>
    Zapret2
}

/// <summary>
/// Layout of an unpacked zapret-discord-youtube distribution.
/// The GUI never copies its own binaries: it drives the upstream folder as-is.
///
/// 1.x uses bin\winws.exe and old-style --dpi-desync options.
/// 2.x uses bin\winws2.exe, lua\*.lua and --lua-desync options.
/// Both layouts are detected automatically, so an old folder keeps working
/// next to a new one.
/// </summary>
public sealed class ZapretPaths
{
    public ZapretPaths(string root)
    {
        Root = Path.GetFullPath(root);
        Engine = DetectEngine(Root);
    }

    public string Root { get; }

    public ZapretEngine Engine { get; }

    public bool IsZapret2 => Engine == ZapretEngine.Zapret2;

    public string BinDir => Path.Combine(Root, "bin");
    public string ListsDir => Path.Combine(Root, "lists");
    public string UtilsDir => Path.Combine(Root, "utils");
    public string LuaDir => Path.Combine(Root, "lua");

    /// <summary>Engine executable of the detected layout: winws2.exe or winws.exe.</summary>
    public string WinwsExe => Path.Combine(BinDir, IsZapret2 ? "winws2.exe" : "winws.exe");

    public string Winws2Exe => Path.Combine(BinDir, "winws2.exe");
    public string LegacyWinwsExe => Path.Combine(BinDir, "winws.exe");

    /// <summary>Process name without extension: winws2 or winws.</summary>
    public string ProcessName => IsZapret2 ? "winws2" : "winws";

    /// <summary>Name shown in the interface and messages.</summary>
    public string EngineDisplay => IsZapret2 ? "winws2.exe (Zapret 2)" : "winws.exe";

    public string WinDivertDll => Path.Combine(BinDir, "WinDivert.dll");
    public string WinDivertSys => Path.Combine(BinDir, "WinDivert64.sys");
    public string IpSetAll => Path.Combine(ListsDir, "ipset-all.txt");
    public string IpSetBackup => IpSetAll + ".backup";
    public string ListGeneral => Path.Combine(ListsDir, "list-general.txt");
    public string ListGoogle => Path.Combine(ListsDir, "list-google.txt");
    public string ListExclude => Path.Combine(ListsDir, "list-exclude.txt");
    public string IpSetExclude => Path.Combine(ListsDir, "ipset-exclude.txt");
    public string ListGeneralUser => Path.Combine(ListsDir, "list-general-user.txt");
    public string ListExcludeUser => Path.Combine(ListsDir, "list-exclude-user.txt");
    public string IpSetExcludeUser => Path.Combine(ListsDir, "ipset-exclude-user.txt");
    public string GameFilterFile => Path.Combine(UtilsDir, "game_filter.enabled");
    public string YoutubeWsFile => Path.Combine(UtilsDir, "youtube_ws.enabled");
    public string TargetsFile => Path.Combine(UtilsDir, "targets.txt");

    public bool IsValid => File.Exists(WinwsExe);

    /// <summary>Strategy .bat files shipped with the distribution, service.bat excluded.</summary>
    public IEnumerable<string> StrategyFiles()
    {
        if (!Directory.Exists(Root)) return Array.Empty<string>();
        return Directory.EnumerateFiles(Root, "*.bat")
            .Where(p => !Path.GetFileName(p).StartsWith("service", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
    }

    private static ZapretEngine DetectEngine(string root)
    {
        try
        {
            if (File.Exists(Path.Combine(root, "bin", "winws2.exe"))) return ZapretEngine.Zapret2;
        }
        catch
        {
            // unreadable path: fall through to the legacy layout
        }

        return ZapretEngine.Legacy;
    }

    /// <summary>Looks for a usable distribution, in the order: explicit hint, app folder, common dev locations.</summary>
    public static ZapretPaths? Discover(string? hint = null)
    {
        foreach (var candidate in Candidates(hint))
        {
            try
            {
                var p = new ZapretPaths(candidate);
                if (p.IsValid) return p;
            }
            catch
            {
                // invalid path, keep looking
            }
        }
        return null;
    }

    public static IEnumerable<string> Candidates(string? hint = null)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(hint)) list.Add(hint!);

        // The first-run downloader stores a fresh build here.
        list.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZapretControl", "zapret"));

        var baseDir = AppContext.BaseDirectory;
        list.Add(Path.Combine(baseDir, "zapret"));
        list.Add(baseDir);
        list.Add(Path.GetFullPath(Path.Combine(baseDir, "..")));
        list.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..")));
        list.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..")));

        // Development layout: <repo>/src/Zapret.App/bin/Debug/net9.0-windows -> <repo>/src/zapret
        var up = baseDir;
        for (var i = 0; i < 6; i++)
        {
            up = Path.GetFullPath(Path.Combine(up, ".."));
            list.Add(Path.Combine(up, "src", "zapret"));
            list.Add(Path.Combine(up, "zapret"));
        }

        return list.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
