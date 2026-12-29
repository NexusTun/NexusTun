using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;

namespace NexusTun.Core;

public static class UpdateCoordinator
{
    internal const string Prefix = ".nexustun-update-";
    internal const string RecoveryExe = "NexusTun-Recovery.exe";
    public static bool IsRecoveryCopy => string.Equals(Path.GetFileName(Environment.ProcessPath),
        RecoveryExe, StringComparison.OrdinalIgnoreCase);
    private const string Exe = "NexusTun.exe";
    private static string Root => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    private static string LockPath(string root) => Path.Combine(root, ".nexustun-install.lock");
    private static UpdateChannel? health;
    private static string? healthWork;
    public static bool CheckingHealth => health != null;
    private static readonly HashSet<string> RestoredSessions = [];
    private static readonly HashSet<string> ExpiredSessions = [];
    public static bool HasRelocatedBackup { get; private set; }
    public static bool CheckingRollback => RestoredSessions.Count != 0;
    public static bool HasRetainedBackups => ExpiredSessions.Count != 0;

    // Assembly.Location is intentionally empty only for the bundled build.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("SingleFile", "IL3000")]
    public static bool IsPortable => string.IsNullOrEmpty(typeof(UpdateCoordinator).Assembly.Location)
        && string.Equals(Environment.ProcessPath, Path.Combine(Root, Exe), StringComparison.OrdinalIgnoreCase);

