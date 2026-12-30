using System.Text.Json;
using ServiceLib.Common;
using ServiceLib.Models.Configs;

namespace NexusTun.Core;

public sealed record TunProfile(
    string Id,
    string DisplayName,
    bool EnableLegacyProtect,
    string Stack,
    int Mtu,
    bool StrictRoute,
    bool AutoRoute,
    bool EnableIPv6);

/// <summary>
/// Automated multi-profile TUN fallback engine.
/// Remembers the last working TUN profile for instant future connects and cycles through
/// ISP/Firewall-friendly fallbacks before gracefully degrading to System Proxy.
/// </summary>
public sealed class TunAutoPilot
{
    private static readonly string SavedProfilePath = Utils.GetConfigPath("nexustun_tun_profile.json");

    public static readonly IReadOnlyList<TunProfile> DefaultProfiles =
    [
        new("singbox_mixed_1408", "هوشمند سریع (sing-box mixed • MTU 1408)", true, "mixed", 1408, true, true, false),
        new("singbox_gvisor_1280", "سازگار با فایروال و موبایل (sing-box gvisor • MTU 1280)", true, "gvisor", 1280, true, true, false),
        new("xray_native_1280", "هسته تک‌پروسسی Xray TUN (MTU 1280)", false, "gvisor", 1280, false, true, false),
    ];

    public static string GetLocalizedDisplayName(TunProfile profile) => profile.Id switch
    {
        "singbox_mixed_1408" => AppLanguage.T("هوشمند سریع • \u200Esing-box mixed • MTU 1408\u200E", "Fast Smart • sing-box mixed • MTU 1408"),
        "singbox_gvisor_1280" => AppLanguage.T("سازگار با فایروال • \u200Esing-box gvisor • MTU 1280\u200E", "Firewall-Friendly • sing-box gvisor • MTU 1280"),
        "xray_native_1280" => AppLanguage.T("هسته تک‌پروسسی • \u200EXray TUN • MTU 1280\u200E", "Single-Process • Xray TUN • MTU 1280"),
        "user_custom" => AppLanguage.T($"تنظیمات دستی • \u200E{profile.Stack} • MTU {profile.Mtu}\u200E", $"Custom • {profile.Stack} • MTU {profile.Mtu}"),
        _ => profile.DisplayName
    };

    public IReadOnlyList<TunProfile> BuildOrderedCandidateList(string? manualStack = null, int? manualMtu = null)
    {
        var list = new List<TunProfile>();

        // If user explicitly customized stack/MTU in Advanced Settings, try that first
        if (!string.IsNullOrWhiteSpace(manualStack) || manualMtu is > 0)
        {
            list.Add(new TunProfile(
                "user_custom",
                $"تنظیمات دستی ({manualStack ?? "mixed"} • MTU {manualMtu ?? 1408})",
                true,
                manualStack ?? "mixed",
                manualMtu ?? 1408,
                true,
                true,
                false));
        }

        // Prioritize last known working profile on this PC
        var savedId = LoadSavedProfileId();
        if (!string.IsNullOrWhiteSpace(savedId))
        {
            var match = DefaultProfiles.FirstOrDefault(p => p.Id == savedId);
            if (match is not null)
            {
                list.Add(match);
            }
        }

        foreach (var p in DefaultProfiles)
        {
            if (list.All(x => x.Id != p.Id))
            {
                list.Add(p);
            }
        }

        return list;
    }

    public static void ApplyProfileToConfig(Config config, TunProfile profile)
    {
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.EnableLegacyProtect = profile.EnableLegacyProtect;
        config.TunModeItem.Stack = profile.Stack;
        config.TunModeItem.Mtu = profile.Mtu;
        config.TunModeItem.StrictRoute = profile.StrictRoute;
        config.TunModeItem.AutoRoute = profile.AutoRoute;
        config.TunModeItem.EnableIPv6Address = profile.EnableIPv6;
        config.TunModeItem.IcmpRouting = "rule";
    }

    public void SaveWorkingProfile(string profileId)
    {
        try
        {
            var dir = Path.GetDirectoryName(SavedProfilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SavedProfilePath, JsonSerializer.Serialize(new { ProfileId = profileId, SavedAt = DateTime.UtcNow }));
        }
        catch { }
    }

    private static string? LoadSavedProfileId()
    {
        try
        {
            if (!File.Exists(SavedProfilePath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(SavedProfilePath));
            return doc.RootElement.TryGetProperty("ProfileId", out var prop) ? prop.GetString() : null;
        }
        catch
        {
            return null;
        }
    }
}
