using System.Text;
using System.Text.RegularExpressions;

namespace Zapret.Core;

/// <summary>One raw option, e.g. <c>--dpi-desync=multisplit</c> or <c>--lua-desync=fake</c>.</summary>
public sealed class WinwsArg
{
    public WinwsArg(string name, string? value = null)
    {
        Name = name;
        Value = value;
    }

    /// <summary>Option name including the leading dashes, lower-cased.</summary>
    public string Name { get; }

    public string? Value { get; set; }

    public override string ToString() => Value is null ? Name : $"{Name}={Value}";
}

/// <summary>A single winws "profile" (one filter block delimited by --new).</summary>
public sealed class WinwsProfile
{
    public List<WinwsArg> Args { get; } = new();

    public string? Get(string name) =>
        Args.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    public IEnumerable<string> GetAll(string name) =>
        Args.Where(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Value)
            .Where(v => !string.IsNullOrEmpty(v))
            .Select(v => v!);

    public bool Has(string name) => Args.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Optional profile label from --name.</summary>
    public string? Name => Get("--name");

    /// <summary>Ports of the filter block, in the form winws prints them.</summary>
    public string Ports
    {
        get
        {
            var tcp = Get("--filter-tcp");
            var udp = Get("--filter-udp");
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(tcp)) parts.Add("tcp " + tcp);
            if (!string.IsNullOrEmpty(udp)) parts.Add("udp " + udp);
            if (parts.Count > 0) return string.Join(", ", parts);

            if (Get("--template") is { Length: > 0 } template) return "шаблон " + template;
            if (Get("--import") is { Length: > 0 } import) return "импорт " + import;
            return "any";
        }
    }

    /// <summary>What this block applies to: hostlist / ipset / ip-id / l7 / template.</summary>
    public string Scope
    {
        get
        {
            var parts = new List<string>();
            if (Get("--filter-l7") is { Length: > 0 } l7) parts.Add("l7:" + l7);
            var hl = GetAll("--hostlist").Select(DisplayName.Of).ToList();
            if (hl.Count > 0) parts.Add("hostlist:" + string.Join("+", hl));
            if (GetAll("--hostlist-domains").ToList() is { Count: > 0 } hd) parts.Add("domains:" + string.Join(",", hd));
            if (Get("--ipset") is { Length: > 0 } ipset) parts.Add("ipset:" + DisplayName.Of(ipset));
            if (GetAll("--ipset-exclude").Any()) parts.Add("ipset-exclude");
            if (GetAll("--hostlist-exclude").Any()) parts.Add("hostlist-exclude");
            if (Get("--hostlist-auto") is { Length: > 0 }) parts.Add("auto-hostlist");
            if (Get("--payload") is { Length: > 0 } payload) parts.Add("payload:" + payload);
            if (Get("--in-range") is { Length: > 0 } inRange) parts.Add("in:" + inRange);
            if (Get("--out-range") is { Length: > 0 } outRange) parts.Add("out:" + outRange);
            if (Has("%YoutubeWSProfile%")) parts.Add("YouTube WS профиль");
            if (Has("%YoutubeWSOptions%")) parts.Add("YouTube WS аргументы");
            if (parts.Count == 0) parts.Add("all traffic");
            return string.Join("; ", parts);
        }
    }

    /// <summary>Desync chain: dpi-desync (1.x) and lua-desync function names (2.x).</summary>
    public string Desync
    {
        get
        {
            var list = new List<string>();
            foreach (var value in GetAll("--dpi-desync"))
            {
                foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!list.Contains(token)) list.Add(token);
                }
            }
            foreach (var value in GetAll("--lua-desync"))
            {
                var token = value.Split(':', 2)[0].Trim();
                if (token.Length > 0 && !list.Contains(token)) list.Add(token);
            }
            return list.Count == 0 ? "-" : string.Join(",", list);
        }
    }

    public string Repeats => FirstOrJoin(
        new[] { Get("--dpi-desync-repeats") }.Concat(ParamValues("repeats")));

    public string SplitPos => FirstOrJoin(
        new[] { Get("--dpi-desync-split-pos") }.Concat(ParamValues("pos")));

    public string SeqOvl => FirstOrJoin(
        new[] { Get("--dpi-desync-split-seqovl") }.Concat(ParamValues("seqovl")));

    public string Fooling
    {
        get
        {
            var legacy = Get("--dpi-desync-fooling");
            var known = new[] { "badsum", "tcp_md5", "tcp_ts", "tcp_ts_up", "ip_id", "tcp_seq", "tcp_ack", "tcp_flags_unset", "tls_mod", "ip_ttl", "ip6_ttl", "autottl" };
            var lua = new List<string>();
            foreach (var value in GetAll("--lua-desync"))
            {
                foreach (var part in value.Split(':'))
                {
                    var name = part.Split('=', 2)[0];
                    if (known.Contains(name, StringComparer.OrdinalIgnoreCase) && !lua.Contains(name))
                        lua.Add(name);
                }
            }
            if (!string.IsNullOrEmpty(legacy)) lua.Insert(0, legacy);
            return lua.Count == 0 ? "-" : string.Join(",", lua);
        }
    }

    public string Cutoff
    {
        get
        {
            var legacy = Get("--dpi-desync-cutoff");
            if (!string.IsNullOrEmpty(legacy)) return legacy;
            return Get("--out-range") ?? "-";
        }
    }

    public IEnumerable<string> FakeFiles
    {
        get
        {
            var result = new List<string>();
            foreach (var value in Args.Where(a => a.Name.StartsWith("--dpi-desync-fake", StringComparison.OrdinalIgnoreCase)))
            {
                if (string.IsNullOrEmpty(value.Value)) continue;
                var name = DisplayName.Of(value.Value!);
                if (!result.Contains(name, StringComparer.OrdinalIgnoreCase)) result.Add(name);
            }
            foreach (var value in GetAll("--lua-desync"))
            {
                foreach (Match m in Regex.Matches(value, @"(?:^|:)blob=([^:]+)"))
                {
                    var name = m.Groups[1].Value;
                    if (!result.Contains(name, StringComparer.OrdinalIgnoreCase)) result.Add(name);
                }
            }
            foreach (var value in GetAll("--blob"))
            {
                var name = value.Split(':', 2)[0];
                if (name.Length > 0 && !result.Contains(name, StringComparer.OrdinalIgnoreCase)) result.Add(name);
            }
            return result;
        }
    }

    /// <summary>File name out of "%BIN%tls_clienthello_www_google_com.bin" or a full path.</summary>
    private static class DisplayName
    {
        public static string Of(string value)
        {
            var name = value;
            var slash = name.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0) name = name[(slash + 1)..];
            var percent = name.LastIndexOf('%');
            if (percent >= 0) name = name[(percent + 1)..];
            return name;
        }
    }

    public string Fakes
    {
        get
        {
            var files = FakeFiles.ToList();
            return files.Count == 0 ? "-" : string.Join(", ", files);
        }
    }

    private IEnumerable<string> ParamValues(string name)
    {
        foreach (var value in GetAll("--lua-desync"))
        {
            var m = Regex.Match(value, $@"(?:^|:){Regex.Escape(name)}=([^:]+)");
            if (m.Success) yield return m.Groups[1].Value;
        }
    }

    private static string FirstOrJoin(IEnumerable<string?> values)
    {
        var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).Distinct().ToList();
        return list.Count == 0 ? "-" : string.Join("/", list);
    }
}

