using System.Runtime.InteropServices;
using Microsoft.Win32;
using ServiceLib.Common;
using ServiceLib.Models.CoreConfigs;

namespace NexusTun.Core;

// Three-layer zero-bandwidth background hog shield for Gaming Mode:
// 1. Sing-box TUN route + DNS reject rules (0 bytes/sec inside TUN for processes & update CDNs).
// 2. Dynamic kernel WFP ALE outbound app block (0 bytes/sec outside TUN, e.g. Split Tunnel Include, auto-removed by Windows kernel on exit/crash).
// 3. Write-ahead journaled DeliveryOptimization (no P2P, 1 KB/s bg / 8 KB/s fg) + BITS (1 Kbps) policies for shared svchost transfers.
internal sealed class GamingBandwidth(RegistryKey hive, string prefix, bool enableKernelShield = false)
{
    internal static readonly string[] BlockedProcessNames =
    [
        // Windows Update & Servicing hogs
        "MoUsoCoreWorker.exe",
        "UsoClient.exe",
        "wuauclt.exe",
        "TiWorker.exe",
        "TrustedInstaller.exe",
        "SIHClient.exe",
        "uhssvc.exe",
        "WaasMedicAgent.exe",
        "MusNotification.exe",
        "omadmclient.exe",

        // Windows Store & silent app updaters
        "WinStore.App.exe",
        "AppInstaller.exe",

        // Windows Telemetry & Crash dump uploaders
        "CompatTelRunner.exe",
        "DiagTrackRunner.exe",
        "DeviceCensus.exe",
        "WerFault.exe",
        "wermgr.exe",

        // Silent browser auto-updaters (Chrome, Edge, Brave, Opera, Firefox)
        "MicrosoftEdgeUpdate.exe",
        "GoogleUpdate.exe",
        "GoogleCrashHandler.exe",
        "GoogleCrashHandler64.exe",
        "BraveUpdate.exe",
        "BraveCrashHandler.exe",
        "BraveCrashHandler64.exe",
        "opera_autoupdate.exe",
        "default-browser-agent.exe",

        // Office, Adobe & Cloud sync background hogs (never game launchers)
        "OfficeClickToRun.exe",
        "OfficeC2RClient.exe",
        "AdobeARM.exe",
        "AdobeUpdateService.exe",
        "CCXProcess.exe",
        "OneDrive.exe",
        "OneDriveStandaloneUpdater.exe",
        "FileCoAuth.exe",
        "DropboxUpdate.exe"
    ];

    internal static readonly string[] BlockedDomainSuffixes =
    [
        // Windows Update & Delivery Optimization CDNs (Xbox Live / Microsoft Auth untouched)
        "windowsupdate.com",
        "update.microsoft.com",
        "windowsupdate.microsoft.com",
        "dl.delivery.mp.microsoft.com",
        "delivery.mp.microsoft.com",
        "tlu.dl.delivery.mp.microsoft.com",
        "emdl.ws.microsoft.com",
        "ntservicepack.microsoft.com",
        "statsfe2.update.microsoft.com",
        "fe2cr.update.microsoft.com",
        "tsfe.trafficshaping.dsp.mp.microsoft.com",

        // Windows Telemetry & Error Reporting
        "vortex.data.microsoft.com",
        "v10.events.data.microsoft.com",
        "v20.events.data.microsoft.com",
        "settings-win.data.microsoft.com",
        "watson.telemetry.microsoft.com",
        "telemetry.microsoft.com",
        "oca.microsoft.com",
        "wer.microsoft.com",

        // Silent browser background updater endpoints
        "update.googleapis.com",
        "msedge.api.cdp.microsoft.com"
    ];

    internal static BackgroundBlockSpec BuildCoreSpec() =>
        new(BlockedProcessNames, BlockedDomainSuffixes);

    private static readonly Dictionary<string, Dictionary<string, int>> Limits = new()
    {
        ["DeliveryOptimization"] = new()
        {
            ["DOMaxBackgroundDownloadBandwidth"] = 1, // 1 KB/s (0 = unlimited in DO policy)
            ["DOMaxForegroundDownloadBandwidth"] = 8, // 8 KB/s cap on Store/DO foreground
            ["DODownloadMode"] = 99                   // Simple mode: completely disables P2P peering/upload
        },
        ["BITS"] = new()
        {
            ["MaxTransferRateOnSchedule"] = 1,        // 1 Kbps (128 bytes/s)
            ["MaxTransferRateOffSchedule"] = 1,       // 1 Kbps (128 bytes/s)
            ["MaxBandwidthValidFrom"] = 0,
            ["MaxBandwidthValidTo"] = 23,
            ["UseSystemMaximum"] = 0,
            ["EnableBITSMaxBandwidth"] = 1
        }
    };

    private GamingWfpAppBlock? _wfpShield;
    private string Journal => prefix + @"\NexusTun\GamingRollback";
    private string Policy(string name) => prefix + @"\Policies\Microsoft\Windows\" + name;