    public static async Task WaitForCoresAsync(string root)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (!HasRunningCore(root)) return;
            await Task.Delay(250);
        }
        throw new IOException("Xray or sing-box is still running or cannot be inspected.");
    }

    private static bool HasRunningCore(string root)
    {
        var bin = Path.Combine(root, "bin") + Path.DirectorySeparatorChar;
        bool busy = false;
        bool unknown = false;
        foreach (var name in new[] { "xray", "sing-box" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.HasExited) continue;
                    if (process.MainModule?.FileName is not { } path) unknown = true;
                    else if (path.StartsWith(bin, StringComparison.OrdinalIgnoreCase)) busy = true;
                }
                catch (InvalidOperationException) { /* exited */ }
                catch (System.ComponentModel.Win32Exception) { unknown = true; }
            }
        }
        // Elevated processes from other installations may deny MainModule access.
        // Windows refuses write access to a mapped executable. Probe without changing any bytes.
        if (!busy && unknown)
        {
            foreach (var name in new[] { "bin/xray/xray.exe", "bin/sing_box/sing-box.exe" })
            {
                try
                {
                    using var probe = File.Open(UpdateFiles.Under(root, name), FileMode.Open, FileAccess.Write, FileShare.None);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
            }
        }
        return busy;
    }

    public static Task PrepareAsync(StagedUpdatePackage package, Func<Task<bool>>? disconnect = null,
        UpdateReconnect? reconnect = null) =>
        Task.Run(() => StartHelper(package.StageDirectory, package, disconnect, reconnect));

    internal static string ValidateWorkspace(string root, string work)
    {
        var name = Path.GetFileName(work);
        if (!string.Equals(Path.GetDirectoryName(work), root, StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[Prefix.Length..], "N", out _))
            throw new InvalidDataException("Invalid update workspace.");
        UpdateFiles.RejectLink(work);
        ValidatePrivateDirectory(work);
        return name[Prefix.Length..];
    }

    private static void ValidatePrivateDirectory(string work)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var owner = admin ? new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) : identity.User!;
        var acl = new DirectoryInfo(work).GetAccessControl();
        if (!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) || !acl.AreAccessRulesProtected ||
            acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .Any(rule => !owner.Equals(rule.IdentityReference)))
            throw new UnauthorizedAccessException("Restart with the same account and administrator mode used to begin the update. A Windows volume with ACL support is required.");
    }

    private static Process Start(string path, params string[] args)
    {
        var info = new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Cannot start update process.");
    }

    private static async Task StartHelper(string work, StagedUpdatePackage? package, Func<Task<bool>>? disconnect = null, UpdateReconnect? reconnect = null)
    {
        if (!IsPortable) throw new InvalidOperationException("Run the portable single-file build to install updates.");
        ValidateWorkspace(Root, work);
        var nonce = Guid.NewGuid();
        using var channel = UpdateChannel.Listen(nonce);
        var copy = Path.Combine(work, RecoveryExe);
        var expected = package == null ? new UpdateTransaction(Root, work).RecoveryHash : UpdateFiles.Hash(Environment.ProcessPath!);
        if (!UpdateFiles.Exists(copy))
        {
            var source = package == null && UpdateFiles.Hash(Environment.ProcessPath!) != expected
                ? Path.Combine(work, "backup", Exe) : Environment.ProcessPath!;
            if (UpdateFiles.Hash(source) != expected) throw new InvalidDataException("Recovery executable unavailable.");
            File.Copy(source, copy);
        }
        using var locked = File.OpenRead(copy);
        if (Convert.ToHexString(SHA256.HashData(locked)) != expected)
            throw new InvalidDataException("Helper copy failed verification.");

        using var helper = Start(copy, "--apply-update", Environment.ProcessId.ToString(),
            nonce.ToString("N"), package?.ComputedSha256 ?? "recover", package?.Version ?? "",
            package?.IsSmallPackage == true ? "small" : "full", package?.BinRevision ?? "");
        channel.Accept(helper, 60);
        channel.Expect(UpdateChannel.Ready, 180);
        if (helper.HasExited) throw new IOException("Update helper exited.");
        reconnect?.Save(work);
        if (disconnect != null && !await disconnect().ConfigureAwait(false))
            throw new IOException("Unable to safely disconnect the VPN.");
        if (HasRunningCore(Root)) throw new IOException("A VPN core is still running.");
        channel.Send(UpdateChannel.Go);
    }

    internal static bool IsInstalling(string root)
    {
        var path = LockPath(root);
        if (!UpdateFiles.Exists(path)) return false;
        try
        {
            // Recover only an empty stale lock left by a machine reset.
            using (var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                if (probe.Length != 0) throw new InvalidDataException("Invalid update lock.");
            File.Delete(path);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32) { return true; }
    }

    internal static FileStream LockInstall(string root) => new(LockPath(root), FileMode.CreateNew,
        FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    private static EventWaitHandle ApplicationLifetime(string root, out bool created)
    {
        var path = Path.Combine(root, Exe).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)));
        return new EventWaitHandle(false, EventResetMode.ManualReset, @"Global\NexusTun-Live-" + key, out created);
    }

    public static IDisposable EnterApplication()
    {
        var lifetime = ApplicationLifetime(Root, out _);
        if (!CheckingHealth && IsPortable && IsInstalling(Root))
        {
            lifetime.Dispose();
            throw new IOException("An installation is active.");
        }
        return lifetime;
    }

    // The verified old bundle can also be started directly if the main executable is missing.
    // No directory, payload or executable path is accepted from the command line.
    public static int Rescue()
    {
        if (!IsRecoveryCopy) throw new InvalidOperationException();
        var work = Root;
        var root = Path.GetDirectoryName(work)!;
        var id = ValidateWorkspace(root, work);
        var tx = new UpdateTransaction(root, work);
        var exe = Path.Combine(root, Exe);
        if (IsInstalling(root)) throw new IOException("An installation is active.");
        using (LockInstall(root))
        {
            if (!tx.Pending || tx.RecoveryHash != UpdateFiles.Hash(Environment.ProcessPath!))
                throw new InvalidDataException("No matching interrupted update.");
            // Other portable installations can be running elevated. Probe only this installation.
            using var running = ApplicationLifetime(root, out var created);
            if (!created) throw new IOException("Close NexusTun before recovery.");
            if (UpdateFiles.Exists(exe))
            {
                using var probe = File.Open(exe, FileMode.Open, FileAccess.Write, FileShare.None);
            }
            WaitForCoresAsync(root).GetAwaiter().GetResult();
            tx.Recover();
        }
        Start(exe, "--update-rolled-back", id).Dispose();
        return 0;
    }

    // Runs before WPF, logging, ServiceLib, database access and single-instance activation.
    public static int RunHelper(string[] args)
    {
        var work = Root;
        var root = Path.GetDirectoryName(work)!;
        var id = ValidateWorkspace(root, work);
        if (args.Length != 7 || !int.TryParse(args[1], out var pid)) return 1;
        using var parent = Process.GetProcessById(pid);
        var exe = Path.Combine(root, Exe);
        var transaction = new UpdateTransaction(root, work);
        if (!IsRecoveryCopy || !string.Equals(parent.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase) ||
            (args[3] == "recover" ? transaction.RecoveryHash : UpdateFiles.Hash(exe)) != UpdateFiles.Hash(Environment.ProcessPath!)) return 1;
        using var channel = UpdateChannel.Connect(Guid.ParseExact(args[2], "N"), pid);
        using var lease = LockInstall(root);
        Dictionary<string, string>? plan = null;
        if (args[3] != "recover")
        {
            using var zip = File.OpenRead(Path.Combine(work, "package.zip"));
            if (Convert.ToHexString(SHA256.HashData(zip)) != args[3]) throw new InvalidDataException("Package verification failed.");
            zip.Position = 0;
            plan = UpdateFiles.ReadArchive(zip, null, CancellationToken.None);
            var payload = Path.Combine(work, "payload");
            UpdateFiles.RejectLink(payload);
            var revision = string.IsNullOrEmpty(args[6]) ? null : args[6];
            if (args[5] == "small" ? !UpdateFiles.MatchesBin(root, revision) || plan.Keys.Any(n => n.StartsWith("bin/"))
                                    : !UpdateFiles.ValidPortable(plan, revision))
                throw new InvalidDataException("Incompatible runtime files.");
            var version = FileVersionInfo.GetVersionInfo(Path.Combine(payload, Exe));
            if ($"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}" != args[4])
                throw new InvalidDataException("Release version mismatch.");
            UpdateSpace.BeforeInstall(root, work, plan.Keys, false);
        }
        else if (!transaction.Pending) throw new InvalidOperationException("No interrupted update.");
        channel.Send(UpdateChannel.Ready);
        // A cancelled or failed disconnect closes the pipe without granting permission to install.
        try { channel.Expect(UpdateChannel.Go, 180); }
        catch (IOException) { return 1; }
        if (!parent.WaitForExit(90000))
        {
            var timeout = new TimeoutException("NexusTun did not exit. No files replaced.");
            LogFailure(root, id, timeout);
            throw timeout;
        }

        try
        {
            using (ApplicationLifetime(root, out var created))
                if (!created) throw new IOException("Close NexusTun before installation.");
            WaitForCoresAsync(root).GetAwaiter().GetResult();
            if (plan != null)
            {
                InstallAndCheck(transaction, root, work, plan, id);
                return 0;
            }
            transaction.Recover();
        }
        catch (Exception ex)
        {
            LogFailure(root, id, ex);
            if (transaction.Pending || transaction.Committed) throw;
            if (plan != null && !transaction.Finished && !new UpdateLedger(work).Started)
                UpdateLedger.WriteNew(Path.Combine(work, "aborted"), id);
        }
        lease.Dispose();
        Start(exe, "--update-rolled-back", id).Dispose();
        return 5;
    }

    private static void InstallAndCheck(UpdateTransaction transaction, string root, string work,
        Dictionary<string, string> plan, string id)
    {
        UpdateSpace.BeforeInstall(root, work, plan.Keys, false);
        var nonce = Guid.NewGuid();
        using var server = UpdateChannel.Listen(nonce);
        Process? child = null;
        try
        {
            transaction.Apply(plan, () =>
            {
                child = Start(Path.Combine(root, Exe), "--update-health", id, nonce.ToString("N"), Environment.ProcessId.ToString());
                server.Accept(child, 90);
                server.Expect(UpdateChannel.Healthy, 180);
                return !child.HasExited;
            }, () =>
            {
                if (child is null || child.HasExited) return;
                server.Dispose();
                if (child.WaitForExit(3000)) return;
                child.Kill();
                if (!child.WaitForExit(15000)) throw new IOException("Close the failed version to finish recovery.");
            });
            server.Send(UpdateChannel.Committed);
        }
        finally { child?.Dispose(); }
    }

    private static void LogFailure(string root, string id, Exception failure)
    {
        try
        {
            // No subscription data, usernames, command lines or local paths.
            var log = Path.Combine(root, "guiLogs");
            UpdateFiles.RejectLink(log);
            Directory.CreateDirectory(log);
            using var writer = new StreamWriter(new FileStream(Path.Combine(log, $"update-{id}.log"),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            var work = Path.Combine(root, Prefix + id);
            var phase = new[] { "rolled-back", "rolling-back", "committed", "awaiting-health", "installing", "staging" }
                .FirstOrDefault(name => File.Exists(Path.Combine(work, name))) ?? "prepare";
            writer.WriteLine($"{DateTime.UtcNow:O} {phase} {failure.GetType().Name} 0x{failure.HResult:X8}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
    }

    public static bool ResumeInterruptedInstall()
    {
        if (!IsPortable) return false;
        if (IsInstalling(Root)) return true;
        foreach (var work in Directory.EnumerateDirectories(Root, Prefix + "*"))
        {
            var id = Path.GetFileName(work)[Prefix.Length..];
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            UpdateFiles.RejectLink(work);
            var transaction = new UpdateTransaction(Root, work);
            if (new UpdateLedger(work).RelocatedCompleted())
            {
                HasRelocatedBackup = true;
                continue;
            }
            // Never interpret access denied as an absent journal.
            if (transaction.Pending)
            {
                ValidateWorkspace(Root, work);
                StartHelper(work, null).GetAwaiter().GetResult();
                return true;
            }
            if (transaction.Finished && !transaction.Committed)
            {
                ValidateWorkspace(Root, work);
                var ledger = new UpdateLedger(work);
                if (ledger.ApprovedAt() == null) RestoredSessions.Add(id);
                else if (ledger.RetentionExpired(DateTimeOffset.UtcNow)) ExpiredSessions.Add(id);
            }
            else if (transaction.Committed || (transaction.CanClean &&
                Directory.GetLastWriteTimeUtc(work) < DateTime.UtcNow.AddDays(-1)))
                _ = CleanupAsync(id);
        }
        return false;
    }

    public static void BeginHealth(string id, Guid nonce, int parentId)
    {
        if (!IsPortable || !Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Invalid health session.");
        var work = Path.Combine(Root, Prefix + id);
        ValidateWorkspace(Root, work);
        using var parent = Process.GetProcessById(parentId);
        if (!string.Equals(Path.GetDirectoryName(parent.MainModule?.FileName), work, StringComparison.OrdinalIgnoreCase)
            || !new UpdateTransaction(Root, work).Pending || !UpdateFiles.Exists(Path.Combine(work, "awaiting-health")))
            throw new InvalidDataException("Inactive update session.");
        health = UpdateChannel.Connect(nonce, parentId);
        healthWork = work;
        if (!UpdateFiles.HasCompleteBin(Root)) throw new InvalidDataException("Incomplete runtime dependencies.");
    }

    public static UpdateReconnect? ConfirmStartup()
    {
        if (health is null || healthWork is null) throw new InvalidOperationException("No update session.");
        using (health)
        {
            health.Send(UpdateChannel.Healthy);
            health.Expect(UpdateChannel.Committed, 180);
        }
        health = null;
        var reconnect = UpdateReconnect.Take(healthWork, committed: true);
        _ = CleanupAsync(Path.GetFileName(healthWork)[Prefix.Length..]);
        return reconnect;
    }

    internal static void DiscardStaging(string work)
    {
        try
        {
            var id = ValidateWorkspace(Root, work);
            if (UpdateFiles.Exists(Path.Combine(work, "staging"))) _ = CleanupAsync(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
    }

    // A verified file rollback must also boot and load the old application's data.
    // If startup exits early, the next launch will pick up the same receipt.
    internal static UpdateReconnect? ConfirmRestoredStartup(Action<string, string> verifyData, string? launchId)
    {
        foreach (var id in ExpiredSessions)
            _ = CleanupAsync(id, verifyData);
        ExpiredSessions.Clear();
        UpdateReconnect? request = null;
        foreach (var id in RestoredSessions)
        {
            var work = Path.Combine(Root, Prefix + id);
            ValidateWorkspace(Root, work);
            var tx = new UpdateTransaction(Root, work);
            tx.VerifyRestoredStartup(verifyData, DateTimeOffset.UtcNow);
            ArchiveFailed(work, id);
            var candidate = UpdateReconnect.Take(work, committed: true);
            if (launchId == id && RestoredSessions.Count == 1) request = candidate;
        }
        if (RestoredSessions.Count == 0 && Guid.TryParseExact(launchId, "N", out _))
        {
            var work = Path.Combine(Root, Prefix + launchId);
            if (UpdateFiles.Exists(work))
            {
                ValidateWorkspace(Root, work);
                var aborted = Path.Combine(work, "aborted");
                if (!new UpdateLedger(work).Started && UpdateFiles.Exists(aborted) &&
                    System.Text.Json.JsonSerializer.Deserialize<string>(File.ReadAllBytes(aborted)) == launchId)
                {
                    request = UpdateReconnect.Take(work, committed: true);
                    File.Delete(aborted);
                    DiscardStaging(work);
                }
            }
        }
        RestoredSessions.Clear();
        return request;
    }

    private static void ArchiveFailed(string work, string id)
    {
        var failed = new UpdateSnapshot(Root, work).Failed;
        if (!UpdateFiles.Exists(failed)) return;
        var archive = new DirectoryInfo(Path.Combine(Root, ".nexustun-recovery-" + id));
        if (!archive.Exists) archive.Create(new DirectoryInfo(work).GetAccessControl());
        UpdateFiles.RejectLink(archive.FullName);
        ValidatePrivateDirectory(archive.FullName);
        Directory.Move(failed, Path.Combine(archive.FullName, "guiConfigs"));
    }

    private static readonly Lock Retirement = new();
    public sealed record BackupInfo(string Id, DateTimeOffset Verified, long Bytes, string PlanHash);

    public static IEnumerable<BackupInfo> RollbackBackups()
    {
        foreach (var work in Directory.EnumerateDirectories(Root, Prefix + "*"))
        {
            var id = Path.GetFileName(work)[Prefix.Length..];
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            var ledger = new UpdateLedger(work);
            UpdateFiles.RejectLink(work);
            if (ledger.RelocatedCompleted()) continue;
            ValidateWorkspace(Root, work);
            if (ledger.ApprovedAt() is not { } verified) continue;
            yield return new(id, verified, UpdateSnapshot.Files(work).Sum(p => new FileInfo(p).Length), ledger.Read().Hash);
        }
    }

    // Explicit housekeeping after an approved rollback. Keep the entire sealed
    // config generation, even when legitimate later edits prevent automatic cleanup.
    public static void ArchiveRollback(BackupInfo backup)
    {
        if (!Guid.TryParseExact(backup.Id, "N", out _)) throw new InvalidDataException();
        var work = Path.Combine(Root, Prefix + backup.Id);
        using var guard = Retirement.EnterScope();
        using var lease = LockInstall(Root);
        ValidateWorkspace(Root, work);
        var ledger = new UpdateLedger(work);
        var (plan, hash) = ledger.Read();
        if (hash != backup.PlanHash || ledger.ApprovedAt() != backup.Verified ||
            !ledger.RetentionExpired(DateTimeOffset.UtcNow)) throw new InvalidDataException();
        new UpdateSnapshot(Root, work).Validate(plan.Settings);
        // Reject links before moving the private directory out of the startup scan.
        foreach (var _ in UpdateSnapshot.Files(work)) { }
        var archive = Path.Combine(Root, ".nexustun-archive-" + backup.Id);
        Directory.Move(work, archive);
        foreach (var name in new[] { "package.zip", RecoveryExe, "rollback.reserve", "reconnect.json" })
            File.Delete(Path.Combine(archive, name));
        foreach (var name in new[] { "backup", "payload" })
        {
            var folder = Path.Combine(archive, name);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    internal static Task CleanupAsync(string id) => CleanupAsync(id, null);

    internal static async Task CleanupAsync(string id, Action<string, string>? verifyData)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        var work = Path.Combine(Root, Prefix + id);
        var retired = Path.Combine(Root, ".nexustun-clean-" + id);
        bool moved = false;
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(350).ConfigureAwait(false);
            try
            {
                if (moved) { Directory.Delete(retired, recursive: true); return; }
                if (!Directory.Exists(work)) return;
                ValidateWorkspace(Root, work);
                if (UpdateFiles.Exists(LockPath(Root))) continue;
                using var guard = Retirement.EnterScope();
                var tx = new UpdateTransaction(Root, work);
                if (!tx.CanClean) return;
                if (tx.Finished && !tx.Committed)
                {
                    if (verifyData == null || !new UpdateLedger(work).RetentionExpired(DateTimeOffset.UtcNow)) return;
                    try { verifyData(Root, work); }
                    catch (Exception) { return; } // A changed or inaccessible database must retain the backup.
                }
                ArchiveFailed(work, id);
                // Remove the entire completed session from the startup scan atomically.
                // Never delete a journal or a backup piecemeal in an active workspace.
                if (!tx.CanClean) return;
                Directory.Move(work, retired);
                moved = true;
                Directory.Delete(retired, recursive: true);
                return;
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
