using System.Diagnostics;
using System.Net.NetworkInformation;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler;
using ServiceLib.Handler.Builder;
using ServiceLib.Handler.Data;
using ServiceLib.Handler.SysProxy;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

public sealed record ConnectionAttemptResult(
    bool Success,
    bool IsTunActive,
    bool FellBackToProxy,
    int VerifiedPingMs,
    int ActiveLocalPort,
    string StatusMessage,
    string? WarningBanner = null);

/// <summary>
/// Manages core startup, local port fallback, TUN verification, and reachability checks.
/// </summary>
public sealed partial class NexusTunConnectionService
{
    public const string TunBlockedFallbackWarning =
        "حالت TUN روی این سیستم فعال نشد (عدم دسترسی Admin یا محدودیت درایور سیستم) و اتصال به‌صورت خودکار روی حالت Proxy برقرار شد. توجه: در حالت Proxy همه نرم‌افزارها تونل نمی‌شوند.";

    private readonly TunAutoPilot _tunAutoPilot = new();
    private readonly SmartDnsManager _dnsManager = new();
    private readonly NexusTunTelemetryService _telemetry = new();
    private readonly Queue<string> _recentLogs = new();
    private readonly object _logLock = new();
    private readonly SemaphoreSlim _transition = new(1, 1);
    private bool _coreInitialized;
    private TunKillSwitch? _killSwitch;
    private bool _protectedTunHasPreCore;
    public bool TunTrafficBlocked => _killSwitch != null && IsTunActive &&
        (!CoreManager.Instance.IsMainProcessRunning ||
         (_protectedTunHasPreCore && !CoreManager.Instance.IsPreProcessRunning));
    public const string RecoveryWarning = "بازیابی شبکه کامل نشد. با دسترسی مدیر دوباره بازیابی شبکه را اجرا کنید.";

    public bool IsConnected { get; private set; }
    public bool IsTunActive { get; private set; }
    public string? ActiveProfileId { get; private set; }
    public int ActiveLocalPort { get; private set; } = NexusTunBootstrap.DefaultNexusTunLocalPort;

    public event Action<string>? OnCoreLog;

    public async Task<bool> InitializeAsync()
    {
        await _transition.WaitAsync();
        try { return await InitializeCoreAsync(); }
        finally { _transition.Release(); }
    }

    private async Task<bool> InitializeCoreAsync()
    {
        var config = ConfigState.Instance.Current;
        var restored = _bandwidth.Restore() & await _dnsManager.RestoreNetworkIfDirtyAsync();

        if (!_coreInitialized)
        {
            await CoreManager.Instance.Init(config, (_, msg) =>
            {
                AppendLog(msg);
                return Task.CompletedTask;
            });
            _coreInitialized = true;
        }
        return restored;
    }

