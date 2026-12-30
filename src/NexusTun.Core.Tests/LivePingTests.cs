using System.Net;
using System.Net.Sockets;
using System.Text;
using NexusTun.Core;

namespace NexusTun.Core.Tests;

public sealed class LivePingTests
{
    private static async Task Reply(TcpListener server, string status, int delay = 0)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var socket = await server.AcceptTcpClientAsync(limit.Token);
        var stream = socket.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        var request = await reader.ReadLineAsync(limit.Token);
        if (request != "GET http://example.invalid/probe HTTP/1.1") throw new InvalidDataException(request);
        while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 }) { }
        await Task.Delay(delay, limit.Token);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), limit.Token);
    }

    private static LivePingSession Start(TcpListener server)
    {
        server.Start();
        return new LivePingSession(((IPEndPoint)server.LocalEndpoint).Port, "http://example.invalid/probe");
    }

    [Test]
    public async Task LostProxyDoesNotRepeatLastSuccess()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        using var session = Start(server);
        var reply = Reply(server, "204 No Content");
        await Assert.That(await session.MeasureAsync()).IsGreaterThan(0);
        await reply;
        server.Stop();
        await Assert.That(await session.MeasureAsync()).IsEqualTo(-1);
    }

    [Test]
    public async Task RealSlowResponseIsNotClamped()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        using var session = Start(server);
        var reply = Reply(server, "204 No Content", 430);
        await Assert.That(await session.MeasureAsync()).IsGreaterThan(390);
        await reply;
    }

    [Test]
    public async Task FailureAndRedirectDoNotProduceLatency()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        using var session = Start(server);
        foreach (var status in new[] { "502 Bad Gateway", "302 Found" })
        {
            var reply = Reply(server, status);
            await Assert.That(await session.MeasureAsync()).IsEqualTo(-1);
            await reply;
        }
    }

    [Test]
    public async Task DisconnectCancelsPendingProbe()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        using var session = Start(server);
        var pending = session.MeasureAsync();
        using var socket = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(4));
        session.Dispose();
        await Assert.That(await pending.WaitAsync(TimeSpan.FromSeconds(2))).IsEqualTo(-1);
    }

    [Test]
    public async Task MissingSamplesDoNotShowZeroJitter()
    {
        var quality = new GamingQuality();
        quality.Add(80);
        quality.Add(-1);
        quality.Add(95);
        await Assert.That(quality.HasJitter).IsFalse();
        quality.Add(105);
        await Assert.That(quality.HasJitter).IsTrue();
        await Assert.That(quality.Jitter).IsEqualTo(10d);
    }
}
