using System.Diagnostics;
using System.Net;
using ServiceLib.Handler.Data;

namespace NexusTun.Core;

// One client per connection. Only dashboard telemetry uses this probe.
public sealed class LivePingSession : IDisposable
{
    private static readonly HttpRequestOptionsKey<Stopwatch> Timer = new("LivePingTimer");
    private readonly HttpClient _client;
    private readonly string _url;
    private int _busy;

    public LivePingSession(int port) : this(port, ConfigState.Instance.Current.SpeedTestItem.SpeedPingTestUrl) { }

    internal LivePingSession(int port, string? url)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        _url = string.IsNullOrWhiteSpace(url) ? "https://www.gstatic.com/generate_204" : url;
        _client = new HttpClient(new SocketsHttpHandler
        {
            // Never fall back to a direct system route if the tunnel disappears.
            Proxy = new WebProxy($"http://127.0.0.1:{port}"),
            UseProxy = true,
            UseCookies = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            PlaintextStreamFilter = (context, _) =>
            {
                // A new connection (including silent pool reconnects) is now past TLS.
                if (context.InitialRequestMessage.Options.TryGetValue(Timer, out var clock))
                    clock.Restart();
                return ValueTask.FromResult(context.PlaintextStream);
            }
        }) { Timeout = TimeSpan.FromSeconds(3) };
        _client.DefaultRequestHeaders.CacheControl = new() { NoCache = true, NoStore = true };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd($"NexusTun/{typeof(LivePingSession).Assembly.GetName().Version?.ToString(3)}");
    }

    public bool Busy => Volatile.Read(ref _busy) != 0;

    public async Task<int> MeasureAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return -1;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _url);
            var timer = Stopwatch.StartNew();
            request.Options.Set(Timer, timer);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            timer.Stop();
            return response.IsSuccessStatusCode ? Math.Max(1, (int)timer.ElapsedMilliseconds) : -1;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            return -1;
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    public void Dispose() => _client.Dispose();
}
