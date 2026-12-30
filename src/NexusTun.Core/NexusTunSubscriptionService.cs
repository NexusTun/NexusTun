using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Helper;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

public sealed record SubscriptionQuotaInfo(
    long UploadBytes,
    long DownloadBytes,
    long TotalBytes,
    long? ExpireUnixSeconds,
    string? ProfileTitle,
    DateTime UpdatedAtUtc)
{
    public double UsedGb => Math.Round(((double)UploadBytes + DownloadBytes) / (1024.0 * 1024.0 * 1024.0), 2);
    public double TotalGb => TotalBytes > 0 ? Math.Round(TotalBytes / (1024.0 * 1024.0 * 1024.0), 2) : 0;
    public double RemainingGb => TotalBytes > 0 ? Math.Max(0, Math.Round(((double)TotalBytes - UploadBytes - DownloadBytes) / (1024.0 * 1024.0 * 1024.0), 2)) : 0;
    public double UsedPercent => TotalBytes > 0 ? Math.Clamp((((double)UploadBytes + DownloadBytes) * 100.0) / TotalBytes, 0, 100) : 0;

    public int? RemainingDays => DaysAt(DateTimeOffset.UtcNow);

    internal int? DaysAt(DateTimeOffset now)
    {
        if (ExpireUnixSeconds is not long value || value <= 0 || value > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return null;
        var exp = value > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(value)
            : DateTimeOffset.FromUnixTimeSeconds(value);
        return Math.Max(0, (int)Math.Ceiling((exp - now).TotalDays));
    }
}

public sealed record NexusTunServerNode(
    string IndexId,
    string SubId,
    string GroupName,
    bool IsManual,
    string RawRemarks,
    string DisplayName,
    string CountryCode,
    string CountryNameFa,
    bool IsIranTunnel,
    string Address,
    int Port,
    string Protocol,
    string Transport);

public sealed record SingleConfigImportResult(
    bool Success,
    string Message,
    int AddedCount,
    string? FirstAddedIndexId);

public sealed record NexusTunSubscriptionRecord(
    string Id,
    string Name,
    string Url,
    int ServerCount,
    SubscriptionQuotaInfo? Quota);

public sealed record SubscriptionRefreshResult(
    bool Success,
    string Message,
    int ImportedCount,
    int FilteredDummyCount,
    SubscriptionQuotaInfo? Quota);

/// <summary>
/// Multi-subscription manager built cleanly on top of v2rayN's ServiceLib SQLite store.
/// Captures PasarGuard / Marzban HTTP headers (subscription-userinfo, profile-title)
/// and delegates protocol parsing (VLESS/xhttp, Trojan, Shadowsocks, VMess, etc.) to ConfigDbHandler.AddBatchServers.
/// </summary>
public sealed class NexusTunSubscriptionService
{
    public const string AllGroupId = "__all__";
    public const string ManualGroupId = "__manual__";
    public static string ManualGroupDisplayName => AppLanguage.T("کانفیگ‌های دستی", "Manual Configs");

    private static readonly string MetaFilePath = Utils.GetConfigPath("nexustun_sub_meta.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private Dictionary<string, SubscriptionQuotaInfo> LoadQuotaCache()
    {
        try
        {
            if (File.Exists(MetaFilePath))
            {
                var json = File.ReadAllText(MetaFilePath);
                return JsonSerializer.Deserialize<Dictionary<string, SubscriptionQuotaInfo>>(json) ?? new();
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTunSubscriptionService.LoadQuotaCache", ex);
        }
        return new();
    }

    private void SaveQuotaCache(Dictionary<string, SubscriptionQuotaInfo> cache)
    {
        try
        {
            var dir = Path.GetDirectoryName(MetaFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(MetaFilePath + ".tmp", JsonSerializer.Serialize(cache, JsonOpts));
            File.Move(MetaFilePath + ".tmp", MetaFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTunSubscriptionService.SaveQuotaCache", ex);
        }
    }

    public async Task<List<NexusTunSubscriptionRecord>> GetSubscriptionsAsync()
    {
        var subs = await ConfigDbQuery.SubscriptionSubItems() ?? [];
        var cache = LoadQuotaCache();
        var list = new List<NexusTunSubscriptionRecord>();

        foreach (var s in subs)
        {
            var profiles = await ConfigDbQuery.ProfileItems(s.Id) ?? [];
            var realCount = profiles.Count(p => !ServerRemarkParser.IsDummyInfoNode(p));
            cache.TryGetValue(s.Id, out var quota);
            list.Add(new NexusTunSubscriptionRecord(s.Id, s.Remarks ?? AppLanguage.T("اشتراک", "Subscription"), s.Url ?? "", realCount, quota));
        }

        return list;
    }

    public async Task<(SubItem Sub, SubscriptionRefreshResult Refresh)> AddAndFetchSubscriptionAsync(string name, string url, int? fallbackProxyPort = null, CancellationToken ct = default)
    {
        var cleanUrl = (url ?? string.Empty).Trim();
        if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(AppLanguage.T(
                "لینک اشتراک معتبر نیست. لینک باید با https:// یا http:// شروع شود.",
                "Invalid subscription URL. It must start with https:// or http://."));
        }

        var existingSubs = await ConfigDbQuery.SubscriptionSubItems() ?? [];
        var maxSort = existingSubs.Count > 0 ? existingSubs.Max(s => s.Sort) : 0;

        var sub = new SubItem
        {
            Id = Utils.GetGuid(false),
            Remarks = string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim(),
            Url = cleanUrl,
            Enabled = true,
            AutoUpdateInterval = 15,
            SubItemType = ESubItemType.Subscription,
            Sort = maxSort + 1
        };

        await ConfigDbHandler.AddSubItem(sub);
        var refresh = await RefreshSubscriptionAsync(sub.Id, ct, fallbackProxyPort);
        return (sub, refresh);
    }

    public async Task<SingleConfigImportResult> AddSingleConfigAsync(string rawConfigText, string? customName = null)
    {
        var clean = (rawConfigText ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return new SingleConfigImportResult(false, AppLanguage.T(
                "لطفاً لینک کانفیگ (مثل vless://، vmess://، trojan://، ss:// یا hysteria2://) را وارد کنید.",
                "Please enter a config link (such as vless://, vmess://, trojan://, ss://, or hysteria2://)."), 0, null);
        }

        // Prevent accidentally pasting an http/https subscription URL into single config import
        var lines = clean.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 1 &&
            (lines[0].StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             lines[0].StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return new SingleConfigImportResult(false, AppLanguage.T(
                "این آدرس یک لینک اشتراک (HTTP/HTTPS) است. لطفاً آن را در بخش «مدیریت اشتراک» وارد کنید.",
                "This is a subscription URL (HTTP/HTTPS). Please add it under Subscription Management."), 0, null);
        }

        try
        {
            var beforeManual = (await ConfigDbQuery.ProfileItems(string.Empty) ?? [])
                .Where(p => string.IsNullOrEmpty(p.Subid))
                .Select(p => p.IndexId)
                .ToHashSet();

            var added = await ConfigDbHandler.AddBatchServers(clean, string.Empty, isSub: false);
            if (added <= 0)
            {
                return new SingleConfigImportResult(false, AppLanguage.T(
                    "کانفیگ معتبری شناسایی نشد. فرمت لینک را بررسی کنید.",
                    "No valid config detected. Please check the link format."), 0, null);
            }

            var afterManual = (await ConfigDbQuery.ProfileItems(string.Empty) ?? [])
                .Where(p => string.IsNullOrEmpty(p.Subid) && !beforeManual.Contains(p.IndexId))
                .ToList();

            var trimmedName = customName?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedName) && afterManual.Count == 1)
            {
                afterManual[0].Remarks = trimmedName;
                await SQLiteHelper.Instance.UpdateAsync(afterManual[0]);
            }

            var firstId = afterManual.FirstOrDefault()?.IndexId;
            var msg = added == 1
                ? AppLanguage.T("تک کانفیگ با موفقیت به بخش «کانفیگ‌های دستی» اضافه شد.", "Config added to Manual Configs.")
                : AppLanguage.T($"{added} کانفیگ با موفقیت به بخش «کانفیگ‌های دستی» اضافه شدند.", $"{added} configs added to Manual Configs.");

            return new SingleConfigImportResult(true, msg, added, firstId);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTunSubscriptionService.AddSingleConfigAsync", ex);
            return new SingleConfigImportResult(false, AppLanguage.T($"خطا در افزودن کانفیگ: {ex.Message}", $"Failed to add config: {ex.Message}"), 0, null);
        }
    }

    public async Task<int> GetManualConfigCountAsync()
    {
        var all = await ConfigDbQuery.ProfileItems(string.Empty) ?? [];
        return all.Count(p => string.IsNullOrEmpty(p.Subid) && !ServerRemarkParser.IsDummyInfoNode(p));
    }

    public async Task<int> RefreshAllEnabledSubscriptionsAsync(int? fallbackProxyPort = null, CancellationToken ct = default)
    {
        var subs = await ConfigDbQuery.SubscriptionSubItems() ?? [];
        var updatedCount = 0;
        foreach (var s in subs.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Url)))
        {
            if (ct.IsCancellationRequested) break;
            var res = await RefreshSubscriptionAsync(s.Id, ct, fallbackProxyPort);
            if (res.Success) updatedCount++;
        }
        return updatedCount;
    }

    internal static bool IsRefreshDue(SubItem sub, long now, bool startup, int intervalMultiplier = 1) =>
        sub.Enabled && !string.IsNullOrWhiteSpace(sub.Url) && sub.AutoUpdateInterval > 0 &&
        (startup || sub.UpdateTime <= 0 || sub.UpdateTime > now || now - sub.UpdateTime >= sub.AutoUpdateInterval * 60L * Math.Max(1, intervalMultiplier));

    private readonly Dictionary<string, long> _retryAfter = new();

    public async Task<(int Attempted, int Updated)> RefreshScheduledAsync(bool startup, int? proxyPort, CancellationToken ct, int intervalMultiplier = 1)
    {
        var subs = await ConfigDbQuery.SubscriptionSubItems() ?? [];
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int attempted = 0, updated = 0;
        foreach (var sub in subs)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsRefreshDue(sub, now, startup, intervalMultiplier) || _retryAfter.GetValueOrDefault(sub.Id) > now) continue;
            attempted++;
            var result = await RefreshSubscriptionAsync(sub.Id, ct, proxyPort);
            if (result.Success)
            {
                updated++;
                _retryAfter.Remove(sub.Id);
            }
            else _retryAfter[sub.Id] = now + 300;
        }
        return (attempted, updated);
    }

    internal static bool HasUsableImport(int added, int realCount) => added > 0 && realCount > 0;

    public async Task<SubscriptionRefreshResult> RefreshSubscriptionAsync(string subId, CancellationToken ct = default, int? fallbackProxyPort = null)
    {
        var sub = await ConfigDbQuery.GetSubItem(subId);
        if (sub is null || string.IsNullOrWhiteSpace(sub.Url))
        {
            return new SubscriptionRefreshResult(false, AppLanguage.T("اشتراک موردنظر یافت نشد.", "Subscription not found."), 0, 0, null);
        }

        try
        {
            HttpResponseMessage? resp = null;
            Exception? lastEx = null;

            // Attempt 1: Direct / system-routed (works in Direct & TUN mode)
            try
            {
                resp = await FetchSubHttpAsync(sub.Url, proxyPort: null, ct);
            }
            catch (Exception ex) when (fallbackProxyPort is > 0 && !ct.IsCancellationRequested)
            {
                lastEx = ex;
            }

            // Attempt 2: Retry through active local proxy port if direct failed (e.g. ISP blocks panel domain while in Proxy mode)
            if (resp is null && fallbackProxyPort is > 0)
            {
                resp = await FetchSubHttpAsync(sub.Url, proxyPort: fallbackProxyPort, ct);
            }

            if (resp is null)
            {
                throw lastEx ?? new InvalidOperationException(AppLanguage.T("عدم پاسخ از سرور اشتراک.", "No response from subscription server."));
            }

            using (resp)
            {
                if ((int)resp.StatusCode == 404)
                {
                    return new SubscriptionRefreshResult(false, AppLanguage.T(
                        "این اشتراک در پنل حذف یا منقضی شده است (HTTP 404 Not Found). لطفاً لینک اشتراک معتبر وارد کنید.",
                        "This subscription was deleted or expired on the panel (HTTP 404 Not Found). Please enter a valid link."), 0, 0, null);
                }
                if (!resp.IsSuccessStatusCode)
                {
                    return new SubscriptionRefreshResult(false, AppLanguage.T(
                        $"خطای سرور اشتراک (HTTP {(int)resp.StatusCode})",
                        $"Subscription server error (HTTP {(int)resp.StatusCode})"), 0, 0, null);
                }

                var body = await ReadBoundedStringAsync(resp.Content, MaxSubscriptionBytes, ct);
                if (string.IsNullOrWhiteSpace(body))
                {
                    return new SubscriptionRefreshResult(false, AppLanguage.T("پاسخ لینک اشتراک خالی است.", "Subscription response is empty."), 0, 0, null);
                }

                var added = await ConfigDbHandler.AddBatchServers(body, sub.Id, true);

                var allImported = added > 0 ? await ConfigDbQuery.ProfileItems(sub.Id) ?? [] : new List<ProfileItem>();
                var dummyCount = allImported.Count(ServerRemarkParser.IsDummyInfoNode);
                var realCount = allImported.Count - dummyCount;

                if (!HasUsableImport(added, realCount))
                    return new(false, added <= 0
                        ? AppLanguage.T("پاسخ جدید اشتراک معتبر نیست. سرورهای قبلی حفظ شدند.", "New subscription response is invalid. Previous servers were kept.")
                        : AppLanguage.T("هیچ سرور قابل اتصالی در اشتراک یافت نشد.", "No connectable servers found in this subscription."), 0, dummyCount, null);

                // Parse PasarGuard / Marzban / 3x-ui subscription-userinfo, profile-title & Content-Disposition headers
                var quota = ParseQuotaHeaders(resp.Headers, resp.Content.Headers, sub.Url);
                if (quota is not null)
                {
                    var cache = LoadQuotaCache();
                    cache[sub.Id] = quota;
                    SaveQuotaCache(cache);

                    if (!string.IsNullOrWhiteSpace(quota.ProfileTitle) &&
                        (string.IsNullOrWhiteSpace(sub.Remarks) ||
                         sub.Remarks == "اشتراک جدید" ||
                         sub.Remarks == "اشتراک" ||
                         (Uri.TryCreate(sub.Url, UriKind.Absolute, out var u) &&
                          string.Equals(sub.Remarks, u.Host, StringComparison.OrdinalIgnoreCase))))
                    {
                        sub.Remarks = quota.ProfileTitle;
                    }
                }

                sub.UpdateTime = DateTimeOffset.Now.ToUnixTimeSeconds();
                await SQLiteHelper.Instance.UpdateAsync(sub);

                return new SubscriptionRefreshResult(
                    Success: true,
                    Message: AppLanguage.T($"{realCount} سرور با موفقیت دریافت شد.", $"{realCount} servers imported successfully."),
                    ImportedCount: realCount,
                    FilteredDummyCount: dummyCount,
                    Quota: quota);
            }
        }
        catch (TaskCanceledException)
        {
            return new SubscriptionRefreshResult(false, AppLanguage.T("زمان دریافت اشتراک به پایان رسید (Timeout).", "Subscription request timed out."), 0, 0, null);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTunSubscriptionService.RefreshSubscriptionAsync", ex);
            return new SubscriptionRefreshResult(false, AppLanguage.T($"خطا در دریافت اشتراک: {ex.Message}", $"Failed to fetch subscription: {ex.Message}"), 0, 0, null);
        }
    }

    internal const int MaxSubscriptionBytes = 5 * 1024 * 1024;
    private const int MaxRedirects = 5;

    internal static async Task<string> ReadBoundedStringAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long len && len > maxBytes)
            throw new InvalidDataException(AppLanguage.T("حجم پاسخ لینک اشتراک بیش از حد مجاز است.", "Subscription response exceeds size limit."));

        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException(AppLanguage.T("حجم پاسخ لینک اشتراک بیش از حد مجاز است.", "Subscription response exceeds size limit."));
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static bool IsSafeRedirect(Uri current, Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps)
            return false;
        if (current.Scheme == Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttps)
            return false;
        if (!current.IsLoopback && target.IsLoopback)
            return false;
        if (System.Net.IPAddress.TryParse(target.Host.Trim('[', ']'), out var ip))
        {
            if (System.Net.IPAddress.IsLoopback(ip) && !current.IsLoopback) return false;
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                var isPrivate = b[0] is 0 or 10 or 127 || (b[0] == 172 && b[1] is >= 16 and <= 31)
                    || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
                if (isPrivate && !current.IsLoopback) return false;
            }
        }
        return true;
    }

    internal static async Task<HttpResponseMessage> FetchSubHttpAsync(string url, int? proxyPort, CancellationToken ct)
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = false,
            UseProxy = proxyPort is > 0,
            Proxy = proxyPort is > 0 ? new System.Net.WebProxy($"http://127.0.0.1:{proxyPort.Value}") : null
        };
        using var http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(18)
        };
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"NexusTun/{version?.ToString(3) ?? "0.4.1"} (Windows)");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));

        var currentUri = new Uri(url);
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var resp = await http.GetAsync(currentUri, HttpCompletionOption.ResponseContentRead, ct);
            var code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } loc)
            {
                var nextUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                resp.Dispose();
                if (!IsSafeRedirect(currentUri, nextUri))
                    throw new InvalidOperationException(AppLanguage.T("تغییر مسیر ناامن در لینک اشتراک مسدود شد.", "Unsafe redirect blocked in subscription URL."));
                currentUri = nextUri;
                continue;
            }
            return resp;
        }
        throw new InvalidOperationException(AppLanguage.T("تعداد تغییر مسیرهای لینک اشتراک بیش از حد مجاز است.", "Too many redirects in subscription URL."));
    }

    public async Task<SubItem?> GetSubscriptionAsync(string subId) =>
        await ConfigDbQuery.GetSubItem(subId);

    public async Task<(bool Success, string Message)> UpdateSubscriptionAsync(string subId, string newName, string newUrl, int? fallbackProxyPort = null, CancellationToken ct = default)
    {
        var sub = await ConfigDbQuery.GetSubItem(subId);
        if (sub is null)
        {
            return (false, AppLanguage.T("اشتراک موردنظر یافت نشد.", "Subscription not found."));
        }

        var cleanUrl = (newUrl ?? string.Empty).Trim();
        if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return (false, AppLanguage.T(
                "لینک اشتراک معتبر نیست. لینک باید با https:// یا http:// شروع شود.",
                "Invalid subscription URL. It must start with https:// or http://."));
        }

        var urlChanged = !string.Equals(sub.Url?.Trim(), cleanUrl, StringComparison.Ordinal);
        var wantAutoTitle = string.IsNullOrWhiteSpace(newName);

        if (wantAutoTitle)
        {
            var cache = LoadQuotaCache();
            if (!urlChanged && cache.TryGetValue(sub.Id, out var cached) && !string.IsNullOrWhiteSpace(cached.ProfileTitle))
            {
                sub.Remarks = cached.ProfileTitle;
            }
            else
            {
                sub.Remarks = uri.Host;
            }
        }
        else
        {
            sub.Remarks = newName.Trim();
        }

        sub.Url = cleanUrl;
        await SQLiteHelper.Instance.UpdateAsync(sub);
        if (urlChanged)
        {
            // A replacement plan may provide no quota headers at all.
            var cache = LoadQuotaCache();
            if (cache.Remove(sub.Id)) SaveQuotaCache(cache);
        }

        if (urlChanged || (wantAutoTitle && string.Equals(sub.Remarks, uri.Host, StringComparison.OrdinalIgnoreCase)))
        {
            var refresh = await RefreshSubscriptionAsync(sub.Id, ct, fallbackProxyPort);
            return (refresh.Success, refresh.Success
                ? AppLanguage.T($"اشتراک ویرایش و بروزرسانی شد ({refresh.ImportedCount} سرور).", $"Subscription updated ({refresh.ImportedCount} servers).")
                : AppLanguage.T($"اشتراک ذخیره شد اما بروزرسانی ناموفق بود: {refresh.Message}", $"Subscription saved, but refresh failed: {refresh.Message}"));
        }

        return (true, AppLanguage.T("اطلاعات اشتراک با موفقیت ویرایش شد.", "Subscription details updated."));
    }

    public async Task DeleteSubscriptionAsync(string subId)
    {
        await ConfigDbHandler.DeleteSubItem(subId);
        var cache = LoadQuotaCache();
        if (cache.Remove(subId))
        {
            SaveQuotaCache(cache);
        }
    }

    public async Task<List<NexusTunServerNode>> GetServersAsync(string? subId = null)
    {
        var subs = await ConfigDbQuery.SubscriptionSubItems() ?? [];
        var subNameMap = subs.ToDictionary(
            s => s.Id,
            s => string.IsNullOrWhiteSpace(s.Remarks) ? AppLanguage.T("اشتراک", "Subscription") : s.Remarks.Trim());
        var subOrderMap = subs
            .Select((s, idx) => (s.Id, idx))
            .ToDictionary(x => x.Id, x => x.idx);

        List<ProfileItem> profiles;
        if (string.IsNullOrEmpty(subId) || subId == AllGroupId)
        {
            profiles = await ConfigDbQuery.ProfileItems(string.Empty) ?? [];
        }
        else if (subId == ManualGroupId)
        {
            var all = await ConfigDbQuery.ProfileItems(string.Empty) ?? [];
            profiles = all.Where(p => string.IsNullOrEmpty(p.Subid)).ToList();
        }
        else
        {
            profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];
        }

        var ordered = profiles
            .Where(p => !ServerRemarkParser.IsDummyInfoNode(p))
            .OrderBy(p => string.IsNullOrEmpty(p.Subid)
                ? int.MaxValue
                : (subOrderMap.TryGetValue(p.Subid, out var ord) ? ord : int.MaxValue - 1))
            .ToList();

        var result = new List<NexusTunServerNode>(ordered.Count);

        foreach (var p in ordered)
        {
            var isManual = string.IsNullOrEmpty(p.Subid);
            var groupName = isManual
                ? ManualGroupDisplayName
                : (subNameMap.TryGetValue(p.Subid, out var gName) ? gName : AppLanguage.T("سایر اشتراک‌ها", "Other Subscriptions"));

            var meta = ServerRemarkParser.Parse(p.Remarks);
            result.Add(new NexusTunServerNode(
                IndexId: p.IndexId,
                SubId: p.Subid ?? string.Empty,
                GroupName: groupName,
                IsManual: isManual,
                RawRemarks: p.Remarks ?? string.Empty,
                DisplayName: meta.DisplayName,
                CountryCode: meta.CountryCode,
                CountryNameFa: meta.CountryNameFa,
                IsIranTunnel: meta.IsIranTunnel,
                Address: p.Address ?? string.Empty,
                Port: p.Port,
                Protocol: p.ConfigType.ToString(),
                Transport: string.IsNullOrWhiteSpace(p.Network) ? "tcp" : p.Network));
        }

        return result;
    }

    public async Task<ProfileItem?> GetRawProfileAsync(string indexId) =>
        await ConfigDbQuery.GetProfileItem(indexId);

    public async Task<bool> SaveProfileAsync(ProfileItem item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.IndexId)) return false;
        return await SQLiteHelper.Instance.UpdateAsync(item) > 0;
    }

    public async Task<bool> DeleteServerAsync(string indexId)
    {
        if (string.IsNullOrWhiteSpace(indexId)) return false;
        return await SQLiteHelper.Instance.TableAsync<ProfileItem>().DeleteAsync(p => p.IndexId == indexId) > 0;
    }

    public static string? GetShareUri(ProfileItem item) =>
        ServiceLib.Handler.Fmt.FmtHandler.GetShareUri(item);

    public static SubscriptionQuotaInfo? ParseQuotaHeaders(HttpResponseHeaders headers, HttpContentHeaders? contentHeaders = null, string? requestUrl = null)
    {
        string? userInfo = null;
        string? profileTitle = null;

        if (headers.TryGetValues("subscription-userinfo", out var uiVals))
        {
            userInfo = uiVals.FirstOrDefault();
        }
        if (headers.TryGetValues("profile-title", out var ptVals))
        {
            profileTitle = DecodeHeaderTitle(ptVals.FirstOrDefault());
        }

        // Fallback 1: Content-Disposition filename (used by Marzban / PasarGuard / 3x-ui for username!)
        if (string.IsNullOrWhiteSpace(profileTitle) && contentHeaders is not null)
        {
            var cd = contentHeaders.ContentDisposition;
            var rawFileName = cd?.FileNameStar ?? cd?.FileName;
            if (string.IsNullOrWhiteSpace(rawFileName) &&
                contentHeaders.TryGetValues("Content-Disposition", out var cdVals))
            {
                var rawCd = cdVals.FirstOrDefault() ?? string.Empty;
                var starMatch = Regex.Match(rawCd, @"filename\*\s*=\s*UTF-8''([^;\r\n]+)", RegexOptions.IgnoreCase);
                if (starMatch.Success)
                {
                    rawFileName = Uri.UnescapeDataString(starMatch.Groups[1].Value.Trim());
                }
                else
                {
                    var fnMatch = Regex.Match(rawCd, @"filename\s*=\s*""?([^"";\r\n]+)""?", RegexOptions.IgnoreCase);
                    if (fnMatch.Success)
                    {
                        rawFileName = fnMatch.Groups[1].Value.Trim();
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(rawFileName))
            {
                var cleaned = DecodeHeaderTitle(rawFileName.Trim('"', '\'', ' '));
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    // Strip common export extensions like .txt / .yaml / .json
                    foreach (var ext in new[] { ".txt", ".yaml", ".yml", ".json", ".conf" })
                    {
                        if (cleaned.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                        {
                            cleaned = cleaned[..^ext.Length].Trim();
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        profileTitle = cleaned;
                    }
                }
            }
        }

        // Fallback 2: URL query string ?remarks=... or ?name=...
        if (string.IsNullOrWhiteSpace(profileTitle) && !string.IsNullOrWhiteSpace(requestUrl) &&
            Uri.TryCreate(requestUrl, UriKind.Absolute, out var reqUri) && !string.IsNullOrWhiteSpace(reqUri.Query))
        {
            var qs = Utils.ParseQueryString(reqUri.Query);
            var qName = qs["remarks"] ?? qs["name"] ?? qs["user"];
            if (!string.IsNullOrWhiteSpace(qName))
            {
                profileTitle = Uri.UnescapeDataString(qName).Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(userInfo))
        {
            return !string.IsNullOrWhiteSpace(profileTitle)
                ? new SubscriptionQuotaInfo(0, 0, 0, null, profileTitle, DateTime.UtcNow)
                : null;
        }

        long upload = 0, download = 0, total = 0;
        long? expire = null;

        foreach (var part in userInfo.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length != 2) continue;
            var key = kv[0].ToLowerInvariant();
            if (!long.TryParse(kv[1], out var val)) continue;

            switch (key)
            {
                case "upload": upload = val; break;
                case "download": download = val; break;
                case "total": total = val; break;
                case "expire": expire = val; break;
            }
        }

        return new SubscriptionQuotaInfo(upload, download, total, expire, profileTitle, DateTime.UtcNow);
    }

    private static string? DecodeHeaderTitle(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (value.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                value = Encoding.UTF8.GetString(Convert.FromBase64String(value[7..].Trim())).Trim();
            }
            catch { }
        }

        if (value.Contains('%'))
        {
            try
            {
                value = Uri.UnescapeDataString(value).Trim();
            }
            catch { }
        }

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
