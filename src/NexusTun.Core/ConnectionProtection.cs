using System.Security.Cryptography;
using System.Text.Json;

namespace NexusTun.Core;

internal static class ConnectionProtection
{
    // Fingerprint the effective core rules, independent of UI labels, icons and order.
    internal static string Policy(SplitTunnelOptions? split)
    {
        if (split is not { IsActive: true }) return "";
        if (!Enum.IsDefined(split.Mode) || split.Entries.Any(entry => entry == null ||
                (split with { Apps = [entry] }).ToCoreSpec() == null)) return "invalid";
        var spec = split.ToCoreSpec()!;
        static string[] Sorted(IEnumerable<string> values) =>
            values.Select(v => v.ToUpperInvariant()).Order(StringComparer.Ordinal).ToArray();
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            spec.IsExclude,
            Names = Sorted(spec.ProcessNames),
            Paths = Sorted(spec.ProcessPaths),
            Folders = Sorted(spec.ProcessPathRegexes)
        })));
    }

    internal static bool Matches(UpdateReconnect request, string id, bool tun, bool gaming, bool kill, SplitTunnelOptions? split)
    {
        if (!tun) split = null;
        return request == UpdateReconnect.Create(true, id, tun, gaming, tun && !gaming && kill, Policy(split));
    }
}
