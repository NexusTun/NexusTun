using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexusTun.Core;

public sealed record UpdateCheckResult(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string? DownloadUrl = null,
    string? AssetFileName = null,
    long AssetSizeBytes = 0,
    string? ExpectedSha256 = null,
    string? ReleaseNotes = null,
    bool IsSmallPackage = false,
    UpdateCheckResult? PortableFallback = null,
    string? BinRevision = null)
{
    public UpdateCheckResult? GetManualPackage()
    {
        var full = IsSmallPackage ? PortableFallback : this;
        return full is { IsSmallPackage: false, CanAutoUpdate: true } ? full : null;
    }
    public bool CanAutoUpdate => HasUpdate &&
        !string.IsNullOrWhiteSpace(DownloadUrl) &&
        !string.IsNullOrWhiteSpace(ExpectedSha256);
}

public static partial class NexusTunUpdateService
{
    public const string RepoUrl = "https://github.com/NexusTun/NexusTun";
    public const string ReleasesUrl = RepoUrl + "/releases";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/NexusTun/NexusTun/releases/latest";
    private const string RepoApiUrl = "https://api.github.com/repos/NexusTun/NexusTun";

    public static async Task<int?> FetchGitHubStarsAsync(int? fallbackProxyPort = null, CancellationToken ct = default)
    {
        var current = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.5.0";
        string? json = null;
        try
        {
            json = await FetchGitHubJsonAsync(RepoApiUrl, proxyPort: null, current, ct);
        }
        catch when (fallbackProxyPort is > 0 && !ct.IsCancellationRequested)
        {
            try
            {
                json = await FetchGitHubJsonAsync(RepoApiUrl, proxyPort: fallbackProxyPort, current, ct);
            }
            catch { return null; }
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("stargazers_count", out var prop) && prop.TryGetInt32(out var stars) && stars >= 0)
            {
                return stars;
            }
        }
        catch { }
        return null;
    }

    public static string FormatStarCount(int stars) =>
        stars >= 1000 ? $"{stars / 1000.0:0.#}k" : stars.ToString();

    public static async Task<UpdateCheckResult?> CheckForUpdateAsync(
        string? currentVersion = null,
        int? fallbackProxyPort = null,
        CancellationToken ct = default)
    {
        var current = string.IsNullOrWhiteSpace(currentVersion)
            ? (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.5.0")
            : currentVersion.Trim();

        string? json = null;
        try
        {
            json = await FetchLatestReleaseJsonAsync(fallbackProxyPort, current, ct);
        }
        catch
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(json) ? null : await Task.Run(() => ParseReleaseJson(json, current), ct);
    }

    internal static UpdateCheckResult? ParseReleaseJson(string json, string currentVersion, string? installDirectory = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;

            var tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(tag)) return null;

            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(htmlUrl) ||
                !htmlUrl.StartsWith(RepoUrl + "/", StringComparison.OrdinalIgnoreCase))
            {
                htmlUrl = ReleasesUrl;
            }

            var body = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
                ? bodyProp.GetString()
                : null;

            var latest = tag.TrimStart('v', 'V');
            var current = currentVersion.TrimStart('v', 'V');
            var result = new UpdateCheckResult(IsNewerVersion(current, latest), current, latest,
                htmlUrl, ReleaseNotes: ExtractReadableReleaseNotes(body));
            var descriptors = Regex.Matches(body ?? "", @"(?im)^NexusTun-Bin-v(\d+):[ \t]*([A-F0-9]{64})[ \t]*\r?$");
            if (descriptors.Count > 1 || (descriptors.Count == 1 && descriptors[0].Groups[1].Value != "1"))
                return result; // A newer package protocol requires a manual upgrade.
            var revision = descriptors.Count == 1 ? descriptors[0].Groups[2].Value.ToUpperInvariant() : null;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return result;

            UpdateCheckResult? FindPackage(string kind)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var n) || n.GetString() is not { } name ||
                        !(name.Equals($"NexusTun-{kind}-win-x64.zip", StringComparison.OrdinalIgnoreCase) ||
                          name.Equals($"NexusTun-v{latest}-{kind}-win-x64.zip", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (!asset.TryGetProperty("browser_download_url", out var value) ||
                        value.GetString() is not { } url || !NexusTunSelfUpdater.IsAllowedInitialDownloadUrl(url) ||
                        new Uri(url).AbsolutePath != $"/NexusTun/NexusTun/releases/download/{tag}/{name}")
                        continue;

                    var sha = asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String
                        ? ParseDigestSha256(digest.GetString()) : ExtractSha256FromReleaseBody(body, name);
                    if (sha is null) continue;
                    return result with
                    {
                        DownloadUrl = url, AssetFileName = name, ExpectedSha256 = sha,
                        AssetSizeBytes = asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var length)
                            ? Math.Max(0, length) : 0,
                        BinRevision = revision,
                        IsSmallPackage = !string.Equals(kind, "Portable", StringComparison.OrdinalIgnoreCase)
                    };
                }
                return null;
            }

            var portable = FindPackage("Portable");
            if ((FindPackage("AutoUpdater-Only") ?? FindPackage("Update")) is { } small &&
                UpdateFiles.MatchesBin(installDirectory ?? AppContext.BaseDirectory, revision))
                return small with { PortableFallback = portable };
            return portable ?? result;
        }
        catch
        {
            return null;
        }
    }

    internal static string? ParseDigestSha256(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        var trimmed = digest.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["sha256:".Length..].Trim();
        return Sha256ExactRegex().IsMatch(trimmed) ? trimmed.ToLowerInvariant() : null;
    }

    internal static string? ExtractSha256FromReleaseBody(string? body, string? assetFileName)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        if (!string.IsNullOrWhiteSpace(assetFileName))
        {
            foreach (Match m in Sha256WithFileRegex().Matches(body))
            {
                var hash = m.Groups[1].Value;
                var file = m.Groups[2].Value.Trim();
                if (string.Equals(file, assetFileName, StringComparison.OrdinalIgnoreCase))
                    return hash.ToLowerInvariant();
            }
        }

        return null;
    }

    internal static string? ExtractReadableReleaseNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var result = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("NexusTun-Bin-", StringComparison.OrdinalIgnoreCase) ||
                Sha256WithFileRegex().IsMatch(line)) continue;
            if (line.StartsWith("## ") &&
                (line.Contains("Installation", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("Checksum", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)))
            {
                break;
            }

            if (HorizontalRuleRegex().IsMatch(line))
                continue;
            line = HtmlTagRegex().Replace(line, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (result.Count > 0 && !string.IsNullOrWhiteSpace(result[^1]))
                    result.Add(string.Empty);
                continue;
            }

            if (line.StartsWith("> "))
                line = line[2..].Trim();
            if (line.StartsWith("#"))
                line = line.TrimStart('#', ' ');
            line = line.Replace("**", "").Replace("`", "");
            if (line.StartsWith("- "))
                line = "• " + line[2..];

            line = StripUnsupportedSymbols(line);

            if (!string.IsNullOrWhiteSpace(line))
                result.Add(line);
            else if (result.Count > 0 && !string.IsNullOrWhiteSpace(result[^1]))
                result.Add(string.Empty);
        }

        while (result.Count > 0 && string.IsNullOrWhiteSpace(result[^1]))
            result.RemoveAt(result.Count - 1);

        var text = string.Join(Environment.NewLine, result);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public static string? SelectReleaseNotesForLanguage(string? notes, bool preferPersian)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        var lines = notes.Replace("\r\n", "\n").Split('\n');
        int faIdx = -1, enIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i].Trim();
            if (faIdx < 0 && (l.Contains("تغییرات نسخه", StringComparison.Ordinal) || l.Contains("(فارسی)", StringComparison.Ordinal)))
                faIdx = i;
            if (enIdx < 0 && (l.Contains("What's New", StringComparison.OrdinalIgnoreCase) || l.Contains("(English)", StringComparison.OrdinalIgnoreCase)))
                enIdx = i;
        }

        if (faIdx < 0 || enIdx < 0 || faIdx == enIdx)
            return notes.Trim();

        int start, end;
        if (preferPersian)
        {
            start = faIdx;
            end = faIdx < enIdx ? enIdx : lines.Length;
        }
        else
        {
            start = enIdx;
            end = enIdx < faIdx ? faIdx : lines.Length;
        }

        var slice = lines[start..end].ToList();
        while (slice.Count > 0 && string.IsNullOrWhiteSpace(slice[0])) slice.RemoveAt(0);
        while (slice.Count > 0 && string.IsNullOrWhiteSpace(slice[^1])) slice.RemoveAt(slice.Count - 1);
        return slice.Count == 0 ? notes.Trim() : string.Join(Environment.NewLine, slice);
    }

    public static bool IsRtlText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        int rtl = 0, latin = 0;
        foreach (var ch in text)
        {
            if (ch is >= '\u0600' and <= '\u06FF') rtl++;
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')) latin++;
        }
        return rtl > 0 && rtl * 2 >= latin;
    }

    private static string StripUnsupportedSymbols(string line)
    {
        // Strip surrogate-pair emojis and variation selectors that render as missing-glyph boxes in WPF.
        var sb = new System.Text.StringBuilder(line.Length);
        foreach (var rune in line.EnumerateRunes())
        {
            var v = rune.Value;
            if (v >= 0x1F000 || v is 0xFE0F or 0xFE0E or 0x200D or (>= 0x2600 and <= 0x27BF))
                continue;
            sb.Append(rune.ToString());
        }
        return MultipleSpacesRegex().Replace(sb.ToString(), " ").Trim();
    }

    internal static bool IsNewerVersion(string currentVersion, string latestVersion)
    {
        if (!TryParseSemVer(currentVersion, out var cur) || !TryParseSemVer(latestVersion, out var lat))
            return false;
        return lat > cur;
    }

    private static bool TryParseSemVer(string raw, out Version version)
    {
        return Version.TryParse(raw.Trim(), out version!) && version.Build >= 0 && version.Revision < 0;
    }

    private static Task<string?> FetchLatestReleaseJsonAsync(int? proxyPort, string currentVersion, CancellationToken ct) =>
        FetchGitHubJsonAsync(LatestReleaseApiUrl, proxyPort, currentVersion, ct);

    internal static bool IsAllowedGitHubApiUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsDefaultPort: true, UserInfo.Length: 0 } &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> FetchGitHubJsonAsync(string url, int? proxyPort, string currentVersion, CancellationToken ct)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseProxy = proxyPort is > 0,
            Proxy = proxyPort is > 0 ? new WebProxy($"http://127.0.0.1:{proxyPort.Value}") : null
        };
        using var http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"NexusTun/{currentVersion}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        var currentUri = new Uri(url);
        for (var redirect = 0; redirect <= 3; redirect++)
        {
            using var resp = await http.GetAsync(currentUri, ct);
            if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = resp.Headers.Location;
                if (location is null) return null;
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                if (!IsAllowedGitHubApiUri(nextUri))
                    throw new InvalidOperationException("Blocked GitHub API redirect to untrusted host.");
                currentUri = nextUri;
                continue;
            }

            resp.EnsureSuccessStatusCode();
            return await resp.Content.ReadAsStringAsync(ct);
        }

        return null;
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256ExactRegex();

    [GeneratedRegex(@"\b([0-9a-fA-F]{64})[ \t]+\*?([^\s\r\n`]+)")]
    private static partial Regex Sha256WithFileRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultipleSpacesRegex();

    [GeneratedRegex(@"^[-*_]{3,}$")]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();
}
