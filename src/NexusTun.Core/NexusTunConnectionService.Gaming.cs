using Microsoft.Win32;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

public sealed partial class NexusTunConnectionService
{
    private readonly GamingBandwidth _bandwidth = new(Registry.LocalMachine, "SOFTWARE", enableKernelShield: true);
    public GamingProfile? ActiveGamingProfile { get; private set; }
    public bool SplitGaming => IsSplitTunnelActive;
    private static bool GameCoresRunning(GamingProfile profile) =>
        CoreManager.Instance.IsMainProcessRunning &&
        (profile.Core != ECoreType.Xray || CoreManager.Instance.IsPreProcessRunning);
    public bool GamingCoreStopped => ActiveGamingProfile is { } active && !GameCoresRunning(active);

    private async Task<ConnectionAttemptResult> ConnectGamingAsync(Config config, ProfileItem node, int port,
        GamingOptions options, SplitTunnelOptions? splitTunnel, Action<string>? progress, CancellationToken ct)
    {
        if (!Utils.IsAdministrator() || !HasWintunDriver())
            return new(false, false, false, -1, port, AppLanguage.T(
                "Gaming به دسترسی مدیر و درایور Wintun نیاز دارد.",
                "Gaming mode requires Administrator privileges and the Wintun driver."));

        var effectiveSplit = splitTunnel is { IsActive: true }
            ? splitTunnel
            : (options.GamesOnly && options.Paths.Length > 0
                ? new SplitTunnelOptions(true, SplitTunnelMode.Include,
                    options.Paths.Select(p => new SplitTunnelApp(SplitTunnelMatchKind.ExactPath, p, Path.GetFileNameWithoutExtension(p), p)).ToArray())
                : null);
        var isIncludeSplit = effectiveSplit is { IsActive: true, Mode: SplitTunnelMode.Include };

        var tun = config.TunModeItem;
        var profiles = GamingProfiles.Candidates(node, options, tun.Mtu > 0 ? tun.Mtu : 1408,
            string.IsNullOrWhiteSpace(tun.Stack) ? "mixed" : tun.Stack);
        var key = GamingProfiles.NetworkKey(node, options);
        var cached = options.Remember && !options.Calibrate ? GamingProfiles.Load(key) : null;
        if (cached != null && profiles.Remove(cached.Profile)) profiles.Insert(0, cached.Profile);
        if (options.NativeUdp && node.ConfigType == EConfigType.Shadowsocks)
        {
            node.SetProtocolExtra(node.GetProtocolExtra() with { Uot = false });
            node.MuxEnabled = false;
            config.Inbound.First().UdpEnabled = true;
        }
        config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedClear;
        var measured = new List<(GamingProfile Profile, double Cost, int Ping)>();
        GamingProfile? running = null;
        var bgBlock = options.LimitWindows ? GamingBandwidth.BuildCoreSpec() : null;
        async Task<int> Start(GamingProfile profile, bool calibrating = false)
        {
            running = null;
            await CoreManager.Instance.CoreStop();
            _telemetry.ResetSession();
            await Task.Delay(250, ct);
            TunAutoPilot.ApplyProfileToConfig(config, new("gaming", profile.Label, true, profile.Stack,
                profile.Mtu, true, true, false));
            node.CoreType = profile.Core;
            // Include our probe only during calibration so it crosses the TUN with the candidate MTU.
            var spec = effectiveSplit?.ToCoreSpec(
                isIncludeSplit && calibrating ? Environment.ProcessPath : null);
            var result = await StartCoreInternalAsync(config, node, false, spec, bgBlock);
            if (!result.Ok) { AppendLog($"Gaming {profile.Label}: {result.Error}"); return -1; }
            if (!GameCoresRunning(profile)) return -1;
            var up = await WaitForTunInterfaceAndProcessesAsync(true, 5000, ct);
            if (!up.Ok) { AppendLog(up.Reason); return -1; }
            FlushWindowsDnsCacheQuietly();
            var ping = await MeasureConnectionAsync(port, ct);
            if (ping > 0 && (!isIncludeSplit || calibrating)) ping = await MeasureConnectionAsync(null, ct);
            if (!GameCoresRunning(profile)) return -1;
            if (ping > 0 && !(calibrating && isIncludeSplit)) running = profile;
            return ping;
        }

        foreach (var profile in profiles)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(AppLanguage.T(
                $"آزمایش بازی {profiles.IndexOf(profile)+1}/{profiles.Count} • {profile.Label}",
                $"Testing Gaming {profiles.IndexOf(profile)+1}/{profiles.Count} • {profile.Label}"));
            var ping = await Start(profile, cached?.Profile != profile);
            if (ping <= 0) continue;
            if (cached?.Profile == profile)
            {
                measured.Add((profile, cached.Cost, ping));
                break;
            }
            var quality = new GamingQuality();
            for (int i = 0; i < 3; i++)
            {
                quality.Add(await _telemetry.MeasureLiveTunnelPingAsync(false, null, ct));
                ct.ThrowIfCancellationRequested();
            }
            if (quality.Failures < quality.Count) measured.Add((profile, quality.Cost, ping));
            AppendLog($"Gaming {profile.Label}: score {quality.Cost:F0}, jitter {quality.Jitter:F1}");
        }
        foreach (var best in measured.OrderBy(x => x.Cost))
        {
            var ping = running == best.Profile && GameCoresRunning(best.Profile) ? best.Ping : await Start(best.Profile);
            if (ping <= 0) continue;
            ct.ThrowIfCancellationRequested();
            if (options.Remember && cached?.Profile != best.Profile) GamingProfiles.Save(key, best.Profile, best.Cost);
            _telemetry.ResetSession();
            var warning = options.LimitWindows && !_bandwidth.Apply()
                ? AppLanguage.T(
                    "بخشی از محدودیت دانلود ویندوز اعمال نشد. سیاست‌های قبلی حفظ شدند.",
                    "Some Windows background download limits could not be applied. Previous policies were kept.") : null;
            ActiveGamingProfile = best.Profile;
            ActiveSplitTunnel = effectiveSplit;
            IsConnected = IsTunActive = true;
            ActiveProfileId = node.IndexId;
            return new(true, true, false, ping, port, AppLanguage.T("حالت بازی متصل شد", "Gaming mode connected"), warning);
        }
        return new(false, false, false, -1, port, AppLanguage.T(
            "اتصال بازی تأیید نشد. تنظیمات هسته و دسترسی سرور را بررسی کنید.",
            "Gaming connection could not be verified. Check core settings and server reachability."));
    }
}
