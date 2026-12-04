using System.Text;
using System.Text.RegularExpressions;

namespace Zapret.Core;

/// <summary>
/// The YouTube WS setting of zapret-discord-youtube 2.x, stored in
/// utils\youtube_ws.enabled exactly like service.bat does.
///
/// Upstream adds a separate GooglevideoWS profile that compensates the WebSocket
/// window size for googlevideo.com. The mode table and the profile template are
/// read from service.bat, so a future upstream change is picked up without
/// editing the GUI; if the file cannot be parsed, the 2.0.0 defaults are used.
/// </summary>
public sealed class YouTubeWs
{
    public const string DefaultMode = "ws-disorder";
    public const string DisabledMode = "disabled";
    public const string BackupSuffix = ".no-youtube.bak";

    private static readonly string[] FallbackModes =
    {
        "disabled", "ws-fake", "ws-disorder", "ws-disorder2"
    };

    private static readonly Dictionary<string, string> FallbackActions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ws-fake"] = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
        ["ws-disorder"] = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero",
        ["ws-disorder2"] = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero"
    };

    private static readonly Dictionary<string, string> FallbackExtra = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ws-fake"] = "--blob=gz:0x00000000"
    };

    private const string FallbackOptions =
        "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";

    private const string FallbackProfile =
        "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 " +
        "--lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x " +
        "--lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello %YoutubeWSActions% --new";

    private readonly ZapretPaths _paths;
    private readonly Dictionary<string, string> _actions;
    private readonly Dictionary<string, string> _extra;
    private readonly string _optionsTemplate;
    private readonly string _profileTemplate;

    private YouTubeWs(
        ZapretPaths paths,
        string mode,
        IReadOnlyList<string> availableModes,
        Dictionary<string, string> actions,
        Dictionary<string, string> extra,
        string optionsTemplate,
        string profileTemplate)
    {
        _paths = paths;
        Mode = mode;
        AvailableModes = availableModes;
        _actions = actions;
        _extra = extra;
        _optionsTemplate = optionsTemplate;
        _profileTemplate = profileTemplate;
    }

    public string Mode { get; set; }

    public IReadOnlyList<string> AvailableModes { get; }

    public bool Enabled => !Mode.Equals(DisabledMode, StringComparison.OrdinalIgnoreCase);

    public string Status => Mode switch
    {
        DisabledMode => "выключен",
        "ws-fake" => "включён (ws-fake)",
        "ws-disorder" => "включён (ws-disorder)",
        "ws-disorder2" => "включён (ws-disorder2)",
        _ => Mode
    };

    /// <summary>Global arguments inserted into the first line of every strategy.</summary>
    public string Options
    {
        get
        {
            if (!Enabled) return "";
            return Expand(_optionsTemplate);
        }
    }

    /// <summary>The GooglevideoWS profile inserted before the first regular profile.</summary>
    public string Profile
    {
        get
        {
            if (!Enabled) return "";
            return Expand(_profileTemplate);
        }
    }

    private string Expand(string template)
    {
        var actions = _actions.TryGetValue(Mode, out var a) ? a : "";
        var extra = _extra.TryGetValue(Mode, out var e) ? e : "";
        return template
            .Replace("%YoutubeWSActions%", actions, StringComparison.OrdinalIgnoreCase)
            .Replace("%YoutubeWSExtra%", extra, StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    public static YouTubeWs Load(ZapretPaths paths)
    {
        var mode = ReadMode(paths);
        var modes = new List<string>(FallbackModes);
        var actions = new Dictionary<string, string>(FallbackActions, StringComparer.OrdinalIgnoreCase);
        var extra = new Dictionary<string, string>(FallbackExtra, StringComparer.OrdinalIgnoreCase);
        var options = FallbackOptions;
        var profile = FallbackProfile;

        try
        {
            var service = Path.Combine(paths.Root, "service.bat");
            if (File.Exists(service))
            {
                var text = File.ReadAllText(service);

                var parsedModes = new List<string>();
                foreach (Match m in Regex.Matches(text,
                             @"^\s*call\s+:youtube_ws_mode\s+(\S+)(?:\s+""(.*?)"")?(?:\s+""(.*?)"")?\s*$",
                             RegexOptions.Multiline | RegexOptions.IgnoreCase))
                {
                    var name = m.Groups[1].Value.Trim();
                    if (name.Length == 0) continue;
                    if (!parsedModes.Contains(name, StringComparer.OrdinalIgnoreCase)) parsedModes.Add(name);
                    actions[name] = m.Groups[2].Success ? m.Groups[2].Value : "";
                    extra[name] = m.Groups[3].Success ? m.Groups[3].Value : "";
                }

                if (parsedModes.Count > 0)
                {
                    modes = parsedModes;
                    if (!modes.Contains(DisabledMode, StringComparer.OrdinalIgnoreCase))
                        modes.Insert(0, DisabledMode);
                }

                // :youtube_ws_status first clears the variables with empty assignments,
                // then fills them; the last non-empty assignment is the real template.
                var optionsValues = Regex.Matches(text,
                        @"^\s*set\s+""YoutubeWSOptions=(.*)""\s*$",
                        RegexOptions.Multiline | RegexOptions.IgnoreCase)
                    .Cast<Match>()
                    .Select(m => m.Groups[1].Value)
                    .LastOrDefault(v => v.Length > 0);
                if (optionsValues is not null) options = optionsValues;

                // service.bat appends the optional global argument (for example
                // --blob=gz:...) on a separate line:
                //   if defined YoutubeWSExtra set "YoutubeWSOptions=%YoutubeWSOptions% %YoutubeWSExtra%"
                var extraAppend = Regex.Match(text,
                    @"^\s*if\s+defined\s+YoutubeWSExtra\s+set\s+""YoutubeWSOptions=(.*)""\s*$",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (extraAppend.Success && !options.Contains("%YoutubeWSExtra%", StringComparison.OrdinalIgnoreCase))
                {
                    options = extraAppend.Groups[1].Value
                        .Replace("%YoutubeWSOptions%", options, StringComparison.OrdinalIgnoreCase);
                }

                var profileValues = Regex.Matches(text,
                        @"^\s*set\s+""YoutubeWSProfile=(.*)""\s*$",
                        RegexOptions.Multiline | RegexOptions.IgnoreCase)
                    .Cast<Match>()
                    .Select(m => m.Groups[1].Value)
                    .LastOrDefault(v => v.Length > 0);
                if (profileValues is not null) profile = profileValues;
            }
        }
        catch
        {
            // unreadable service.bat: use the built-in 2.0.0 defaults
        }

        if (!modes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            mode = modes.FirstOrDefault(m => !m.Equals(DisabledMode, StringComparison.OrdinalIgnoreCase))
                   ?? DisabledMode;
        }

        return new YouTubeWs(paths, mode, modes, actions, extra, options, profile);
    }

    private static string ReadMode(ZapretPaths paths)
    {
        try
        {
            if (!File.Exists(paths.YoutubeWsFile)) return DefaultMode;
            foreach (var line in File.ReadAllLines(paths.YoutubeWsFile))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("mode=", StringComparison.OrdinalIgnoreCase)) continue;
                var value = trimmed[5..].Trim();
                if (value.Length > 0) return value.ToLowerInvariant();
            }
        }
        catch
        {
            // fall through to the default
        }
        return DefaultMode;
    }

    public void Save()
    {
        Directory.CreateDirectory(_paths.UtilsDir);
        File.WriteAllText(_paths.YoutubeWsFile, $"mode={Mode}\r\n", new UTF8Encoding(false));
    }

    /// <summary>Known modes get a short Russian explanation for the interface.</summary>
    public static string Describe(string mode) => mode switch
    {
        DisabledMode => "выключен: профиль GooglevideoWS не добавляется",
        "ws-fake" => "фейковый пакет и multidisorder для googlevideo",
        "ws-disorder" => "multidisorder, режим по умолчанию в 2.0",
        "ws-disorder2" => "multidisorder с другим набором позиций",
        _ => "режим из service.bat"
    };

    /// <summary>
    /// "Do not bypass YouTube" also has to disable the GooglevideoWS profile,
    /// otherwise it would keep bypassing googlevideo.com. The previous mode is
    /// kept in a sidecar file and restored by <see cref="RestoreAfterExclusion"/>.
    /// </summary>
    public static void DisableForExclusion(ZapretPaths paths)
    {
        try
        {
            var backup = paths.YoutubeWsFile + BackupSuffix;
            if (File.Exists(paths.YoutubeWsFile) && !File.Exists(backup))
                File.Copy(paths.YoutubeWsFile, backup, overwrite: true);

            Directory.CreateDirectory(paths.UtilsDir);
            File.WriteAllText(paths.YoutubeWsFile, $"mode={DisabledMode}\r\n", new UTF8Encoding(false));
        }
        catch
        {
            // the list change is still useful; WS stays as it was
        }
    }

    public static void RestoreAfterExclusion(ZapretPaths paths)
    {
        try
        {
            var backup = paths.YoutubeWsFile + BackupSuffix;
            if (File.Exists(backup))
            {
                File.Copy(backup, paths.YoutubeWsFile, overwrite: true);
                File.Delete(backup);
            }
            else
            {
                Directory.CreateDirectory(paths.UtilsDir);
                File.WriteAllText(paths.YoutubeWsFile, $"mode={DefaultMode}\r\n", new UTF8Encoding(false));
            }
        }
        catch
        {
            // best effort
        }
    }
}
