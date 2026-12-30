using System.Security.Cryptography;
using System.Text.Json;
using ServiceLib.Common;

namespace NexusTun.Core;

public readonly record struct ServerKey(string Id, string Fingerprint)
{
    internal static string Hash(params object[] parts) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    public static ServerKey From(NexusTunServerNode node) => new(
        Hash(node.SubId, node.IndexId),
        node.IsManual ? "" : Hash(node.SubId, node.RawRemarks, node.Address, node.Port, node.Protocol, node.Transport));
}

public readonly record struct QuotaWarning(int Traffic, int Expiry)
{
    public bool Active => Traffic > 0 || Expiry > 0;

    public static QuotaWarning Evaluate(SubscriptionQuotaInfo? quota, DateTimeOffset now)
    {
        if (quota == null) return default;
        decimal used = (decimal)quota.DownloadBytes + quota.UploadBytes;
        int traffic = quota.TotalBytes <= 0 || quota.UploadBytes < 0 || quota.DownloadBytes < 0 ? 0 :
            used >= quota.TotalBytes ? 2 : used * 10 >= quota.TotalBytes * 9m ? 1 : 0;
        var expiry = quota.DaysAt(now) switch { 0 => 3, 1 => 2, 2 or 3 => 1, _ => 0 };
        return new(traffic, expiry);
    }

    public string Message => string.Join(" · ", new[]
    {
        Traffic switch
        {
            2 => AppLanguage.T("حجم تمام شده", "Data exhausted"),
            1 => AppLanguage.T("۱۰٪ یا کمتر باقی مانده", "10% or less remaining"),
            _ => ""
        },
        Expiry switch
        {
            3 => AppLanguage.T("اشتراک منقضی شده", "Subscription expired"),
            2 => AppLanguage.T("حداکثر ۲۴ ساعت تا انقضا", "Expires within 24 hours"),
            1 => AppLanguage.T("تا ۳ روز دیگر منقضی می‌شود", "Expires within 3 days"),
            _ => ""
        }
    }.Where(x => x.Length != 0));
}

// Owned by the UI thread. Keep identifiers opaque and never persist URLs, names or credentials.
public sealed class ServerActivity
{
    private sealed record Alert(QuotaWarning Warning, long? Expiration);
    private sealed class State
    {
        public HashSet<ServerKey> Pins { get; set; } = [];
        public Dictionary<string, Alert> Alerts { get; set; } = [];
    }

    private readonly string _path;
    private readonly State _state = new();
    public bool Saved { get; private set; } = true;
    private readonly bool _readOnly;
    public ServerActivity() : this(Utils.GetConfigPath("nexustun_activity.json")) { }

    internal ServerActivity(string path)
    {
        _path = path;
        try
        {
            if (!UpdateFiles.Exists(path)) return;
            var state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(path));
            if (state?.Pins == null || state.Alerts == null || state.Alerts.Values.Any(a => a == null))
                throw new InvalidDataException();
            _state = state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _readOnly = true;
            Saved = false;
        }
    }

    private void Save()
    {
        if (_readOnly) return;
        var tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, _state);
            File.Move(tmp, _path, true);
            Saved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Saved = false;
            try { File.Delete(tmp); } catch { }
        }
    }

    // Subscription refresh can issue fresh IDs. Only remap unambiguous endpoints.
    public void Reconcile(IEnumerable<ServerKey> servers)
    {
        var current = servers.ToHashSet();
        var unique = current.Where(k => !string.IsNullOrEmpty(k.Fingerprint)).GroupBy(k => k.Fingerprint)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        var ids = current.ToDictionary(k => k.Id);
        ServerKey Map(ServerKey key) => ids.TryGetValue(key.Id ?? "", out var match) ? match :
            unique.GetValueOrDefault(key.Fingerprint ?? "", key);
        _state.Pins = _state.Pins.Select(Map).ToHashSet();
    }

    public bool Pinned(ServerKey key) => _state.Pins.Contains(key);
    public void TogglePin(ServerKey key)
    {
        if (!_state.Pins.Add(key)) _state.Pins.Remove(key);
        Save();
    }


    public bool ShouldNotify(string id, SubscriptionQuotaInfo? quota, DateTimeOffset now)
    {
        if (quota == null) return false;
        var key = ServerKey.Hash(id);
        var warning = QuotaWarning.Evaluate(quota, now);
        var previous = _state.Alerts.GetValueOrDefault(key);
        if (!warning.Active)
        {
            if (_state.Alerts.Remove(key)) Save();
            return false;
        }
        var alert = new Alert(warning, quota.ExpireUnixSeconds);
        if (previous == alert) return false;
        _state.Alerts[key] = alert;
        Save();
        return previous == null || warning.Traffic > previous.Warning.Traffic ||
            warning.Expiry > previous.Warning.Expiry || warning.Expiry > 0 && previous.Expiration != alert.Expiration;
    }
}
