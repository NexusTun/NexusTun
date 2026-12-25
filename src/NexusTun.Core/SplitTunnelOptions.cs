using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ServiceLib.Models.CoreConfigs;

namespace NexusTun.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SplitTunnelMode
{
    Include = 0,
    Exclude = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SplitTunnelMatchKind
{
    ProcessName = 0,
    ExactPath = 1,
    Folder = 2
}

public sealed record SplitTunnelApp(
    SplitTunnelMatchKind Kind,
    string Value,
    string DisplayName,
    string? IconSourcePath = null)
{
    public string NormalizedKey => $"{Kind}:{Value.Trim().TrimEnd('\\', '/').ToLowerInvariant()}";
}

public sealed record SplitTunnelOptions(
    bool Enabled = false,
    SplitTunnelMode Mode = SplitTunnelMode.Include,
    SplitTunnelApp[]? Apps = null)
{
    [JsonIgnore]
    public SplitTunnelApp[] Entries => Apps ?? [];

    [JsonIgnore]
    public bool IsActive => Enabled && Entries.Length > 0;

    public SplitTunnelSpec? ToCoreSpec(string? extraTemporaryPath = null)
    {
        if (!IsActive) return null;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var regexes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var app in Entries)
        {
            var raw = app.Value?.Trim();
            if (string.IsNullOrWhiteSpace(raw)) continue;

            switch (app.Kind)
            {
                case SplitTunnelMatchKind.ProcessName:
                    var exeName = Path.GetFileName(raw);
                    if (!string.IsNullOrWhiteSpace(exeName))
                    {
                        if (!exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            exeName += ".exe";
                        names.Add(exeName);
                    }
                    break;

                case SplitTunnelMatchKind.ExactPath:
                    var normalizedPath = raw.Replace('/', '\\');
                    if (Path.IsPathFullyQualified(normalizedPath))
                        paths.Add(normalizedPath);
                    break;

                case SplitTunnelMatchKind.Folder:
                    var folderRegex = BuildWindowsFolderRegex(raw);
                    if (!string.IsNullOrEmpty(folderRegex))
                        regexes.Add(folderRegex);
                    break;
            }
        }

        if (!string.IsNullOrWhiteSpace(extraTemporaryPath))
        {
            paths.Add(extraTemporaryPath.Replace('/', '\\'));
        }

        if (names.Count == 0 && paths.Count == 0 && regexes.Count == 0)
            return null;

        return new SplitTunnelSpec(
            IsExclude: Mode == SplitTunnelMode.Exclude,
            ProcessNames: [.. names],
            ProcessPaths: [.. paths],
            ProcessPathRegexes: [.. regexes]);
    }

    internal static string? BuildWindowsFolderRegex(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return null;
        var clean = folderPath.Trim().Replace('/', '\\').TrimEnd('\\');
        if (!Path.IsPathFullyQualified(clean)) return null;
        return $@"(?i)^{Regex.Escape(clean + "\\")}.+";
    }
}
