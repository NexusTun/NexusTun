using Microsoft.Win32;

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
            using (var bits = root.OpenSubKey(policies + "BITS", true)!)
            {
                await Assert.That((int)bits.GetValue("MaxTransferRateOnSchedule")!).IsEqualTo(512);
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
                // Simulate a live non-owner PID with an outdated start timestamp (PID reuse after crash/reboot)
                var otherPid = System.Diagnostics.Process.GetProcesses()
                    .FirstOrDefault(p => p.Id != Environment.ProcessId && p.Id > 4)?.Id ?? 4;
                log.SetValue("Owner", otherPid);
                log.SetValue("OwnerStart", 1L, RegistryValueKind.QWord);
            }
            await Assert.That(limits.Restore()).IsTrue();
            await Assert.That(root.OpenSubKey(prefix + @"\NexusTun\GamingRollback") == null).IsTrue();
        }
        finally { root.DeleteSubKeyTree(prefix, false); }
    }
}
