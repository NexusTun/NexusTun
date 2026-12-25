using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace NexusTun.Desktop.Helpers;

public sealed record DiscoveredWindowsApp(
    string ExeName,
    string FullPath,
    string DisplayName,
    bool IsRunning,
    ImageSource? Icon);

internal static class WindowsAppDiscovery
{
    private static readonly HashSet<string> IgnoredExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "NexusTun.exe", "xray.exe", "sing-box.exe", "explorer.exe", "svchost.exe",
        "ApplicationFrameHost.exe", "SystemSettings.exe", "TextInputHost.exe",
        "SearchHost.exe", "StartMenuExperienceHost.exe", "ShellExperienceHost.exe",
        "RuntimeBroker.exe", "sihost.exe", "taskhostw.exe", "ctfmon.exe", "conhost.exe",
        "dwm.exe", "csrss.exe", "lsass.exe", "services.exe", "wininit.exe", "winlogon.exe",
        "spoolsv.exe", "dllhost.exe", "smartscreen.exe", "SecurityHealthSystray.exe",
        "Widgets.exe", "WidgetService.exe", "PhoneExperienceHost.exe", "LockApp.exe"
    };

    public static List<DiscoveredWindowsApp> DiscoverApps()
    {
        var byExeName = new Dictionary<string, (string Path, bool Running)>(StringComparer.OrdinalIgnoreCase);
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        bool IsCandidateExe(string? fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;
            if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(winDir) && fullPath.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)) return false;
            var fileName = Path.GetFileName(fullPath);
            if (IgnoredExeNames.Contains(fileName)) return false;
            if (fileName.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                fileName.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                fileName.Contains("crashpad", StringComparison.OrdinalIgnoreCase) ||
                fileName.Contains("updater", StringComparison.OrdinalIgnoreCase) ||
                fileName.Contains("helper", StringComparison.OrdinalIgnoreCase))
                return false;
            return File.Exists(fullPath);
        }

        // 1. Running user processes
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4) continue;
                var hasWindow = proc.MainWindowHandle != nint.Zero;
                string? path = null;
                try { path = proc.MainModule?.FileName; } catch { }
                if (!IsCandidateExe(path)) continue;

                var exeName = Path.GetFileName(path!);
                if (hasWindow || !byExeName.ContainsKey(exeName))
                {
                    byExeName[exeName] = (path!, hasWindow || (byExeName.TryGetValue(exeName, out var prev) && prev.Running));
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        // 2. Registered Windows App Paths (HKCU & HKLM)
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var appPaths = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (appPaths is null) continue;
                foreach (var subName in appPaths.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = appPaths.OpenSubKey(subName);
                        var raw = (sub?.GetValue(null) as string)?.Trim('"', ' ');
                        if (!IsCandidateExe(raw)) continue;
                        var exeName = Path.GetFileName(raw!);
                        if (!byExeName.ContainsKey(exeName))
                            byExeName[exeName] = (raw!, false);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 3. Common user-installed desktop apps under LocalAppData / Roaming AppData
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var knownPaths = new[]
        {
            Path.Combine(roamingApp, "Telegram Desktop", "Telegram.exe"),
            Path.Combine(localApp, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(localApp, "Programs", "cursor", "Cursor.exe"),
            Path.Combine(roamingApp, "Spotify", "Spotify.exe"),
            Path.Combine(localApp, "WhatsApp", "WhatsApp.exe"),
        };
        foreach (var kp in knownPaths)
        {
            if (!IsCandidateExe(kp)) continue;
            var exeName = Path.GetFileName(kp);
            if (!byExeName.ContainsKey(exeName))
                byExeName[exeName] = (kp, false);
        }

        // Discord / Slack versioned app-* folders under LocalAppData
        foreach (var vendor in new[] { ("Discord", "Discord.exe"), ("slack", "slack.exe") })
        {
            try
            {
                var root = Path.Combine(localApp, vendor.Item1);
                if (!Directory.Exists(root)) continue;
                var latest = Directory.GetDirectories(root, "app-*")
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                    .Select(d => Path.Combine(d, vendor.Item2))
                    .FirstOrDefault(File.Exists);
                if (IsCandidateExe(latest) && !byExeName.ContainsKey(vendor.Item2))
                    byExeName[vendor.Item2] = (latest!, false);
            }
            catch { }
        }

        var results = new List<DiscoveredWindowsApp>(byExeName.Count);
        foreach (var (exeName, info) in byExeName)
        {
            var friendly = GetFriendlyAppName(info.Path, exeName);
            var icon = ExtractIcon(info.Path);
            results.Add(new DiscoveredWindowsApp(exeName, info.Path, friendly, info.Running, icon));
        }

        return results
            .OrderByDescending(a => a.IsRunning)
            .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static string GetFriendlyAppName(string fullPath, string fallbackExeName)
    {
        try
        {
            if (File.Exists(fullPath))
            {
                var info = FileVersionInfo.GetVersionInfo(fullPath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                    return info.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(info.ProductName))
                    return info.ProductName.Trim();
            }
        }
        catch { }
        return Path.GetFileNameWithoutExtension(fallbackExeName);
    }

    public static ImageSource? ExtractIcon(string? path, bool isFolder = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!isFolder && !File.Exists(path)) return null;
        if (isFolder && !Directory.Exists(path)) return null;

        try
        {
            var shfi = new SHFILEINFO();
            const uint flags = 0x000000100 | 0x000000000; // SHGFI_ICON | SHGFI_LARGEICON (32x32 crisp)
            var res = SHGetFileInfoW(path, 0, ref shfi, (uint)Marshal.SizeOf(shfi), flags);
            if (res == nint.Zero || shfi.hIcon == nint.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    shfi.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DestroyIcon(shfi.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);
}
