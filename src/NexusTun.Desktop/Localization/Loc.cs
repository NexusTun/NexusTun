using System.Windows;
using NexusTun.Core;

namespace NexusTun.Desktop.Localization;

public static class Loc
{
    private const string FaUri = "Localization/Strings.fa.xaml";
    private const string EnUri = "Localization/Strings.en.xaml";

    private static ResourceDictionary? _activeDict;

    public static string CurrentLanguage => AppLanguage.Current;
    public static bool IsEnglish => AppLanguage.IsEnglish;
    public static bool IsPersian => AppLanguage.IsPersian;
    public static FlowDirection CurrentFlowDirection => FlowDirection.RightToLeft;

    public static event Action? LanguageChanged;

    public static void Apply(string? languageCode, bool notify = true)
    {
        var normalized = AppLanguage.Normalize(languageCode);
        AppLanguage.Set(normalized);

        var app = Application.Current;
        if (app is not null)
        {
            var uri = new Uri(normalized == "en" ? EnUri : FaUri, UriKind.Relative);
            var nextDict = new ResourceDictionary { Source = uri };
            var merged = app.Resources.MergedDictionaries;

            if (_activeDict is not null)
            {
                var idx = merged.IndexOf(_activeDict);
                if (idx >= 0)
                {
                    merged[idx] = nextDict;
                }
                else
                {
                    merged.Add(nextDict);
                }
            }
            else
            {
                var existing = merged.FirstOrDefault(d =>
                    d.Source is not null &&
                    (d.Source.OriginalString.Contains("Strings.fa.xaml", StringComparison.OrdinalIgnoreCase) ||
                     d.Source.OriginalString.Contains("Strings.en.xaml", StringComparison.OrdinalIgnoreCase)));
                if (existing is not null)
                {
                    var idx = merged.IndexOf(existing);
                    merged[idx] = nextDict;
                }
                else
                {
                    merged.Add(nextDict);
                }
            }

            _activeDict = nextDict;
        }

        if (notify)
        {
            LanguageChanged?.Invoke();
        }
    }

    public static string T(string fa, string en) => IsEnglish ? $"\u2066{en}\u2069" : fa;

    public static string Get(string key, string fallback = "")
    {
        if (Application.Current?.TryFindResource(key) is string s)
        {
            return s;
        }
        return fallback;
    }

    public static string F(string key, params object[] args)
    {
        var template = Get(key);
        return string.IsNullOrEmpty(template) ? string.Empty : string.Format(template, args);
    }
}
