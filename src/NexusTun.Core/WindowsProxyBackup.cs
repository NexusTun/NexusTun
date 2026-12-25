using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using ServiceLib.Common;

namespace NexusTun.Core;

internal static class WindowsProxyBackup
{
    private const string SettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private static readonly string[] SettingsNames = ["ProxyEnable", "ProxyServer", "ProxyOverride", "AutoConfigURL", "AutoDetect"];
    private static string BackupPath => Utils.GetConfigPath("nexustun_proxy_rollback.json");

    internal sealed record Value(RegistryValueKind Kind, JsonElement Data);
    internal sealed record Snapshot(Dictionary<string, Value> Settings, Dictionary<string, Value> Connections);

    internal static void Save()
    {
        var path = BackupPath;
        if (File.Exists(path)) return;

        using var settings = Registry.CurrentUser.OpenSubKey(SettingsPath)
            ?? throw new IOException("Windows proxy settings are unavailable.");
        using var connections = settings.OpenSubKey("Connections");
        var snapshot = new Snapshot(ReadValues(settings, SettingsNames),
            connections is null ? [] : ReadValues(connections, BinaryNames(connections)));
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(snapshot));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    internal static bool TryRestore()
    {
        var path = BackupPath;
        if (!File.Exists(path)) return true;

        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Missing proxy backup.");
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsPath, writable: true)
                ?? throw new IOException("Windows proxy settings are unavailable.");
            using var connections = settings.CreateSubKey("Connections");
            RestoreValues(settings, SettingsNames, snapshot.Settings);
            RestoreValues(connections, [.. BinaryNames(connections), .. snapshot.Connections.Keys], snapshot.Connections);
            _ = InternetSetOption(0, 39, 0, 0); // INTERNET_OPTION_SETTINGS_CHANGED
            _ = InternetSetOption(0, 37, 0, 0); // INTERNET_OPTION_REFRESH
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTun.RestoreProxy", ex);
            return false;
        }
    }

    private static string[] BinaryNames(RegistryKey key) =>
        key.GetValueNames().Where(name => key.GetValueKind(name) == RegistryValueKind.Binary).ToArray();

    private static Dictionary<string, Value> ReadValues(RegistryKey key, IEnumerable<string> names)
    {
        var values = new Dictionary<string, Value>();
        foreach (var name in names)
        {
            var data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (data is not null)
                values.Add(name, new Value(key.GetValueKind(name), JsonSerializer.SerializeToElement(data)));
        }
        return values;
    }

    private static void RestoreValues(RegistryKey key, IEnumerable<string> names, Dictionary<string, Value> values)
    {
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!values.TryGetValue(name, out var value))
            {
                key.DeleteValue(name, throwOnMissingValue: false);
                continue;
            }

            object data = value.Kind switch
            {
                RegistryValueKind.Binary => value.Data.GetBytesFromBase64(),
                RegistryValueKind.DWord => value.Data.GetInt32(),
                RegistryValueKind.QWord => value.Data.GetInt64(),
                RegistryValueKind.MultiString => value.Data.Deserialize<string[]>()!,
                RegistryValueKind.String or RegistryValueKind.ExpandString => value.Data.GetString()!,
                _ => throw new InvalidDataException("Unsupported proxy registry value."),
            };
            key.SetValue(name, data, value.Kind);
        }
    }

    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(nint handle, int option, nint buffer, int length);
}

