using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler;
using ServiceLib.Handler.Data;
using ServiceLib.Helper;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

public sealed record EnvironmentCheckResult(
    bool IsRunningFromTempArchive,
    bool IsAdministrator,
    string AppBaseDirectory,
    string ServiceLibVersion,
    bool HasXrayBinary,
    bool HasSingboxBinary,
    bool HasWintunDll,
    bool HasGeoIpDat,
    bool HasGeoSiteDat,
    bool HasSrsRulesets,
    int LoadedServerCount,
    int LoadedSubscriptionCount,
    string? ErrorMessage = null);

/// <summary>
/// Initializes portable storage and fills in missing NexusTun settings.
/// </summary>
public static class NexusTunBootstrap
{
    public const string GlobalRoutingRemark = "NexusTun Global (تونل کامل همه ترافیک)";
    public const string IranRoutingRemark = "NexusTun Iran (دور زدن سایت‌های داخلی ایران)";
    public const int DefaultNexusTunLocalPort = 10808;
    public const int CurrentConfigSchemaVersion = 2;
    private static string MigrationMarkerPath => Utils.GetConfigPath("nexustun_schema_version.txt");

    public static bool IsRunningFromTempArchive()
    {
        var baseDir = AppContext.BaseDirectory;
        var tempPath = Path.GetTempPath();
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            return false;
        }