    public async Task<ConnectionAttemptResult> ConnectAsync(
        string serverIndexId,
        bool wantTunMode,
        bool enableAutoTunFallback,
        bool enableAutoDns,
        string? preConnectDirectIp = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default, GamingOptions? gaming = null, bool useTunKillSwitch = false)
    {
        await _transition.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ConnectionAttemptResult result;
            try
            {
                result = await ConnectCoreAsync(serverIndexId, wantTunMode, enableAutoTunFallback, enableAutoDns, onProgress, ct, gaming, wantTunMode && gaming == null && useTunKillSwitch);
                ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                result = new(false, false, false, -1, ActiveLocalPort, "اتصال لغو شد.");
            }
            catch (Exception ex)
            {
                Logging.SaveLog("NexusTun.Connect", ex);
                result = new(false, false, false, -1, ActiveLocalPort, $"خطای اتصال: {ex.Message}");
            }
            if (!result.Success && !await StopCoreAndRestoreAsync())
                return result with { WarningBanner = RecoveryWarning };
            if (result.Success && result.ActiveLocalPort != NexusTunBootstrap.DefaultNexusTunLocalPort)
            {
                var notice = $"پورت پیش‌فرض {NexusTunBootstrap.DefaultNexusTunLocalPort} یا یکی از پورت‌های وابسته درگیر است. پورت موقت این اتصال: {result.ActiveLocalPort} (در اتصال بعدی دوباره پورت پیش‌فرض بررسی می‌شود).";
                result = result with { WarningBanner = string.IsNullOrEmpty(result.WarningBanner)
                    ? notice : $"{result.WarningBanner}\n{notice}" };
            }
            return result;
        }
        finally { _transition.Release(); }
    }

    private async Task<ConnectionAttemptResult> ConnectCoreAsync(string serverIndexId, bool wantTunMode,
        bool enableAutoTunFallback, bool enableAutoDns, Action<string>? onProgress, CancellationToken ct, GamingOptions? gaming, bool useTunKillSwitch)
    {
        if (!await InitializeCoreAsync())
            return new(false, false, false, -1, 0, RecoveryWarning);
        ct.ThrowIfCancellationRequested();

        ActiveGamingProfile = null;
        gaming?.Validate();
        var config = gaming == null && !useTunKillSwitch ? ConfigState.Instance.Current : JsonUtils.DeepCopy(ConfigState.Instance.Current)!;
        if (gaming != null) config.TunModeItem.EnableIPv6Address = false;
        var node = await ConfigDbQuery.GetProfileItem(serverIndexId);
        if (node is null)
        {
            return new ConnectionAttemptResult(false, false, false, -1, 0, "سرور انتخاب‌شده در دیتابیس یافت نشد.");
        }

        // Release previous protection only after its core and network settings are restored.
        if (_killSwitch != null)
        {
            if (!await StopCoreAndRestoreAsync())
                return new(false, false, false, -1, 0, RecoveryWarning);
        }
        else
        {
            await CoreManager.Instance.CoreStop();
        }
        IsConnected = IsTunActive = false;
        ActiveProfileId = null;
        await Task.Delay(250, ct);

        // Ensure our local port block (port..port+6) is NOT occupied by another running app (e.g. v2rayN on 10808!)
        AppManager.Instance.RuntimeLocalPort = null;
        var cleanPort = SelectLocalPort(IsPortBlockBusy);
        if (cleanPort != NexusTunBootstrap.DefaultNexusTunLocalPort)
            onProgress?.Invoke($"در حال اتصال با پورت موقت {cleanPort}…");
        AppManager.Instance.RuntimeLocalPort = cleanPort;
        ActiveLocalPort = cleanPort;

        if (enableAutoDns || useTunKillSwitch)
        {
            _dnsManager.ApplyCoreAntiCensorshipDns(config);
            onProgress?.Invoke("در حال بررسی DNS دامنهٔ سرور...");
            var source = await EndpointDns.ResolveAsync(node, !useTunKillSwitch && config.TunModeItem.EnableIPv6Address, ct);
            if (source != null) AppendLog($"DNS دامنهٔ سرور: {source}");
            ct.ThrowIfCancellationRequested();
            if (!useTunKillSwitch && Utils.IsAdministrator() && gaming?.GamesOnly != true)
            {
                onProgress?.Invoke("تنظیم خودکار DNS سیستم (خارجی + شکن/الکترو/زیرساخت)...");
                if (!await _dnsManager.ApplyWindowsNicDnsAsync(ct))
                {
                    AppendLog("اعمال DNS کارت شبکه انجام نشد.");
                    if (!await _dnsManager.RestoreNetworkIfDirtyAsync())
                        return new(false, false, false, -1, cleanPort, RecoveryWarning);
                }
            }
        }

        config.IndexId = node.IndexId;

        if (gaming != null)
            return await ConnectGamingAsync(config, node, cleanPort, gaming, onProgress, ct);

        // Branch A: Smart TUN Mode
        if (wantTunMode)
        {
            var canTryTun = Utils.IsAdministrator() && HasWintunDriver();
            if (canTryTun)
            {
                var candidates = enableAutoTunFallback
                    ? BuildProfilesRespectingCurrentConfig(config)
                    : [BuildSingleProfileFromConfig(config)];

                if (useTunKillSwitch)
                {
                    if (node.ConfigType is EConfigType.Custom or EConfigType.Outbound or EConfigType.PolicyGroup or EConfigType.ProxyChain
                        || !System.Net.IPAddress.TryParse(node.Address, out var address)
                        || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || node.Port is < 1 or > 65535)
                        return new(false, false, false, -1, cleanPort, "Kill Switch برای این اتصال به یک سرور IPv4 نیاز دارد.");

                    config.TunModeItem.RouteExcludeAddress = [];
                    config.Inbound.First().AllowLANConn = false;
                    _killSwitch = new TunKillSwitch(address, node.Port);
                }

                foreach (var profile in candidates)
                {
                    _killSwitch?.SetTunnel(null);
                    ct.ThrowIfCancellationRequested();
                    onProgress?.Invoke($"راه‌اندازی TUN: \u2066{profile.DisplayName}\u2069…");
                    AppendLog($"[TunAutoPilot] Testing TUN profile: {profile.Id} (LegacyProtect={profile.EnableLegacyProtect}, Stack={profile.Stack}, MTU={profile.Mtu})");

                    TunAutoPilot.ApplyProfileToConfig(config, useTunKillSwitch ? profile with { AutoRoute = true, StrictRoute = true } : profile);
                    config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedClear;
                    if (!useTunKillSwitch) await ConfigTextHandler.SaveConfig();

                    var started = await StartCoreInternalAsync(config, node, enableSysProxy: false);
                    if (!started.Ok)
                    {
                        AppendLog($"[TunAutoPilot] {profile.Id} failed to build/start: {started.Error}");
                        continue;
                    }

                    // Wait up to 3.5s for Wintun virtual adapter to appear & come UP
                    var tunUp = await WaitForTunInterfaceAndProcessesAsync(expectSingboxPre: profile.EnableLegacyProtect, timeoutMs: 3500, ct);
                    if (!tunUp.Ok)
                    {
                        AppendLog($"[TunAutoPilot] {profile.Id} virtual adapter/process failed: {tunUp.Reason}");
                        await CoreManager.Instance.CoreStop();
                        continue;
                    }

                    if (_killSwitch != null)
                    {
                        var adapter = NexusTunTelemetryService.FindActiveTunInterface();
                        if (adapter is null)
                        {
                            await CoreManager.Instance.CoreStop();
                            continue;
                        }
                        _killSwitch.SetTunnel(adapter);
                        _protectedTunHasPreCore = CoreManager.Instance.IsPreProcessRunning;
                    }

                    // Flush stale Windows DNS cache (prevents poisoned 10.10.34.35 IPs from lingering)
                    FlushWindowsDnsCacheQuietly();

                    var tunPing = await MeasureConnectionAsync(cleanPort, ct);
                    if (tunPing > 0 && (profile.AutoRoute || useTunKillSwitch))
                    {
                        // The local proxy probe alone cannot confirm that Windows traffic traverses TUN.
                        tunPing = await MeasureConnectionAsync(null, ct);
                        if (tunPing <= 0)
                            AppendLog($"[TunAutoPilot] {profile.Id} system traffic check failed.");
                    }

                    if (tunPing > 0)
                    {
                        _tunAutoPilot.SaveWorkingProfile(profile.Id);
                        IsConnected = true;
                        IsTunActive = true;
                        ActiveProfileId = node.IndexId;
                        AppendLog($"[TunAutoPilot] TUN connected & verified! ({profile.Id}, {tunPing}ms)");
                        return new ConnectionAttemptResult(true, true, false, tunPing, cleanPort, $"متصل و ایمن — \u2066TUN • {profile.Stack.ToUpperInvariant()}\u2069");
                    }

                    AppendLog($"[TunAutoPilot] {profile.Id} tunnel health check failed. Trying next fallback...");
                    await CoreManager.Instance.CoreStop();
                    await Task.Delay(250, ct);
                }
            }
            else
            {
                AppendLog($"[TunAutoPilot] Cannot start TUN: IsAdministrator={Utils.IsAdministrator()}, HasWintun={HasWintunDriver()}");
            }

            // Stage 4: Graceful Fallback to System Proxy
            if (enableAutoTunFallback && !useTunKillSwitch)
            {
                onProgress?.Invoke("TUN فعال نشد — در حال سوییچ خودکار به حالت Proxy...");
                var proxyFallback = await ConnectProxyModeAsync(config, node, cleanPort, ct);
                if (proxyFallback.Success)
                {
                    return proxyFallback with
                    {
                        FellBackToProxy = true,
                        WarningBanner = TunBlockedFallbackWarning
                    };
                }

                return new ConnectionAttemptResult(
                    false, false, true, -1, cleanPort,
                    "اتصال به این سرور برقرار نشد (سرور در دسترس نیست یا پورت مسدود است).",
                    TunBlockedFallbackWarning);
            }

            return new ConnectionAttemptResult(
                false, false, false, -1, cleanPort,
                Utils.IsAdministrator()
                    ? "راه‌اندازی TUN با این سرور ناموفق بود. جزئیات در لاگ تنظیمات پیشرفته ثبت شد."
                    : "برای اتصال در حالت TUN، برنامه باید با دسترسی Administrator اجرا شود.");
        }

        // Branch B: Standard Proxy Mode
        onProgress?.Invoke($"در حال اتصال به {node.Remarks} (حالت Proxy)...");
        return await ConnectProxyModeAsync(config, node, cleanPort, ct);
    }

    private async Task<ConnectionAttemptResult> ConnectProxyModeAsync(Config config, ProfileItem node, int localPort, CancellationToken ct, bool retryPortConflict = true)
    {
        config.TunModeItem.EnableTun = false;
        config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedChange;
        await ConfigTextHandler.SaveConfig();

        var started = await StartCoreInternalAsync(config, node, enableSysProxy: true);
        if (!started.Ok)
        {
            return new ConnectionAttemptResult(false, false, false, -1, localPort, $"خطا در اجرای هسته: {started.Error}");
        }

        await Task.Delay(700, ct);
        if (!CoreManager.Instance.IsMainProcessRunning)
        {
            await CoreManager.Instance.CoreStop();
            if (retryPortConflict && IsPortBlockBusy(localPort))
            {
                ct.ThrowIfCancellationRequested();
                var next = SelectLocalPort(candidate => candidate == localPort || IsPortBlockBusy(candidate));
                AppManager.Instance.RuntimeLocalPort = next;
                ActiveLocalPort = next;
                AppendLog($"Proxy port {localPort} became unavailable. Retrying on {next}.");
                return await ConnectProxyModeAsync(config, node, next, ct, retryPortConflict: false);
            }
            return new ConnectionAttemptResult(false, false, false, -1, localPort, "پروسس هسته بلافاصله پس از اجرا بسته شد (تنظیمات کانفیگ یا پورت را بررسی کنید).");
        }

        var ping = await MeasureConnectionAsync(localPort, ct);
        if (ping <= 0)
        {
            await CoreManager.Instance.CoreStop();
            return new ConnectionAttemptResult(false, false, false, -1, localPort, "سرور انتخاب‌شده پاسخ نداد (Timeout). سرور دیگری انتخاب کنید.");
        }

        IsConnected = true;
        IsTunActive = false;
        ActiveProfileId = node.IndexId;
        return new ConnectionAttemptResult(true, false, false, ping, localPort, "متصل (حالت Proxy)");
    }

    private async Task<(bool Ok, string? Error)> StartCoreInternalAsync(Config config, ProfileItem node, bool enableSysProxy, string[]? paths = null)
    {
        try
        {
            AppManager.Instance.RefreshRuntimeStatsPorts();
            var allResult = await CoreConfigContextBuilder.BuildAll(config, node);
            if (!allResult.Success || allResult.MainResult.Context is null)
            {
                var err = string.Join(" | ", allResult.CombinedValidatorResult.Errors);
                return (false, string.IsNullOrWhiteSpace(err) ? "تنظیمات کانفیگ نامعتبر است." : err);
            }

            if (paths is { Length: > 0 })
            {
                var tun = allResult.PreSocksResult?.Context ?? allResult.MainResult.Context;
                if (!tun.IsTunEnabled || tun.RunCoreType != ECoreType.sing_box)
                    return (false, "تونل اختصاصی به sing-box نیاز دارد.");
                tun.GamingPaths = paths;
            }
            await CoreManager.Instance.LoadCore(allResult.MainResult.Context, allResult.PreSocksResult?.Context);
            WindowsProxyBackup.Save();
            if (!await SysProxyHandler.UpdateSysProxy(config, !enableSysProxy))
                return (false, "اعمال تنظیمات پروکسی ویندوز انجام نشد.");
            return (true, null);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTunConnectionService.StartCoreInternalAsync", ex);
            return (false, ex.Message);
        }
    }

    internal static int SelectLocalPort(Func<int, bool> isBusy)
    {
        const int preferred = NexusTunBootstrap.DefaultNexusTunLocalPort;
        for (var candidate = preferred; candidate <= preferred + 1000; candidate += 20)
        {
            if (!isBusy(candidate)) return candidate;
        }
        throw new IOException("پورت آزاد برای اجرای هسته یافت نشد.");
    }

    private static bool IsPortBlockBusy(int basePort)
    {
        try
        {
            var used = IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Concat(IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners())
                .Select(ep => ep.Port)
                .ToHashSet();

            for (var offset = 0; offset <= 6; offset++)
            {
                if (used.Contains(basePort + offset))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private async Task<(bool Ok, string Reason)> WaitForTunInterfaceAndProcessesAsync(bool expectSingboxPre, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();

            if (!IsOurCoreProcessAlive())
            {
                return (false, "پروسس اصلی هسته متوقف شد.");
            }

            if (expectSingboxPre && !IsOurSpecificBinProcessAlive("sing-box", Path.Combine(AppContext.BaseDirectory, "bin", "sing_box")))
            {
                // Note: if the node itself runs on sing-box single-process TUN, PreSocks isn't separate, which is fine as long as sing-box is alive
                if (!IsOurSpecificBinProcessAlive("xray", Path.Combine(AppContext.BaseDirectory, "bin", "xray")))
                {
                    return (false, "پروسس TUN متوقف شد.");
                }
            }

            var tunNic = NexusTunTelemetryService.FindActiveTunInterface();
            if (tunNic is not null)
            {
                var hasIpv4 = tunNic.GetIPProperties().UnicastAddresses
                    .Any(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (hasIpv4)
                {
                    return (true, $"TUN Interface UP: {tunNic.Name} ({tunNic.Description})");
                }
            }

            await Task.Delay(350, ct);
        }

        return (false, "کارت شبکه مجازی Wintun در ویندوز فعال نشد (Timeout).");
    }

    private bool IsOurCoreProcessAlive()
    {
        var ourBinRoot = Path.Combine(AppContext.BaseDirectory, "bin");
        return IsOurSpecificBinProcessAlive("xray", ourBinRoot) ||
               IsOurSpecificBinProcessAlive("sing-box", ourBinRoot);
    }

    private static bool IsOurSpecificBinProcessAlive(string processName, string expectedDirPrefix)
    {
        var normalizedPrefix = Path.GetFullPath(expectedDirPrefix).TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try
            {
                if (p.HasExited) continue;
                var fullPath = p.MainModule?.FileName;
                if (!string.IsNullOrEmpty(fullPath) &&
                    fullPath.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore processes belonging to other elevated contexts if inaccessible
            }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }

    private static async Task<int> MeasureConnectionAsync(int? localPort, CancellationToken ct)
    {
        var url = ConfigState.Instance.Current.SpeedTestItem.SpeedPingTestUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            url = "https://www.gstatic.com/generate_204";
        }

        using var http = NexusTunTelemetryService.CreateIpv4HttpClient(
            useLocalProxy: localPort.HasValue,
            explicitProxyPort: localPort,
            timeout: TimeSpan.FromSeconds(localPort.HasValue ? 4 : 7));
        try
        {
            var sw = Stopwatch.StartNew();
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            sw.Stop();
            if ((int)resp.StatusCode is >= 200 and < 400)
            {
                return Math.Max(1, (int)sw.ElapsedMilliseconds);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return -1;
    }

    private static void FlushWindowsDnsCacheQuietly()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "ipconfig.exe",
                Arguments = "/flushdns",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(1200);
        }
        catch { }
    }

    private IReadOnlyList<TunProfile> BuildProfilesRespectingCurrentConfig(Config config)
    {
        var list = new List<TunProfile>
        {
            BuildSingleProfileFromConfig(config)
        };
        foreach (var p in _tunAutoPilot.BuildOrderedCandidateList())
        {
            if (list.All(x => x.Stack != p.Stack || x.Mtu != p.Mtu || x.EnableLegacyProtect != p.EnableLegacyProtect))
            {
                list.Add(p);
            }
        }
        return list;
    }

    private static TunProfile BuildSingleProfileFromConfig(Config config)
    {
        var t = config.TunModeItem;
        var stack = string.IsNullOrWhiteSpace(t.Stack) ? "gvisor" : t.Stack;
        var mtu = t.Mtu > 0 ? t.Mtu : 1408;
        return new TunProfile(
            $"cfg_{stack}_{mtu}_{(t.EnableLegacyProtect ? "sbox" : "xray")}",
            $"{(t.EnableLegacyProtect ? "sing-box" : "Xray")} ({stack} • MTU {mtu})",
            t.EnableLegacyProtect,
            stack,
            mtu,
            t.StrictRoute,
            t.AutoRoute,
            t.EnableIPv6Address);
    }

    public async Task<bool> DisconnectAsync()
    {
        await _transition.WaitAsync();
        try { return await StopCoreAndRestoreAsync(); }
        finally { _transition.Release(); }
    }

    private async Task<bool> StopCoreAndRestoreAsync()
    {
        ActiveGamingProfile = null;
        var stopped = _bandwidth.Restore();
        try { await CoreManager.Instance.CoreStop(); }
        catch (Exception ex)
        {
            stopped = false;
            Logging.SaveLog("NexusTunConnectionService.CoreStop", ex);
        }
        IsConnected = IsTunActive = false;
        ActiveProfileId = null;
        AppManager.Instance.RuntimeLocalPort = null;
        AppManager.Instance.ClearRuntimeStatsPorts();
        ActiveLocalPort = NexusTunBootstrap.DefaultNexusTunLocalPort;
        var restored = await _dnsManager.RestoreNetworkIfDirtyAsync();
        if (_killSwitch != null)
        {
            var ks = _killSwitch;
            _killSwitch = null;
            _protectedTunHasPreCore = false;
            try
            {
                ks.Dispose();
                // DNS lookups attempted while the tunnel was down may have cached failures.
                FlushWindowsDnsCacheQuietly();
            }
            catch (Exception ex)
            {
                Logging.SaveLog("NexusTun.ReleaseTunKillSwitch", ex);
                restored = false;
            }
        }
        if (!restored || !stopped) AppendLog(RecoveryWarning);
        return stopped && restored;
    }

    public async Task<string> RecoverNetworkAsync() => await DisconnectAsync()
        ? "توقف هسته و بررسی بازیابی DNS و پروکسی انجام شد."
        : RecoveryWarning;

    public async Task<bool> SetAutoStartupAsync(bool enabled)
    {
        var config = ConfigState.Instance.Current;
        config.GuiItem.AutoRun = enabled;
        await ConfigTextHandler.SaveConfig();
        return await AutoStartupHandler.UpdateTask(config);
    }

    public static bool RelaunchAsAdministrator()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return false;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public string GetRecentLogsText()
    {
        lock (_logLock)
        {
            return string.Join(Environment.NewLine, _recentLogs);
        }
    }

    private void AppendLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var line = $"[{DateTime.Now:HH:mm:ss}] {message.Trim()}";
        lock (_logLock)
        {
            _recentLogs.Enqueue(line);
            while (_recentLogs.Count > 160) _recentLogs.Dequeue();
        }
        OnCoreLog?.Invoke(line);
    }

    private static bool HasWintunDriver()
    {
        return File.Exists(Utils.GetBinPath("wintun.dll", ECoreType.sing_box.ToString()))
            || File.Exists(Utils.GetBinPath("wintun.dll", ECoreType.Xray.ToString()))
            || File.Exists(Path.Combine(AppContext.BaseDirectory, "wintun.dll"));
    }
}
