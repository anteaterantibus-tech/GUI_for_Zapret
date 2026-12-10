using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zapret.Core;

public sealed class ShellReleaseInfo
{
    public required string Tag { get; init; }
    public required string Version { get; init; }
    public string Name { get; init; } = "";
    public string Body { get; init; } = "";
    public string HtmlUrl { get; init; } = "";
    public string PortableUrl { get; init; } = "";
    public long PortableSize { get; init; }
    public string? Digest { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public (int Major, int Minor, int Patch, int Build) Key { get; init; }
}

/// <summary>Checks and downloads Zapret Control shell releases from our own GitHub repo.</summary>
public sealed class ShellUpdateService
{
    private readonly HttpClient _api;
    private readonly HttpClient _download;

    public ShellUpdateService()
    {
        _api = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _api.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretControl/" + AppInfo.ShellVersion);
        _download = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        _download.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretControl/" + AppInfo.ShellVersion);
    }

    public async Task<ShellReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(AppInfo.SelfRepo)) return null;

        var url = $"https://api.github.com/repos/{AppInfo.SelfRepo}/releases?per_page=30";
        using var response = await _api.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var list = new List<ShellReleaseInfo>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;

            var tag = element.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var key = ParseVersion(tag);
            if (key is null || key.Value.Major != AppInfo.ShellLine) continue;

            var name = element.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag;
            var body = element.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var html = element.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            var date = element.TryGetProperty("published_at", out var d) && d.TryGetDateTimeOffset(out var dt)
                ? dt
                : DateTimeOffset.MinValue;

            string portableUrl = "";
            string? digest = null;
            long size = 0;
            var tagVersion = tag.TrimStart('v', 'V');

            if (element.TryGetProperty("assets", out var assets))
            {
                JsonElement? best = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    var assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    if (!assetName.EndsWith("-Portable.exe", StringComparison.OrdinalIgnoreCase)) continue;

                    if (assetName.Contains(tagVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        best = asset;
                        break;
                    }
                    best ??= asset;
                }

                if (best is JsonElement chosen)
                {
                    portableUrl = chosen.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    size = chosen.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                    digest = chosen.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
                }
            }

            if (string.IsNullOrWhiteSpace(portableUrl)) continue;

            list.Add(new ShellReleaseInfo
            {
                Tag = tag,
                Version = FormatVersion(key.Value),
                Name = name,
                Body = body,
                HtmlUrl = html,
                PortableUrl = portableUrl,
                PortableSize = size,
                Digest = digest,
                PublishedAt = date,
                Key = key.Value
            });
        }

        return list.OrderByDescending(r => r.Key).FirstOrDefault();
    }

    public static bool IsNewer(string tag, string current) => Compare(tag, current) > 0;

    public static int Compare(string a, string b)
    {
        var ka = ParseVersion(a);
        var kb = ParseVersion(b);
        if (ka is null || kb is null) return 0;
        return ka.Value.CompareTo(kb.Value);
    }

    public static (int Major, int Minor, int Patch, int Build)? ParseVersion(string? value)
    {
        var match = Regex.Match(value ?? "", @"^[vV]?(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?");
        if (!match.Success) return null;

        int Part(int index) =>
            match.Groups[index].Success && int.TryParse(match.Groups[index].Value, out var number) ? number : 0;

        return (Part(1), Part(2), Part(3), Part(4));
    }

    public static string FormatVersion((int Major, int Minor, int Patch, int Build) version) =>
        version.Build > 0
            ? $"{version.Major}.{version.Minor}.{version.Patch}.{version.Build}"
            : $"{version.Major}.{version.Minor}.{version.Patch}";

    public async Task<string> DownloadAsync(
        ShellReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ZapretControl-update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"ZapretControl-{release.Version}-Portable.exe");

        using var response = await _download
            .GetAsync(release.PortableUrl, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? release.PortableSize;
        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            var buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                readTotal += read;
                if (total > 0) progress?.Report((double)readTotal / total);
            }
        }

        var info = new FileInfo(file);
        if (info.Length < 10 * 1024 * 1024)
            throw new InvalidOperationException("Скачанный файл обновления слишком маленький.");

        using (var fs = File.OpenRead(file))
        {
            var header = new byte[2];
            if (fs.Read(header, 0, 2) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                throw new InvalidOperationException("Скачанный файл не похож на exe.");
        }

        if (!string.IsNullOrWhiteSpace(release.Digest) &&
            release.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            using var sha = SHA256.Create();
            await using var fs = File.OpenRead(file);
            var hash = await sha.ComputeHashAsync(fs, ct).ConfigureAwait(false);
            var hex = Convert.ToHexString(hash).ToLowerInvariant();
            if (!string.Equals(hex, release.Digest[7..], StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Контрольная сумма обновления не совпала.");
        }

        return file;
    }
}
