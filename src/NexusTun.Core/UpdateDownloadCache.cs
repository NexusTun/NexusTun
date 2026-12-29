namespace NexusTun.Core;

// A digest identifies the expected content. Each writer creates a fresh file,
// never opens a previous user's file for write and never stores a signed URL.
internal sealed class UpdateDownloadCache : IDisposable
{
    private readonly FileStream _lease;
    private readonly string _cache;
    private readonly string _key;
    internal string Part => Path.Combine(_cache, _key + ".part");
    internal string Temporary { get; }

    internal UpdateDownloadCache(string cache, string digest)
    {
        if (!IsKey(digest)) throw new InvalidDataException("Invalid package identity.");
        _cache = cache;
        _key = digest.ToUpperInvariant();
        Temporary = Path.Combine(cache, $"{_key}.{Guid.NewGuid():N}.tmp");
        UpdateFiles.RejectLink(Part);
        var lockPath = Path.Combine(cache, _key + ".lock");
        if (UpdateFiles.Exists(lockPath))
        {
            using (var stale = File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.None))
                if (stale.Length != 0) throw new InvalidDataException("Invalid download lock.");
            File.Delete(lockPath);
        }
        _lease = new FileStream(lockPath, FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    private static bool IsKey(string key) => key.Length == 64 && key.All(char.IsAsciiHexDigit);

    private static bool IsTemporary(string name)
    {
        var parts = name.Split('.');
        return parts is [_, _, "tmp"] && IsKey(parts[0]) && Guid.TryParseExact(parts[1], "N", out _);
    }

    private IEnumerable<string> Candidates()
    {
        if (UpdateFiles.Exists(Part)) yield return Part;
        foreach (var path in Directory.EnumerateFiles(_cache, _key + ".*.tmp"))
            if (path != Temporary && IsTemporary(Path.GetFileName(path)) && UpdateFiles.Exists(path))
                yield return path;
    }

    internal void Consolidate(long limit)
    {
        var source = Candidates().Select(path => new FileInfo(path))
            .Where(file => file.Length > 0 && file.Length <= limit)
            .MaxBy(file => file.Length);
        // Keep one checkpoint even if a server ignores Range or a copy is interrupted.
        if (source != null && !string.Equals(source.FullName, Path.GetFullPath(Part), StringComparison.OrdinalIgnoreCase))
            File.Move(source.FullName, Part, true);
        foreach (var path in Candidates().ToArray())
            if (source == null || path != Part) File.Delete(path);
    }

    internal async Task RestoreAsync(FileStream output, long limit, CancellationToken token)
    {
        if (!UpdateFiles.Exists(Part)) return;
        await using var input = File.OpenRead(Part);
        if (input.Length > limit) throw new InvalidDataException("Download cache changed.");
        await input.CopyToAsync(output, token);
        output.Flush(true);
    }

    internal async Task CheckpointAsync(FileStream output, CancellationToken token)
    {
        if (output.Length == 0 || UpdateFiles.Exists(Part) && new FileInfo(Part).Length >= output.Length) return;
        var checkpoint = Path.Combine(_cache, $"{_key}.{Guid.NewGuid():N}.tmp");
        output.Position = 0;
        await using (var copy = new FileStream(checkpoint, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
        {
            await output.CopyToAsync(copy, token);
            copy.Flush(true);
        }
        File.Move(checkpoint, Part, true);
    }

    internal void KeepProgress()
    {
        if (!File.Exists(Temporary)) return;
        var current = new FileInfo(Temporary).Length;
        if (current > 0 && (!UpdateFiles.Exists(Part) || current > new FileInfo(Part).Length))
            File.Move(Temporary, Part, true);
        else File.Delete(Temporary);
    }

    internal void Clear()
    {
        try
        {
            File.Delete(Temporary);
            foreach (var path in Candidates()) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Prune on next use. */ }
    }

    internal static void Prune(string cache, DateTime utcNow)
    {
        foreach (var path in Directory.EnumerateFiles(cache))
        {
            var name = Path.GetFileName(path);
            var key = name.Split('.')[0];
            if (!(IsTemporary(name) || name == key + ".part" && IsKey(key) ||
                  name.Length == 36 && name.EndsWith(".tmp", StringComparison.Ordinal) &&
                  Guid.TryParseExact(key, "N", out _))) continue;
            try
            {
                if (File.Exists(Path.Combine(cache, key + ".lock")) || !UpdateFiles.Exists(path)) continue;
                if (File.GetLastWriteTimeUtc(path) < utcNow.AddDays(-7)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
    }

    public void Dispose() => _lease.Dispose();
}
