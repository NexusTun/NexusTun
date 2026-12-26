using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ServiceLib.Common;

namespace NexusTun.Core;

public enum ServerRouteKind
{
    Unknown = 0,
    Tunnel = 1,
    Cloudflare = 2,
    Fastly = 3,
    CloudFront = 4,
    Direct = 5
}

/// <summary>
/// Classifies server endpoints (direct IP or domain behind DNS) into Tunnel (Iran),
/// Cloudflare CDN, Fastly CDN, AWS CloudFront CDN, or Direct using the bundled geoip.dat.
/// </summary>
public static class ServerRouteClassifier
{
    private readonly record struct Cidr4(uint Network, uint Mask);
    private readonly record struct Cidr6(UInt128 Network, UInt128 Mask);

    private sealed class GeoIpTables
    {
        public List<Cidr4> Ir4 { get; } = [];
        public List<Cidr6> Ir6 { get; } = [];
        public List<Cidr4> Cloudflare4 { get; } = [];
        public List<Cidr6> Cloudflare6 { get; } = [];
        public List<Cidr4> Fastly4 { get; } = [];
        public List<Cidr6> Fastly6 { get; } = [];
        public List<Cidr4> CloudFront4 { get; } = [];
        public List<Cidr6> CloudFront6 { get; } = [];
        public bool Loaded => Ir4.Count > 0 || Cloudflare4.Count > 0 || Fastly4.Count > 0 || CloudFront4.Count > 0;
    }

    private static readonly Lazy<GeoIpTables> Tables = new(LoadBundledGeoIp, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly ConcurrentDictionary<string, ServerRouteKind> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim DnsGate = new(8, 8);

    public static ServerRouteKind ClassifyImmediate(string? address, bool remarkSuggestsTunnel = false)
    {
        var clean = NormalizeHost(address);
        if (string.IsNullOrEmpty(clean))
            return remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown;

        if (IPAddress.TryParse(clean, out var ip))
        {
            var kind = ClassifyIp(ip);
            if (kind != ServerRouteKind.Unknown) return kind;
            return remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown;
        }

        if (Cache.TryGetValue(clean, out var cached) && cached != ServerRouteKind.Unknown)
            return cached;

        return remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown;
    }

    public static async Task<ServerRouteKind> ClassifyAsync(string? address, bool remarkSuggestsTunnel = false, CancellationToken ct = default)
    {
        var clean = NormalizeHost(address);
        if (string.IsNullOrEmpty(clean))
            return remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown;

        if (IPAddress.TryParse(clean, out var directIp))
        {
            var kind = ClassifyIp(directIp);
            return kind != ServerRouteKind.Unknown
                ? kind
                : (remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown);
        }

        if (Cache.TryGetValue(clean, out var cached))
            return cached != ServerRouteKind.Unknown
                ? cached
                : (remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown);

        await DnsGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Cache.TryGetValue(clean, out cached))
                return cached != ServerRouteKind.Unknown
                    ? cached
                    : (remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

            var ips = await Dns.GetHostAddressesAsync(clean, timeoutCts.Token).ConfigureAwait(false);
            var resolved = ClassifyIpSet(ips);
            if (resolved != ServerRouteKind.Unknown)
            {
                Cache[clean] = resolved;
                return resolved;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // DNS failed or timed out — do not permanently cache transient failures
        }
        finally
        {
            DnsGate.Release();
        }

        return remarkSuggestsTunnel ? ServerRouteKind.Tunnel : ServerRouteKind.Unknown;
    }

    internal static ServerRouteKind ClassifyIpSet(IEnumerable<IPAddress> addresses)
    {
        var best = ServerRouteKind.Unknown;
        foreach (var ip in addresses)
        {
            var kind = ClassifyIp(ip);
            if (kind == ServerRouteKind.Tunnel) return ServerRouteKind.Tunnel;
            if (kind is ServerRouteKind.Cloudflare or ServerRouteKind.Fastly or ServerRouteKind.CloudFront)
                best = kind;
            else if (kind == ServerRouteKind.Direct && best == ServerRouteKind.Unknown)
                best = ServerRouteKind.Direct;
        }
        return best;
    }

    public static ServerRouteKind ClassifyIp(IPAddress ip) => ClassifyIpWithTables(ip, Tables.Value);

    private static ServerRouteKind ClassifyIpWithTables(IPAddress ip, GeoIpTables tables)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (!IsPublicIp(ip)) return ServerRouteKind.Unknown;
        if (!tables.Loaded) return ServerRouteKind.Unknown;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var val = BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
            if (Contains(tables.Ir4, val)) return ServerRouteKind.Tunnel;
            if (Contains(tables.Cloudflare4, val)) return ServerRouteKind.Cloudflare;
            if (Contains(tables.Fastly4, val)) return ServerRouteKind.Fastly;
            if (Contains(tables.CloudFront4, val)) return ServerRouteKind.CloudFront;
            return ServerRouteKind.Direct;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var val = BinaryPrimitives.ReadUInt128BigEndian(ip.GetAddressBytes());
            if (Contains(tables.Ir6, val)) return ServerRouteKind.Tunnel;
            if (Contains(tables.Cloudflare6, val)) return ServerRouteKind.Cloudflare;
            if (Contains(tables.Fastly6, val)) return ServerRouteKind.Fastly;
            if (Contains(tables.CloudFront6, val)) return ServerRouteKind.CloudFront;
            return ServerRouteKind.Direct;
        }

