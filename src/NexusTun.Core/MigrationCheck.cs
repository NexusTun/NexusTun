using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Entities;
using SQLite;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexusTun.Core;

// Compare the offline state with the migrated data in memory only. Do not write
// identifiers, credentials, subscription URLs or settings to logs or the ledger.
public sealed class MigrationCheck
{
    private readonly List<ProfileItem> _profiles;
    private readonly List<SubItem> _subscriptions;
    private readonly JsonObject? _config;
    private readonly string? _options;
#pragma warning disable CS0618 // Legacy groups are moved into profile protocol settings in v3.
    private readonly Dictionary<string, ProfileGroupItem> _groups;
#pragma warning restore CS0618
    private readonly List<RoutingItem> _routes;
    private readonly List<DNSItem> _dns;
    private readonly List<FullConfigTemplateItem> _templates;
    private readonly Dictionary<string, string> _files;

    private static bool IsSidecar(string name) => name.ToLowerInvariant() is not
        ("guindb.db" or "guindb.db-wal" or "guindb.db-shm" or "guindb.db-journal" or
         "guinconfig.json" or "nexustun_options.json" or "nexustun_schema_version.txt" or
         "nexustun_network_rollback.json" or "nexustun_proxy_rollback.json");

    private static Dictionary<string, string> Sidecars(string root)
    {
        var dir = Path.Combine(root, "guiConfigs");
        return UpdateSnapshot.Files(dir).Select(path => Path.GetRelativePath(dir, path))
            .Where(IsSidecar).ToDictionary(name => name, name => UpdateFiles.Hash(Path.Combine(dir, name)),
                StringComparer.OrdinalIgnoreCase);
    }

    private static List<T> Optional<T>(SQLiteConnection db) where T : new() =>
        db.GetTableInfo(typeof(T).Name).Count == 0 ? [] : db.Query<T>($"SELECT * FROM {typeof(T).Name}");

    private static bool RowsKept<T>(SQLiteConnection db, List<T> original, List<T> current,
        Func<T, string> key, Func<T, T, bool> valid, params string[] migrated) where T : class
    {
        var index = current.ToDictionary(key);
        var columns = db.GetMapping(typeof(T)).Columns.Where(c => !migrated.Contains(c.Name)).ToArray();
        foreach (var old in original)
        {
            if (!index.TryGetValue(key(old), out var item)) return false;
            foreach (var column in columns)
            {
                var value = column.GetValue(old);
                if (value == null || value is string text && string.IsNullOrWhiteSpace(text)) continue;
                if (!Equals(value, column.GetValue(item))) return false;
            }
            if (!valid(old, item)) return false;
        }
        return true;
    }

    public MigrationCheck(string root)
    {
        if (!Utils.HasWritePermission()) throw new IOException("Portable storage is unavailable.");
        using var db = Open(root);
        _profiles = db.Query<ProfileItem>("SELECT * FROM ProfileItem");
        _subscriptions = db.Query<SubItem>("SELECT * FROM SubItem");
#pragma warning disable CS0618
        _groups = Optional<ProfileGroupItem>(db).ToDictionary(g => g.IndexId);
#pragma warning restore CS0618
        _routes = Optional<RoutingItem>(db);
        _dns = Optional<DNSItem>(db);
        _templates = Optional<FullConfigTemplateItem>(db);
        _files = Sidecars(root);
        _config = ReadConfig(root);
        _options = ReadOptions(root);
    }

    public static UpdateReconnect? ConfirmRestoredStartup(string? launchId) =>
        UpdateCoordinator.ConfirmRestoredStartup(VerifyRollback, launchId);

