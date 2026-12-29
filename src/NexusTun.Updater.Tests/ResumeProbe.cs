using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using NexusTun.Core;

// Exit the test host from the body reader without running cancellation or finally.
internal sealed class ResumeProbe(bool interrupt) : HttpMessageHandler
{
    private static readonly byte[] Bytes = Enumerable.Range(0, 16384).Select(i => (byte)(i % 251)).ToArray();

    internal static async Task TestAsync()
    {
        var dir = Directory.CreateTempSubdirectory("NexusTun-resume-");
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add("download");
            start.ArgumentList.Add(dir.FullName);
            using var child = Process.Start(start)!;
            if (!child.WaitForExit(30000) || child.ExitCode != 42) throw new Exception("Expected interrupted transfer.");
            await Fetch(dir.FullName, false);
            if (!File.ReadAllBytes(Path.Combine(dir.FullName, "complete.zip")).SequenceEqual(Bytes) ||
                dir.EnumerateFiles().Count() != 1) throw new Exception("Incorrect or orphaned transfer.");
            Console.WriteLine("PASS download crash -> resumed at byte 8192");
        }
        finally { dir.Delete(true); }
    }

    internal static async Task<int> DownloadAsync(string dir)
    {
        if (!Path.GetFileName(dir).StartsWith("NexusTun-resume-") ||
            !string.Equals(Path.GetDirectoryName(dir), Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
                StringComparison.OrdinalIgnoreCase)) return 1;
        await Fetch(dir, true);
        return 0;
    }

    private static async Task Fetch(string dir, bool cut)
    {
        using var http = new HttpClient(new ResumeProbe(cut));
        var package = new UpdateCheckResult(true, "0.4.1", "0.5.0", "release",
            "https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/update.zip",
            AssetSizeBytes: Bytes.Length, ExpectedSha256: Convert.ToHexString(SHA256.HashData(Bytes)));
        await NexusTunSelfUpdater.DownloadCachedAsync(http, package, dir, Path.Combine(dir, "complete.zip"), null, default);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (interrupt) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CrashStream()) });
        if (request.Headers.Range?.ToString() != "bytes=8192-") throw new Exception("Crash lost saved bytes.");
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(Bytes[8192..]) };
        response.Content.Headers.ContentRange = new(8192, Bytes.Length - 1, Bytes.Length);
        return Task.FromResult(response);
    }

    private sealed class CrashStream() : MemoryStream(Bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0) Environment.Exit(42);
            return base.ReadAsync(buffer[..8192], token);
        }
    }
}
