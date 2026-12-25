using System.Net;
using System.Text.Json;
using ServiceLib.Enums;
using ServiceLib.Models.Entities;

namespace NexusTun.Core.Tests;

public class NetworkTests
{
    private static ProfileItem Node() => new()
    {
        Address = "relay.example", ConfigType = EConfigType.VLESS, StreamSecurity = "tls", Network = "ws"
    };
    private static Task<List<IPAddress>> Reply(string ip) => Task.FromResult<List<IPAddress>>([IPAddress.Parse(ip)]);

    [Test]
    public async Task SubscriptionRequestIdentifiesNexusTun()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = NexusTunSubscriptionService.FetchSubHttpAsync($"http://127.0.0.1:{port}/sub", null, timeout.Token);
        using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = connection.GetStream();
        using var reader = new System.IO.StreamReader(stream);
        string? userAgent = null;
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } header)
        {
            if (header.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase))
                userAgent = header["User-Agent:".Length..].Trim();
        }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
        using var response = await request;
        await Assert.That(userAgent?.StartsWith("NexusTun/", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task BusyProxyPortFallbackDoesNotChangeTheDefault()
    {
        const int preferred = NexusTunBootstrap.DefaultNexusTunLocalPort;
        var busyPorts = new HashSet<int> { preferred, preferred + 20 };
        await Assert.That(NexusTunConnectionService.SelectLocalPort(busyPorts.Contains)).IsEqualTo(preferred + 40);
        busyPorts.Clear();
        await Assert.That(NexusTunConnectionService.SelectLocalPort(busyPorts.Contains)).IsEqualTo(preferred);
    }

    [Test]
    public async Task AutoUpdateUsesMinutesAndHonorsDisabledSubscriptions()
    {
        var sub = new SubItem { Url = "https://example.test/sub", AutoUpdateInterval = 15, UpdateTime = 100 };
        await Assert.That(NexusTunSubscriptionService.IsRefreshDue(sub, 999, false)).IsFalse();
        await Assert.That(NexusTunSubscriptionService.IsRefreshDue(sub, 1000, false)).IsTrue();
        await Assert.That(NexusTunSubscriptionService.IsRefreshDue(sub, 101, true)).IsTrue();
        sub.Enabled = false;
        await Assert.That(NexusTunSubscriptionService.IsRefreshDue(sub, 1000, true)).IsFalse();
        sub.Enabled = true;
        sub.AutoUpdateInterval = 0;
        await Assert.That(NexusTunSubscriptionService.IsRefreshDue(sub, 1000, true)).IsFalse();
    }

    [Test]
    public async Task ForeignFirst()
    {
        var node = Node();
        var seen = new List<string>();
        await EndpointDns.ResolveAsync(node, false, default, (server, _, _, _) =>
        {
            seen.Add(server);
            return server == "1.1.1.1" ? Reply("192.0.2.1") : throw new IOException();
        });
        await Assert.That(string.Join(",", seen)).IsEqualTo(EndpointDns.Foreign);
        await Assert.That(node.Address).IsEqualTo("192.0.2.1");
        await Assert.That(node.Sni).IsEqualTo("relay.example");
        await Assert.That(node.GetTransportExtra().Host).IsEqualTo("relay.example");
    }

    [Test]
    public async Task DomesticAfterInvalidAnswers()
    {
        var node = Node();
        node.Sni = "sni.example";
        node.SetTransportExtra(node.GetTransportExtra() with { Host = "host.example" });
        var seen = new List<string>();
        await EndpointDns.ResolveAsync(node, false, default, (server, _, _, _) =>
        {
            seen.Add(server);
            return Reply(server == "217.218.155.155" ? "192.0.2.2" : "10.10.34.35");
        });
        await Assert.That(string.Join(",", seen)).IsEqualTo(SmartDnsManager.DefaultDirectDns);
        await Assert.That(node.Address).IsEqualTo("192.0.2.2");
        await Assert.That(node.Sni).IsEqualTo("sni.example");
        await Assert.That(node.GetTransportExtra().Host).IsEqualTo("host.example");
    }

    [Test]
    public async Task TimeoutFallsBack()
    {
        var node = Node();
        await EndpointDns.ResolveAsync(node, false, default, async (server, _, _, token) =>
        {
            if (EndpointDns.Foreign.Split(',').Contains(server)) await Task.Delay(Timeout.Infinite, token);
            return [IPAddress.Parse("192.0.2.3")];
        });
        await Assert.That(node.Address).IsEqualTo("192.0.2.3");
    }

    [Test]
    public async Task NoAnswersPreservesDomain()
    {
        var node = Node();
        await EndpointDns.ResolveAsync(node, false, default, (_, _, _, _) => Reply("0.0.0.0"));
        await Assert.That(node.Address).IsEqualTo("relay.example");
    }

    [Test]
    public async Task LiteralDoesNotQuery()
    {
        var node = Node();
        node.Address = "192.0.2.4";
        var calls = 0;
        await EndpointDns.ResolveAsync(node, false, default, (_, _, _, _) => { calls++; return Reply("192.0.2.5"); });
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    public async Task CancellationDoesNotFallBack()
    {
        using var cts = new CancellationTokenSource();
        var domestic = false;
        var cancelled = false;
        try
        {
            await EndpointDns.ResolveAsync(Node(), false, cts.Token, (server, _, _, _) =>
            {
                domestic |= EndpointDns.Domestic.Split(',').Contains(server);
                cts.Cancel();
                return Reply("192.0.2.6");
            });
        }
        catch (OperationCanceledException) { cancelled = true; }
        await Assert.That(cancelled && !domestic).IsTrue();
    }

    [Test]
    public async Task BackupSurvivesFailureUntilSuccessfulRetry()
    {
        var path = Path.GetTempFileName();
        try
        {
            var backup = new NicDnsBackup("test", false, ["192.0.2.1"], DateTime.UtcNow);
            File.WriteAllText(path, JsonSerializer.Serialize(backup));
            await Assert.That(await SmartDnsManager.RestoreBackupAsync(path, false, _ => Task.CompletedTask)).IsFalse();
            await Assert.That(File.Exists(path)).IsTrue();
            await Assert.That(await SmartDnsManager.RestoreBackupAsync(path, true, _ => throw new IOException())).IsFalse();
            await Assert.That(File.Exists(path)).IsTrue();
            await Assert.That(await SmartDnsManager.RestoreBackupAsync(path, true, b =>
                b.OriginalDnsServers.Single() == "192.0.2.1" ? Task.CompletedTask : throw new IOException())).IsTrue();
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task OptionsRoundTrip()
    {
        var path = Path.GetTempFileName();
        try
        {
            var settings = new ConnectionOptions(false, false);
            settings.Write(path);
            await Assert.That(ConnectionOptions.Read(path)).IsEqualTo(settings);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task ExpirationUnits()
    {
        var q = new SubscriptionQuotaInfo(0,0,0,1600000000,null,DateTime.UtcNow);
        await Assert.That(q.RemainingDays).IsEqualTo(0);
        await Assert.That((q with { ExpireUnixSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds() }).RemainingDays).IsEqualTo(1);
        await Assert.That((q with { ExpireUnixSeconds = long.MaxValue }).RemainingDays).IsNull();
        await Assert.That((q with { ExpireUnixSeconds = 0 }).RemainingDays).IsNull();
    }

    [Test]
    public async Task ExistingServersDoNotMaskFailedRefresh()
    {
        await Assert.That(NexusTunSubscriptionService.HasUsableImport(0, 7)).IsFalse();
        await Assert.That(NexusTunSubscriptionService.HasUsableImport(3, 0)).IsFalse();
        await Assert.That(NexusTunSubscriptionService.HasUsableImport(3, 2)).IsTrue();
    }

    [Test]
    public async Task EmptyResponseAndSecondaryForeignServer()
    {
        var node = Node();
        node.Network = "grpc";
        await EndpointDns.ResolveAsync(node, false, default, (server, _, _, _) =>
            server == "8.8.4.4" ? Reply("192.0.2.7") : Task.FromResult<List<IPAddress>>([]));
        await Assert.That(node.Address).IsEqualTo("192.0.2.7");
        await Assert.That(node.GetTransportExtra().GrpcAuthority).IsEqualTo("relay.example");
    }

    [Test]
    public async Task SubscriptionRejectsOversizedBody()
    {
        using var content = new StringContent(new string('a', 1024));
        var rejected = false;
        try { await NexusTunSubscriptionService.ReadBoundedStringAsync(content, 256, default); }
        catch (InvalidDataException) { rejected = true; }
        await Assert.That(rejected).IsTrue();
        var ok = await NexusTunSubscriptionService.ReadBoundedStringAsync(content, 2048, default);
        await Assert.That(ok.Length).IsEqualTo(1024);
    }

    [Test]
    public async Task SubscriptionRedirectBlocksDowngradeAndPrivateTargets()
    {
        var httpsOrigin = new Uri("https://panel.example.com/sub");
        await Assert.That(NexusTunSubscriptionService.IsSafeRedirect(httpsOrigin, new Uri("https://cdn.example.com/sub"))).IsTrue();
        await Assert.That(NexusTunSubscriptionService.IsSafeRedirect(httpsOrigin, new Uri("http://panel.example.com/sub"))).IsFalse();
        await Assert.That(NexusTunSubscriptionService.IsSafeRedirect(httpsOrigin, new Uri("https://127.0.0.1/sub"))).IsFalse();
        await Assert.That(NexusTunSubscriptionService.IsSafeRedirect(httpsOrigin, new Uri("https://192.168.1.1/sub"))).IsFalse();
        await Assert.That(NexusTunSubscriptionService.IsSafeRedirect(httpsOrigin, new Uri("file:///C:/Windows/win.ini"))).IsFalse();
    }

    [Test]
    public async Task UpdateCheckerComparesVersionsAndValidatesReleaseUrl()
    {
        var newer = NexusTunUpdateService.ParseReleaseJson(
            """{"tag_name":"v0.4.0","html_url":"https://github.com/NexusTun/NexusTun/releases/tag/v0.4.0","draft":false,"prerelease":false}""",
            "0.3.0");
        await Assert.That(newer is { HasUpdate: true, LatestVersion: "0.4.0" }).IsTrue();
        await Assert.That(newer!.ReleaseUrl).IsEqualTo("https://github.com/NexusTun/NexusTun/releases/tag/v0.4.0");

        var same = NexusTunUpdateService.ParseReleaseJson(
            """{"tag_name":"v0.3.0","html_url":"https://evil.example/payload"}""",
            "0.3.0");
        await Assert.That(same is { HasUpdate: false }).IsTrue();
        await Assert.That(same!.ReleaseUrl).IsEqualTo(NexusTunUpdateService.ReleasesUrl);

        var draft = NexusTunUpdateService.ParseReleaseJson(
            """{"tag_name":"v0.5.0","draft":true}""",
            "0.3.0");
        await Assert.That(draft is null).IsTrue();
    }
}