    // SQLite can create or update shared-memory files even for read-only readers.
    // Open a disposable copy so the sealed WAL generation stays untouched.
    internal static void VerifyRollback(string root, string work)
    {
        var ledger = new UpdateLedger(work);
        var (plan, _) = ledger.Read();
        var snapshot = new UpdateSnapshot(root, work);
        snapshot.Validate(plan.Settings);
        if (!plan.Settings.Hashes.ContainsKey("guiNDB.db"))
            throw new InvalidDataException("Missing original database. Backup retained.");
        var probe = Path.Combine(work, "verify-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(probe, "guiConfigs");
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var name in new[] { "guiNDB.db", "guiNDB.db-wal", "guiNDB.db-shm", "guiNDB.db-journal",
                                         Global.ConfigFileName, "nexustun_options.json" })
            {
                if (!plan.Settings.Hashes.TryGetValue(name, out var hash)) continue;
                var copy = Path.Combine(dir, name);
                File.Copy(Path.Combine(work, "original-config", name), copy);
                if (UpdateFiles.Hash(copy) != hash) throw new InvalidDataException("Settings snapshot changed.");
            }
            var baseline = new MigrationCheck(probe);
            baseline.Verify(probe);
            foreach (var pair in plan.Settings.Hashes.Where(p => IsSidecar(p.Key)))
                baseline._files.Add(pair.Key, pair.Value);
            baseline.Verify(root);
        }
        finally { Directory.Delete(probe, true); }
    }

    private static bool Preserved(RoutingItem old, RoutingItem item)
    {
        if (old.IsActive && !item.IsActive || item.RuleVersion < old.RuleVersion) return false;
        if (Kept(old.RuleSet, item.RuleSet) && Kept(old.FinalOutboundTag, item.FinalOutboundTag)) return true;
        if (string.IsNullOrWhiteSpace(old.RuleSet) || string.IsNullOrWhiteSpace(item.RuleSet)) return false;
        var rules = JsonUtils.Deserialize<List<RulesItem>>(old.RuleSet);
        var after = JsonUtils.Deserialize<List<RulesItem>>(item.RuleSet);
        if (rules == null || after == null) return false;
        var normalized = RoutingRuleUtils.Normalize(rules, old.FinalOutboundTag);
        if (normalized.FinalOutboundTag != item.FinalOutboundTag) return false;
        var expected = normalized.Rules;
        if (old.RuleVersion < RoutingItem.CurrentRuleVersion && item.RuleVersion >= RoutingItem.CurrentRuleVersion)
        {
            expected = ConfigDbHandler.SplitLegacyConditions(expected).Rules;
            // A split creates fresh IDs. Compare the ordered conditions and actions.
            foreach (var rule in expected.Concat(after)) rule.Id = "";
        }
        return JsonUtils.Serialize(expected, false) == JsonUtils.Serialize(after, false);
    }

    private static JsonObject? ReadConfig(string root)
    {
        var path = Path.Combine(root, "guiConfigs", Global.ConfigFileName);
        if (!UpdateFiles.Exists(path)) return null;
        var content = File.ReadAllText(path);
        if (JsonUtils.Deserialize<Config>(content) == null)
            throw new InvalidDataException("Invalid application settings.");
        return JsonNode.Parse(content, new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!.AsObject();
    }

    private static string? ReadOptions(string root)
    {
        var path = Path.Combine(root, "guiConfigs", "nexustun_options.json");
        if (!UpdateFiles.Exists(path)) return null;
        if (JsonSerializer.Deserialize<ConnectionOptions>(File.ReadAllText(path)) == null)
            throw new InvalidDataException("Invalid connection settings.");
        return JsonSerializer.Serialize(ConnectionOptions.Read(path));
    }

    private static SQLiteConnection Open(string root)
    {
        var config = Path.Combine(root, "guiConfigs");
        UpdateFiles.RejectLink(config);
        var path = Path.Combine(config, "guiNDB.db");
        UpdateFiles.RejectLink(path);
        return new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly, false);
    }

    private static bool Kept(string? before, string? after) => string.IsNullOrWhiteSpace(before) || before == after;

#pragma warning disable CS0618 // Compare the original v2/v3 columns before approving the conversion.
    private bool Preserved(ProfileItem old, ProfileItem current)
    {
        if (old.ConfigVersion > current.ConfigVersion) return false;
        if (old.ConfigVersion < 4 && current.ConfigVersion >= 4 &&
            !string.IsNullOrWhiteSpace(old.Network + old.RequestHost + old.Path + old.HeaderType + old.Extra))
        {
            var upgraded = JsonUtils.DeepCopy(old)!;
            ConfigDbHandler.UpgradeTransport(upgraded);
            if (upgraded.Network != current.Network || upgraded.TransportExtra != current.TransportExtra) return false;
        }
        else if (!Kept(old.Network, current.Network) || !Kept(old.TransportExtra, current.TransportExtra)) return false;
        if (old.Port is > 0 and <= 65535 && old.Port != current.Port || old.IsValid() && !current.IsValid()) return false;
        if (old.ConfigVersion >= 3 || current.ConfigVersion < 3)
            return Kept(old.ProtoExtra, current.ProtoExtra) && Kept(old.Id, current.Id);

        var extra = current.GetProtocolExtra();
        if (old.ConfigType is EConfigType.PolicyGroup or EConfigType.ProxyChain)
            return extra.GroupType == old.ConfigType.ToString() &&
                (!_groups.TryGetValue(old.IndexId, out var group) || group.NotHasChild() ||
                 Kept(group.ChildItems, extra.ChildItems) && Kept(group.SubChildItems, extra.SubChildItems) &&
                 Kept(group.Filter, extra.Filter) && group.MultipleLoad == extra.MultipleLoad);
        if (old.ConfigType == EConfigType.TUIC)
            return Kept(old.Id, current.Username) && Kept(old.Security, current.Password) &&
                Kept(old.HeaderType, extra.CongestionControl);
        if (!Kept(old.Id, current.Password)) return false;
        return old.ConfigType switch
        {
            EConfigType.HTTP or EConfigType.SOCKS => Kept(old.Security, current.Username),
            EConfigType.VLESS => Kept(old.Flow, extra.Flow) && Kept(old.Security, extra.VlessEncryption),
            EConfigType.VMess => Kept(old.Security, extra.VmessSecurity) && extra.AlterId == old.AlterId.ToString(),
            EConfigType.Shadowsocks => Kept(old.Security, extra.SsMethod),
            EConfigType.Hysteria2 => Kept(old.Path, extra.SalamanderPass) && Kept(old.Ports, extra.Ports),
            EConfigType.WireGuard => Kept(old.PublicKey, extra.WgPublicKey) && Kept(old.RequestHost, extra.WgInterfaceAddress) &&
                Kept(old.Path, extra.WgReserved) && extra.WgMtu == (int.TryParse(old.ShortId, out var mtu) ? mtu : 1280),
            _ => true
        };
    }
