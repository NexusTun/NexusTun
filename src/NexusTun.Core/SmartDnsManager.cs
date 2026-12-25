using Microsoft.Win32;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using ServiceLib.Common;
using ServiceLib.Models.Configs;

namespace NexusTun.Core;

public sealed record NicDnsBackup(
    string InterfaceName,
    bool WasDhcp,
    List<string> OriginalDnsServers,
    DateTime SavedAtUtc, string? InterfaceId = null);

public sealed class SmartDnsManager
{
    public const string DefaultDirectDns = EndpointDns.Foreign + "," + EndpointDns.Domestic;
    public const string DefaultRemoteDns = "https://dns.google/dns-query,https://cloudflare-dns.com/dns-query,8.8.8.8,1.1.1.1";
    public const string DefaultBootstrapDns = "8.8.8.8";
    private static readonly string[] WindowsNicDnsChain = DefaultDirectDns.Split(',');

    private static readonly string RollbackFile = Utils.GetConfigPath("nexustun_network_rollback.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public void ApplyCoreAntiCensorshipDns(Config config)
    {
        config.SimpleDNSItem.DirectDNS = DefaultDirectDns;
        config.SimpleDNSItem.RemoteDNS = DefaultRemoteDns;
        config.SimpleDNSItem.BootstrapDNS = DefaultBootstrapDns;
    }

    private static string[] ReadManualDns(string id)
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}")
            ?? throw new IOException("Network interface settings unavailable.");
        var servers = (key.GetValue("NameServer") as string ?? "")
            .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!servers.All(IsValidIpv4)) throw new InvalidDataException("Invalid interface DNS settings.");
        return servers;
    }

    public async Task<bool> ApplyWindowsNicDnsAsync(CancellationToken ct = default)
    {
        if (!Utils.IsAdministrator() || File.Exists(RollbackFile)) return false;
        try
        {
            var nic = FindPrimaryActiveInterface();
            if (nic is null) return false;
            // DHCP for the IP address and automatic DNS are independent Windows settings.
            var manual = ReadManualDns(nic.Id);
            var backup = new NicDnsBackup(nic.Name, manual.Length == 0, [.. manual], DateTime.UtcNow, nic.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(RollbackFile)!);
            await File.WriteAllTextAsync(RollbackFile + ".tmp", JsonSerializer.Serialize(backup, JsonOpts), ct);
            File.Move(RollbackFile + ".tmp", RollbackFile);
            await SetDnsAsync(nic.Name, WindowsNicDnsChain, ct);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Logging.SaveLog("SmartDnsManager.ApplyWindowsNicDnsAsync", ex);
            return false;
        }
    }

    public async Task<bool> RestoreNetworkIfDirtyAsync(CancellationToken ct = default)
    {
        var proxyOk = WindowsProxyBackup.TryRestore();
        var dnsOk = await RestoreBackupAsync(RollbackFile, Utils.IsAdministrator(), async backup =>
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => backup.InterfaceId is null
                ? n.Name == backup.InterfaceName
                : string.Equals(n.Id, backup.InterfaceId, StringComparison.OrdinalIgnoreCase));
            if (nic is null) return;
            List<string> expected = backup.WasDhcp ? [] : backup.OriginalDnsServers;
            await SetDnsAsync(nic.Name, expected, ct);
            if (!ReadManualDns(nic.Id).SequenceEqual(expected))
                throw new IOException("Windows DNS settings did not match the saved configuration.");
        });
        return proxyOk && dnsOk;
    }

    internal static async Task<bool> RestoreBackupAsync(string path, bool elevated, Func<NicDnsBackup, Task> restore)
    {
        if (!File.Exists(path)) return true;
        if (!elevated) return false;
        try
        {
            var backup = JsonSerializer.Deserialize<NicDnsBackup>(await File.ReadAllTextAsync(path));
            if (backup is null || string.IsNullOrWhiteSpace(backup.InterfaceName)
                || (!backup.WasDhcp && (backup.OriginalDnsServers is not { Count: > 0 }
                    || !backup.OriginalDnsServers.All(IsValidIpv4)))) return false;
            await restore(backup);
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SmartDnsManager.RestoreNetworkIfDirtyAsync", ex);
            return false;
        }
    }

    private static async Task SetDnsAsync(string name, IReadOnlyList<string> servers, CancellationToken ct)
    {
        if (servers.Count == 0)
            await RunNetshArgsAsync(["interface", "ipv4", "set", "dnsservers", $"name={name}", "source=dhcp"], ct);
        else
        {
            await RunNetshArgsAsync(["interface", "ipv4", "set", "dnsservers", $"name={name}", "static", servers[0], "primary", "validate=no"], ct);
            for (int i = 1; i < servers.Count; i++)
                await RunNetshArgsAsync(["interface", "ipv4", "add", "dnsservers", $"name={name}", servers[i], $"index={i+1}", "validate=no"], ct);
        }
        await RunProcessArgsAsync("ipconfig.exe", ["/flushdns"], ct);
    }

    private static NetworkInterface? FindPrimaryActiveInterface()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                     && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
                     && !n.Name.Contains("wintun", StringComparison.OrdinalIgnoreCase)
                     && !n.Description.Contains("wintun", StringComparison.OrdinalIgnoreCase)
                     && !n.Description.Contains("sing-tun", StringComparison.OrdinalIgnoreCase)
                     && !n.Description.Contains("xray", StringComparison.OrdinalIgnoreCase)
                     && !n.Description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
                     && !n.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(n => n.GetIPProperties().GatewayAddresses
                .Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)));
    }

    private static bool IsValidIpv4(string? ipText) =>
        !string.IsNullOrWhiteSpace(ipText) &&
        IPAddress.TryParse(ipText.Trim(), out var addr) &&
        addr.AddressFamily == AddressFamily.InterNetwork;

    private static Task RunNetshArgsAsync(IEnumerable<string> args, CancellationToken ct) =>
        RunProcessArgsAsync("netsh.exe", args, ct);

    private static async Task RunProcessArgsAsync(string fileName, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = new Process { StartInfo = psi };
        ct.ThrowIfCancellationRequested();
        proc.Start();
        // Finish the current mutation before rollback begins.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try { await proc.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            if (!proc.HasExited) proc.Kill();
            await proc.WaitForExitAsync();
            throw new TimeoutException(fileName);
        }
        if (proc.ExitCode != 0) throw new IOException($"{fileName} exited with {proc.ExitCode}");
        ct.ThrowIfCancellationRequested();
    }
}
