using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;

namespace NexusTun.Core.Tests;

public class TunKillSwitchTests
{
    [Test]
    public async Task PreferencesDefaultOffAndRoundTrip()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """{"AutoDns":false,"AutoTunFallback":true}""");
            var previous = ConnectionOptions.Read(path);
            await Assert.That(previous.TunKillSwitch).IsFalse();
            (previous with { TunKillSwitch = true }).Write(path);
            var saved = ConnectionOptions.Read(path);
            await Assert.That(saved.TunKillSwitch).IsTrue();
            await Assert.That(saved.AutoDns).IsFalse();
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task InvalidEndpointIsRejectedBeforeInstallingFilters()
    {
        var rejected = false;
        try { using var guard = new TunKillSwitch(IPAddress.IPv6Loopback, 443); }
        catch (ArgumentException) { rejected = true; }
        await Assert.That(rejected).IsTrue();
    }

    [Test]
    public async Task NativeFilterLayoutMatchesWindowsX64()
    {
        if (IntPtr.Size != 8) return;
        var filter = typeof(TunKillSwitch).GetNestedType("Filter", BindingFlags.NonPublic)!;
        var condition = typeof(TunKillSwitch).GetNestedType("Condition", BindingFlags.NonPublic)!;
        await Assert.That(Marshal.SizeOf(filter)).IsEqualTo(200);
        await Assert.That(Marshal.OffsetOf(filter, "Context").ToInt32()).IsEqualTo(152);
        await Assert.That(Marshal.SizeOf(condition)).IsEqualTo(40);
    }
}
