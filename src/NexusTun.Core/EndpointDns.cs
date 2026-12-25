using System.Globalization;
using System.Net;
using System.Net.Sockets;
using ServiceLib.Enums;
using ServiceLib.Manager;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

internal static class EndpointDns
{
    internal const string Foreign = "8.8.8.8,8.8.4.4,1.1.1.1";
    internal const string Domestic = "178.22.122.100,185.51.200.2,78.157.42.100,78.157.42.101,217.218.127.127,217.218.155.155";

    internal static async Task<string?> ResolveAsync(ProfileItem node, bool ipv6, CancellationToken ct,
        Func<string, string, bool, CancellationToken, Task<List<IPAddress>>>? query = null)
    {
        var host = node.Address?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(host) || IPAddress.TryParse(host.Trim('[', ']'), out _)
            || Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.')
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || node.ConfigType is EConfigType.Custom or EConfigType.Outbound or EConfigType.PolicyGroup or EConfigType.ProxyChain)
            return null;

        var domain = new IdnMapping().GetAscii(host);
        query ??= (server, name, v6, token) =>
            new EndpointResolveManager.UdpDnsResolver(new IPEndPoint(IPAddress.Parse(server), 53))
                .ResolveAsync(name, v6, token);

        foreach (var group in new[] { Foreign, Domestic })
        {
            ct.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var token = timeout.Token;
            async Task<IPAddress?> TryServer(string server, bool v6)
            {
                try
                {
                    var answers = await query(server, domain, v6, token).WaitAsync(token);
                    return answers.FirstOrDefault(IsUsable);
                }
                catch (Exception) { return null; } // A single resolver failure cannot abort the tier.
            }

            var pending = group.Split(',').SelectMany(server => ipv6
                ? new[] { TryServer(server, false), TryServer(server, true) }
                : new[] { TryServer(server, false) }).ToList();
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                var ip = await done;
                ct.ThrowIfCancellationRequested();
                if (ip is null) continue;
                timeout.Cancel();
                // GetProfileItem returns a fresh SQLite row. Never persist the transient address.
                var transport = node.GetTransportExtra();
                if (string.IsNullOrWhiteSpace(node.Sni) &&
                    (node.StreamSecurity is "tls" or "reality" || node.ConfigType is EConfigType.Trojan
                        or EConfigType.Hysteria2 or EConfigType.TUIC or EConfigType.Anytls or EConfigType.Naive or EConfigType.MASQUE))
                    node.Sni = domain;
                var authority = string.IsNullOrWhiteSpace(node.Sni) ? domain : node.Sni;
                if (node.GetNetwork() is "ws" or "httpupgrade" or "xhttp" && string.IsNullOrWhiteSpace(transport.Host))
                    node.SetTransportExtra(transport with { Host = authority });
                if (node.GetNetwork() == "grpc" && string.IsNullOrWhiteSpace(transport.GrpcAuthority))
                    node.SetTransportExtra(transport with { GrpcAuthority = authority });
                node.Address = ip.ToString();
                return group == Foreign ? AppLanguage.T("خارجی", "Foreign") : AppLanguage.T("داخلی", "Domestic");
            }
        }
        return AppLanguage.T("هسته", "Core");
    }

    private static bool IsUsable(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !ip.Equals(IPAddress.IPv6Any) && !ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast && !ip.IsIPv6UniqueLocal;
        return b[0] is not (0 or 10 or >= 224)
            && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] == 168)
            && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 100 && b[1] is >= 64 and <= 127);
    }
}
