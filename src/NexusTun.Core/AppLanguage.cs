namespace NexusTun.Core;

public static class AppLanguage
{
    private static volatile string _current = "fa";

    public static string Current => _current;
    public static bool IsEnglish => string.Equals(_current, "en", StringComparison.OrdinalIgnoreCase);
    public static bool IsPersian => !IsEnglish;

    public static string Normalize(string? code) =>
        string.Equals(code?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "fa";

    public static void Set(string? code)
    {
        _current = Normalize(code);
    }

    public static string T(string fa, string en) => IsEnglish ? en : fa;
}
