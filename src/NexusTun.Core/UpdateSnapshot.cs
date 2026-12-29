using System.Security.AccessControl;

namespace NexusTun.Core;

// Only called by the helper after the app has exited. An offline snapshot includes
// SQLite WAL, SHM and rollback files together, including unknown legacy config files.
internal sealed class UpdateSnapshot(string root, string work)
{
    private string Live => Path.Combine(root, "guiConfigs");
    private string Snapshot => Path.Combine(work, "original-config");
    internal string Failed => Path.Combine(work, "failed-config");

    internal static IEnumerable<string> Files(string dir)
    {
        UpdateFiles.RejectLink(dir);
        foreach (var path in Directory.EnumerateFileSystemEntries(dir))
        {
            UpdateFiles.RejectLink(path);
            if (Directory.Exists(path))
            {
                foreach (var nested in Files(path)) yield return nested;
            }
            else yield return path;
        }
    }

    internal static long Size(string root)
    {
        var path = Path.Combine(root, "guiConfigs");
        return Directory.Exists(path) ? Files(path).Sum(file => new FileInfo(file).Length) : 0;
    }

    private static IEnumerable<string> Entries(string dir)
    {
        UpdateFiles.RejectLink(dir);
        yield return dir;
        foreach (var path in Directory.EnumerateFileSystemEntries(dir))
        {
            UpdateFiles.RejectLink(path);
            if (Directory.Exists(path))
            {
                foreach (var nested in Entries(path)) yield return nested;
            }
            else yield return path;
        }
    }

    private static FileSystemInfo Info(string path) =>
        Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);

    private static string Access(string path) =>
        (Info(path) is DirectoryInfo d ? (FileSystemSecurity)d.GetAccessControl(AccessControlSections.Access)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Access))
        .GetSecurityDescriptorSddlForm(AccessControlSections.Access);

    private static FileSystemSecurity Parse(string path, string value)
    {
        FileSystemSecurity acl = Directory.Exists(path) ? new DirectorySecurity() : new FileSecurity();
        acl.SetSecurityDescriptorSddlForm(value, AccessControlSections.Access);
        return acl;
    }

    private static bool Matches(string dir, ConfigImage image, bool checkAccess = false)
    {
        if (!UpdateFiles.Exists(dir)) return !image.Existed;
        if (!image.Existed) return false;
        int count = 0, files = 0;
        foreach (var path in Entries(dir))
        {
            var key = Path.GetRelativePath(dir, path);
            if (!image.Access.TryGetValue(key, out var value)) return false;
            if (checkAccess && Access(path) != value) return false;
            count++;
            if (Directory.Exists(path)) continue;
            if (!image.Hashes.TryGetValue(key, out var hash) || UpdateFiles.Hash(path) != hash) return false;
            files++;
        }
        return count == image.Access.Count && files == image.Hashes.Count;
    }

    private static ConfigImage CopyTree(string from, string to)
    {
        if (UpdateFiles.Exists(to)) throw new IOException("Backup destination already exists.");
        var sources = new Dictionary<string, FileStream>();
        try
        {
            // Exclude writers across the entire SQLite generation, including WAL and SHM.
            foreach (var path in Files(from))
                sources.Add(path, File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read));

            var image = new ConfigImage(true, [], []);
            foreach (var path in Entries(from))
            {
                var key = Path.GetRelativePath(from, path);
                image.Access.Add(key, Access(path));
                var target = key == "." ? to : Path.Combine(to, key);
                if (Directory.Exists(path)) Directory.CreateDirectory(target);
                else
                {
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                    sources[path].CopyTo(output);
                    output.Flush(true);
                    image.Hashes.Add(key, UpdateFiles.Hash(path));
                }
            }
            if (!Matches(to, image) || !Matches(from, image, true))
                throw new IOException("Settings backup verification failed.");
            return image;
        }
        finally { foreach (var source in sources.Values) source.Dispose(); }
    }

    internal ConfigImage Capture()
    {
        var image = UpdateFiles.Exists(Live) ? CopyTree(Live, Snapshot) : new ConfigImage(false, [], []);
        Validate(image);
        return image;
    }

    internal void Validate(ConfigImage image)
    {
        if (!Matches(Snapshot, image)) throw new IOException("Damaged settings backup. Original data retained.");
        if (image.Existed)
            foreach (var path in Entries(Snapshot))
                Parse(path, image.Access[Path.GetRelativePath(Snapshot, path)]);
    }

    internal void Restore(ConfigImage image, Action<string>? checkpoint = null)
    {
        Validate(image);
        if (!Matches(Live, image))
        {
            var temporary = Path.Combine(work, "restore-config");
            if (image.Existed)
            {
                if (UpdateFiles.Exists(temporary) && !Matches(temporary, image))
                    Directory.Move(temporary, Path.Combine(work, "incomplete-" + Guid.NewGuid().ToString("N")));
                if (!UpdateFiles.Exists(temporary)) CopyTree(Snapshot, temporary);
                if (!Matches(temporary, image)) throw new IOException("Invalid recovery copy.");
            }
            if (UpdateFiles.Exists(Live))
            {
                if (UpdateFiles.Exists(Failed)) throw new IOException("Another settings generation exists. Backups retained.");
                Directory.Move(Live, Failed);
                checkpoint?.Invoke("config-moved");
            }
            if (image.Existed) Directory.Move(temporary, Live);
            checkpoint?.Invoke("config-restored");
        }
        if (image.Existed)
        {
            foreach (var path in Entries(Live))
            {
                var value = image.Access[Path.GetRelativePath(Live, path)];
                if (Access(path) == value) continue;
                var acl = Parse(path, value);
                if (acl is DirectorySecurity directory) new DirectoryInfo(path).SetAccessControl(directory);
                else new FileInfo(path).SetAccessControl((FileSecurity)acl);
            }
        }
        VerifyRestored(image);
    }

    internal void VerifyRestored(ConfigImage image)
    {
        if (!Matches(Live, image, true)) throw new IOException("Restored settings or permissions differ. Backups retained.");
    }
}

