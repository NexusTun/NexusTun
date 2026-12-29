using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexusTun.Core;

// Both copies are immutable after preparation. Checksums detect torn writes and
// corruption; the private workspace ACL is the trust boundary.
internal sealed record OriginalFile(string Name, string? Hash, string InstalledHash);
internal sealed record ConfigImage(bool Existed, Dictionary<string, string> Hashes, Dictionary<string, string> Access);
internal sealed record UpdatePlan(int Format, string Session, string State, int FileCount,
    OriginalFile[] Files, ConfigImage Settings);

internal sealed class UpdateLedger(string work)
{
    internal string Journal => Path.Combine(work, "pending.json");
    private string Closed => Path.Combine(work, "closed.json");
    private string Mirror => Path.Combine(work, "plan.backup");
    private readonly string? _originalSession;
    private UpdateLedger(string work, string originalSession) : this(work) => _originalSession = originalSession;
    private string Session => _originalSession ?? Digest(Path.TrimEndingDirectorySeparator(Path.GetFullPath(work)).ToUpperInvariant());
    private sealed record Envelope(string Data, string Digest);
    private sealed record Receipt(string State, string Digest);
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private string Seal(string state, string hash) => Digest($"1/{Session}/{state}/{hash}");

    internal static void WriteNew<T>(string path, T data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(stream, data);
            stream.Flush(true);
        }
        File.Move(temp, path);
    }

    internal void Prepare(List<OriginalFile> files, ConfigImage settings)
    {
        var plan = new UpdatePlan(1, Session, "prepared", files.Count, files.ToArray(), settings);
        Validate(plan);
        var data = JsonSerializer.Serialize(plan);
        var envelope = new Envelope(data, Digest(data));
        WriteNew(Mirror, envelope);
        WriteNew(Journal, envelope);
        if (ReadCopy(Mirror) != envelope || ReadCopy(Journal) != envelope)
            throw new InvalidDataException("Recovery plan was not persisted.");
    }

    private void Validate(UpdatePlan plan)
    {
        if (plan is not { Format: 1, State: "prepared", FileCount: > 0, Files: not null,
                Settings.Hashes: not null, Settings.Access: not null } ||
            plan.Session != Session || plan.FileCount != plan.Files.Length ||
            !plan.Files.Any(f => f is { Name: "NexusTun.exe", Hash: not null }) ||
            plan.Files.Any(f => f == null || string.IsNullOrEmpty(f.Name) || !IsHash(f.InstalledHash) ||
                (f.Hash != null && !IsHash(f.Hash))) ||
            plan.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.FileCount ||
            plan.Settings.Existed != plan.Settings.Access.ContainsKey(".") ||
            !plan.Settings.Existed && (plan.Settings.Hashes.Count != 0 || plan.Settings.Access.Count != 0))
            throw new InvalidDataException("Incomplete recovery plan. Backups retained.");
        foreach (var file in plan.Files) UpdateFiles.Under(work, file.Name);
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static Envelope? ReadCopy(string path)
    {
        if (!UpdateFiles.Exists(path)) return null;
        try
        {
            var copy = JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(path));
            return copy?.Data != null && copy.Digest == Digest(copy.Data) ? copy : null;
        }
        catch (JsonException) { return null; }
    }

    internal (UpdatePlan Plan, string Hash) Read()
    {
        var primary = ReadCopy(Journal) ?? ReadCopy(Closed);
        var mirror = ReadCopy(Mirror);
        if (primary != null && mirror != null && primary != mirror)
            throw new InvalidDataException("Conflicting recovery plans. Backups retained.");
        var copy = primary ?? mirror ?? throw new InvalidDataException("No valid recovery plan. Backups retained.");
        var plan = JsonSerializer.Deserialize<UpdatePlan>(copy.Data);
        Validate(plan!);
        return (plan!, copy.Digest);
    }

    // A moved terminal session is evidence only. Never return a ledger capable
    // of applying, approving, reconnecting or retiring anything at the new path.
    internal bool RelocatedCompleted()
    {
        // The atomic decision can precede the final journal rename.
        if (!UpdateFiles.Exists(Path.Combine(work, "decision.json")) && !UpdateFiles.Exists(Closed)) return false;
        var primary = ReadCopy(Journal) ?? ReadCopy(Closed);
        if (primary == null || primary != ReadCopy(Mirror)) return false;
        var plan = JsonSerializer.Deserialize<UpdatePlan>(primary.Data);
        if (!IsHash(plan?.Session) || plan!.Session == Session) return false;
        var original = new UpdateLedger(work, plan.Session);
        var decision = original.Decision();
        return decision == "committed" || decision == "rolled-back" && original.ApprovedAt() != null;
    }

    internal bool Started => new[] { "pending.json", "plan.backup", "closed.json", "installing", "awaiting-health",
        "rolling-back", "committed", "rolled-back", "decision.json" }
        .Any(name => UpdateFiles.Exists(Path.Combine(work, name))) ||
        (!UpdateFiles.Exists(Path.Combine(work, "preparing")) &&
         new[] { "backup", "original-config", "failed-config", "rollback.reserve", "restore-config" }
             .Any(name => UpdateFiles.Exists(Path.Combine(work, name))));

    internal bool StagingOnly => !Started && UpdateFiles.Exists(Path.Combine(work, "staging")) &&
        Directory.EnumerateFileSystemEntries(work).Select(Path.GetFileName).All(name =>
            name is "staging" or "reconnect.json" or "package.zip" or "payload" or "NexusTun-Recovery.exe");

    internal string? Decision()
    {
        string? result = null;
        foreach (var name in new[] { "decision.json", "committed", "rolled-back" })
        {
            var path = Path.Combine(work, name);
            if (!UpdateFiles.Exists(path)) continue;
            var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path));
            if (receipt is not { State: "committed" or "rolled-back" } ||
                name != "decision.json" && name != receipt.State ||
                result != null && result != receipt.State || receipt.Digest != Seal(receipt.State, Read().Hash))
                throw new InvalidDataException("Invalid update decision. Backups retained.");
            result = receipt.State;
        }
        if (result == null && UpdateFiles.Exists(Closed))
            throw new InvalidDataException("Missing final decision. Backups retained.");
        return result;
    }

    private sealed record Approval(long Time, string Digest);
    private string ApprovalPath => Path.Combine(work, "startup-verified.json");

    internal DateTimeOffset? ApprovedAt()
    {
        if (!UpdateFiles.Exists(ApprovalPath)) return null;
        var approval = JsonSerializer.Deserialize<Approval>(File.ReadAllBytes(ApprovalPath));
        if (approval == null || Decision() != "rolled-back" ||
            approval.Digest != Seal("boot-" + approval.Time, Read().Hash))
            throw new InvalidDataException("Invalid rollback approval. Backups retained.");
        return DateTimeOffset.FromUnixTimeSeconds(approval.Time);
    }

    internal void Approve(string expectedHash, DateTimeOffset now)
    {
        if (Decision() != "rolled-back" || Read().Hash != expectedHash)
            throw new InvalidDataException("Unverified rollback.");
        var time = now.ToUnixTimeSeconds();
        WriteNew(ApprovalPath, new Approval(time, Seal("boot-" + time, expectedHash)));
    }

    internal bool RetentionExpired(DateTimeOffset now) =>
        ApprovedAt() is { } time && now - time >= TimeSpan.FromHours(24);

    internal void Finish(string state, string expectedHash)
    {
        if (Read().Hash != expectedHash || Decision() != null)
            throw new InvalidDataException("Update plan changed.");
        var receipt = new Receipt(state, Seal(state, expectedHash));
        WriteNew(Path.Combine(work, "decision.json"), receipt);
        // From here cleanup errors must never reverse the decision.
        try
        {
            WriteNew(Path.Combine(work, state), receipt);
            if (ReadCopy(Journal)?.Digest == expectedHash) File.Move(Journal, Closed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }
}
