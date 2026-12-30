using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NexusTun.Core.Tests;

public class UpdateServiceTests
{
    private const string SampleSha = "cad6de07e9dd7592a50c112b98d7c19a7484968523c02a41f7d900dbb9db2f66";

    [Test]
    public async Task ParseReleaseJsonReadsAssetDigestAndReleaseNotes()
    {
        var json = $$"""
        {
          "tag_name": "v0.5.0",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/NexusTun/NexusTun/releases/tag/v0.5.0",
          "body": "## What's New\n- **In-App Updater**: One-click update.\n## Installation / Upgrade\n1. Extract zip.\n## Checksum (SHA-256)\n{{SampleSha}}  NexusTun-v0.5.0-Portable-win-x64.zip",
          "assets": [
            {
              "name": "NexusTun-v0.5.0-Portable-win-x64.zip",
              "size": 136314880,
              "digest": "sha256:{{SampleSha}}",
              "browser_download_url": "https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun-v0.5.0-Portable-win-x64.zip"
            }
          ]
        }
        """;

        var result = NexusTunUpdateService.ParseReleaseJson(json, "0.4.1");
        await Assert.That(result).IsNotNull();
        await Assert.That(result!.HasUpdate).IsTrue();
        await Assert.That(result.LatestVersion).IsEqualTo("0.5.0");
        await Assert.That(result.CanAutoUpdate).IsTrue();
        await Assert.That(result.AssetFileName).IsEqualTo("NexusTun-v0.5.0-Portable-win-x64.zip");
        await Assert.That(result.AssetSizeBytes).IsEqualTo(136314880L);
        await Assert.That(result.ExpectedSha256).IsEqualTo(SampleSha);
        await Assert.That(result.ReleaseNotes).Contains("In-App Updater");
        await Assert.That(result.ReleaseNotes).DoesNotContain("Checksum");
    }

    [Test]
    public async Task ParseReleaseJsonFallsBackToBodyChecksumWhenDigestMissing()
    {
        var json = $$"""
        {
          "tag_name": "v0.5.0",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/NexusTun/NexusTun/releases/tag/v0.5.0",
          "body": "Notes here\n\n{{SampleSha.ToUpperInvariant()}}  NexusTun-v0.5.0-Portable-win-x64.zip",
          "assets": [
            {
              "name": "NexusTun-v0.5.0-Portable-win-x64.zip",
              "size": 1024,
              "browser_download_url": "https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun-v0.5.0-Portable-win-x64.zip"
            }
          ]
        }
        """;

        var result = NexusTunUpdateService.ParseReleaseJson(json, "0.4.1");
        await Assert.That(result).IsNotNull();
        await Assert.That(result!.CanAutoUpdate).IsTrue();
        await Assert.That(result.ExpectedSha256).IsEqualTo(SampleSha);
    }

    [Test]
    public async Task UrlAllowlistRejectsUntrustedHostsAndHttpDowngrade()
    {
        await Assert.That(NexusTunSelfUpdater.IsAllowedInitialDownloadUrl(
            "https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun-v0.5.0-Portable-win-x64.zip")).IsTrue();
        await Assert.That(NexusTunSelfUpdater.IsAllowedInitialDownloadUrl(
            "http://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun.zip")).IsFalse();
        await Assert.That(NexusTunSelfUpdater.IsAllowedInitialDownloadUrl(
            "https://github.com/OtherUser/NexusTun/releases/download/v0.5.0/NexusTun.zip")).IsFalse();
        await Assert.That(NexusTunSelfUpdater.IsAllowedInitialDownloadUrl(
            "https://evil.example/NexusTun.zip")).IsFalse();

        await Assert.That(NexusTunSelfUpdater.IsAllowedRedirectUri(
            new Uri("https://objects.githubusercontent.com/github-production-release-asset/file.zip"))).IsTrue();
        await Assert.That(NexusTunSelfUpdater.IsAllowedRedirectUri(
            new Uri("https://release-assets.githubusercontent.com/file.zip"))).IsTrue();
        await Assert.That(NexusTunSelfUpdater.IsAllowedRedirectUri(
            new Uri("https://github.com/other/project/releases/download/v1/file.zip"))).IsFalse();
        await Assert.That(NexusTunSelfUpdater.IsAllowedRedirectUri(
            new Uri("https://release-assets.githubusercontent.com:8443/file.zip"))).IsFalse();
        await Assert.That(NexusTunSelfUpdater.IsAllowedRedirectUri(
            new Uri("https://evil.example/file.zip"))).IsFalse();
        await Assert.That(NexusTunSelfUpdater.IsAllowedRedirectUri(
            new Uri("http://objects.githubusercontent.com/file.zip"))).IsFalse();
    }