internal static class UpdateSpace
{
    internal const long Reserve = 64L * 1024 * 1024;
    internal static void Require(string root, long bytes, long? available = null)
    {
        var free = available ?? new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
        if (free < checked(bytes + Reserve))
            throw new IOException($"فضای کافی نیست / Free at least {Math.Ceiling((bytes + Reserve - free) / 1048576d)} MiB more for update and recovery.");
    }

    internal static void BeforeDownload(string cache, string destination, long size,
        long? cacheFree = null, long? destinationFree = null)
    {
        var sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(cache)),
            Path.GetPathRoot(Path.GetFullPath(destination)), StringComparison.OrdinalIgnoreCase);
        // Existing partial bytes already occupy disk. Allow a fresh working file
        // and a complete verified destination before releasing the older copy.
        Require(cache, sameVolume ? checked(2 * size) : size, cacheFree);
        if (!sameVolume) Require(destination, size, destinationFree);
    }

    internal static void BeforeInstall(string root, string work, IEnumerable<string> files, bool includeHelper, long? available = null)
    {
        long backup = 0, largest = 0, largestOld = 0, growth = 0;
        foreach (var name in files)
        {
            var current = new FileInfo(UpdateFiles.Under(root, name));
            var length = current.Exists ? current.Length : 0;
            var incoming = new FileInfo(UpdateFiles.Under(Path.Combine(work, "payload"), name)).Length;
            backup = checked(backup + length);
            growth = checked(growth + Math.Max(0, incoming - length));
            largest = Math.Max(largest, incoming);
            largestOld = Math.Max(largestOld, length);
        }
        var exe = new FileInfo(Path.Combine(root, "NexusTun.exe")).Length;
        Require(root, checked(backup + growth + largest + largestOld + 2 * UpdateSnapshot.Size(root) + (includeHelper ? exe : 0)), available);
    }
}
