using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace NexusTun.Core.Tests;

public sealed class UpdateDownloadTests
{
    private static readonly byte[] Body = "verified package"u8.ToArray();
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Body));
    private static readonly UpdateCheckResult Package = new(true, "0.4.0", "0.4.1", "release",
        "https://github.com/NexusTun/NexusTun/releases/download/v0.4.1/NexusTun-Portable-win-x64.zip",
        AssetSizeBytes: Body.Length, ExpectedSha256: Digest);

    private sealed class Sandbox : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("update-download-").FullName;
        public string Part => Path.Combine(Root, Digest + ".part");
        public string Output => Path.Combine(Root, "package.zip");
        public async Task Run(Func<HttpRequestMessage, HttpResponseMessage> respond, CancellationToken token = default)
        {
            using var client = new HttpClient(new FakeHttp(respond));
            await NexusTunSelfUpdater.DownloadCachedAsync(client, Package, Root, Output, null, token);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Partial(int start)
    {
        var content = new ByteArrayContent(Body[start..]);
        content.Headers.ContentRange = new ContentRangeHeaderValue(start, Body.Length - 1, Body.Length);
        return new(HttpStatusCode.PartialContent) { Content = content };
    }

    private static HttpResponseMessage Full(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    [Test]
    public async Task ResumeSurvivesRedirectAndRemovesCacheOnlyAfterVerification()
    {
        using var sandbox = new Sandbox();
        File.WriteAllBytes(sandbox.Part, Body[..4]);
        var calls = 0;
        await sandbox.Run(request =>
        {
            if (request.Headers.Range?.ToString() != "bytes=4-") throw new Exception("Lost range");
            if (++calls == 1) return new(HttpStatusCode.Found)
                { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/file") } };
            return Partial(4);
        });
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(UpdateFiles.Hash(sandbox.Output)).IsEqualTo(Digest);
        await Assert.That(File.Exists(sandbox.Part)).IsFalse();
    }

    [Test]
    public async Task ServerCanIgnoreOrRejectRangeWithoutDuplicatingBytes()
    {
        foreach (var reject in new[] { true, false })
        {
            using var box = new Sandbox();
            File.WriteAllBytes(box.Part, Body[..5]);
            var calls = 0;
            await box.Run(request =>
            {
                calls++;
                if (reject && calls == 1) return new(HttpStatusCode.RequestedRangeNotSatisfiable);
                if (calls > 1 && request.Headers.Range != null) throw new Exception("Stale range");
                return Full(Body);
            });
            await Assert.That(calls).IsEqualTo(reject ? 2 : 1);
            await Assert.That(UpdateFiles.Hash(box.Output)).IsEqualTo(Digest);
        }
    }

    [Test]
    public async Task InterruptedTransferRetriesFromLastByte()
    {
        using var box = new Sandbox();
        var calls = 0;
        await box.Run(request =>
        {
            if (++calls == 1)
            {
                var response = Full(Body[..6]);
                response.Content.Headers.ContentLength = Body.Length;
                return response;
            }
            if (request.Headers.Range?.ToString() != "bytes=6-") throw new Exception("Did not resume");
            return Partial(6);
        });
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(UpdateFiles.Hash(box.Output)).IsEqualTo(Digest);
    }

    [Test]
    public async Task IgnoredRangeDuringRetryCannotDiscardLongerCheckpoint()
    {
        using var box = new Sandbox();
        var calls = 0;
        await Assert.That(async () => await box.Run(_ =>
        {
            var response = Full(Body[..(++calls == 1 ? 8 : 2)]);
            response.Content.Headers.ContentLength = Body.Length;
            return response;
        })).Throws<HttpRequestException>();
        await Assert.That(File.ReadAllBytes(box.Part).SequenceEqual(Body[..8])).IsTrue();
        await box.Run(_ => Partial(8));
        await Assert.That(UpdateFiles.Hash(box.Output)).IsEqualTo(Digest);
    }

    [Test]
    public async Task FailedRetriesRetainPartialAcrossAttempts()
    {
        using var box = new Sandbox();
        var calls = 0;
        await Assert.That(async () => await box.Run(_ =>
        {
            if (++calls > 1) throw new HttpRequestException("offline");
            var response = Full(Body[..3]);
            response.Content.Headers.ContentLength = Body.Length;
            return response;
        })).Throws<HttpRequestException>();
        await Assert.That(new FileInfo(box.Part).Length).IsEqualTo(3L);
        await Assert.That(File.Exists(box.Output)).IsFalse();
        await box.Run(_ => Partial(3));
        await Assert.That(UpdateFiles.Hash(box.Output)).IsEqualTo(Digest);
    }

    [Test]
    public async Task InvalidRangesAndCorruptedPartialNeverProduceAnOutput()
    {
        foreach (var offset in new[] { 0, 3, 5 })
        {
            using var box = new Sandbox();
            File.WriteAllBytes(box.Part, new byte[3]);
            await Assert.That(async () => await box.Run(_ => Partial(offset))).Throws<InvalidDataException>();
            await Assert.That(File.Exists(box.Output)).IsFalse();
            await Assert.That(File.Exists(box.Part)).IsEqualTo(offset != 3);
        }
    }

    [Test]
    public async Task InvalidResponseAfterCrashRetainsBestPrefixAndPrunesDuplicates()
    {
        using var box = new Sandbox();
        File.WriteAllBytes(box.Part, Body[..2]);
        for (int i = 3; i <= 7; i++)
            File.WriteAllBytes(Path.Combine(box.Root, $"{Digest}.{Guid.NewGuid():N}.tmp"), Body[..i]);
        foreach (var response in new[] { Partial(5), new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body[..3]) } })
        {
            await Assert.That(async () => await box.Run(_ => response)).Throws<InvalidDataException>();
            await Assert.That(File.ReadAllBytes(box.Part).SequenceEqual(Body[..7])).IsTrue();
            await Assert.That(Directory.GetFiles(box.Root, "*.tmp").Length).IsEqualTo(0);
        }
        await box.Run(_ => Partial(7));
        await Assert.That(File.ReadAllBytes(box.Output).SequenceEqual(Body)).IsTrue();
    }

    [Test]
    public async Task CancelledResumePreservesPreviouslySavedBytes()
    {
        using var box = new Sandbox();
        File.WriteAllBytes(box.Part, Body[..4]);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await box.Run(_ => throw new Exception("Unexpected request"), cancel.Token); }
        catch (OperationCanceledException) { }
        await Assert.That(new FileInfo(box.Part).Length).IsEqualTo(4L);
        await Assert.That(File.Exists(box.Output)).IsFalse();
    }

    [Test]
    public async Task ActiveProxyIsUsedForGitHubAndCdnWithoutDirectRedirects()
    {
        using var handler = NexusTunSelfUpdater.DownloadHandler(12345);
        await Assert.That(handler.UseProxy).IsTrue();
        await Assert.That(handler.AllowAutoRedirect).IsFalse();
        foreach (var host in new[] { "github.com", "release-assets.githubusercontent.com" })
            await Assert.That(handler.Proxy!.GetProxy(new Uri("https://" + host))!.Port).IsEqualTo(12345);
        using var direct = NexusTunSelfUpdater.DownloadHandler(null);
        await Assert.That(direct.UseProxy).IsFalse();
    }

    [Test]
    public async Task ManualChoiceAlwaysRequiresFullPackage()
    {
        var small = Package with { IsSmallPackage = true };
        await Assert.That(small.GetManualPackage() == null).IsTrue();
        await Assert.That((small with { PortableFallback = Package }).GetManualPackage() == Package).IsTrue();
        await Assert.That(Package.GetManualPackage() == Package).IsTrue();
        await Assert.That((Package with { ExpectedSha256 = null }).GetManualPackage() == null).IsTrue();
    }

    [Test]
    public async Task ReconnectOnlyOnceAfterCommitForOriginalMode()
    {
        using var box = new Sandbox();
        foreach (var (tun, gaming) in new[] { (false, false), (true, false), (true, true) })
        {
            var request = UpdateReconnect.Create(true, "original", tun, gaming)!;
            request.Save(box.Root);
            await Assert.That(UpdateReconnect.Take(box.Root, false) == null).IsTrue();
            await Assert.That(UpdateReconnect.Take(box.Root, true) == request).IsTrue();
            await Assert.That(UpdateReconnect.Take(box.Root, true) == null).IsTrue();
        }
        await Assert.That(UpdateReconnect.Create(false, "active", true, false) == null).IsTrue();
        await Assert.That(UpdateReconnect.Create(true, null, false, false) == null).IsTrue();
        await Assert.That(UpdateReconnect.Create(true, "invalid", false, true) == null).IsTrue();
        File.WriteAllText(Path.Combine(box.Root, "reconnect.json"), "{bad");
        await Assert.That(UpdateReconnect.Take(box.Root, true) == null).IsTrue();
    }

    private sealed class PausableStream(CancellationTokenSource cancel) : MemoryStream(Body)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0) cancel.Cancel();
            return base.ReadAsync(buffer[..4], token);
        }
    }

    [Test]
    public async Task PauseDuringDownloadPersistsBytesForNextSession()
    {
        using var box = new Sandbox();
        using var cancel = new CancellationTokenSource();
        var stopped = false;
        try
        {
            await box.Run(_ => new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StreamContent(new PausableStream(cancel)) }, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { stopped = true; }
        await Assert.That(stopped).IsTrue();
        await Assert.That(File.Exists(box.Output)).IsFalse();
        await Assert.That(new FileInfo(box.Part).Length).IsEqualTo(4L);
        await box.Run(_ => Partial(4));
        await Assert.That(UpdateFiles.Hash(box.Output)).IsEqualTo(Digest);
    }

    [Test]
    public async Task ResumeRejectsExternalRedirectAndKeepsExistingOutput()
    {
        using var box = new Sandbox();
        File.WriteAllBytes(box.Part, Body[..4]);
        File.WriteAllText(box.Output, "previous");
        await Assert.That(async () => await box.Run(_ => new(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("https://example.invalid/file") } })).Throws<InvalidOperationException>();
        await Assert.That(File.ReadAllText(box.Output)).IsEqualTo("previous");
        await Assert.That(new FileInfo(box.Part).Length).IsEqualTo(4L);
    }

    [Test]
    public async Task ManualDownloadWithoutVerifiedFullPackagePreservesExistingZip()
    {
        using var box = new Sandbox();
        var small = Package with { IsSmallPackage = true };
        File.WriteAllText(box.Output, "previous");
        await Assert.That(async () => await NexusTunSelfUpdater.DownloadPortableAsync(small,
            box.Output, null, null, default)).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllText(box.Output)).IsEqualTo("previous");
    }
}
