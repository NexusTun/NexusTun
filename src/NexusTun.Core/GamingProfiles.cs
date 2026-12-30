using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Manager;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

public sealed record GamingOptions(
    bool AutoCore = true, bool AutoMtu = true, bool NativeUdp = true,
    bool GamesOnly = false, string[]? Games = null, bool LimitWindows = false,
    bool Remember = true, bool Calibrate = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] Paths => GamesOnly ? Games ?? [] : [];

    public void Validate()
    {
        if (GamesOnly && (Paths.Length == 0 || Paths.Any(path =>
            !Path.IsPathFullyQualified(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))))
            throw new InvalidOperationException(AppLanguage.T(
                "برای تونل اختصاصی، فایل اجرایی معتبر بازی را انتخاب کنید.",
                "Select a valid game executable for dedicated tunneling."));
    }
}

public sealed class GamingQuality
{
    private readonly Queue<int> _samples = new();
    public void Add(int milliseconds)
    {
        if (_samples.Count == 30) _samples.Dequeue();
        _samples.Enqueue(milliseconds);
    }

    public int Count => _samples.Count;
    public int Failures => _samples.Count(x => x <= 0);
    public int SuccessRate => Count == 0 ? 0 : (Count - Failures) * 100 / Count;
    public bool HasJitter => _samples.Zip(_samples.Skip(1)).Any(pair => pair.First > 0 && pair.Second > 0);
    public double Jitter => _samples.Zip(_samples.Skip(1))
        .Where(pair => pair.First > 0 && pair.Second > 0)
        .Select(pair => (double)Math.Abs(pair.First - pair.Second)).DefaultIfEmpty().Average();

    public int Spikes
    {
        get
        {
            var sorted = _samples.Where(x => x > 0).Order().ToArray();
            if (sorted.Length < 3) return 0;
            var median = sorted[(sorted.Length - 1) / 2];
            return sorted.Count(x => x >= median + Math.Max(40, median / 2));
        }
    }

    public double Cost => _samples.Where(x => x > 0).DefaultIfEmpty(4000).Average()
        + Jitter * 2 + Spikes * 50 + (100 - SuccessRate) * 10;
}

public sealed record GamingProfile(ECoreType Core, string Stack, int Mtu)
{
    public string Label => $"{(Core == ECoreType.sing_box ? "sing-box" : Core)} · {Stack} · MTU {Mtu}";
}

internal sealed record GamingMemory(GamingProfile Profile, double Cost, DateTime Updated);

internal static class GamingProfiles
{
    public static string NetworkKey(ProfileItem node, GamingOptions options)
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 &&
            n.Name is not ("singbox_tun" or "xray_tun") && n.GetIPProperties().GatewayAddresses.Count > 0);
        var properties = nic?.GetIPProperties();
        var gateway = properties?.GatewayAddresses.FirstOrDefault()?.Address;
        var network = $"{nic?.Id}|{gateway}|{properties?.DnsSuffix}|{properties?.UnicastAddresses.FirstOrDefault()?.Address}";
        var identity = $"{network}|{node.IndexId}|{node.Subid}|{node.Address}|{node.Port}|{node.ConfigType}|{options.AutoCore}|{options.AutoMtu}|{options.NativeUdp}|{string.Join('|', options.Paths)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string FileName(string key) => Utils.GetConfigPath($"nexustun_game_{key}.json");

    public static GamingMemory? Load(string key)
    {
        try
        {
            var path = FileName(key);
            if (!File.Exists(path)) return null;
            var item = JsonSerializer.Deserialize<GamingMemory>(File.ReadAllText(path));
            return item?.Updated > DateTime.UtcNow.AddDays(-7) ? item : null;
        }
        catch (Exception ex) { Logging.SaveLog("Gaming.Load", ex); return null; }
    }

    public static void Save(string key, GamingProfile profile, double cost)
    {
        try
        {
            var path = FileName(key);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new GamingMemory(profile, cost, DateTime.UtcNow)));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) { Logging.SaveLog("Gaming.Save", ex); }
    }

    public static List<GamingProfile> Candidates(ProfileItem node, GamingOptions options, int mtu, string stack)
    {
        var configured = AppManager.Instance.GetCoreType(node, node.ConfigType);
        var cores = new List<ECoreType> { configured };
        if (options.AutoCore && node.ConfigType == EConfigType.Shadowsocks)
        {
            var method = node.GetProtocolExtra().SsMethod;
            if (Global.SsSecuritiesInSingbox.Contains(method)) cores.Add(ECoreType.sing_box);
            if (Global.SsSecuritiesInXray.Contains(method)) cores.Add(ECoreType.Xray);
        }
        var profiles = new List<GamingProfile>();
        foreach (var core in cores.Distinct())
        {
            if (core is not (ECoreType.Xray or ECoreType.sing_box)) continue;
            var preferred = options.AutoCore ? (core == ECoreType.Xray ? "mixed" : "system") : stack;
            profiles.Add(new(core, preferred, options.AutoMtu ? 1408 : mtu));
            if (options.AutoMtu) profiles.Add(new(core, preferred, 1280));
            if (options.AutoCore) profiles.Add(new(core, "gvisor", options.AutoMtu ? 1360 : mtu));
        }
        return profiles.Distinct().ToList();
    }
}
