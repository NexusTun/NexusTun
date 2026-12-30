using ServiceLib.Common;
using SkiaSharp;

namespace NexusTun.Core.Tests;

public sealed class ServerActivityTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);

    private sealed class Sandbox : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nexus-activity-");
        public string FilePath => Path.Combine(_root.FullName, "activity.json");
        public void Dispose() => _root.Delete(true);
    }

    private static ServerKey Key(string id, string sub = "sub-a") => ServerKey.From(
        new(id, sub, "group", sub == "", "private-name", "node", "DE", "country", false, "example.test", 443, "VLESS", "ws"));

    [Test]
    public async Task LegacyHistoryIsIgnoredAndNextSaveKeepsPinsOnly()
    {
        using var box = new Sandbox();
        var key = Key("first");
        new ServerActivity(box.FilePath).TogglePin(key);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(box.FilePath))!;
        legacy["Visits"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"At":"2026-01-01T00:00:00Z"}]""");
        File.WriteAllText(box.FilePath, legacy.ToJsonString());
        var loaded = new ServerActivity(box.FilePath);
        await Assert.That(loaded.Pinned(key)).IsTrue();
        loaded.TogglePin(Key("second"));
        await Assert.That(File.ReadAllText(box.FilePath).Contains("Visits")).IsFalse();
        await Assert.That(new ServerActivity(box.FilePath).Pinned(key)).IsTrue();
    }

    [Test]
    public async Task RefreshOnlyRemapsUnambiguousServersInSameSubscription()
    {
        using var box = new Sandbox();
        var state = new ServerActivity(box.FilePath);
        var old = Key("old");
        state.TogglePin(old);
        state.Reconcile([Key("new"), Key("other"), Key("old", "sub-b")]);
        await Assert.That(state.Pinned(Key("new"))).IsFalse();
        await Assert.That(state.Pinned(Key("old", "sub-b"))).IsFalse();
        state.Reconcile([Key("new"), Key("other", "sub-b")]);
        await Assert.That(state.Pinned(Key("new"))).IsTrue();
        var json = File.ReadAllText(box.FilePath);
        foreach (var secret in new[] { "private-name", "example.test", "sub-a" })
            await Assert.That(json.Contains(secret)).IsFalse();
    }

    [Test]
    public async Task CorruptActivityFileIsNotOverwritten()
    {
        using var box = new Sandbox();
        File.WriteAllText(box.FilePath, "broken");
        var state = new ServerActivity(box.FilePath);
        state.TogglePin(Key("a"));
        await Assert.That(state.Saved).IsFalse();
        await Assert.That(File.ReadAllText(box.FilePath)).IsEqualTo("broken");
    }

    [Test]
    public async Task ThresholdsEscalateOnceAndResetAfterRenewal()
    {
        using var box = new Sandbox();
        var history = new ServerActivity(box.FilePath);
        var quota = new SubscriptionQuotaInfo(1, 88, 100, Now.AddDays(4).ToUnixTimeSeconds(), null, Now.UtcDateTime);
        await Assert.That(history.ShouldNotify("sub", quota, Now)).IsFalse();
        var low = quota with { DownloadBytes = 89 };
        await Assert.That(history.ShouldNotify("sub", low, Now)).IsTrue();
        history = new ServerActivity(box.FilePath);
        await Assert.That(history.ShouldNotify("sub", low, Now)).IsFalse();
        await Assert.That(history.ShouldNotify("other", low, Now)).IsTrue();
        await Assert.That(history.ShouldNotify("sub", low, Now.AddDays(1))).IsTrue();
        await Assert.That(history.ShouldNotify("sub", low, Now.AddDays(2))).IsFalse();
        await Assert.That(history.ShouldNotify("sub", low, Now.AddDays(3))).IsTrue();
        await Assert.That(history.ShouldNotify("sub", low, Now.AddDays(4))).IsTrue();
        await Assert.That(history.ShouldNotify("sub", low with { DownloadBytes = 99 }, Now.AddDays(4))).IsTrue();
        await Assert.That(history.ShouldNotify("sub", quota, Now)).IsFalse();
        await Assert.That(history.ShouldNotify("sub", low, Now)).IsTrue();
    }

    [Test]
    public async Task UnknownQuotaAndMillisecondExpiryAreHandledIndependently()
    {
        var quota = new SubscriptionQuotaInfo(0, 100, 0, null, null, Now.UtcDateTime);
        await Assert.That(QuotaWarning.Evaluate(quota, Now).Active).IsFalse();
        await Assert.That(QuotaWarning.Evaluate(null, Now).Active).IsFalse();
        await Assert.That(QuotaWarning.Evaluate(quota with { ExpireUnixSeconds = Now.AddHours(1).ToUnixTimeMilliseconds() }, Now))
            .IsEqualTo(new QuotaWarning(0, 2));
        await Assert.That(QuotaWarning.Evaluate(quota with { TotalBytes = 1, ExpireUnixSeconds = long.MaxValue }, Now))
            .IsEqualTo(new QuotaWarning(2, 0));
    }

    [Test]
    public async Task ExtractsQrFromLargerScreenshotWithoutOpeningUrl()
    {
        using var box = new Sandbox();
        foreach (var value in new[] { "https://example.test/sub/a", "vless://test@example.test:443#demo" })
        {
            using var qr = SKBitmap.Decode(QRCodeUtils.GenQRCode(value)!);
            using var bitmap = new SKBitmap(1400, 850);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.DarkSlateBlue);
            canvas.DrawBitmap(qr, new SKRect(750, 220, 1150, 620), SKSamplingOptions.Default);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(box.FilePath, png.ToArray());
            await Assert.That(ScreenshotQr.ReadFile(box.FilePath)).IsEqualTo(value);
        }
    }

    [Test]
    public async Task InvalidScreenshotAndUnsafeQrAreRejected()
    {
        await Assert.That(ScreenshotQr.Read([0, 1, 2]) == null).IsTrue();
        await Assert.That(ScreenshotQr.Fits(12000, 12000)).IsFalse();
        await Assert.That(ScreenshotQr.Read(QRCodeUtils.GenQRCode("file:///C:/test")!) == null).IsTrue();
        await Assert.That(ScreenshotQr.Supported("https://example.test\nsecond")).IsFalse();
        await Assert.That(ScreenshotQr.Supported("javascript:alert(1)")).IsFalse();
    }
}
