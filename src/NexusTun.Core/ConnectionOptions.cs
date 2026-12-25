using System.Text.Json;
using ServiceLib.Common;

namespace NexusTun.Core;

public sealed record ConnectionOptions(bool AutoDns = true, bool AutoTunFallback = true, GamingOptions? Gaming = null, bool TunKillSwitch = false)
{
    private static string OptionsPath => Utils.GetConfigPath("nexustun_options.json");

    public static ConnectionOptions Load() => Read(OptionsPath);
    public void Save() => Write(OptionsPath);

    internal static ConnectionOptions Read(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<ConnectionOptions>(File.ReadAllText(path)) ?? new()
        : new();

    internal void Write(string path)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}
