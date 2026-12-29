namespace NexusTun.Core;

// All replacements are same-volume. Preserve both the source snapshot and the
// failed generation until a complete verified decision has reached disk.
internal sealed class UpdateTransaction(string root, string work, Action<string>? checkpoint = null)
{
    private readonly UpdateLedger _ledger = new(work);
    internal string Journal => _ledger.Journal;
    private string Backup => Path.Combine(work, "backup");
    private string Payload => Path.Combine(work, "payload");
    private string Reserve => Path.Combine(work, "rollback.reserve");
    internal string RecoveryHash => _ledger.Read().Plan.Files.Single(f => f.Name == "NexusTun.exe").Hash!;
    internal bool Committed => _ledger.Decision() == "committed";
    internal bool Finished => _ledger.Decision() != null;
    internal bool Pending => _ledger.Started && !Finished;
    internal bool CanClean => _ledger.Decision() switch
    {
        "committed" => true,
        "rolled-back" => _ledger.RetentionExpired(DateTimeOffset.UtcNow),
        _ => _ledger.StagingOnly
    };
    private void Mark(string phase)
    {
        var path = Path.Combine(work, phase);
        if (!UpdateFiles.Exists(path)) UpdateLedger.WriteNew(path, true);
        checkpoint?.Invoke(phase);
    }

    internal void Apply(Dictionary<string, string> expected, Func<bool> healthCheck, Action? stopChild = null)
    {
        if (_ledger.Started) throw new IOException("An update is already recorded here.");
        var preparing = Path.Combine(work, "preparing");
        UpdateLedger.WriteNew(preparing, true);
        var originals = new List<OriginalFile>();
        long largestOld = 0;
        foreach (var (name, hash) in expected.OrderBy(pair => pair.Key == "NexusTun.exe"))
        {
            var source = UpdateFiles.Under(Payload, name);
            if (UpdateFiles.Hash(source) != hash) throw new InvalidDataException("Staged content changed.");
            var target = UpdateFiles.Under(root, name);
            string? oldHash = null;
            if (UpdateFiles.Exists(target))
            {
                oldHash = UpdateFiles.Hash(target);
                if (oldHash != hash)
                {
                    var backup = UpdateFiles.Under(Backup, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    CopyVerified(target, backup, oldHash);
                    largestOld = Math.Max(largestOld, new FileInfo(backup).Length);
                }
            }
            originals.Add(new(name, oldHash, hash));
        }

        var settings = new UpdateSnapshot(root, work);
        var image = settings.Capture();
        using (var reserve = new FileStream(Reserve, FileMode.CreateNew, FileAccess.Write))
        {
            reserve.SetLength(checked(largestOld + UpdateSnapshot.Size(root)));
            reserve.Flush(true);
        }
        _ledger.Prepare(originals, image);
        var (plan, digest) = _ledger.Read();
        try
        {
            File.Delete(preparing);
            Mark("installing");
            foreach (var file in plan.Files.Where(f => f.Hash != f.InstalledHash))
            {
                var target = UpdateFiles.Under(root, file.Name);
                if (Current(target) != file.Hash) throw new IOException("File changed during installation.");
                Replace(UpdateFiles.Under(Payload, file.Name), target, file.InstalledHash);
                checkpoint?.Invoke(file.Name);
            }
            Mark("awaiting-health");
            if (!healthCheck()) throw new InvalidOperationException("The updated application did not start.");
            Verify(plan, installed: true);
            _ledger.Finish("committed", digest);
        }
        catch
        {
            stopChild?.Invoke();
            if (Committed) throw;
            Recover();
            throw;
        }
    }

    private static string? Current(string path) => UpdateFiles.Exists(path) ? UpdateFiles.Hash(path) : null;

    private void Verify(UpdatePlan plan, bool installed)
    {
        foreach (var file in plan.Files)
            if (Current(UpdateFiles.Under(root, file.Name)) != (installed ? file.InstalledHash : file.Hash))
                throw new IOException("Final verification failed. Backups retained.");
    }

    internal void VerifyRestoredStartup(Action<string, string> verifyData, DateTimeOffset now)
    {
        if (_ledger.Decision() != "rolled-back") throw new InvalidDataException("No completed rollback.");
        var (plan, hash) = _ledger.Read();
        Verify(plan, installed: false);
        new UpdateSnapshot(root, work).Validate(plan.Settings);
        verifyData(root, work);
        _ledger.Approve(hash, now);
    }

    internal void Recover()
    {
        if (Finished) return;
        var (plan, digest) = _ledger.Read();
        var settings = new UpdateSnapshot(root, work);
        settings.Validate(plan.Settings);
        UpdateFiles.RejectLink(Backup);
        UpdateFiles.RejectLink(Reserve);
        File.Delete(Reserve);
        Mark("rolling-back");
        List<Exception> failures = [];
        foreach (var file in plan.Files.Reverse())
        {
            try
            {
                var path = UpdateFiles.Under(root, file.Name);
                var actual = Current(path);
                if (actual == file.Hash) continue;
                if (actual != null && actual != file.InstalledHash)
                    throw new IOException("An independently changed file was preserved.");
                if (file.Hash == null)
                    Retry(() => File.Delete(path));
                else
                    Replace(UpdateFiles.Under(Backup, file.Name), path, file.Hash);
            }
            catch (Exception ex) { failures.Add(ex); }
        }
        // Never rely on the optional progress markers to decide if data needs recovery.
        try { settings.Restore(plan.Settings, checkpoint); }
        catch (Exception ex) { failures.Add(ex); }
        if (failures.Count != 0) throw new AggregateException("Recovery incomplete. Backups retained.", failures);
        Verify(plan, installed: false);
        settings.VerifyRestored(plan.Settings);
        _ledger.Finish("rolled-back", digest);
    }

    private static void CopyVerified(string source, string destination, string hash)
    {
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
        {
            input.CopyTo(output);
            output.Flush(true);
        }
        if (UpdateFiles.Hash(destination) != hash) throw new InvalidDataException("Copy verification failed.");
    }

    private static void Replace(string source, string target, string hash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        // Sibling inherits the installation ACL, even when staging is administrator-only.
        var next = target + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            CopyVerified(source, next, hash);
            if (UpdateFiles.Exists(target))
                Retry(() => File.Replace(next, target, null));
            else
                Retry(() => File.Move(next, target));
            if (UpdateFiles.Hash(target) != hash) throw new InvalidDataException("Installation verification failed.");
        }
        finally
        {
            try { File.Delete(next); } catch (IOException) { }
        }
    }

    private static void Retry(Action change)
    {
        for (var i = 0; ; i++)
        {
            try { change(); return; }
            catch (Exception e) when (i < 14 && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(400);
            }
        }
    }
}