    public bool Apply()
    {
        try
        {
            if (!Restore()) return false;

            if (enableKernelShield)
            {
                try { _wfpShield = GamingWfpAppBlock.TryCreate(); }
                catch (Exception ex) { Logging.SaveLog("Gaming.WfpShield", ex); }
            }

            using var log = hive.CreateSubKey(Journal);
            log.SetValue("Owner", Environment.ProcessId);
            log.SetValue("OwnerStart", System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks, RegistryValueKind.QWord);
            foreach (var (group, values) in Limits)
            {
                using var previous = hive.OpenSubKey(Policy(group));
                using var limits = previous?.OpenSubKey("Throttling");
                if (values.Keys.Any(key => previous?.GetValue(key) != null) || limits?.GetValue("EnableBandwidthLimits") != null)
                    continue;
                log.SetValue(group, previous == null ? 1 : 0);
                log.Flush();
                using var target = hive.CreateSubKey(Policy(group));
                foreach (var (name, value) in values) target.SetValue(name, value, RegistryValueKind.DWord);
            }
            return Limits.Keys.All(group => log.GetValue(group) != null);
        }
        catch (Exception ex) { Logging.SaveLog("Gaming.Limit", ex); Restore(); return false; }
    }

    public bool Restore()
    {
        var wfp = _wfpShield;
        _wfpShield = null;
        try { wfp?.Dispose(); }
        catch (Exception ex) { Logging.SaveLog("Gaming.WfpRelease", ex); }

        try
        {
            using (var log = hive.OpenSubKey(Journal))
            {
                if (log == null) return true;
                if (log.GetValue("Owner") is int owner && owner != Environment.ProcessId)
                {
                    var expectedStart = log.GetValue("OwnerStart") as long?;
                    try
                    {
                        using var other = System.Diagnostics.Process.GetProcessById(owner);
                        if (!other.HasExited && (expectedStart is null || other.StartTime.ToUniversalTime().Ticks == expectedStart.Value))
                            return false;
                    }
                    catch (ArgumentException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
                foreach (var (group, values) in Limits)
                {
                    if (log.GetValue(group) is not int created) continue;
                    using var target = hive.OpenSubKey(Policy(group), true);
                    if (target == null) continue;
                    foreach (var (name, value) in values.Reverse())
                        if (target.GetValue(name) is int current && current == value)
                            target.DeleteValue(name, false);
                    if (created == 1 && target.ValueCount == 0 && target.SubKeyCount == 0)
                        hive.DeleteSubKey(Policy(group), false);
                }
            }
            hive.DeleteSubKey(Journal, false);
            return true;
        }
        catch (Exception ex) { Logging.SaveLog("Gaming.Restore", ex); return false; }
    }

    internal static IEnumerable<string> DiscoverInstalledHogPaths()
    {
        var sys = Environment.SystemDirectory;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var candidates = new[]
        {
            Path.Combine(sys, "MoUsoCoreWorker.exe"),
            Path.Combine(sys, "UsoClient.exe"),
            Path.Combine(sys, "wuauclt.exe"),
            Path.Combine(sys, "SIHClient.exe"),
            Path.Combine(sys, "CompatTelRunner.exe"),
            Path.Combine(sys, "DeviceCensus.exe"),
            Path.Combine(sys, "WerFault.exe"),
            Path.Combine(sys, "wermgr.exe"),
            Path.Combine(sys, "WaasMedicAgent.exe"),
            Path.Combine(sys, "MusNotification.exe"),
            Path.Combine(win, "servicing", "TrustedInstaller.exe"),
            Path.Combine(pf, "Microsoft Update Health Tools", "uhssvc.exe"),
            Path.Combine(pf, "Common Files", "microsoft shared", "ClickToRun", "OfficeClickToRun.exe"),
            Path.Combine(pf, "Common Files", "microsoft shared", "ClickToRun", "OfficeC2RClient.exe"),
            Path.Combine(pf86, "Microsoft", "EdgeUpdate", "MicrosoftEdgeUpdate.exe"),
            Path.Combine(pf86, "Google", "Update", "GoogleUpdate.exe"),
            Path.Combine(pf, "Google", "Update", "GoogleUpdate.exe"),
            Path.Combine(pf86, "BraveSoftware", "Update", "BraveUpdate.exe"),
            Path.Combine(pf, "Microsoft OneDrive", "OneDrive.exe"),
            Path.Combine(pf, "Microsoft OneDrive", "OneDriveStandaloneUpdater.exe"),
            Path.Combine(local, "Microsoft", "OneDrive", "OneDrive.exe"),
            Path.Combine(local, "Microsoft", "OneDrive", "OneDriveStandaloneUpdater.exe"),
            Path.Combine(local, "Google", "Update", "GoogleUpdate.exe"),
            Path.Combine(pf86, "Common Files", "Adobe", "ARM", "1.0", "AdobeARM.exe")
        };

        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }
}

// Dynamic WFP session (FWPM_SESSION_FLAG_DYNAMIC): blocks background updater executables
// even outside TUN (e.g. Split Tunnel Include mode) and vanishes automatically if process exits.
internal sealed unsafe class GamingWfpAppBlock : IDisposable
{
    private static readonly Guid Connect4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid Connect6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    private static readonly Guid App = new("d78e1e87-8644-4ea5-9437-d809ecefc971");

    private readonly Guid _sublayer = Guid.NewGuid();
    private nint _engine;

    private GamingWfpAppBlock(nint engine) => _engine = engine;

    public static GamingWfpAppBlock? TryCreate()
    {
        var paths = GamingBandwidth.DiscoverInstalledHogPaths().ToArray();
        if (paths.Length == 0) return null;

        var session = new Session { Flags = 1, Timeout = 3000 }; // FWPM_SESSION_FLAG_DYNAMIC = 1
        if (FwpmEngineOpen0(null, 10, 0, ref session, out var engine) != 0 || engine == 0)
            return null;

        var instance = new GamingWfpAppBlock(engine);
        if (FwpmTransactionBegin0(engine, 0) != 0)
        {
            instance.Dispose();
            return null;
        }

        try
        {
            var layer = new Sublayer
            {
                Key = instance._sublayer,
                Display = new() { Name = "NexusTun Gaming Background Shield" },
                Weight = 0x4000
            };
            if (FwpmSubLayerAdd0(engine, ref layer, 0) != 0)
            {
                _ = FwpmTransactionAbort0(engine);
                instance.Dispose();
                return null;
            }

            var added = 0;
            foreach (var path in paths)
            {
                if (FwpmGetAppIdFromFileName0(path, out var appId) != 0 || appId == 0) continue;
                try
                {
                    var cond = new Condition(App, 0, new(12, appId));
                    if (AddBlockFilter(engine, instance._sublayer, Connect4, cond)) added++;
                    _ = AddBlockFilter(engine, instance._sublayer, Connect6, cond);
                }
                finally
                {
                    FwpmFreeMemory0(ref appId);
                }
            }

            if (added == 0 || FwpmTransactionCommit0(engine) != 0)
            {
                _ = FwpmTransactionAbort0(engine);
                instance.Dispose();
                return null;
            }

            return instance;
        }
        catch
        {
            _ = FwpmTransactionAbort0(engine);
            instance.Dispose();
            return null;
        }
    }

    private static bool AddBlockFilter(nint engine, Guid sublayer, Guid layer, Condition condition)
    {
        var filter = new Filter
        {
            Display = new() { Name = "NexusTun Gaming Hog Block" },
            Layer = layer,
            Sublayer = sublayer,
            Weight = new(1, 10),
            ConditionCount = 1,
            Conditions = (nint)(&condition),
            Action = new() { Type = 0x1001u } // FWP_ACTION_BLOCK
        };
        return FwpmFilterAdd0(engine, ref filter, 0, out _) == 0;
    }

    public void Dispose()
    {
        if (_engine == 0) return;
        var engine = _engine;
        _engine = 0;
        _ = FwpmEngineClose0(engine);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Display
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Description;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Session
    {
        public Guid Key;
        public Display Display;
        public uint Flags, Timeout, Pid;
        public nint Sid, UserName;
        public int KernelMode;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public uint Size; public nint Data; }

    [StructLayout(LayoutKind.Sequential)] private struct Sublayer
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public nint Provider;
        public Blob Data;
        public ushort Weight;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Value(uint type, nint data)
    {
        public readonly uint Type = type;
        public readonly nint Data = data;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Condition(Guid key, uint match, Value value)
    {
        public readonly Guid Key = key;
        public readonly uint Match = match;
        public readonly Value Value = value;
    }

    [StructLayout(LayoutKind.Sequential)] private struct FilterAction { public uint Type; public Guid Key; }

    [StructLayout(LayoutKind.Explicit)] private struct Context
    {
        [FieldOffset(0)] public ulong Raw;
        [FieldOffset(0)] public Guid Key;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Filter
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public nint Provider;
        public Blob Data;
        public Guid Layer, Sublayer;
        public Value Weight;
        public uint ConditionCount;
        public nint Conditions;
        public FilterAction Action;
        public Context Context;
        public nint Reserved;
        public ulong Id;
        public Value EffectiveWeight;
    }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmEngineOpen0(string? server, uint authService, nint identity, ref Session session, out nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerAdd0(nint engine, ref Sublayer layer, nint security);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterAdd0(nint engine, ref Filter filter, nint security, out ulong id);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionBegin0(nint engine, uint flags);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionCommit0(nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionAbort0(nint engine);
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmGetAppIdFromFileName0(string path, out nint appId);
    [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref nint memory);
}