    [Test]
    public async Task ExtractRejectsZipSlipTraversalAndPreservesGuiConfigsOnApply()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"nexustun-upd-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1) Malicious Zip Slip archive must be rejected
            var badZip = Path.Combine(tempRoot, "bad.zip");
            using (var archive = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../escape.txt");
                using var sw = new StreamWriter(entry.Open());
                sw.Write("malicious");
            }

            var badStage = Path.Combine(tempRoot, "bad-stage");
            using var badInput = File.OpenRead(badZip);
            await Assert.That(() => UpdateFiles.ReadArchive(badInput, badStage, default))
                .Throws<InvalidDataException>();

            // 2) Valid archive extracts cleanly, SHA-256 matches, and Apply preserves guiConfigs/
            var goodZip = Path.Combine(tempRoot, "good.zip");
            using (var archive = ZipFile.Open(goodZip, ZipArchiveMode.Create))
            {
                var exeEntry = archive.CreateEntry("NexusTun.exe");
                using (var sw = new StreamWriter(exeEntry.Open())) sw.Write("NEW-EXE-V050");

                var binEntry = archive.CreateEntry("bin/xray.exe");
                using (var sw = new StreamWriter(binEntry.Open())) sw.Write("NEW-XRAY");
            }

            var expectedSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(goodZip))).ToLowerInvariant();
            using var verification = File.OpenRead(goodZip);
            var computedSha = await NexusTunSelfUpdater.VerifyPackageAsync(verification, expectedSha, default);
            await Assert.That(computedSha).IsEqualTo(expectedSha.ToUpperInvariant());

            using var input = File.OpenRead(goodZip);
            var plan = UpdateFiles.ReadArchive(input, Path.Combine(tempRoot, "payload"), default);

            var appDir = Path.Combine(tempRoot, "app-dir");
            Directory.CreateDirectory(Path.Combine(appDir, "guiConfigs"));
            Directory.CreateDirectory(Path.Combine(appDir, "bin"));
            await File.WriteAllTextAsync(Path.Combine(appDir, "NexusTun.exe"), "OLD-EXE-V041");
            await File.WriteAllTextAsync(Path.Combine(appDir, "bin", "xray.exe"), "OLD-XRAY");
            await File.WriteAllTextAsync(Path.Combine(appDir, "guiConfigs", "user_subs.db"), "KEEP-ME-SAFE");

            Directory.CreateDirectory(Path.Combine(appDir, "guiLogs"));
            var log = Path.Combine(appDir, "guiLogs", "latest.log");
            File.WriteAllText(log, "previous log");
            new UpdateTransaction(appDir, tempRoot).Apply(plan, () => true);
            await Assert.That(File.ReadAllText(log)).IsEqualTo("previous log");

            await Assert.That(await File.ReadAllTextAsync(Path.Combine(appDir, "NexusTun.exe"))).IsEqualTo("NEW-EXE-V050");
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(appDir, "bin", "xray.exe"))).IsEqualTo("NEW-XRAY");
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(appDir, "guiConfigs", "user_subs.db"))).IsEqualTo("KEEP-ME-SAFE");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Test]
    public async Task HealthFailureRestoresOldFilesAndRemovesAddedFiles()
    {
        using var sandbox = new Sandbox();
        var tx = new UpdateTransaction(sandbox.App, sandbox.Work);
        var plan = sandbox.Prepare();
        var ran = false;
        await Assert.That(() => tx.Apply(plan, () =>
        {
            ran = File.ReadAllText(Path.Combine(sandbox.App, "NexusTun.exe")) == "new";
            return false;
        })).Throws<InvalidOperationException>();
        await Assert.That(ran).IsTrue();
        await Assert.That(File.Exists(tx.Journal)).IsFalse();
        await sandbox.AssertRestored();
    }

    [Test]
    public async Task FailedMidInstallRestoresAlreadyReplacedCore()
    {
        using var sandbox = new Sandbox();
        var plan = sandbox.Prepare();
        // Force a failure after the first two replacements, before replacing the executable.
        File.WriteAllText(Path.Combine(sandbox.App, "bin", "blocked"), "obstruction");
        plan["bin/blocked/file.dat"] = sandbox.Stage("bin/blocked/file.dat");
        var tx = new UpdateTransaction(sandbox.App, sandbox.Work);
        await Assert.That(() => tx.Apply(plan, () => true)).Throws<IOException>();
        await sandbox.AssertRestored();
    }

    [Test]
    public async Task ChangedStagingCannotBeInstalled()
    {
        using var sandbox = new Sandbox();
        var plan = sandbox.Prepare();
        File.WriteAllText(Path.Combine(sandbox.Work, "payload", "NexusTun.exe"), "changed");
        var tx = new UpdateTransaction(sandbox.App, sandbox.Work);
        await Assert.That(() => tx.Apply(plan, () => true)).Throws<InvalidDataException>();
        await sandbox.AssertRestored();
    }

    [Test]
    public async Task RejectsDataPathsAndWindowsAliases()
    {
        foreach (var name in new[] { "guiConfigs/user.db", "guiLogs/a.log", "bin/../guiLogs/a", "bin/file:stream", "bin/CON", "bin/a.", "bin//x" })
            await Assert.That(() => UpdateFiles.Under(Path.GetTempPath(), name)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task PackageChoiceDependsOnCompleteBinAndVerifiedAsset()
    {
        using var sandbox = new Sandbox();
        object Asset(string kind, string? digest) => new
        {
            name = $"NexusTun-{kind}-win-x64.zip", digest,
            browser_download_url = $"https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun-{kind}-win-x64.zip"
        };
        var revision = UpdateFiles.BinFingerprint(UpdateFiles.RequiredBin.ToDictionary(n => n, _ => Convert.ToHexString(SHA256.HashData("installed"u8))));
        UpdateCheckResult Select(string? smallHash, bool reverse, bool legacy = false)
        {
            var assets = new[] { Asset("Portable", SampleSha), Asset("Update", smallHash) };
            if (reverse) Array.Reverse(assets);
            var json = System.Text.Json.JsonSerializer.Serialize(new { tag_name = "v0.5.0", assets, body = legacy ? "" : $"NexusTun-Bin-v1: {revision}" });
            return NexusTunUpdateService.ParseReleaseJson(json, "0.4.1", sandbox.App)!;
        }
        await Assert.That(Select(SampleSha, true).IsSmallPackage).IsFalse();
        foreach (var file in UpdateFiles.RequiredBin) Sandbox.Put(sandbox.App, file, "installed");
        await Assert.That(Select(SampleSha, false).IsSmallPackage).IsTrue();
        await Assert.That(Select(SampleSha, true).PortableFallback!.AssetFileName).IsEqualTo("NexusTun-Portable-win-x64.zip");
        await Assert.That(Select(null, false).IsSmallPackage).IsFalse();
        await Assert.That(Select(SampleSha, false, true).IsSmallPackage).IsFalse();
        Sandbox.Put(sandbox.App, UpdateFiles.RequiredBin[0], "obsolete");
        await Assert.That(Select(SampleSha, false).IsSmallPackage).IsFalse();
        Sandbox.Put(sandbox.App, UpdateFiles.RequiredBin[0], "");
        await Assert.That(Select(SampleSha, false).IsSmallPackage).IsFalse();
        await Assert.That(NexusTunUpdateService.ExtractSha256FromReleaseBody(SampleSha + "  other.zip", "this.zip")).IsNull();
    }

    [Test]
    public async Task MissingOrMismatchedHashBlocksInstallation()
    {
        foreach (var sha in new[] { "", SampleSha })
        {
            using var input = new MemoryStream("invalid"u8.ToArray());
            await Assert.That(async () => { await NexusTunSelfUpdater.VerifyPackageAsync(input, sha, default); })
                .Throws<InvalidDataException>();
        }
    }

    [Test]
    public async Task InterruptedRecoveryCanResumeFromJournal()
    {
        using var sandbox = new Sandbox();
        var tx = new UpdateTransaction(sandbox.App, sandbox.Work);
        var plan = sandbox.Prepare();
        var backup = Path.Combine(sandbox.Work, "backup", "NexusTun.exe");
        await Assert.That(() => tx.Apply(plan, () =>
        {
            File.Move(backup, backup + ".held");
            return false;
        })).Throws<AggregateException>();
        await Assert.That(File.Exists(tx.Journal)).IsTrue();
        await Assert.That(File.ReadAllText(Path.Combine(sandbox.App, "bin/xray.exe"))).IsEqualTo("old core");
        File.Move(backup + ".held", backup);
        new UpdateTransaction(sandbox.App, sandbox.Work).Recover();
        await Assert.That(File.Exists(tx.Journal)).IsFalse();
        await sandbox.AssertRestored();
    }

    [Test]
    public async Task GitHubApiRedirectGuardAndVersionedSmallPackageWork()
    {
        await Assert.That(NexusTunUpdateService.IsAllowedGitHubApiUri(
            new Uri("https://api.github.com/repositories/12345/releases/latest"))).IsTrue();
        await Assert.That(NexusTunUpdateService.IsAllowedGitHubApiUri(
            new Uri("http://api.github.com/repositories/12345/releases/latest"))).IsFalse();
        await Assert.That(NexusTunUpdateService.IsAllowedGitHubApiUri(
            new Uri("https://evil.example/releases/latest"))).IsFalse();
        await Assert.That(NexusTunUpdateService.IsAllowedGitHubApiUri(
            new Uri("https://api.github.com:8443/releases/latest"))).IsFalse();

        using var sandbox = new Sandbox();
        await Assert.That(NexusTunSelfUpdater.CanWriteInstallDirectory(sandbox.Work)).IsTrue();

        foreach (var file in UpdateFiles.RequiredBin) Sandbox.Put(sandbox.App, file, "installed");
        var revision = UpdateFiles.BinFingerprint(
            UpdateFiles.RequiredBin.ToDictionary(n => n, _ => Convert.ToHexString(SHA256.HashData("installed"u8))));
        var body = $"NexusTun-Bin-v1: {revision}\n{SampleSha}  NexusTun-v0.5.0-Portable-win-x64.zip\n{SampleSha}  NexusTun-v0.5.0-AutoUpdater-Only-win-x64.zip";
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            tag_name = "v0.5.0",
            body,
            assets = new[]
            {
                new
                {
                    name = "NexusTun-v0.5.0-Portable-win-x64.zip",
                    size = 135000000L,
                    browser_download_url = "https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun-v0.5.0-Portable-win-x64.zip"
                },
                new
                {
                    name = "NexusTun-v0.5.0-AutoUpdater-Only-win-x64.zip",
                    size = 76000000L,
                    browser_download_url = "https://github.com/NexusTun/NexusTun/releases/download/v0.5.0/NexusTun-v0.5.0-AutoUpdater-Only-win-x64.zip"
                }
            }
        });

        var parsed = NexusTunUpdateService.ParseReleaseJson(json, "0.4.1", sandbox.App);
        await Assert.That(parsed).IsNotNull();
        await Assert.That(parsed!.IsSmallPackage).IsTrue();
        await Assert.That(parsed.AssetFileName).IsEqualTo("NexusTun-v0.5.0-AutoUpdater-Only-win-x64.zip");
        await Assert.That(parsed.PortableFallback?.AssetFileName).IsEqualTo("NexusTun-v0.5.0-Portable-win-x64.zip");
    }

    [Test]
    public async Task ReleaseNotesStripHtmlAndSelectMatchingLanguage()
    {
        const string body = """
            <div dir="rtl">

            ## 🚀 تغییرات نسخه v0.5.0 (فارسی)
            - **آپدیت خودکار:** نصب یک‌کلیکه با `AutoUpdater-Only`

            </div>

            ---

            ## 🌍 What's New in NexusTun v0.5.0 (English)
            - **In-App Auto-Updater:** One-click update.

            ## 📦 Installation / Upgrade
            1. Extract archive.
            """;

        var extracted = NexusTunUpdateService.ExtractReadableReleaseNotes(body);
        await Assert.That(extracted).IsNotNull();
        await Assert.That(extracted!).DoesNotContain("<div");
        await Assert.That(extracted).DoesNotContain("</div>");
        await Assert.That(extracted).DoesNotContain("---");
        await Assert.That(extracted).DoesNotContain("Extract archive");

        var fa = NexusTunUpdateService.SelectReleaseNotesForLanguage(extracted, preferPersian: true);
        var en = NexusTunUpdateService.SelectReleaseNotesForLanguage(extracted, preferPersian: false);
        await Assert.That(fa!).Contains("تغییرات نسخه");
        await Assert.That(fa!).DoesNotContain("What's New");
        await Assert.That(en!).Contains("What's New");
        await Assert.That(en!).DoesNotContain("تغییرات نسخه");
        await Assert.That(NexusTunUpdateService.IsRtlText(fa)).IsTrue();
        await Assert.That(NexusTunUpdateService.IsRtlText(en)).IsFalse();
    }

    private sealed class Sandbox : IDisposable
    {
        public string Work { get; } = Directory.CreateTempSubdirectory("آپدیت O'Reilly ").FullName;
        public string App => Path.Combine(Work, "app");

        public static string Put(string root, string name, string body)
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, body);
            return path;
        }

        public string Stage(string name) => UpdateFiles.Hash(Put(Path.Combine(Work, "payload"), name, "new"));

        public Dictionary<string, string> Prepare()
        {
            Put(App, "guiConfigs/user.db", "config");
            Put(App, "guiLogs/user.log", "log");
            Put(App, "NexusTun.exe", "old");
            Put(App, "bin/xray.exe", "old core");
            return new[] { "NexusTun.exe", "bin/xray.exe", "bin/added.dat" }.ToDictionary(n => n, Stage);
        }

        public async Task AssertRestored()
        {
            await Assert.That(File.ReadAllText(Path.Combine(App, "NexusTun.exe"))).IsEqualTo("old");
            await Assert.That(File.ReadAllText(Path.Combine(App, "bin/xray.exe"))).IsEqualTo("old core");
            await Assert.That(File.Exists(Path.Combine(App, "bin/added.dat"))).IsFalse();
            await Assert.That(File.ReadAllText(Path.Combine(App, "guiConfigs/user.db"))).IsEqualTo("config");
            await Assert.That(File.ReadAllText(Path.Combine(App, "guiLogs/user.log"))).IsEqualTo("log");
        }

        public void Dispose() => Directory.Delete(Work, true);
    }
}