        return ServerRouteKind.Unknown;
    }

    private static bool IsPublicIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !ip.Equals(IPAddress.IPv6Any)
                && !ip.IsIPv6LinkLocal
                && !ip.IsIPv6Multicast
                && !ip.IsIPv6UniqueLocal
                && !ip.IsIPv6SiteLocal;
        }

        var b = ip.GetAddressBytes();
        // Exclude 0.x, 10.x (also ISP DNS poisoning like 10.10.34.35), 100.64/10, 127.x, 169.254/16, 172.16/12, 192.168/16, >=224
        return b[0] is not (0 or 10 or 127 or >= 224)
            && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] == 168)
            && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    private static string NormalizeHost(string? address)
    {
        var s = (address ?? string.Empty).Trim();
        if (s.Length >= 2 && s[0] == '[' && s[^1] == ']')
            s = s[1..^1];
        return s;
    }

    private static bool Contains(List<Cidr4> list, uint ip)
    {
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if ((ip & c.Mask) == c.Network) return true;
        }
        return false;
    }

    private static bool Contains(List<Cidr6> list, UInt128 ip)
    {
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if ((ip & c.Mask) == c.Network) return true;
        }
        return false;
    }

    private static GeoIpTables LoadBundledGeoIp()
    {
        var candidates = new[]
        {
            Utils.GetBinPath("geoip.dat"),
            Path.Combine(AppContext.BaseDirectory, "bin", "geoip.dat"),
            Path.Combine(AppContext.BaseDirectory, "geoip.dat")
        };

        var path = candidates.FirstOrDefault(File.Exists);
        return path is not null ? LoadFromFile(path) : new GeoIpTables();
    }

    internal static ServerRouteKind ClassifyIpFromFile(string geoIpDatPath, IPAddress ip) =>
        ClassifyIpWithTables(ip, LoadFromFile(geoIpDatPath));

    private static GeoIpTables LoadFromFile(string path)
    {
        var tables = new GeoIpTables();
        try
        {
            var data = File.ReadAllBytes(path);
            ParseGeoIpList(data, tables);
        }
        catch
        {
            // Corrupt or unreadable geoip.dat — fail gracefully
        }
        return tables;
    }

    private static void ParseGeoIpList(ReadOnlySpan<byte> data, GeoIpTables tables)
    {
        var pos = 0;
        while (pos < data.Length)
        {
            var tag = ReadVarint(data, ref pos);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 1 && wire == 2)
            {
                var len = (int)ReadVarint(data, ref pos);
                if (len < 0 || pos + len > data.Length) break;
                ParseGeoIpEntry(data.Slice(pos, len), tables);
                pos += len;
            }
            else
            {
                SkipField(data, ref pos, wire);
            }
        }
    }

    private static void ParseGeoIpEntry(ReadOnlySpan<byte> entry, GeoIpTables tables)
    {
        // Pass 1: find country_code quickly so we skip irrelevant countries without parsing their CIDRs
        string? code = null;
        var pos = 0;
        while (pos < entry.Length)
        {
            var tag = ReadVarint(entry, ref pos);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 1 && wire == 2)
            {
                var len = (int)ReadVarint(entry, ref pos);
                if (len < 0 || pos + len > entry.Length) return;
                code = Encoding.UTF8.GetString(entry.Slice(pos, len)).ToUpperInvariant();
                break;
            }
            SkipField(entry, ref pos, wire);
        }

        if (code is null) return;

        (List<Cidr4> V4, List<Cidr6> V6)? target = code switch
        {
            "IR" or "ARVAN" or "ARVANCLOUD" => (tables.Ir4, tables.Ir6),
            "CLOUDFLARE" => (tables.Cloudflare4, tables.Cloudflare6),
            "FASTLY" => (tables.Fastly4, tables.Fastly6),
            "CLOUDFRONT" => (tables.CloudFront4, tables.CloudFront6),
            _ => null
        };

        if (target is null) return;

        // Pass 2: parse CIDRs for the matched country/CDN
        pos = 0;
        while (pos < entry.Length)
        {
            var tag = ReadVarint(entry, ref pos);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 2 && wire == 2)
            {
                var len = (int)ReadVarint(entry, ref pos);
                if (len < 0 || pos + len > entry.Length) break;
                ParseCidr(entry.Slice(pos, len), target.Value.V4, target.Value.V6);
                pos += len;
            }
            else
            {
                SkipField(entry, ref pos, wire);
            }
        }
    }

    private static void ParseCidr(ReadOnlySpan<byte> cidr, List<Cidr4> v4, List<Cidr6> v6)
    {
        ReadOnlySpan<byte> ipBytes = default;
        uint prefix = 0;
        var pos = 0;
        while (pos < cidr.Length)
        {
            var tag = ReadVarint(cidr, ref pos);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 1 && wire == 2)
            {
                var len = (int)ReadVarint(cidr, ref pos);
                if (len < 0 || pos + len > cidr.Length) return;
                ipBytes = cidr.Slice(pos, len);
                pos += len;
            }
            else if (field == 2 && wire == 0)
            {
                prefix = (uint)ReadVarint(cidr, ref pos);
            }
            else
            {
                SkipField(cidr, ref pos, wire);
            }
        }

        if (ipBytes.Length == 4 && prefix <= 32)
        {
            var mask = prefix == 0 ? 0u : uint.MaxValue << (int)(32 - prefix);
            var net = BinaryPrimitives.ReadUInt32BigEndian(ipBytes) & mask;
            v4.Add(new Cidr4(net, mask));
        }
        else if (ipBytes.Length == 16 && prefix <= 128)
        {
            var mask = prefix == 0 ? UInt128.Zero : (~UInt128.Zero) << (int)(128 - prefix);
            var net = BinaryPrimitives.ReadUInt128BigEndian(ipBytes) & mask;
            v6.Add(new Cidr6(net, mask));
        }
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        var shift = 0;
        while (pos < data.Length && shift < 64)
        {
            var b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        return result;
    }

    private static void SkipField(ReadOnlySpan<byte> data, ref int pos, int wire)
    {
        switch (wire)
        {
            case 0:
                ReadVarint(data, ref pos);
                break;
            case 1:
                pos = Math.Min(data.Length, pos + 8);
                break;
            case 2:
                var len = (int)ReadVarint(data, ref pos);
                pos = len >= 0 ? Math.Min(data.Length, pos + len) : data.Length;
                break;
            case 5:
                pos = Math.Min(data.Length, pos + 4);
                break;
            default:
                pos = data.Length;
                break;
        }
    }
}
