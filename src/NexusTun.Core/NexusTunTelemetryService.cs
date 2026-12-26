using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;

namespace NexusTun.Core;

public sealed record IpIdentityResult(string IpAddress, string CountryCode, string CountryNameFa);
public sealed record TrafficSpeedSample(double DownloadMbps, double UploadMbps, double TotalSessionMb);

/// <summary>
/// Live tunnel latency, IPv4-first IP/country lookup, and speed test helper.
/// </summary>
public sealed class NexusTunTelemetryService
{
    private string? _trackedInterfaceId;
    private long _lastRxBytes;
    private long _lastTxBytes;
    private DateTime _lastSampleTime;
    private double _sessionBytes;

    // Warm Keep-Alive HTTP client so live tunnel ping measures true 1-RTT
    private readonly SemaphoreSlim _warmPingLock = new(1, 1);
    private HttpClient? _warmPingClient;
    private bool _warmPingWarmedUp;
    private string _warmPingKey = string.Empty;
    private static readonly string AppUserAgent =
        $"NexusTun/{System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.4.1"}";

    private static readonly Dictionary<string, string> CountryNamesFa = new(StringComparer.OrdinalIgnoreCase)
    {
        ["IR"] = "ایران", ["FR"] = "فرانسه", ["DE"] = "آلمان", ["NL"] = "هلند",
        ["US"] = "آمریکا", ["FI"] = "فنلاند", ["TR"] = "ترکیه", ["AE"] = "امارات",
        ["GB"] = "انگلستان", ["UK"] = "انگلستان", ["CA"] = "کانادا", ["SG"] = "سنگاپور", ["JP"] = "ژاپن",
        ["SE"] = "سوئد", ["CH"] = "سوئیس", ["AT"] = "اتریش", ["PL"] = "لهستان",
        ["RU"] = "روسیه", ["IT"] = "ایتالیا", ["ES"] = "اسپانیا", ["AU"] = "استرالیا", ["HK"] = "هنگ‌کنگ"
    };

    public void ResetSession()
    {
        _sessionBytes = 0;
        _trackedInterfaceId = null;
        _lastRxBytes = 0;
        _lastTxBytes = 0;
        ResetWarmPingClient();
    }

    private void ResetWarmPingClient()
    {
        if (!_warmPingLock.Wait(50)) return;
        try { DisposeWarmPingClientLocked(); }
        finally { _warmPingLock.Release(); }
    }

    private void DisposeWarmPingClientLocked()
    {
        try { _warmPingClient?.Dispose(); } catch { }
        _warmPingClient = null;
        _warmPingWarmedUp = false;
        _warmPingKey = string.Empty;
    }

    public TrafficSpeedSample SampleTraffic(bool isTunActive)
    {
        var (nicId, rx, tx) = ReadPrimaryActiveBytes();
        var now = DateTime.UtcNow;

        if (string.IsNullOrEmpty(nicId) || _trackedInterfaceId != nicId)
        {
            _trackedInterfaceId = nicId;
            _lastRxBytes = rx;
            _lastTxBytes = tx;
            _lastSampleTime = now;
            return new TrafficSpeedSample(0, 0, Math.Round(_sessionBytes / (1024.0 * 1024.0), 2));
        }

        var dt = Math.Max(0.25, (now - _lastSampleTime).TotalSeconds);
        var dRx = rx >= _lastRxBytes ? rx - _lastRxBytes : 0;
        var dTx = tx >= _lastTxBytes ? tx - _lastTxBytes : 0;
        _lastRxBytes = rx;
        _lastTxBytes = tx;
        _lastSampleTime = now;

        var dlMbps = (dRx * 8.0) / (dt * 1_000_000.0);
        var ulMbps = (dTx * 8.0) / (dt * 1_000_000.0);
        if (dlMbps > 2000 || ulMbps > 2000)
            return new TrafficSpeedSample(0, 0, Math.Round(_sessionBytes / (1024.0 * 1024.0), 2));

        _sessionBytes += dRx + dTx;
        return new TrafficSpeedSample(
            Math.Round(dlMbps, 2),
            Math.Round(ulMbps, 2),
            Math.Round(_sessionBytes / (1024.0 * 1024.0), 2));
    }

    private static (string? Id, long Rx, long Tx) ReadPrimaryActiveBytes()
    {
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                         && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                         && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
                         && !n.Name.Contains("wintun", StringComparison.OrdinalIgnoreCase)
                         && !n.Name.Contains("sing", StringComparison.OrdinalIgnoreCase)
                         && !n.Name.Contains("xray", StringComparison.OrdinalIgnoreCase)
                         && !n.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase)
                         && !n.Description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
                         && !n.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var primary = nics.FirstOrDefault(n =>
                n.GetIPProperties().GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                ?? nics.OrderByDescending(n => n.GetIPStatistics().BytesReceived).FirstOrDefault();

            if (primary is null) return (null, 0, 0);
            var statistics = primary.GetIPStatistics();
            return (primary.Id, statistics.BytesReceived, statistics.BytesSent);
        }
        catch
        {
            return (null, 0, 0);
        }
    }

    public static NetworkInterface? FindActiveTunInterface(IEnumerable<NetworkInterface>? interfaces = null)
    {
        var list = interfaces ?? NetworkInterface.GetAllNetworkInterfaces();
        return list.FirstOrDefault(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            (string.Equals(n.Name, "singbox_tun", StringComparison.OrdinalIgnoreCase)
             || string.Equals(n.Name, "xray_tun", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Measures TRUE 1-RTT live ping through the active VPN tunnel using a persistent warm Keep-Alive connection
    /// (eliminating the 250-350ms cold TLS handshake inflation).
    /// </summary>
    public async Task<int> MeasureLiveTunnelPingAsync(bool useLocalProxy, int? explicitProxyPort, CancellationToken ct = default)
    {
        var url = ConfigState.Instance.Current.SpeedTestItem.SpeedPingTestUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            url = "https://www.gstatic.com/generate_204";
        }

        var key = $"{useLocalProxy}:{explicitProxyPort}:{url}";
        await _warmPingLock.WaitAsync(ct);
        try
        {
            if (_warmPingClient is null || _warmPingKey != key)
            {
                DisposeWarmPingClientLocked();
                _warmPingClient = CreateWarmKeepAliveClient(useLocalProxy, explicitProxyPort);
                _warmPingKey = key;
            }

            if (!_warmPingWarmedUp)
            {
                using var warmResp = await _warmPingClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                _warmPingWarmedUp = true;
            }

            var sw = Stopwatch.StartNew();
            using var resp = await _warmPingClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            sw.Stop();
            if ((int)resp.StatusCode is >= 200 and < 400)
            {
                return Math.Max(1, (int)sw.ElapsedMilliseconds);
            }
        }
        catch
        {
            DisposeWarmPingClientLocked();
        }
        finally
        {
            _warmPingLock.Release();
        }

        return -1;
    }

    private static HttpClient CreateWarmKeepAliveClient(bool useLocalProxy, int? explicitProxyPort)
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            ConnectTimeout = TimeSpan.FromSeconds(4)
        };

        if (useLocalProxy)
        {
            var port = explicitProxyPort ?? AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
            if (port > 0)
            {
                handler.Proxy = new WebProxy($"http://127.0.0.1:{port}");
                handler.UseProxy = true;
            }
        }
        else
        {
            handler.UseProxy = false;
            handler.ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
                var ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? throw new SocketException((int)SocketError.HostNotFound);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(ipv4, context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppUserAgent);
        return client;
    }

    public async Task<IpIdentityResult?> DetectIpIdentityAsync(bool useLocalProxy, int? explicitProxyPort = null, CancellationToken ct = default)
    {
        using var http = CreateIpv4HttpClient(useLocalProxy, explicitProxyPort, TimeSpan.FromSeconds(4));

        var endpoints = new[]
        {
            "https://api-ipv4.ip.sb/geoip",
            "https://ipwho.is/",
            "https://freeipapi.com/api/json",
            "https://api.ipapi.is",
            "https://api.ipify.org?format=json"
        };

        foreach (var url in endpoints)
        {
            try
            {
                var json = await http.GetStringAsync(url, ct);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string? ip = null;
                if (root.TryGetProperty("ip", out var ipProp)) ip = ipProp.GetString();
                else if (root.TryGetProperty("ipAddress", out var ipAddrProp)) ip = ipAddrProp.GetString();
                else if (root.TryGetProperty("query", out var qProp)) ip = qProp.GetString();

                // Accept IPv4 addresses only
                if (string.IsNullOrWhiteSpace(ip) ||
                    !IPAddress.TryParse(ip.Trim(), out var parsedIp) ||
                    parsedIp.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                string? cc = null;
                if (root.TryGetProperty("country_code", out var ccProp)) cc = ccProp.GetString();
                else if (root.TryGetProperty("countryCode", out var cc2Prop)) cc = cc2Prop.GetString();
                else if (root.TryGetProperty("country", out var cProp) && cProp.ValueKind == JsonValueKind.String && cProp.GetString()?.Length == 2) cc = cProp.GetString();
                else if (root.TryGetProperty("location", out var locProp) && locProp.TryGetProperty("country_code", out var locCc)) cc = locCc.GetString();

                var code = string.IsNullOrWhiteSpace(cc) ? "UN" : cc.Trim().ToUpperInvariant();
                if (code == "UK") code = "GB";
                var localizedCountry = ServerRemarkParser.GetLocalizedCountryName(code);
                return new IpIdentityResult(ip.Trim(), code, localizedCountry);
            }
            catch { }
        }

        return null;
    }

    public async Task<double> RunDownloadSpeedTestAsync(bool useLocalProxy, int? explicitProxyPort = null, CancellationToken ct = default)
    {
        try
        {
            using var http = CreateIpv4HttpClient(useLocalProxy, explicitProxyPort, TimeSpan.FromSeconds(15));
            var sw = Stopwatch.StartNew();
            var bytes = await http.GetByteArrayAsync("https://speed.cloudflare.com/__down?bytes=5000000", ct);
            sw.Stop();
            if (bytes.Length == 0 || sw.Elapsed.TotalSeconds <= 0.05) return 0;
            return Math.Round((bytes.Length * 8.0) / (sw.Elapsed.TotalSeconds * 1_000_000.0), 1);
        }
        catch
        {
            return 0;
        }
    }

    public static HttpClient CreateIpv4HttpClient(bool useLocalProxy, int? explicitProxyPort, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };

        if (useLocalProxy)
        {
            var port = explicitProxyPort ?? AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
            if (port > 0)
            {
                handler.Proxy = new WebProxy($"http://127.0.0.1:{port}");
                handler.UseProxy = true;
            }
        }
        else
        {
            handler.UseProxy = false;
            handler.ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
                var ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? throw new SocketException((int)SocketError.HostNotFound);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(ipv4, context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppUserAgent);
        client.DefaultRequestHeaders.ConnectionClose = true;
        return client;
    }
}
