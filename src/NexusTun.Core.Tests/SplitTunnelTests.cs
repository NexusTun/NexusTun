using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Entities;

namespace NexusTun.Core.Tests;

public class SplitTunnelTests
{
    [Test]
    public async Task FolderRegexMatchesNestedExecutablesAndEscapesParentheses()
    {
        var pattern = SplitTunnelOptions.BuildWindowsFolderRegex(@"C:\Program Files (x86)\Riot Games")!;
        await Assert.That(Regex.IsMatch(
            @"c:\program files (x86)\riot games\VALORANT\live\VALORANT-Win64-Shipping.exe", pattern)).IsTrue();
        await Assert.That(Regex.IsMatch(
            @"C:\Program Files (x86)\Riot GamesOther\app.exe", pattern)).IsFalse();
    }

    [Test]
    public async Task LegacyGamingPathsMigrateAndKillSwitchDisablesSplitTunnel()
    {
        var path = Path.GetTempFileName();
        try
        {
            var exe = Environment.ProcessPath!;
            var legacyJson = JsonSerializer.Serialize(new
            {
                AutoDns = true,
                AutoTunFallback = true,
                TunKillSwitch = false,
                Gaming = new { GamesOnly = true, Games = new[] { exe } }
            });
            await File.WriteAllTextAsync(path, legacyJson);

            var migrated = ConnectionOptions.Read(path);
            await Assert.That(migrated.SplitTunnel is { IsActive: true, Mode: SplitTunnelMode.Include }).IsTrue();
            await Assert.That(migrated.SplitTunnel!.Entries.Single().Value).IsEqualTo(exe);

            (migrated with { TunKillSwitch = true }).Write(path);
            var reloaded = ConnectionOptions.Read(path);
            await Assert.That(reloaded.TunKillSwitch).IsTrue();
            await Assert.That(reloaded.SplitTunnel!.IsActive).IsFalse();
            await Assert.That(reloaded.SplitTunnel.Entries.Length).IsEqualTo(1);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task SingboxGeneratesAndValidatesIncludeAndExcludeSplitTunnelConfigs()
    {
        var options = new SplitTunnelOptions(
            Enabled: true,
            Mode: SplitTunnelMode.Include,
            Apps:
            [
                new(SplitTunnelMatchKind.ProcessName, "Discord.exe", "Discord"),
                new(SplitTunnelMatchKind.ExactPath, @"C:\Games\Counter-Strike 2\cs2.exe", "CS2"),
                new(SplitTunnelMatchKind.Folder, @"C:\Program Files (x86)\Riot Games", "Riot Games"),
            ]);

        ServiceLib.Handler.Data.ConfigTextHandler.Init();

        foreach (var mode in new[] { SplitTunnelMode.Include, SplitTunnelMode.Exclude })
        {
            var spec = (options with { Mode = mode }).ToCoreSpec()!;
            var cfg = JsonUtils.DeepCopy(ServiceLib.Handler.Data.ConfigState.Instance.Current)!;
            TunAutoPilot.ApplyProfileToConfig(cfg, new("test", "test", true, "mixed", 1408, true, true, false));
            new SmartDnsManager().ApplyCoreAntiCensorshipDns(cfg);

            var rawSs = "ss://" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("aes-128-gcm:password123")) + "@198.51.100.10:8388#SplitTest";
            var node = ServiceLib.Handler.Fmt.FmtHandler.ResolveConfig(rawSs, out _)!;
            node.CoreType = ECoreType.sing_box;

            var ctx = new CoreConfigContext
            {
                Node = node,
                RunCoreType = ECoreType.sing_box,
                AppConfig = cfg,
                IsTunEnabled = true,
                SimpleDnsItem = cfg.SimpleDNSItem,
                AllProxiesMap = [],
                ProtectDomainList = [],
                ProtectCoreTypeList = [],
                IsWindows = true,
                SplitTunnel = spec,
                RoutingItem = new RoutingItem { Remarks = "Test", RuleSet = "[]" }
            };

            var tmpJson = Path.Combine(Path.GetTempPath(), $"nexustun_split_{mode}_{Guid.NewGuid():N}.json");
            try
            {
                var gen = await CoreConfigHandler.GenerateClientConfig(ctx, tmpJson);
                await Assert.That(gen.Success).IsTrue();

                var rawJson = await File.ReadAllTextAsync(tmpJson);
                using var doc = JsonDocument.Parse(rawJson);
                var rules = doc.RootElement.GetProperty("route").GetProperty("rules").EnumerateArray().ToArray();

                var sniffIdx = Array.FindIndex(rules, r => r.TryGetProperty("action", out var a) && a.GetString() == "sniff");
                var nameIdx = Array.FindIndex(rules, r => r.TryGetProperty("process_name", out var pn)
                    && pn.EnumerateArray().Any(x => x.GetString() == "Discord.exe"));
                var regexIdx = Array.FindIndex(rules, r => r.TryGetProperty("process_path_regex", out _));

                await Assert.That(sniffIdx >= 0 && nameIdx > sniffIdx && regexIdx > sniffIdx).IsTrue();

                var expectedOutbound = mode == SplitTunnelMode.Exclude ? Global.DirectTag : Global.ProxyTag;
                await Assert.That(rules[nameIdx].GetProperty("outbound").GetString()).IsEqualTo(expectedOutbound);
                await Assert.That(rules[regexIdx].GetProperty("outbound").GetString()).IsEqualTo(expectedOutbound);

                // Validate against real sing-box binary if present in repo workspace
                var sboxCandidate = Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory, "..", "..", "..", "..", "NexusTun.Desktop", "bin_assets", "sing_box", "sing-box.exe"));
                if (File.Exists(sboxCandidate))
                {
                    // Rewrite any relative rule_set paths to absolute srss folder so sing-box check succeeds from temp dir
                    var srssDir = Path.Combine(Path.GetDirectoryName(sboxCandidate)!, "..", "srss").Replace("\\", "\\\\");
                    var checkJson = rawJson.Replace("\"srss\\\\", $"\"{srssDir}\\\\");
                    await File.WriteAllTextAsync(tmpJson, checkJson);

                    using var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = sboxCandidate,
                        Arguments = $"check -c \"{tmpJson}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true
                    })!;
                    var err = await proc.StandardError.ReadToEndAsync();
                    await proc.WaitForExitAsync();
                    if (proc.ExitCode != 0)
                        throw new InvalidOperationException($"sing-box check failed ({mode}): {err}");
                }
            }
            finally
            {
                File.Delete(tmpJson);
            }
        }
    }
}
