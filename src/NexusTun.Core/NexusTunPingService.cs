using System.Diagnostics;
using System.Net.Sockets;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Services;

namespace NexusTun.Core;

/// <summary>
/// Real end-to-end VPN tunnel ping (using ServiceLib's SpeedtestService Realping via Xray/sing-box)
/// plus direct baseline internet ping.
/// </summary>
public static class NexusTunPingService
{
    /// <summary>
    /// Tests EVERY server through a REAL temporary VPN tunnel (user -> relay -> destination)
    /// instead of raw TCPing to the entry IP.
    /// </summary>
    public static async Task<Dictionary<string, int>> RunRealTunnelPingAllAsync(
        IEnumerable<string> serverIndexIds,
        Action<string, int>? onServerMeasured = null,
        CancellationToken ct = default)
    {
        var results = new Dictionary<string, int>();
        var ids = serverIndexIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return results;
        }

        var profiles = await ConfigDbQuery.GetProfileItemsByIndexIds(ids);
        if (profiles.Count == 0)
        {
            return results;
        }

        var config = ConfigState.Instance.Current;
        var speedtest = new SpeedtestService(config, res =>
        {
            if (string.IsNullOrWhiteSpace(res.IndexId) || string.IsNullOrWhiteSpace(res.Delay))
            {
                return Task.CompletedTask;
            }

            var raw = res.Delay.Trim();
            // Ignore intermediate status strings ("...", "Testing", etc.) so UI stays in smooth loading state
            if (!int.TryParse(raw, out var ms))
            {
                return Task.CompletedTask;
            }

            // SpeedtestService may emit 0 or negative before final result; only record real >0 ms or final -1
            if (ms == 0)
            {
                return Task.CompletedTask;
            }

            lock (results)
            {
                results[res.IndexId] = ms;
            }
            onServerMeasured?.Invoke(res.IndexId, ms);
            return Task.CompletedTask;
        });

        try
        {
            await speedtest.RunLoop(ESpeedActionType.Realping, profiles, ct);
        }
        finally
        {
            speedtest.ExitLoop();
        }

        // Mark any server that didn't receive a callback as unreachable (-1)
        foreach (var id in ids)
        {
            bool missing;
            lock (results)
            {
                missing = !results.ContainsKey(id);
                if (missing) results[id] = -1;
            }
            if (missing)
            {
                onServerMeasured?.Invoke(id, -1);
            }
        }

        return results;
    }

    public static async Task<int> TcpPingAsync(string host, int port, int timeoutMs = 2500, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
        {
            return -1;
        }

        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            var sw = Stopwatch.StartNew();
            await client.ConnectAsync(host, port, cts.Token);
            sw.Stop();
            return Math.Max(1, (int)sw.ElapsedMilliseconds);
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>
    /// Measures baseline direct ping before VPN connection (used for Before vs After VPN ping comparison).
    /// </summary>
    public static async Task<int> MeasureDirectBaselinePingAsync(CancellationToken ct = default)
    {
        var targets = new (string Host, int Port)[]
        {
            ("1.1.1.1", 443),
            ("8.8.8.8", 443),
            ("www.gstatic.com", 443)
        };

        foreach (var (host, port) in targets)
        {
            var ms = await TcpPingAsync(host, port, 2000, ct);
            if (ms > 0)
            {
                return ms;
            }
        }
        return -1;
    }
}
