using System.Net.NetworkInformation;

namespace NexusTun.Core;

// Only interfaces which came up during our TUN attempt can belong to us.
// Keep failed attempts until those adapters really go down, even without IPv4.
internal sealed class TunAdapterTracker
{
    private readonly HashSet<string> _baseline = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _observed = new(StringComparer.OrdinalIgnoreCase);
    private bool _tracking;

    private static NetworkInterface[] Active() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up).ToArray();

    internal void Begin() => Begin(Active().Select(n => n.Id));
    internal void Begin(IEnumerable<string> active)
    {
        _baseline.Clear();
        _baseline.UnionWith(active);
        _observed.IntersectWith(_baseline);
        _tracking = true;
    }

    internal bool Observe(string id, string name)
    {
        if (!_tracking || _baseline.Contains(id) ||
            !(name.Equals("singbox_tun", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("xray_tun", StringComparison.OrdinalIgnoreCase))) return false;
        _observed.Add(id);
        return true;
    }

    internal NetworkInterface? Find()
    {
        if (!_tracking) return null;
        NetworkInterface? first = null;
        foreach (var adapter in Active())
            if (Observe(adapter.Id, adapter.Name)) first ??= adapter;
        return first;
    }

    internal bool AllDown()
    {
        var active = Active();
        foreach (var adapter in active) Observe(adapter.Id, adapter.Name);
        return AllDown(active.Select(n => n.Id));
    }

    internal bool AllDown(IEnumerable<string> active)
    {
        _observed.IntersectWith(active);
        if (_observed.Count != 0) return false;
        _tracking = false;
        return true;
    }
}