/// <summary>A complete command line: global options plus one or more profiles.</summary>
public sealed class Strategy
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }

    /// <summary>Short name shown in the UI, e.g. "ALT11".</summary>
    public required string Name { get; init; }

    /// <summary>
    /// Verbatim segments: segment 0 holds the global options (--wf-...) followed by
    /// the first filter block, every next segment starts after --new.
    /// Keeping them verbatim guarantees the command line is rebuilt byte for byte.
    /// </summary>
    public List<WinwsProfile> Segments { get; } = new();

    /// <summary>Filter blocks as shown in the UI (the first one includes the global options).</summary>
    public IReadOnlyList<WinwsProfile> Profiles => Segments;

    /// <summary>Human readable note (from the curated catalog, may be empty).</summary>
    public string Note { get; init; } = "";

    public string? GetGlobal(string name) =>
        Segments.Count > 0 ? Segments[0].Get(name) : null;

    /// <summary>First non-empty global option among the given names.</summary>
    public string? GetGlobalAny(params string[] names)
    {
        if (Segments.Count == 0) return null;
        foreach (var name in names)
        {
            var value = Segments[0].Get(name);
            if (!string.IsNullOrEmpty(value)) return value;
        }
        return null;
    }

    public string WfTcp => GetGlobalAny("--wf-tcp-out", "--wf-tcp", "--wf-tcp-in") ?? "-";
    public string WfUdp => GetGlobalAny("--wf-udp-out", "--wf-udp", "--wf-udp-in") ?? "-";

    public IReadOnlyList<string> WfTcpPorts => SplitPorts(WfTcp);
    public IReadOnlyList<string> WfUdpPorts => SplitPorts(WfUdp);

    private static IReadOnlyList<string> SplitPorts(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>All distinct desync methods used by the strategy.</summary>
    public IReadOnlyList<string> Methods
    {
        get
        {
            var result = new List<string>();
            foreach (var p in Profiles)
            {
                foreach (var m in p.Desync.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (m != "-" && !result.Contains(m)) result.Add(m);
                }
            }
            return result;
        }
    }

    public int TotalRepeats => Profiles
        .SelectMany(p => p.Repeats.Split('/', StringSplitOptions.RemoveEmptyEntries))
        .Select(r => int.TryParse(r, out var value) ? value : 0)
        .DefaultIfEmpty(0)
        .Sum();

    /// <summary>One line technical summary, used by the strategy list.</summary>
    public string Summary
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append(Profiles.Count).Append(" профил");
            sb.Append(Profiles.Count == 1 ? "ь" : Profiles.Count is >= 2 and <= 4 ? "я" : "ей");
            if (Methods.Count > 0) sb.Append(" · ").Append(string.Join("+", Methods));
            var fakes = Profiles.SelectMany(p => p.FakeFiles).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (fakes > 0) sb.Append(" · фейков: ").Append(fakes);
            return sb.ToString();
        }
    }

    public override string ToString() => Name;
}

