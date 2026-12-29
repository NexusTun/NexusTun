using System.IO.Compression;
using System.Security.Cryptography;

namespace NexusTun.Core;

internal static class UpdateFiles
{
    internal static readonly string[] RequiredBin = ReadRequiredFiles();

    private static string[] ReadRequiredFiles()
    {
        using var stream = typeof(UpdateFiles).Assembly.GetManifestResourceStream("NexusTun.RequiredBin")
            ?? throw new InvalidDataException("Missing portable file inventory.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal static bool HasCompleteBin(string root)
    {
        try
        {
            return RequiredBin.All(name => new FileInfo(Under(root, name)) is { Exists: true, Length: > 0 });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    // Fingerprint the exact runtime dependencies, including their relative names. The
    // publisher uses the same ordinal order, UTF-8 bytes and LF terminators.
    internal static string BinFingerprint(Dictionary<string, string> files)
    {
        var lines = files.Where(p => p.Key.StartsWith("bin/", StringComparison.Ordinal))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value.ToUpperInvariant()}\n");
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Concat(lines))));
    }

    internal static bool MatchesBin(string root, string? revision)
    {
        if (revision is null || !HasCompleteBin(root)) return false;
        try
        {
            return BinFingerprint(RequiredBin.ToDictionary(n => n, n => Hash(Under(root, n)))) == revision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    internal static bool ValidPortable(Dictionary<string, string> files, string? revision)
    {
        // With a release fingerprint, validate the target inventory, not optional
        // files required by an older client. Legacy archives retain the old checks.
        if (revision == null) return RequiredBin.All(files.ContainsKey);
        return files.ContainsKey("bin/xray/xray.exe") && files.ContainsKey("bin/sing_box/sing-box.exe")
            && BinFingerprint(files) == revision;
    }

    // Only application-owned paths may participate in either install or recovery.
    internal static string Under(string root, string name)
    {
        var parts = name.Split('/');
        if (name != "NexusTun.exe" && name != "LICENSE.txt" &&
            !(parts.Length >= 2 && parts[0] == "bin" && parts.All(ValidSegment)))
            throw new InvalidDataException("Unexpected update path.");

        var path = root;
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            RejectLink(path);
        }
        return path;
    }

    private static bool ValidSegment(string s) => s.Length > 0 && !s.EndsWith('.') &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') &&
        !System.Text.RegularExpressions.Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    internal static bool Exists(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Update path contains a link.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static void RejectLink(string path) => _ = Exists(path);

    internal static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    // Both passes use the same path rules. The helper computes its install plan from the
    // verified archive, never by enumerating a directory that could contain extra files.
    internal static Dictionary<string, string> ReadArchive(Stream input, string? extractTo, CancellationToken ct)
    {
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 2048) throw new InvalidDataException("Too many archive entries.");
        Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);
        long remaining = 1024L * 1024 * 1024;
        if (extractTo != null)
        {
            var size = archive.Entries.Sum(e => e.Length);
            if (size > remaining) throw new InvalidDataException("Archive exceeds extraction limit.");
            UpdateSpace.Require(extractTo, size);
        }
        var buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            var path = Under(extractTo ?? AppContext.BaseDirectory, name);
            if (entry.Length <= 0 || entry.Length > remaining || hashes.ContainsKey(name))
                throw new InvalidDataException("Invalid package size or duplicate file.");
            remaining -= entry.Length;
            if (extractTo != null) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = extractTo == null ? null : new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var source = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count = 0;
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                count += read;
                if (count > entry.Length) throw new InvalidDataException("Invalid entry size.");
                hash.AppendData(buffer, 0, read);
                output?.Write(buffer, 0, read);
            }
            if (count != entry.Length) throw new InvalidDataException("Incomplete archive entry.");
            hashes.Add(name, Convert.ToHexString(hash.GetHashAndReset()));
        }
        if (!hashes.ContainsKey("NexusTun.exe")) throw new InvalidDataException("Missing NexusTun.exe.");
        return hashes;
    }
}
