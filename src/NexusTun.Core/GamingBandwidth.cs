using Microsoft.Win32;
using ServiceLib.Common;

namespace NexusTun.Core;

// A write-ahead journal under the same protected hive as the machine policy.
// Never replace an administrator's policy or undo a subsequent policy change.
internal sealed class GamingBandwidth(RegistryKey hive, string prefix)
{
    private static readonly Dictionary<string, Dictionary<string, int>> Limits = new()
    {
        ["DeliveryOptimization"] = new() { ["DOMaxBackgroundDownloadBandwidth"] = 64, ["DODownloadMode"] = 0 },
        ["BITS"] = new()
        {
            ["MaxTransferRateOnSchedule"] = 512, ["MaxTransferRateOffSchedule"] = 512,
            ["MaxBandwidthValidFrom"] = 0, ["MaxBandwidthValidTo"] = 23,
            ["UseSystemMaximum"] = 0, ["EnableBITSMaxBandwidth"] = 1
        }
    };
    private string Journal => prefix + @"\NexusTun\GamingRollback";
    private string Policy(string name) => prefix + @"\Policies\Microsoft\Windows\" + name;

    public bool Apply()
    {
        try
        {
            if (!Restore()) return false;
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
}
