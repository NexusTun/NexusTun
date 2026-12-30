using System.Net.NetworkInformation;

namespace NexusTun.Core;

// Snapshot immediately before the installer stops the cores. No connection
// attempt depends on adapter identity or on a previous shutdown snapshot.
internal sealed class TunAdapterTracker
{
    private readonly HashSet<string> _unrelated = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _observed = new(StringComparer.OrdinalIgnoreCase);

    private static (string Id, string Name)[] Active() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up).Select(n => (n.Id, n.Name)).ToArray();

    internal static TunAdapterTracker CaptureForUpdate(bool tunActive) => new(tunActive, Active());

    internal TunAdapterTracker(bool tunActive, IEnumerable<(string Id, string Name)> active)
    {
        // A proxy-only installation must not wait on another client's existing TUN.
        foreach (var (id, name) in active)
            if (IsTun(name)) (tunActive ? _observed : _unrelated).Add(id);
    }

    private static bool IsTun(string name) =>
        name.Equals("singbox_tun", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("xray_tun", StringComparison.OrdinalIgnoreCase);

    internal bool AllDown() => AllDown(Active());

    internal bool AllDown((string Id, string Name)[] active)
    {
        _observed.IntersectWith(active.Select(n => n.Id));
        _unrelated.IntersectWith(active.Select(n => n.Id));
        foreach (var (id, name) in active)
            if (IsTun(name) && !_unrelated.Contains(id)) _observed.Add(id);
        return _observed.Count == 0;
    }
}
