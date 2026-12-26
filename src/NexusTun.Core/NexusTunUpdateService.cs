using System.Net;
using System.Reflection;
using System.Text.Json;

namespace NexusTun.Core;

public sealed record UpdateCheckResult(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl);

public static class NexusTunUpdateService
{
    public const string RepoUrl = "https://github.com/NexusTun/NexusTun";
    public const string ReleasesUrl = RepoUrl + "/releases";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/NexusTun/NexusTun/releases/latest";
    private const string RepoApiUrl = "https://api.github.com/repos/NexusTun/NexusTun";

    public static async Task<int?> FetchGitHubStarsAsync(int? fallbackProxyPort = null, CancellationToken ct = default)
    {
        var current = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.4.1";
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
            ? (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.4.1")
            : currentVersion.Trim();

        string? json = null;
        try
        {
            json = await FetchLatestReleaseJsonAsync(proxyPort: null, current, ct);
        }
        catch when (fallbackProxyPort is > 0 && !ct.IsCancellationRequested)
        {
            try
            {
                json = await FetchLatestReleaseJsonAsync(proxyPort: fallbackProxyPort, current, ct);
            }
            catch { return null; }
        }
        catch
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(json) ? null : ParseReleaseJson(json, current);
    }

    internal static UpdateCheckResult? ParseReleaseJson(string json, string currentVersion)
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

            var latestClean = tag.TrimStart('v', 'V');
            var currentClean = currentVersion.TrimStart('v', 'V');
            var hasUpdate = IsNewerVersion(currentClean, latestClean);
            return new UpdateCheckResult(hasUpdate, currentClean, latestClean, htmlUrl);
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsNewerVersion(string currentVersion, string latestVersion)
    {
        if (!TryParseSemVer(currentVersion, out var cur) || !TryParseSemVer(latestVersion, out var lat))
            return false;
        return lat > cur;
    }

    private static bool TryParseSemVer(string raw, out Version version)
    {
        var core = raw.Split('-', '+')[0].Trim();
        return Version.TryParse(core, out version!);
    }

    private static Task<string?> FetchLatestReleaseJsonAsync(int? proxyPort, string currentVersion, CancellationToken ct) =>
        FetchGitHubJsonAsync(LatestReleaseApiUrl, proxyPort, currentVersion, ct);

    private static async Task<string?> FetchGitHubJsonAsync(string url, int? proxyPort, string currentVersion, CancellationToken ct)
    {
        var handler = new HttpClientHandler
        {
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

        using var resp = await http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync(ct);
    }
}