#pragma warning restore CS0618

    // Compare every supplied setting, including unknown extension keys. Allow
    // additions and the specific default repairs performed by the startup loaders.
    private static bool Preserved(JsonNode? before, JsonNode? after, string path = "")
    {
        if (before == null || JsonNode.DeepEquals(before, after)) return true;
        if (after == null) return false;
        if (before is JsonArray array)
            return after is JsonArray updated && updated.Count >= array.Count &&
                array.Select((node, i) => Preserved(node, updated[i], path + "[]")).All(ok => ok);
        if (before is JsonObject obj && after is JsonObject current)
        {
            foreach (var (name, value) in obj)
            {
                if (value == null) continue;
                if (path == "" && name.Equals("ConstItem", StringComparison.OrdinalIgnoreCase) &&
                    value is JsonObject legacy && current[name] == null)
                {
                    foreach (var (key, setting) in legacy)
                    {
                        var section = key == "SubConvertUrl" ? "GuiItem" : "RoutingBasicItem";
                        if (!Preserved(setting, current[section]?[key], section + "." + key)) return false;
                    }
                    continue;
                }
                if (path == "" && name.Equals("GuiItem", StringComparison.OrdinalIgnoreCase) &&
                    value is JsonObject gui && gui["AutoUpdateInterval"] is { } interval &&
                    JsonNode.DeepEquals(interval, current["RoutingBasicItem"]?["AutoUpdateInterval"]))
                {
                    gui = (JsonObject)gui.DeepClone();
                    gui.Remove("AutoUpdateInterval");
                    if (!Preserved(gui, current[name], "GuiItem")) return false;
                    continue;
                }
                if (!Preserved(value, current[name], path.Length == 0 ? name : path + "." + name)) return false;
            }
            return true;
        }
        if (before is not JsonValue scalar) return false;
        if (scalar.TryGetValue<string>(out var text))
            return string.IsNullOrWhiteSpace(text) || path == "GuiItem.RootCertProvider" && !Global.RootCertProviders.Contains(text);
        if (!scalar.TryGetValue<int>(out var n)) return false;
        return path switch
        {
            "Inbound[].LocalPort" => n is <= 0 or > 65535,
            "TunModeItem.Mtu" or "KcpItem.CwndMultiplier" or "KcpItem.MaxSendingWindow" => n <= 0,
            "SpeedTestItem.SpeedTestTimeout" => n < 10,
            "SpeedTestItem.MixedConcurrencyCount" => n < Global.SpeedTestConcurrencyCountMin,
            _ => false
        };
    }

    public void Verify(string root)
    {
        using var db = Open(root);
        var files = Sidecars(root);
        if (db.ExecuteScalar<string>("PRAGMA quick_check") != "ok" ||
            _files.Any(pair => !files.TryGetValue(pair.Key, out var hash) || hash != pair.Value) ||
            !RowsKept(db, _profiles, db.Query<ProfileItem>("SELECT * FROM ProfileItem"), p => p.IndexId, Preserved,
                "ConfigVersion", "Network", "Port", "Id", "ProtoExtra", "TransportExtra") ||
            !RowsKept(db, _subscriptions, db.Query<SubItem>("SELECT * FROM SubItem"), s => s.Id,
                (a, b) => a.SubItemType == 0 || a.SubItemType == b.SubItemType, "SubItemType", "UpdateTime") ||
            !RowsKept(db, _routes, Optional<RoutingItem>(db), r => r.Id, Preserved,
                "RuleSet", "RuleVersion", "RuleNum", "FinalOutboundTag", "IsActive") ||
            !RowsKept(db, _dns, Optional<DNSItem>(db), d => d.Id, (_, _) => true) ||
            !RowsKept(db, _templates, Optional<FullConfigTemplateItem>(db), t => t.Id, (_, _) => true) ||
            !Preserved(_config, ReadConfig(root)) || !Kept(_options, ReadOptions(root)))
            throw new InvalidDataException("Migration validation failed. Original data required.");
    }
}
