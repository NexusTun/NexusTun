using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// Crisp offline vector country flag renderer for WPF (60+ VPN regions + clean ISO badge fallback).
/// </summary>
public sealed class CountryFlagControl : FrameworkElement
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Pen BorderPen = FreezePen(Color.FromArgb(60, 255, 255, 255), 0.8);

    public static readonly DependencyProperty CountryCodeProperty =
        DependencyProperty.Register(nameof(CountryCode), typeof(string), typeof(CountryFlagControl),
            new FrameworkPropertyMetadata("UN", FrameworkPropertyMetadataOptions.AffectsRender));

    public string CountryCode
    {
        get => (string)GetValue(CountryCodeProperty);
        set => SetValue(CountryCodeProperty, value);
    }

    public CountryFlagControl()
    {
        FlowDirection = FlowDirection.LeftToRight;
        Width = 26;
        Height = 18;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth > 0 ? ActualWidth : 26;
        var h = ActualHeight > 0 ? ActualHeight : 18;
        var rect = new Rect(0, 0, w, h);
        dc.PushClip(new RectangleGeometry(rect, 3.5, 3.5));

        var code = (CountryCode ?? "UN").Trim().ToUpperInvariant();
        if (code == "UK") code = "GB";

        switch (code)
        {
            // Vertical tricolors
            case "FR": TriV(dc, w, h, "#002395", "#FFFFFF", "#ED2939"); break;
            case "IT": TriV(dc, w, h, "#009246", "#FFFFFF", "#CE2B37"); break;
            case "BE": TriV(dc, w, h, "#141414", "#FDDA24", "#EF3340"); break;
            case "IE": TriV(dc, w, h, "#169B62", "#FFFFFF", "#FF883E"); break;
            case "RO": TriV(dc, w, h, "#002B7F", "#FCD116", "#CE1126"); break;
            case "MD":
                TriV(dc, w, h, "#0046AE", "#FFD200", "#CC092F");
                dc.DrawEllipse(Brush("#8B5A2B"), null, new Point(w / 2, h / 2), h * 0.14, h * 0.14);
                break;
            case "MX":
                TriV(dc, w, h, "#006847", "#FFFFFF", "#CE1126");
                dc.DrawEllipse(Brush("#7C4D25"), null, new Point(w / 2, h / 2), h * 0.14, h * 0.14);
                break;

            // Horizontal tricolors
            case "DE": TriH(dc, w, h, "#141414", "#DD0000", "#FFCE00"); break;
            case "NL": TriH(dc, w, h, "#AE1C28", "#FFFFFF", "#21468B"); break;
            case "LU": TriH(dc, w, h, "#ED2939", "#FFFFFF", "#00A1DE"); break;
            case "AT": TriH(dc, w, h, "#ED2939", "#FFFFFF", "#ED2939"); break;
            case "RU": TriH(dc, w, h, "#FFFFFF", "#0039A6", "#D52B1E"); break;
            case "BG": TriH(dc, w, h, "#FFFFFF", "#00966E", "#D62612"); break;
            case "HU": TriH(dc, w, h, "#CD2A3E", "#FFFFFF", "#436F4D"); break;
            case "EE": TriH(dc, w, h, "#0072CE", "#141414", "#FFFFFF"); break;
            case "LT": TriH(dc, w, h, "#FDB913", "#006A44", "#C1272D"); break;
            case "AM": TriH(dc, w, h, "#D90012", "#0033A0", "#F2A800"); break;
            case "AZ":
                TriH(dc, w, h, "#00B5E2", "#EF3340", "#509E2F");
                dc.DrawEllipse(Brushes.White, null, new Point(w / 2, h / 2), h * 0.12, h * 0.12);
                break;
            case "IR":
                TriH(dc, w, h, "#239F40", "#FFFFFF", "#DA0000");
                dc.DrawEllipse(Brush("#DA0000"), null, new Point(w / 2, h / 2), h * 0.12, h * 0.12);
                break;
            case "IQ":
                TriH(dc, w, h, "#CE1126", "#FFFFFF", "#141414");
                FillRect(dc, w * 0.32, h * 0.44, w * 0.36, h * 0.12, "#007A3D");
                break;
            case "IN":
                TriH(dc, w, h, "#FF9933", "#FFFFFF", "#138808");
                dc.DrawEllipse(null, FreezePen(Color.FromRgb(0x00, 0x00, 0x80), 1.1), new Point(w / 2, h / 2), h * 0.12, h * 0.12);
                break;
            case "AR":
                TriH(dc, w, h, "#74ACDF", "#FFFFFF", "#74ACDF");
                dc.DrawEllipse(Brush("#F6B40E"), null, new Point(w / 2, h / 2), h * 0.13, h * 0.13);
                break;
            case "ES":
                FillRect(dc, 0, 0, w, h * 0.25, "#AA151B");
                FillRect(dc, 0, h * 0.25, w, h * 0.5, "#F1BF00");
                FillRect(dc, 0, h * 0.75, w, h * 0.25 + 1, "#AA151B");
                FillRect(dc, w * 0.24, h * 0.36, w * 0.12, h * 0.28, "#AA151B");
                break;
            case "LV":
                FillRect(dc, 0, 0, w, h * 0.4, "#9E3039");
                FillRect(dc, 0, h * 0.4, w, h * 0.2, "#FFFFFF");
                FillRect(dc, 0, h * 0.6, w, h * 0.4 + 1, "#9E3039");
                break;
            case "RS": TriH(dc, w, h, "#C6363C", "#0C4076", "#FFFFFF"); break;
            case "SK": TriH(dc, w, h, "#FFFFFF", "#0B4EA2", "#EE1C25"); break;
            case "SI": TriH(dc, w, h, "#FFFFFF", "#005DA4", "#ED1C24"); break;
            case "HR":
                TriH(dc, w, h, "#FF0000", "#FFFFFF", "#171796");
                FillRect(dc, w * 0.43, h * 0.34, w * 0.14, h * 0.26, "#FF0000");
                break;

            // Bicolors
            case "PL":
                FillRect(dc, 0, 0, w, h / 2, "#FFFFFF");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#DC143C");
                break;
            case "ID":
                FillRect(dc, 0, 0, w, h / 2, "#CE1126");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#FFFFFF");
                break;
            case "UA":
                FillRect(dc, 0, 0, w, h / 2, "#005BBB");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#FFD500");
                break;
            case "PT":
                FillRect(dc, 0, 0, w * 0.4, h, "#006600");
                FillRect(dc, w * 0.4, 0, w * 0.6 + 1, h, "#FF0000");
                dc.DrawEllipse(Brush("#FFCC00"), null, new Point(w * 0.4, h * 0.5), h * 0.18, h * 0.18);
                break;

            // Nordic crosses
            case "FI": Nordic(dc, w, h, "#FFFFFF", "#003580", null); break;
            case "SE": Nordic(dc, w, h, "#006AA7", "#FECC00", null); break;
            case "DK": Nordic(dc, w, h, "#C60C30", "#FFFFFF", null); break;
            case "NO": Nordic(dc, w, h, "#BA0C2F", "#00205B", "#FFFFFF"); break;
            case "IS": Nordic(dc, w, h, "#02529C", "#DC1E35", "#FFFFFF"); break;

            // Crosses & special patterns
            case "CH":
                FillRect(dc, 0, 0, w, h, "#D52B1E");
                FillRect(dc, w * 0.42, h * 0.2, w * 0.16, h * 0.6, "#FFFFFF");
                FillRect(dc, w * 0.28, h * 0.4, w * 0.44, h * 0.2, "#FFFFFF");
                break;
            case "GE":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                FillRect(dc, w * 0.42, 0, w * 0.16, h, "#FF0000");
                FillRect(dc, 0, h * 0.38, w, h * 0.24, "#FF0000");
                break;
            case "TR":
                FillRect(dc, 0, 0, w, h, "#E30A17");
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.42, h * 0.5), h * 0.27, h * 0.27);
                dc.DrawEllipse(Brush("#E30A17"), null, new Point(w * 0.47, h * 0.5), h * 0.21, h * 0.21);
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.63, h * 0.5), h * 0.08, h * 0.08);
                break;
            case "AE":
                TriH(dc, w, h, "#00732F", "#FFFFFF", "#111111");
                FillRect(dc, 0, 0, w * 0.26, h, "#FF0000");
                break;
            case "KW":
                TriH(dc, w, h, "#007A3D", "#FFFFFF", "#CE1126");
                FillRect(dc, 0, 0, w * 0.24, h, "#141414");
                break;
            case "OM":
                TriH(dc, w, h, "#FFFFFF", "#DB161B", "#008000");
                FillRect(dc, 0, 0, w * 0.28, h, "#DB161B");
                break;
            case "BH":
                FillRect(dc, 0, 0, w, h, "#CE1126");
                FillRect(dc, 0, 0, w * 0.3, h, "#FFFFFF");
                break;
            case "QA":
                FillRect(dc, 0, 0, w, h, "#8D1B3D");
                FillRect(dc, 0, 0, w * 0.3, h, "#FFFFFF");
                break;
            case "SA":
                FillRect(dc, 0, 0, w, h, "#006C35");
                FillRect(dc, w * 0.22, h * 0.42, w * 0.56, h * 0.14, "#FFFFFF");
                break;
            case "US":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                for (var i = 0; i < 7; i++) FillRect(dc, 0, i * (h / 6.5), w, h / 13, "#B22234");
                FillRect(dc, 0, 0, w * 0.44, h * 0.54, "#3C3B6E");
                break;
            case "MY":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                for (var i = 0; i < 7; i++) FillRect(dc, 0, i * (h / 6.5), w, h / 13, "#CC0001");
                FillRect(dc, 0, 0, w * 0.46, h * 0.54, "#010066");
                dc.DrawEllipse(Brush("#FFCC00"), null, new Point(w * 0.22, h * 0.27), h * 0.15, h * 0.15);
                break;
            case "GB":
                FillRect(dc, 0, 0, w, h, "#012169");
                dc.DrawLine(new Pen(Brushes.White, h * 0.22), new Point(0, 0), new Point(w, h));
                dc.DrawLine(new Pen(Brushes.White, h * 0.22), new Point(w, 0), new Point(0, h));
                dc.DrawLine(new Pen(Brush("#C8102E"), h * 0.1), new Point(0, 0), new Point(w, h));
                dc.DrawLine(new Pen(Brush("#C8102E"), h * 0.1), new Point(w, 0), new Point(0, h));
                FillRect(dc, w * 0.4, 0, w * 0.2, h, "#FFFFFF");
                FillRect(dc, 0, h * 0.36, w, h * 0.28, "#FFFFFF");
                FillRect(dc, w * 0.44, 0, w * 0.12, h, "#C8102E");
                FillRect(dc, 0, h * 0.42, w, h * 0.16, "#C8102E");
                break;
            case "AU":
            case "NZ":
                FillRect(dc, 0, 0, w, h, "#00008B");
                FillRect(dc, 0, 0, w * 0.48, h * 0.52, "#012169");
                FillRect(dc, w * 0.2, 0, w * 0.08, h * 0.52, "#FFFFFF");
                FillRect(dc, 0, h * 0.21, w * 0.48, h * 0.1, "#FFFFFF");
                FillRect(dc, w * 0.22, 0, w * 0.04, h * 0.52, "#C8102E");
                FillRect(dc, 0, h * 0.23, w * 0.48, h * 0.06, "#C8102E");
                dc.DrawEllipse(code == "NZ" ? Brush("#CC142B") : Brushes.White, null, new Point(w * 0.74, h * 0.34), h * 0.07, h * 0.07);
                dc.DrawEllipse(code == "NZ" ? Brush("#CC142B") : Brushes.White, null, new Point(w * 0.78, h * 0.68), h * 0.07, h * 0.07);
                break;
            case "CA":
                FillRect(dc, 0, 0, w * 0.25, h, "#D80621");
                FillRect(dc, w * 0.25, 0, w * 0.5, h, "#FFFFFF");
                FillRect(dc, w * 0.75, 0, w * 0.25 + 1, h, "#D80621");
                dc.DrawEllipse(Brush("#D80621"), null, new Point(w / 2, h / 2), h * 0.18, h * 0.18);
                break;
            case "SG":
                FillRect(dc, 0, 0, w, h / 2, "#EF3340");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#FFFFFF");
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.24, h * 0.25), h * 0.15, h * 0.15);
                dc.DrawEllipse(Brush("#EF3340"), null, new Point(w * 0.29, h * 0.25), h * 0.12, h * 0.12);
                break;
            case "JP":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                dc.DrawEllipse(Brush("#BC002D"), null, new Point(w / 2, h / 2), h * 0.28, h * 0.28);
                break;
            case "KR":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                dc.DrawEllipse(Brush("#CD2E3A"), null, new Point(w / 2, h * 0.45), h * 0.24, h * 0.2);
                dc.DrawEllipse(Brush("#0047A0"), null, new Point(w / 2, h * 0.56), h * 0.24, h * 0.18);
                break;
            case "TW":
                FillRect(dc, 0, 0, w, h, "#FE0000");
                FillRect(dc, 0, 0, w * 0.48, h * 0.52, "#000095");
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.24, h * 0.26), h * 0.13, h * 0.13);
                break;
            case "HK":
                FillRect(dc, 0, 0, w, h, "#DE2910");
                dc.DrawEllipse(Brushes.White, null, new Point(w / 2, h / 2), h * 0.22, h * 0.22);
                break;
            case "VN":
                FillRect(dc, 0, 0, w, h, "#DA251D");
                dc.DrawEllipse(Brush("#FFFF00"), null, new Point(w / 2, h / 2), h * 0.22, h * 0.22);
                break;
            case "TH":
                FillRect(dc, 0, 0, w, h, "#A51931");
                FillRect(dc, 0, h * 0.17, w, h * 0.66, "#FFFFFF");
                FillRect(dc, 0, h * 0.33, w, h * 0.34, "#2D2A4A");
                break;
            case "BR":
                FillRect(dc, 0, 0, w, h, "#009C3B");
                dc.DrawGeometry(Brush("#FFDF00"), null, new PathGeometry([new PathFigure(
                    new Point(w / 2, h * 0.12),
                    [new LineSegment(new Point(w * 0.88, h / 2), true), new LineSegment(new Point(w / 2, h * 0.88), true), new LineSegment(new Point(w * 0.12, h / 2), true)],
                    true)]));
                dc.DrawEllipse(Brush("#002776"), null, new Point(w / 2, h / 2), h * 0.2, h * 0.2);
                break;
            case "CZ":
                FillRect(dc, 0, 0, w, h / 2, "#FFFFFF");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#D7141A");
                dc.DrawGeometry(Brush("#11457E"), null, new PathGeometry([new PathFigure(
                    new Point(0, 0), [new LineSegment(new Point(w * 0.5, h / 2), true), new LineSegment(new Point(0, h), true)], true)]));
                break;
            case "PH":
                FillRect(dc, 0, 0, w, h / 2, "#0038A8");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#CE1126");
                dc.DrawGeometry(Brushes.White, null, new PathGeometry([new PathFigure(
                    new Point(0, 0), [new LineSegment(new Point(w * 0.44, h / 2), true), new LineSegment(new Point(0, h), true)], true)]));
                dc.DrawEllipse(Brush("#FCD116"), null, new Point(w * 0.16, h / 2), h * 0.12, h * 0.12);
                break;
            case "GR":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                for (var i = 0; i < 5; i++) FillRect(dc, 0, i * (h / 4.5), w, h / 9, "#0D5EAF");
                FillRect(dc, 0, 0, w * 0.4, h * 0.56, "#0D5EAF");
                FillRect(dc, w * 0.16, 0, w * 0.08, h * 0.56, "#FFFFFF");
                FillRect(dc, 0, h * 0.23, w * 0.4, h * 0.1, "#FFFFFF");
                break;
            case "IL":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                FillRect(dc, 0, h * 0.14, w, h * 0.14, "#0038B8");
                FillRect(dc, 0, h * 0.72, w, h * 0.14, "#0038B8");
                dc.DrawEllipse(null, FreezePen(Color.FromRgb(0x00, 0x38, 0xB8), 1.2), new Point(w / 2, h / 2), h * 0.14, h * 0.14);
                break;
            case "KZ":
                FillRect(dc, 0, 0, w, h, "#00AFCA");
                dc.DrawEllipse(Brush("#FEC50C"), null, new Point(w / 2, h / 2), h * 0.22, h * 0.22);
                break;
            case "ZA":
                FillRect(dc, 0, 0, w, h / 2, "#DE3831");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#002395");
                FillRect(dc, 0, h * 0.36, w, h * 0.28, "#007A4D");
                dc.DrawGeometry(Brush("#141414"), null, new PathGeometry([new PathFigure(
                    new Point(0, h * 0.15), [new LineSegment(new Point(w * 0.35, h / 2), true), new LineSegment(new Point(0, h * 0.85), true)], true)]));
                break;
            case "CY":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                dc.DrawEllipse(Brush("#D57800"), null, new Point(w / 2, h * 0.46), w * 0.22, h * 0.16);
                break;

            default:
                FillRect(dc, 0, 0, w, h, "#2D2552");
                if (code.Length == 2 && code != "UN" && char.IsLetter(code[0]) && char.IsLetter(code[1]))
                {
                    var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                    var tf = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                    var ft = new FormattedText(code, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, Math.Max(8, h * 0.52), Brush("#DDD6FE"), dpi);
                    dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
                }
                else
                {
                    dc.DrawEllipse(Brush("#8B5CF6"), null, new Point(w / 2, h / 2), h * 0.25, h * 0.25);
                }
                break;
        }

        dc.Pop();
        dc.DrawRoundedRectangle(null, BorderPen, rect, 3.5, 3.5);
    }

    private static void TriV(DrawingContext dc, double w, double h, string c1, string c2, string c3)
    {
        FillRect(dc, 0, 0, w / 3, h, c1);
        FillRect(dc, w / 3, 0, w / 3, h, c2);
        FillRect(dc, 2 * w / 3, 0, w / 3 + 1, h, c3);
    }

    private static void TriH(DrawingContext dc, double w, double h, string c1, string c2, string c3)
    {
        FillRect(dc, 0, 0, w, h / 3, c1);
        FillRect(dc, 0, h / 3, w, h / 3, c2);
        FillRect(dc, 0, 2 * h / 3, w, h / 3 + 1, c3);
    }

    private static void Nordic(DrawingContext dc, double w, double h, string bg, string cross, string? border)
    {
        FillRect(dc, 0, 0, w, h, bg);
        if (border is not null)
        {
            FillRect(dc, w * 0.24, 0, w * 0.24, h, border);
            FillRect(dc, 0, h * 0.34, w, h * 0.32, border);
        }
        FillRect(dc, w * 0.28, 0, w * 0.16, h, cross);
        FillRect(dc, 0, h * 0.4, w, h * 0.2, cross);
    }

    private static void FillRect(DrawingContext dc, double x, double y, double w, double h, string hex) =>
        dc.DrawRectangle(Brush(hex), null, new Rect(x, y, Math.Max(0, w), Math.Max(0, h)));

    private static SolidColorBrush Brush(string hex) =>
        BrushCache.GetOrAdd(hex, static h =>
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
            b.Freeze();
            return b;
        });

    private static Pen FreezePen(Color color, double thickness)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        var p = new Pen(b, thickness);
        p.Freeze();
        return p;
    }
}
