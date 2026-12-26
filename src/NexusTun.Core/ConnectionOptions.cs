using System.Text.Json;
using ServiceLib.Common;

namespace NexusTun.Core;

public sealed record ConnectionOptions(
    bool AutoDns = true,
    bool AutoTunFallback = true,
    GamingOptions? Gaming = null,
    bool TunKillSwitch = false,
    SplitTunnelOptions? SplitTunnel = null,
    string? Language = null,
    bool StarPromptDismissed = false)
{
    private static string OptionsPath => Utils.GetConfigPath("nexustun_options.json");

    public static ConnectionOptions Load() => Read(OptionsPath);
    public void Save() => Write(OptionsPath);

    internal static ConnectionOptions Read(string path)
    {
        if (!File.Exists(path)) return new();
        var loaded = JsonSerializer.Deserialize<ConnectionOptions>(File.ReadAllText(path)) ?? new();
        if (loaded.SplitTunnel is null && loaded.Gaming is { Games: { Length: > 0 } legacyGames })
        {
            var migrated = legacyGames
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => new SplitTunnelApp(SplitTunnelMatchKind.ExactPath, p, Path.GetFileNameWithoutExtension(p), p))
                .DistinctBy(a => a.NormalizedKey)
                .ToArray();
            if (migrated.Length > 0)
            {
                loaded = loaded with
                {
                    SplitTunnel = new SplitTunnelOptions(
                        Enabled: loaded.Gaming.GamesOnly && !loaded.TunKillSwitch,
                        Mode: SplitTunnelMode.Include,
                        Apps: migrated)
                };
            }
        }
        if (loaded.TunKillSwitch && loaded.SplitTunnel is { Enabled: true })
        {
            loaded = loaded with { SplitTunnel = loaded.SplitTunnel with { Enabled = false } };
        }
        return loaded;
    }

    internal void Write(string path)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}
