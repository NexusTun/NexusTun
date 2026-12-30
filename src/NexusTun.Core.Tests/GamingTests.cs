using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Entities;

namespace NexusTun.Core.Tests;

public class GamingTests
{
    [Test]
    public async Task QualitySeparatesFailuresAndSpikes()
    {
        GamingQuality q = new();
        foreach (var ms in new[] { 40, 42, -1, 41, 101 }) q.Add(ms);
        await Assert.That(q.Spikes).IsEqualTo(1);
        await Assert.That(q.Jitter).IsEqualTo(31d);
        await Assert.That(q.SuccessRate).IsEqualTo(80);
        for (int i = 0; i < 30; i++) q.Add(40);
        await Assert.That(q.Count).IsEqualTo(30);
        await Assert.That(q.Cost).IsEqualTo(40d);
    }

    [Test]
    public async Task PathsAndOptionsRoundTrip()
    {
        var path = Path.GetTempFileName();
        try
        {
            var game = new GamingOptions(GamesOnly: true, Games: [Environment.ProcessPath!], LimitWindows: true);
            new ConnectionOptions(Gaming: game).Write(path);
            var saved = ConnectionOptions.Read(path).Gaming!;
            saved.Validate();
            await Assert.That(saved.Paths.Single()).IsEqualTo(Environment.ProcessPath!);
            await Assert.That(saved.LimitWindows).IsTrue();
            await Assert.That((saved with { GamesOnly = false }).Paths.Length).IsEqualTo(0);
            var rejected = false;
            try { (saved with { Games = [] }).Validate(); } catch (InvalidOperationException) { rejected = true; }
            await Assert.That(rejected).IsTrue();
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task PolicyRecoveryAfterRestartAndExternalChange()
    {
        var root = Registry.CurrentUser;
        var prefix = @"Software\NexusTunTests\" + Guid.NewGuid().ToString("N");
        string policies = prefix + @"\Policies\Microsoft\Windows\";
        try
        {
            var limits = new GamingBandwidth(root, prefix);
            await Assert.That(limits.Apply()).IsTrue();
            using (var doKey = root.OpenSubKey(policies + "DeliveryOptimization")!)
            {
                await Assert.That((int)doKey.GetValue("DOMaxBackgroundDownloadBandwidth")!).IsEqualTo(1);
                await Assert.That((int)doKey.GetValue("DOMaxForegroundDownloadBandwidth")!).IsEqualTo(8);
                await Assert.That((int)doKey.GetValue("DODownloadMode")!).IsEqualTo(99);
            }
            using (var bits = root.OpenSubKey(policies + "BITS", true)!)
            {
                await Assert.That((int)bits.GetValue("MaxTransferRateOnSchedule")!).IsEqualTo(1);
                bits.SetValue("MaxTransferRateOnSchedule", 1024);
            }
            var restart = new GamingBandwidth(root, prefix);
            await Assert.That(restart.Restore()).IsTrue();
            await Assert.That(restart.Restore()).IsTrue();
            using var after = root.OpenSubKey(policies + "BITS")!;
            await Assert.That(after.ValueCount).IsEqualTo(1);
            await Assert.That((int)after.GetValue("MaxTransferRateOnSchedule")!).IsEqualTo(1024);
            await Assert.That(root.OpenSubKey(policies + "DeliveryOptimization") == null).IsTrue();
            await Assert.That(limits.Apply()).IsFalse();
            await Assert.That(after.ValueCount).IsEqualTo(1);
            await Assert.That(limits.Restore()).IsTrue();
        }
        finally { root.DeleteSubKeyTree(prefix, false); }
    }

    [Test]
    public async Task RestoreRecoversWhenSavedPidWasReusedByAnotherProcess()
    {
        var root = Registry.CurrentUser;
        var prefix = @"Software\NexusTunTests\" + Guid.NewGuid().ToString("N");
        try
        {
            var limits = new GamingBandwidth(root, prefix);
            await Assert.That(limits.Apply()).IsTrue();
            using (var log = root.OpenSubKey(prefix + @"\NexusTun\GamingRollback", true)!)
            {
                var otherPid = Process.GetProcesses()
                    .FirstOrDefault(p => p.Id != Environment.ProcessId && p.Id > 4)?.Id ?? 4;
                log.SetValue("Owner", otherPid);
                log.SetValue("OwnerStart", 1L, RegistryValueKind.QWord);
            }
            await Assert.That(limits.Restore()).IsTrue();
            await Assert.That(root.OpenSubKey(prefix + @"\NexusTun\GamingRollback") == null).IsTrue();
        }
        finally { root.DeleteSubKeyTree(prefix, false); }
    }

    [Test]
    public async Task SingboxValidatesGamingBackgroundShieldAndPreservesGameLaunchers()
    {
        var spec = GamingBandwidth.BuildCoreSpec();
        await Assert.That(spec.ProcessNames).Contains("MoUsoCoreWorker.exe");
        await Assert.That(spec.ProcessNames).Contains("OneDrive.exe");
        await Assert.That(spec.ProcessNames).Contains("MicrosoftEdgeUpdate.exe");
        await Assert.That(spec.ProcessNames.Any(p => p.Contains("steam", StringComparison.OrdinalIgnoreCase) ||
                                                     p.Contains("epic", StringComparison.OrdinalIgnoreCase) ||
                                                     p.Contains("discord", StringComparison.OrdinalIgnoreCase))).IsFalse();
        await Assert.That(spec.DomainSuffixes.Any(d => d.Contains("xboxlive", StringComparison.OrdinalIgnoreCase) ||
                                                       d.Equals("live.com", StringComparison.OrdinalIgnoreCase))).IsFalse();

        ServiceLib.Handler.Data.ConfigTextHandler.Init();
        var cfg = JsonUtils.DeepCopy(ServiceLib.Handler.Data.ConfigState.Instance.Current)!;
        TunAutoPilot.ApplyProfileToConfig(cfg, new("test", "test", true, "mixed", 1408, true, true, false));
        new SmartDnsManager().ApplyCoreAntiCensorshipDns(cfg);

        var rawSs = "ss://" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("aes-128-gcm:password123")) + "@198.51.100.10:8388#GamingShieldTest";
        var node = ServiceLib.Handler.Fmt.FmtHandler.ResolveConfig(rawSs, out _)!;
        node.CoreType = ECoreType.sing_box;

        var ctx = new CoreConfigContext
        {
            Node = node,
            RunCoreType = ECoreType.sing_box,
            AppConfig = cfg,
            IsTunEnabled = true,
            SimpleDnsItem = cfg.SimpleDNSItem,
            AllProxiesMap = [],
            ProtectDomainList = [],
            ProtectCoreTypeList = [],
            IsWindows = true,
            BackgroundBlock = spec,
            RoutingItem = new RoutingItem { Remarks = "Test", RuleSet = "[]" }
        };

        var tmpJson = Path.Combine(Path.GetTempPath(), $"nexustun_gameshield_{Guid.NewGuid():N}.json");
        try
        {
            var gen = await CoreConfigHandler.GenerateClientConfig(ctx, tmpJson);
            await Assert.That(gen.Success).IsTrue();

            var rawJson = await File.ReadAllTextAsync(tmpJson);
            using var doc = JsonDocument.Parse(rawJson);
            var rules = doc.RootElement.GetProperty("route").GetProperty("rules").EnumerateArray().ToArray();

            var rejectProc = rules.FirstOrDefault(r =>
                r.TryGetProperty("action", out var a) && a.GetString() == "reject" &&
                r.TryGetProperty("process_name", out _));
            var rejectDom = rules.FirstOrDefault(r =>
                r.TryGetProperty("action", out var a) && a.GetString() == "reject" &&
                r.TryGetProperty("domain_suffix", out _));

            await Assert.That(rejectProc.ValueKind).IsEqualTo(JsonValueKind.Object);
            await Assert.That(rejectDom.ValueKind).IsEqualTo(JsonValueKind.Object);

            var sboxCandidate = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "NexusTun.Desktop", "bin_assets", "sing_box", "sing-box.exe"));
            if (File.Exists(sboxCandidate))
            {
                using var p = Process.Start(new ProcessStartInfo(sboxCandidate, $"check -c \"{tmpJson}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                })!;
                var err = await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                await Assert.That(p.ExitCode).IsEqualTo(0);
            }
        }
        finally
        {
            if (File.Exists(tmpJson)) File.Delete(tmpJson);
        }
    }
}
