using NexusTun.Core;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

// Run with scripts/test-updater.ps1. No WPF, system proxy, network or real user data.
var root = AppContext.BaseDirectory;
var settings = Path.Combine(root, "guiConfigs", "settings.txt");
var flag = Path.Combine(root, "fixture");
var version = Assembly.GetEntryAssembly()!.GetName().Version!.ToString(3);
if (args is ["suite", var target])
{
    await ResumeProbe.TestAsync();
    foreach (var scenario in new[] { "healthy", "disconnect-failed", "prepare-failed", "crash", "cut-core", "cut-exe", "cut-health", "cut-restore", "cut-acl", "missing-exe" })
    {
        var temp = Directory.CreateTempSubdirectory("NexusTun O'Reilly آزمایش ");
        try
        {
            var exe = Path.Combine(temp.FullName, "NexusTun.exe");
            File.Copy(Environment.ProcessPath!, exe);
            File.WriteAllText(Path.Combine(temp.FullName, "fixture"), scenario);
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = temp.FullName };
            start.ArgumentList.Add("stage");
            start.ArgumentList.Add(Path.GetFullPath(target));
            using var first = Process.Start(start)!;
            if (!first.WaitForExit(90000) || first.ExitCode != 0) throw new Exception("Staging failed.");
            if (scenario == "disconnect-failed")
            {
                if (UpdateFiles.Hash(exe) != UpdateFiles.Hash(Environment.ProcessPath!) ||
                    File.ReadAllText(Path.Combine(temp.FullName, "guiConfigs", "settings.txt")) != "original")
                    throw new Exception("Failed disconnect altered the installation.");
                Console.WriteLine("PASS disconnect-failed -> untouched installation");
                continue;
            }
            if (scenario.StartsWith("cut-") || scenario == "missing-exe")
            {
                var work = Directory.EnumerateDirectories(temp.FullName, UpdateCoordinator.Prefix + "*").Single();
                var rescue = Path.Combine(work, UpdateCoordinator.RecoveryExe);
                using var fault = Process.Start(new ProcessStartInfo(rescue, "simulate") { UseShellExecute = false })!;
                if (!fault.WaitForExit(90000) || fault.ExitCode == 0 || !File.Exists(Path.Combine(work, "cut")))
                    throw new Exception("Failed to reach " + scenario);
                if (scenario == "missing-exe") File.Move(exe, exe + ".quarantined");
                using var recovery = Process.Start(new ProcessStartInfo(scenario == "missing-exe" ? rescue : exe,
                    scenario == "missing-exe" ? "" : "resume") { UseShellExecute = false })!;
                if (!recovery.WaitForExit(90000) || recovery.ExitCode != 0) throw new Exception("Recovery failed.");
            }
            var result = Path.Combine(temp.FullName, "result");
            if (!SpinWait.SpinUntil(() => File.Exists(result), TimeSpan.FromSeconds(90))) throw new TimeoutException(scenario);
            var expected = scenario == "healthy" ? "0.5.0 migrated" : "0.4.1 original";
            if (File.ReadAllText(result) != expected) throw new Exception("Unexpected version or config after " + scenario);
            if (File.ReadAllText(Path.Combine(temp.FullName, "guiLogs", "original.log")) != "kept" ||
                File.ReadAllText(Path.Combine(temp.FullName, UpdateFiles.RequiredBin[0])) != "runtime")
                throw new Exception("Logs or runtime were not preserved.");
            if (scenario is not ("prepare-failed" or "healthy" or "cut-core" or "cut-exe") &&
                !Directory.EnumerateDirectories(temp.FullName, ".nexustun-recovery-*")
                    .Any(dir => File.ReadAllText(Path.Combine(dir, "guiConfigs", "settings.txt")) == "migrated"))
                throw new Exception("Failed migration copy was lost.");
            Console.WriteLine($"PASS {scenario} -> {expected}");
            if (scenario == "crash")
            {
                var moved = temp.FullName + " moved";
                if (!SpinWait.SpinUntil(() =>
                    {
                        try { temp.MoveTo(moved); return true; }
                        catch (IOException) { return false; }
                        catch (UnauthorizedAccessException) { return false; }
                    }, TimeSpan.FromSeconds(15))) throw new Exception("Cannot move portable fixture.");
                using var launched = Process.Start(new ProcessStartInfo(Path.Combine(temp.FullName, "NexusTun.exe"), "relocated")
                    { UseShellExecute = false, WorkingDirectory = temp.FullName })!;
                if (!launched.WaitForExit(30000) || launched.ExitCode != 0)
                    throw new Exception("Moved Portable startup failed.");
                Console.WriteLine("PASS relocated Portable -> retained verified backup");
            }
        }
        finally
        {
            for (int i = 0; i < 30; i++)
            {
                try { temp.Delete(true); break; }
                catch (Exception e) when (i < 29 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
            }
        }
    }
    return 0;
}
if (args is ["download", var cacheRoot]) return await ResumeProbe.DownloadAsync(cacheRoot);
if (args.FirstOrDefault() == "--apply-update") return UpdateCoordinator.RunHelper(args);
if (UpdateCoordinator.IsRecoveryCopy && args.Length == 0) return UpdateCoordinator.Rescue();
if (UpdateCoordinator.IsRecoveryCopy && args is ["simulate"])
{
    var work = Path.TrimEndingDirectorySeparator(root);
    var app = Path.GetDirectoryName(work)!;
    UpdateCoordinator.ValidateWorkspace(app, work);
    if (!Path.GetFileName(app).StartsWith("NexusTun O'Reilly آزمایش ") ||
        !string.Equals(Path.GetDirectoryName(app), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) return 1;
    var scenario = File.ReadAllText(Path.Combine(app, "fixture"));
    var core = UpdateFiles.RequiredBin[0];
    var phase = scenario switch
    {
        "cut-core" => core, "cut-exe" => "NexusTun.exe",
        "cut-restore" => "config-moved", "cut-acl" => "config-restored", _ => "health"
    };
    void Cut(string current)
    {
        if (current != phase) return;
        File.WriteAllText(Path.Combine(work, "cut"), current);
        Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite);
    }
    using var lease = UpdateCoordinator.LockInstall(app);
    var plan = new[] { core, "NexusTun.exe" }.ToDictionary(n => n, n => UpdateFiles.Hash(Path.Combine(work, "payload", n)));
    new UpdateTransaction(app, work, Cut).Apply(plan, () =>
    {
        File.WriteAllText(Path.Combine(app, "guiConfigs", "settings.txt"), "migrated");
        Cut("health");
        return false;
    });
    return 3;
}
if (!File.Exists(flag)) return 1;
if (args is ["--update-health", var id, var token, var pid])
{
    UpdateCoordinator.BeginHealth(id, Guid.ParseExact(token, "N"), int.Parse(pid));
    using var lifetime = UpdateCoordinator.EnterApplication();
    File.WriteAllText(settings, "migrated");
    if (File.ReadAllText(flag) == "crash") return 7;
    var request = UpdateCoordinator.ConfirmStartup();
    if (request != new UpdateReconnect("active-profile", true, true))
        throw new Exception("Missing reconnect request after commit.");
}
else if (UpdateCoordinator.ResumeInterruptedInstall()) return 0;
else if (args is ["relocated"])
{
    var session = Directory.EnumerateDirectories(root, UpdateCoordinator.Prefix + "*").Single();
    return UpdateCoordinator.HasRelocatedBackup && !UpdateCoordinator.CheckingRollback &&
        File.Exists(Path.Combine(session, "backup", "NexusTun.exe")) && File.ReadAllText(settings) == "original" ? 0 : 1;
}
else if (args is ["stage", var next])
{
    using var lifetime = UpdateCoordinator.EnterApplication();
    Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
    File.WriteAllText(settings, "original");
    Directory.CreateDirectory(Path.Combine(root, "guiLogs"));
    File.WriteAllText(Path.Combine(root, "guiLogs", "original.log"), "kept");
    foreach (var file in UpdateFiles.RequiredBin)
    {
        var path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "runtime");
    }
    var revision = UpdateFiles.BinFingerprint(UpdateFiles.RequiredBin.ToDictionary(n => n, n => UpdateFiles.Hash(Path.Combine(root, n))));
    var work = NexusTunSelfUpdater.CreateWorkspace();
    if (File.ReadAllText(flag) is not ("prepare-failed" or "healthy" or "crash" or "disconnect-failed"))
    {
        var core = Path.Combine(work, "payload", UpdateFiles.RequiredBin[0]);
        Directory.CreateDirectory(Path.GetDirectoryName(core)!);
        File.WriteAllText(core, "new runtime");
        File.Copy(next, Path.Combine(work, "payload", "NexusTun.exe"));
        File.Copy(Environment.ProcessPath!, Path.Combine(work, UpdateCoordinator.RecoveryExe));
        return 0;
    }
    var zip = Path.Combine(work, "package.zip");
    using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        archive.CreateEntryFromFile(next, "NexusTun.exe", CompressionLevel.NoCompression);
    using (var stream = File.OpenRead(zip))
        UpdateFiles.ReadArchive(stream, Path.Combine(work, "payload"), default);
    if (File.ReadAllText(flag) == "disconnect-failed")
    {
        bool called = false;
        try
        {
            await UpdateCoordinator.PrepareAsync(new("0.5.0", work, UpdateFiles.Hash(zip), true, revision),
                () => { called = true; return Task.FromResult(false); });
            throw new Exception("Installer continued after failed disconnect.");
        }
        catch (IOException) when (called) { }
        if (!SpinWait.SpinUntil(() => !UpdateCoordinator.IsInstalling(Path.TrimEndingDirectorySeparator(root)),
                TimeSpan.FromSeconds(15)) || File.Exists(Path.Combine(work, "pending.json")))
            throw new Exception("Installer did not abort cleanly.");
        return 0;
    }
    int disconnects = 0;
    await UpdateCoordinator.PrepareAsync(new("0.5.0", work, UpdateFiles.Hash(zip), true, revision), () =>
    {
        if (!UpdateCoordinator.IsInstalling(Path.TrimEndingDirectorySeparator(root)) ||
            File.Exists(Path.Combine(work, "pending.json")) || File.ReadAllText(settings) != "original")
            throw new Exception("Disconnect was not at the installation boundary.");
        if (File.ReadAllText(flag) == "prepare-failed") File.WriteAllText(Path.Combine(work, "preparing"), "busy");
        disconnects++;
        return Task.FromResult(true);
    }, new UpdateReconnect("active-profile", true, true));
    if (disconnects != 1) throw new Exception("Expected exactly one disconnect.");
    return 0;
}
else if (args.FirstOrDefault() != "--update-rolled-back") return 2;
if (File.ReadAllText(flag) == "prepare-failed")
{
    var request = UpdateCoordinator.ConfirmRestoredStartup((_, _) => throw new Exception("No rollback expected"), args[1]);
    if (request != new UpdateReconnect("active-profile", true, true))
        throw new Exception("No reconnect after failure before mutation.");
}
if (UpdateCoordinator.CheckingRollback)
{
    var session = Directory.EnumerateDirectories(root, UpdateCoordinator.Prefix + "*").Single();
    await UpdateCoordinator.CleanupAsync(Path.GetFileName(session)[UpdateCoordinator.Prefix.Length..]);
    if (!File.Exists(Path.Combine(session, "backup", "NexusTun.exe")) ||
        File.ReadAllText(settings) != "original" || version != "0.4.1")
        throw new Exception("Recovery backup was released before startup validation.");
    var request = UpdateCoordinator.ConfirmRestoredStartup((app, work) =>
    {
        if (File.ReadAllText(Path.Combine(work, "original-config", "settings.txt")) != File.ReadAllText(settings))
            throw new Exception("Recovered settings differ.");
    }, args[1]);
    if (File.ReadAllText(flag) == "crash" && request != new UpdateReconnect("active-profile", true, true))
        throw new Exception("Missing request after verified rollback.");
    await UpdateCoordinator.CleanupAsync(args[1]);
    if (!File.Exists(Path.Combine(session, "backup", "NexusTun.exe")) ||
        new UpdateLedger(session).ApprovedAt() == null)
        throw new Exception("Backup not retained after first verified startup.");
}
if (version == "0.5.0" && !SpinWait.SpinUntil(() => !Directory.EnumerateDirectories(root, ".nexustun-update-*").Any(), TimeSpan.FromSeconds(15)))
    throw new Exception("Workspace cleanup failed.");
File.WriteAllText(Path.Combine(root, "done.tmp"), version + " " + File.ReadAllText(settings));
File.Move(Path.Combine(root, "done.tmp"), Path.Combine(root, "result"));
return 0;