        var normalized = baseDir.Replace('/', '\\');
        if (normalized.StartsWith(tempPath, StringComparison.OrdinalIgnoreCase) &&
            (normalized.Contains(@"\Rar$", StringComparison.OrdinalIgnoreCase) ||
             normalized.Contains(@"\7z", StringComparison.OrdinalIgnoreCase) ||
             normalized.Contains(@"\Temp1_", StringComparison.OrdinalIgnoreCase) ||
             normalized.Contains(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static EnvironmentCheckResult InitializeAndInspect()
    {
        var baseDir = AppContext.BaseDirectory;
        var isFromZip = IsRunningFromTempArchive();
        var isAdmin = Utils.IsAdministrator();

        if (isFromZip)
        {
            return new EnvironmentCheckResult(
                true, isAdmin, baseDir, Utils.GetVersion(false),
                false, false, false, false, false, false, 0, 0,
                AppLanguage.T(
                    $"لطفاً ابتدا فایل فشرده (Zip / WinRAR) برنامه را از حالت فشرده خارج (Extract) کنید و سپس {Path.GetFileName(Utils.GetExePath())} را اجرا نمایید.",
                    $"Please extract the archive (ZIP / WinRAR) completely first, then run {Path.GetFileName(Utils.GetExePath())}."));
        }

        if (!AppManager.Instance.InitApp())
        {
            return new EnvironmentCheckResult(
                false, isAdmin, baseDir, Utils.GetVersion(false),
                false, false, false, false, false, false, 0, 0,
                AppLanguage.T(
                    "خطا در بارگذاری دیتابیس یا فایل تنظیمات اولیه (ServiceLib). لطفاً دسترسی نوشتن در پوشه برنامه را بررسی کنید.",
                    "Failed to initialize the database or settings (ServiceLib). Please check write permissions in the app folder."));
        }

        // InitApp selects the actual storage directory and loads the config without saving it.
        var firstRun = !File.Exists(Utils.GetConfigPath(ServiceLib.Global.ConfigFileName));
        Task.Run(async () =>
        {
            await ApplyNexusTunDefaultsAndRoutingAsync(ConfigState.Instance.Current, firstRun);
        }).GetAwaiter().GetResult();

        var xrayPath = Utils.GetBinPath("xray.exe", ECoreType.Xray.ToString());
        var singboxPath = Utils.GetBinPath("sing-box.exe", ECoreType.sing_box.ToString());
        var wintunInSingbox = Utils.GetBinPath("wintun.dll", ECoreType.sing_box.ToString());
        var wintunInXray = Utils.GetBinPath("wintun.dll", ECoreType.Xray.ToString());
        var wintunRoot = Path.Combine(baseDir, "wintun.dll");
        var geoipPath = Utils.GetBinPath("geoip.dat");
        var geositePath = Utils.GetBinPath("geosite.dat");
        var srsPrivatePath = Path.Combine(Utils.GetBinPath("srss"), "geoip-private.srs");

        var profileCount = Task.Run(() => SQLiteHelper.Instance.TableAsync<ProfileItem>().CountAsync()).GetAwaiter().GetResult();
        var subCount = Task.Run(() => SQLiteHelper.Instance.TableAsync<SubItem>().CountAsync()).GetAwaiter().GetResult();

        return new EnvironmentCheckResult(
            IsRunningFromTempArchive: false,
            IsAdministrator: isAdmin,
            AppBaseDirectory: baseDir,
            ServiceLibVersion: Utils.GetVersion(false),
            HasXrayBinary: File.Exists(xrayPath),
            HasSingboxBinary: File.Exists(singboxPath),
            HasWintunDll: File.Exists(wintunInSingbox) || File.Exists(wintunInXray) || File.Exists(wintunRoot),
            HasGeoIpDat: File.Exists(geoipPath),
            HasGeoSiteDat: File.Exists(geositePath),
            HasSrsRulesets: File.Exists(srsPrivatePath),
            LoadedServerCount: profileCount,
            LoadedSubscriptionCount: subCount);
    }

    internal static bool ApplyDefaults(Config config, bool firstRun)
    {
        bool changed = false;
        var inbound = config.Inbound.FirstOrDefault();
        if (inbound != null && (firstRun || inbound.LocalPort is <= 0 or > 65535))
        {
            inbound.LocalPort = DefaultNexusTunLocalPort;
            changed = true;
        }
        if (firstRun && inbound != null)
        {
            inbound.UdpEnabled = true;
            inbound.SniffingEnabled = true;
            inbound.DestOverride ??= ["http", "tls", "quic"];
        }
        var tun = config.TunModeItem;
        if (firstRun || tun.Mtu <= 0)
        {
            tun.Mtu = 1408;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(tun.Stack))
        {
            tun.Stack = "gvisor";
            changed = true;
        }
        if (firstRun)
        {
            tun.AutoRoute = true;
            tun.StrictRoute = true;
            tun.EnableIPv6Address = false;
            tun.EnableLegacyProtect = true;
            tun.IcmpRouting = "rule";
        }
        var dns = config.SimpleDNSItem;
        if (firstRun || string.IsNullOrWhiteSpace(dns.DirectDNS))
        {
            dns.DirectDNS = SmartDnsManager.DefaultDirectDns;
            changed = true;
        }
        if (firstRun || string.IsNullOrWhiteSpace(dns.RemoteDNS))
        {
            dns.RemoteDNS = SmartDnsManager.DefaultRemoteDns;
            changed = true;
        }
        if (firstRun || string.IsNullOrWhiteSpace(dns.BootstrapDNS))
        {
            dns.BootstrapDNS = SmartDnsManager.DefaultBootstrapDns;
            changed = true;
        }
        // 4. Ensure SpeedPingTestUrl is set to a fast 204 endpoint
        if (string.IsNullOrWhiteSpace(config.SpeedTestItem.SpeedPingTestUrl))
        {
            config.SpeedTestItem.SpeedPingTestUrl = "https://www.gstatic.com/generate_204";
            changed = true;
        }

        // 5. Ensure CoreTypeItem table is populated cleanly (Xray default for VLESS/VMess/Trojan/SS so xhttp always works; sing_box for Hysteria2/TUIC)
        config.CoreTypeItem ??= [];
        foreach (var ct in Enum.GetValues<EConfigType>())
        {
            if (config.CoreTypeItem.Any(x => x.ConfigType == ct)) continue;
            var preferredCore = ct is EConfigType.Hysteria2 or EConfigType.TUIC or EConfigType.Anytls or EConfigType.Naive
                ? ECoreType.sing_box
                : ECoreType.Xray;
            config.CoreTypeItem.Add(new CoreTypeItem { ConfigType = ct, CoreType = preferredCore });
            changed = true;
        }

        return changed;
    }

    private static async Task ApplyNexusTunDefaultsAndRoutingAsync(Config config, bool firstRun)
    {
        var changed = ApplyDefaults(config, firstRun);
        var needsInPlaceUpgrade = ReadSchemaVersion() < CurrentConfigSchemaVersion;
        // 6. Initialize Global and Iran routing presets in SQLite
        var routings = await SQLiteHelper.Instance.TableAsync<RoutingItem>().ToListAsync() ?? [];
        var globalItem = routings.FirstOrDefault(r => r.Remarks == GlobalRoutingRemark);
        if (globalItem is null)
        {
            globalItem = new RoutingItem
            {
                Id = Utils.GetGuid(false),
                Remarks = GlobalRoutingRemark,
                Enabled = true,
                Sort = 1,
                DomainStrategy = "AsIs",
                RuleVersion = RoutingItem.CurrentRuleVersion
            };
            const string globalRulesJson = """
            [
              {
                "remarks": "Bypass Private LAN IPs",
                "outboundTag": "direct",
                "ip": ["127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "169.254.0.0/16"]
              },
              {
                "remarks": "Proxy Everything Else",
                "port": "0-65535",
                "outboundTag": "proxy"
              }
            ]
            """;
            if (await ConfigDbHandler.AddBatchRoutingRules(globalItem, globalRulesJson) != 0)
                throw new IOException("Unable to create routing preset.");
            routings.Add(globalItem);
        }

        var iranItem = routings.FirstOrDefault(r => r.Remarks == IranRoutingRemark);
        if (iranItem is null)
        {
            iranItem = new RoutingItem
            {
                Id = Utils.GetGuid(false),
                Remarks = IranRoutingRemark,
                Enabled = true,
                Sort = 2,
                DomainStrategy = "IPIfNonMatch",
                RuleVersion = RoutingItem.CurrentRuleVersion
            };
            const string iranRulesJson = """
            [
              {
                "remarks": "Bypass Private LAN IPs",
                "outboundTag": "direct",
                "ip": ["127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "169.254.0.0/16"]
              },
              {
                "remarks": "Bypass .ir & Iranian Sites",
                "outboundTag": "direct",
                "domain": ["regexp:\\.ir$", "geosite:private", "geosite:ir"]
              },
              {
                "remarks": "Bypass Iranian IPs",
                "outboundTag": "direct",
                "ip": ["geoip:private", "geoip:ir"]
              },
              {
                "remarks": "Proxy International Traffic",
                "port": "0-65535",
                "outboundTag": "proxy"
              }
            ]
            """;
            if (await ConfigDbHandler.AddBatchRoutingRules(iranItem, iranRulesJson) != 0)
                throw new IOException("Unable to create routing preset.");
            routings.Add(iranItem);
        }

        var activeRouting = routings.FirstOrDefault(r => r.IsActive);
        if (activeRouting is null)
        {
            if (await ConfigDbHandler.SetDefaultRouting(globalItem) != 0)
                throw new IOException("Unable to select routing preset.");
            changed = true;
        }

        if (changed || needsInPlaceUpgrade)
            await SaveMigrationAsync(ConfigTextHandler.SaveConfig, needsInPlaceUpgrade ? MigrationMarkerPath : null);
    }

    internal static async Task SaveMigrationAsync(Func<Task<int>> save, string? marker)
    {
        if (await save() != 0) throw new IOException("Cannot persist migrated settings.");
        if (marker == null) return;
        var temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, CurrentConfigSchemaVersion.ToString());
            File.Move(temporary, marker, true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("Cannot update settings schema version.", ex);
        }
        finally { File.Delete(temporary); }
    }

    private static int ReadSchemaVersion()
    {
        try
        {
            if (File.Exists(MigrationMarkerPath) && int.TryParse(File.ReadAllText(MigrationMarkerPath).Trim(), out var v))
            {
                return v;
            }
        }
        catch { }
        return 0;
    }
}
