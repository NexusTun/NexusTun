using System.Text;
using System.Text.RegularExpressions;
using ServiceLib.Models.Entities;

namespace NexusTun.Core;

public sealed record ParsedServerMeta(
    string DisplayName,
    string CountryCode,
    string CountryNameFa,
    bool IsIranTunnel);

/// <summary>
/// Parses NexusTun / PasarGuard server remarks (e.g. "🇮🇷NEXUSTUN-FR2🇫🇷", "🇩🇪NEXUSTUN-DE1🇩🇪 خانگی")
/// into clean display names, ISO country codes for vector flags, Persian country names,
/// and filters out non-connectable dummy/info nodes (e.g. Address = 0.0.0.0).
/// </summary>
public static partial class ServerRemarkParser
{
    private static readonly Dictionary<string, string> CountryNamesFa = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FR"] = "فرانسه", ["DE"] = "آلمان", ["NL"] = "هلند", ["US"] = "آمریکا",
        ["FI"] = "فنلاند", ["TR"] = "ترکیه", ["AE"] = "امارات", ["GB"] = "انگلستان",
        ["UK"] = "انگلستان", ["CA"] = "کانادا", ["SG"] = "سنگاپور", ["JP"] = "ژاپن",
        ["SE"] = "سوئد", ["CH"] = "سوئیس", ["AT"] = "اتریش", ["PL"] = "لهستان",
        ["IR"] = "ایران", ["RU"] = "روسیه", ["IT"] = "ایتالیا", ["ES"] = "اسپانیا",
        ["AU"] = "استرالیا", ["HK"] = "هنگ‌کنگ", ["NO"] = "نروژ", ["DK"] = "دانمارک",
        ["BE"] = "بلژیک", ["IE"] = "ایرلند", ["UA"] = "اوکراین", ["RO"] = "رومانی",
        ["BG"] = "بلغارستان", ["CZ"] = "چک", ["HU"] = "مجارستان", ["EE"] = "استونی",
        ["LV"] = "لتونی", ["LT"] = "لیتوانی", ["LU"] = "لوکزامبورگ", ["MD"] = "مولداوی",
        ["RS"] = "صربستان", ["GR"] = "یونان", ["PT"] = "پرتغال", ["IN"] = "هند",
        ["KR"] = "کره جنوبی", ["TW"] = "تایوان", ["BR"] = "برزیل", ["MX"] = "مکزیک",
        ["AR"] = "آرژانتین", ["ZA"] = "آفریقای جنوبی", ["KZ"] = "قزاقستان", ["AM"] = "ارمنستان",
        ["GE"] = "گرجستان", ["AZ"] = "آذربایجان", ["IQ"] = "عراق", ["QA"] = "قطر",
        ["SA"] = "عربستان", ["BH"] = "بحرین", ["OM"] = "عمان", ["KW"] = "کویت",
        ["CY"] = "قبرس", ["SK"] = "اسلواکی", ["SI"] = "اسلوونی", ["HR"] = "کرواسی",
        ["IS"] = "ایسلند", ["VN"] = "ویتنام", ["TH"] = "تایلند", ["MY"] = "مالزی",
        ["ID"] = "اندونزی", ["PH"] = "فیلیپین", ["NZ"] = "نیوزیلند", ["IL"] = "اسرائیل",
        ["UN"] = "بین‌المللی"
    };

    private static readonly Dictionary<string, string> CountryNamesEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FR"] = "France", ["DE"] = "Germany", ["NL"] = "Netherlands", ["US"] = "United States",
        ["FI"] = "Finland", ["TR"] = "Turkey", ["AE"] = "UAE", ["GB"] = "United Kingdom",
        ["UK"] = "United Kingdom", ["CA"] = "Canada", ["SG"] = "Singapore", ["JP"] = "Japan",
        ["SE"] = "Sweden", ["CH"] = "Switzerland", ["AT"] = "Austria", ["PL"] = "Poland",
        ["IR"] = "Iran", ["RU"] = "Russia", ["IT"] = "Italy", ["ES"] = "Spain",
        ["AU"] = "Australia", ["HK"] = "Hong Kong", ["NO"] = "Norway", ["DK"] = "Denmark",
        ["BE"] = "Belgium", ["IE"] = "Ireland", ["UA"] = "Ukraine", ["RO"] = "Romania",
        ["BG"] = "Bulgaria", ["CZ"] = "Czechia", ["HU"] = "Hungary", ["EE"] = "Estonia",
        ["LV"] = "Latvia", ["LT"] = "Lithuania", ["LU"] = "Luxembourg", ["MD"] = "Moldova",
        ["RS"] = "Serbia", ["GR"] = "Greece", ["PT"] = "Portugal", ["IN"] = "India",
        ["KR"] = "South Korea", ["TW"] = "Taiwan", ["BR"] = "Brazil", ["MX"] = "Mexico",
        ["AR"] = "Argentina", ["ZA"] = "South Africa", ["KZ"] = "Kazakhstan", ["AM"] = "Armenia",
        ["GE"] = "Georgia", ["AZ"] = "Azerbaijan", ["IQ"] = "Iraq", ["QA"] = "Qatar",
        ["SA"] = "Saudi Arabia", ["BH"] = "Bahrain", ["OM"] = "Oman", ["KW"] = "Kuwait",
        ["CY"] = "Cyprus", ["SK"] = "Slovakia", ["SI"] = "Slovenia", ["HR"] = "Croatia",
        ["IS"] = "Iceland", ["VN"] = "Vietnam", ["TH"] = "Thailand", ["MY"] = "Malaysia",
        ["ID"] = "Indonesia", ["PH"] = "Philippines", ["NZ"] = "New Zealand", ["IL"] = "Israel",
        ["UN"] = "Global"
    };

    public static string GetLocalizedCountryName(string? countryCode)
    {
        var code = string.IsNullOrWhiteSpace(countryCode) ? "UN" : countryCode.Trim().ToUpperInvariant();
        if (AppLanguage.IsEnglish)
        {
            return CountryNamesEn.TryGetValue(code, out var en) ? en : "Global";
        }
        return CountryNamesFa.TryGetValue(code, out var fa) ? fa : "بین‌المللی";
    }

    private static readonly HashSet<string> DummyAddresses = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "0.0.0.0", "::"
    };

    public static bool IsDummyInfoNode(ProfileItem item)
    {
        if (item is null)
        {
            return true;
        }

        var addr = (item.Address ?? string.Empty).Trim();
        return DummyAddresses.Contains(addr) || item.Port <= 0 || item.Port > 65535;
    }

    public static ParsedServerMeta Parse(string? rawRemark)
    {
        var input = (rawRemark ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(input))
        {
            return new ParsedServerMeta("Server", "UN", GetLocalizedCountryName("UN"), false);
        }

        var flags = ExtractRegionalIndicatorFlags(input);
        var isIranTunnel = false;
        var countryCode = "UN";

        if (flags.Count >= 2 && flags[0] == "IR")
        {
            isIranTunnel = true;
            countryCode = flags.FirstOrDefault(f => f != "IR") ?? "UN";
        }
        else if (flags.Count >= 1)
        {
            countryCode = flags[^1];
            if (flags.Contains("IR") && countryCode != "IR")
            {
                isIranTunnel = true;
            }
        }

        // Remove regional indicator flag emojis from display text so Windows doesn't render ugly "IR"/"FR" letters
        var cleaned = StripRegionalIndicators(input);
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();

        // Fallback country detection from server name tokens (case-sensitive so English words like "In" never match "IN")
        if (countryCode == "UN")
        {
            var match = CountryTokenRegex().Match(cleaned);
            if (!match.Success)
            {
                match = AmbiguousCountryTokenRegex().Match(cleaned);
            }
            if (match.Success)
            {
                var token = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                if (token == "UK") token = "GB";
                if (CountryNamesFa.ContainsKey(token))
                {
                    countryCode = token;
                }
            }
        }

        if (countryCode == "UK")
        {
            countryCode = "GB";
        }

        // Also detect Persian "همه اینترنت" or "تانل" hints if only destination flag was set
        if (!isIranTunnel && (cleaned.Contains("تانل") || cleaned.Contains("همه اینترنت")))
        {
            isIranTunnel = true;
        }

        var countryFa = GetLocalizedCountryName(countryCode);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = $"NEXUSTUN-{countryCode}";
        }

        return new ParsedServerMeta(cleaned, countryCode, countryFa, isIranTunnel);
    }

    private static List<string> ExtractRegionalIndicatorFlags(string text)
    {
        var result = new List<string>();
        var runes = text.EnumerateRunes().ToArray();
        for (var i = 0; i < runes.Length - 1; i++)
        {
            var a = runes[i].Value;
            var b = runes[i + 1].Value;
            if (IsRegionalIndicator(a) && IsRegionalIndicator(b))
            {
                var c1 = (char)('A' + (a - 0x1F1E6));
                var c2 = (char)('A' + (b - 0x1F1E6));
                result.Add($"{c1}{c2}");
                i++; // skip second rune of pair
            }
        }
        return result;
    }

    private static string StripRegionalIndicators(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsRegionalIndicator(rune.Value))
            {
                continue;
            }
            sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    private static bool IsRegionalIndicator(int codePoint) => codePoint is >= 0x1F1E6 and <= 0x1F1FF;

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    // Unambiguous 2-letter uppercase country codes (can appear standalone or with digits, e.g. "DE", "FR2", "NL-1")
    [GeneratedRegex(@"(?:^|[\s\-_])(FR|DE|NL|FI|TR|AE|GB|UK|CA|SG|JP|SE|CH|PL|RU|ES|AU|HK|DK|IE|UA|RO|BG|CZ|HU|EE|LV|LT|LU|MD|RS|GR|PT|KR|TW|BR|MX|AR|ZA|KZ|GE|AZ|IQ|QA|SA|BH|OM|KW|CY|SK|SI|HR|VN|TH|PH|NZ|IL)(?:\d|\b)")]
    private static partial Regex CountryTokenRegex();

    // Codes that collide with common English words (IN, IS, IT, US, NO, AT, BE, AM, ID, MY)
    // require either a trailing digit (US1, IN2) or a dash/underscore prefix (NODE-US, VIP_IN)
    [GeneratedRegex(@"(?:(?:[\-_])(US|IN|IS|IT|NO|AT|BE|AM|ID|MY)(?:\d|\b)|(?:^|\s)(US|IN|IS|IT|NO|AT|BE|AM|ID|MY)\d)")]
    private static partial Regex AmbiguousCountryTokenRegex();
}