/// <summary>Curated notes for the strategy files shipped with 1.10.4 and 2.0.0.</summary>
public static class StrategyCatalog
{
    private static readonly Dictionary<string, string> Notes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["general"] = "Базовая стратегия: fake для QUIC/UDP, multisplit по SNI для TCP. Начинать проверку стоит с неё.",
        ["ALT"] = "Вариант на fake + fakedsplit: другой размер перекрытия последовательности, помогает при обрезке TLS.",
        ["ALT2"] = "multisplit без фейка TLS: когда фейк ломает соединение, а простой сплит проходит.",
        ["ALT3"] = "hostfakesplit + fake: фейковый хост в первом пакете, обходит часть DPI по SNI.",
        ["ALT4"] = "fake + multisplit с другим перекрытием, средний по агрессивности вариант.",
        ["ALT5"] = "syndata + multidisorder на TCP-блоках: для провайдеров, которые режут по порядку пакетов.",
        ["ALT6"] = "чистый multisplit без fake, минимальное вмешательство в трафик.",
        ["ALT7"] = "multisplit для общего списка и syndata для ipset: комбинированный профиль.",
        ["ALT8"] = "только fake, без сплита: для провайдеров, которые не реагируют на разрезание пакета.",
        ["ALT9"] = "hostfakesplit на большинстве блоков, агрессивнее ALT3 по числу профилей.",
        ["ALT10"] = "fake-only профили с увеличенным числом повторов.",
        ["ALT11"] = "fake + multisplit с fooling=ts и повторами 8: рабочая лошадка для многих провайдеров.",
        ["ALT12"] = "ALT11 с hostfakesplit на части блоков (TLS 1.3 через фейковый хост).",
        ["ALT13"] = "fake + hostfakesplit почти на всех TCP-блоках, самый агрессивный из ALT-серии.",
        ["ALT14"] = "Новое в 2.0: fake zero4 + multidisorder, рассчитано на обход блокировки по SNI.",
        ["EXP"] = "Экспериментальная сборка, повторяет ALT12 с другими фейками.",
        ["FAKE TLS AUTO"] = "Автоматический подбор TLS-фейка, fake+multidisorder.",
        ["FAKE TLS AUTO ALT"] = "Автоподбор фейка + fakedsplit.",
        ["FAKE TLS AUTO ALT2"] = "Автоподбор фейка + multisplit.",
        ["FAKE TLS AUTO ALT3"] = "Автоподбор фейка + multisplit с другим набором блоков.",
        ["FAKE TLS AUTO ALT4"] = "Новое в 2.0: quic-upgrade и fake + multisplit для googlevideo.",
        ["SIMPLE FAKE"] = "Простые fake-профили без сплита, самый лёгкий вариант.",
        ["SIMPLE FAKE ALT"] = "Простые fake-профили с другими фейками и повторами.",
        ["SIMPLE FAKE ALT2"] = "SIMPLE FAKE с обновлённым TLS-фейком (1.10.4).",
        ["ALT_Custom"] = "Моя стратегия для этой сети: fake+multisplit с ts, hostfakesplit для Google, укороченные повторы."
    };

    private static readonly Dictionary<string, string> Notes2 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["general"] = "Базовая 2.0: lua-desync fake/multisplit, шаблоны профилей i и h. Начинать стоит с неё.",
        ["ALT"] = "2.0: fake + fakedsplit, другой размер перекрытия последовательности.",
        ["ALT2"] = "2.0: multisplit без TLS-фейка, минимальное вмешательство.",
        ["ALT3"] = "2.0: hostfakesplit с фейковым хостом в сплите.",
        ["ALT4"] = "2.0: fake + multisplit с fooling=ts.",
        ["ALT5"] = "2.0: fake + syndata + multidisorder для DPI, режущего по порядку.",
        ["ALT6"] = "2.0: облегчённый multisplit.",
        ["ALT7"] = "2.0: multisplit и syndata на ipset-блоках.",
        ["ALT8"] = "2.0: только fake, без сплита.",
        ["ALT9"] = "2.0: hostfakesplit с хостом ozon.",
        ["ALT10"] = "2.0: fake-only, фейк 4pda.",
        ["ALT11"] = "2.0: fake + multisplit, fooling=ts, sferum-фейк.",
        ["ALT12"] = "2.0: ALT11 с hostfakesplit.",
        ["ALT13"] = "2.0: fake + multisplit + hostfakesplit, агрессивный вариант.",
        ["ALT14"] = "2.0: fake zero4 + multidisorder, добавлен вместе с zapret2.",
        ["EXP"] = "2.0: экспериментальная, fake + multisplit + hostfakesplit.",
        ["FAKE TLS AUTO"] = "2.0: автоподбор TLS-фейка, fake + multidisorder.",
        ["FAKE TLS AUTO ALT"] = "2.0: автоподбор фейка + fakedsplit.",
        ["FAKE TLS AUTO ALT2"] = "2.0: автоподбор фейка + multisplit.",
        ["FAKE TLS AUTO ALT3"] = "2.0: автоподбор фейка + multisplit с другим набором блоков.",
        ["FAKE TLS AUTO ALT4"] = "2.0: quic-upgrade + fake/multisplit для googlevideo.",
        ["SIMPLE FAKE"] = "2.0: простые fake-профили без сплита.",
        ["SIMPLE FAKE ALT"] = "2.0: простые fake-профили с другими фейками.",
        ["SIMPLE FAKE ALT2"] = "2.0: SIMPLE FAKE с обновлённым TLS-фейком.",
        ["ALT_Custom"] = "Пользовательская стратегия в формате выбранной сборки."
    };

    public static string Get(string name) =>
        Notes.TryGetValue(name, out var note) ? note : "";

    public static string Get(string name, bool zapret2) =>
        (zapret2 ? Notes2 : Notes).TryGetValue(name, out var note) ? note : "";
}
