using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// Crisp offline vector country flag renderer for WPF.
/// Avoids Windows Segoe UI Emoji rendering regional indicators as plain two-letter text ("IR", "FR").
/// </summary>
public sealed class CountryFlagControl : FrameworkElement
{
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
        var clip = new RectangleGeometry(rect, 3.5, 3.5);
        dc.PushClip(clip);

        var code = (CountryCode ?? "UN").Trim().ToUpperInvariant();
        switch (code)
        {
            case "FR":
                FillRect(dc, 0, 0, w / 3, h, "#002395");
                FillRect(dc, w / 3, 0, w / 3, h, "#FFFFFF");
                FillRect(dc, 2 * w / 3, 0, w / 3 + 1, h, "#ED2939");
                break;

            case "DE":
                FillRect(dc, 0, 0, w, h / 3, "#141414");
                FillRect(dc, 0, h / 3, w, h / 3, "#DD0000");
                FillRect(dc, 0, 2 * h / 3, w, h / 3 + 1, "#FFCE00");
                break;

            case "NL":
                FillRect(dc, 0, 0, w, h / 3, "#AE1C28");
                FillRect(dc, 0, h / 3, w, h / 3, "#FFFFFF");
                FillRect(dc, 0, 2 * h / 3, w, h / 3 + 1, "#21468B");
                break;

            case "IR":
                FillRect(dc, 0, 0, w, h / 3, "#239F40");
                FillRect(dc, 0, h / 3, w, h / 3, "#FFFFFF");
                FillRect(dc, 0, 2 * h / 3, w, h / 3 + 1, "#DA0000");
                dc.DrawEllipse(Brush("#DA0000"), null, new Point(w / 2, h / 2), h * 0.12, h * 0.12);
                break;

            case "FI":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                FillRect(dc, w * 0.27, 0, w * 0.18, h, "#003580");
                FillRect(dc, 0, h * 0.38, w, h * 0.24, "#003580");
                break;

            case "TR":
                FillRect(dc, 0, 0, w, h, "#E30A17");
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.42, h * 0.5), h * 0.27, h * 0.27);
                dc.DrawEllipse(Brush("#E30A17"), null, new Point(w * 0.47, h * 0.5), h * 0.21, h * 0.21);
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.63, h * 0.5), h * 0.08, h * 0.08);
                break;

            case "AE":
                FillRect(dc, 0, 0, w, h / 3, "#00732F");
                FillRect(dc, 0, h / 3, w, h / 3, "#FFFFFF");
                FillRect(dc, 0, 2 * h / 3, w, h / 3 + 1, "#111111");
                FillRect(dc, 0, 0, w * 0.26, h, "#FF0000");
                break;

            case "US":
                FillRect(dc, 0, 0, w, h, "#FFFFFF");
                for (var i = 0; i < 7; i++)
                {
                    FillRect(dc, 0, i * (h / 6.5), w, h / 13, "#B22234");
                }
                FillRect(dc, 0, 0, w * 0.44, h * 0.54, "#3C3B6E");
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

            case "CA":
                FillRect(dc, 0, 0, w * 0.25, h, "#D80621");
                FillRect(dc, w * 0.25, 0, w * 0.5, h, "#FFFFFF");
                FillRect(dc, w * 0.75, 0, w * 0.25 + 1, h, "#D80621");
                dc.DrawEllipse(Brush("#D80621"), null, new Point(w / 2, h / 2), h * 0.18, h * 0.18);
                break;

            case "SE":
                FillRect(dc, 0, 0, w, h, "#006AA7");
                FillRect(dc, w * 0.28, 0, w * 0.16, h, "#FECC00");
                FillRect(dc, 0, h * 0.4, w, h * 0.2, "#FECC00");
                break;

            case "CH":
                FillRect(dc, 0, 0, w, h, "#D52B1E");
                FillRect(dc, w * 0.42, h * 0.2, w * 0.16, h * 0.6, "#FFFFFF");
                FillRect(dc, w * 0.28, h * 0.4, w * 0.44, h * 0.2, "#FFFFFF");
                break;

            case "AT":
                FillRect(dc, 0, 0, w, h / 3, "#ED2939");
                FillRect(dc, 0, h / 3, w, h / 3, "#FFFFFF");
                FillRect(dc, 0, 2 * h / 3, w, h / 3 + 1, "#ED2939");
                break;

            case "PL":
                FillRect(dc, 0, 0, w, h / 2, "#FFFFFF");
                FillRect(dc, 0, h / 2, w, h / 2 + 1, "#DC143C");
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

            default:
                FillRect(dc, 0, 0, w, h, "#2D2552");
                dc.DrawEllipse(Brush("#8B5CF6"), null, new Point(w / 2, h / 2), h * 0.25, h * 0.25);
                break;
        }

        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 0.8), rect, 3.5, 3.5);
    }

    private static void FillRect(DrawingContext dc, double x, double y, double w, double h, string hex) =>
        dc.DrawRectangle(Brush(hex), null, new Rect(x, y, Math.Max(0, w), Math.Max(0, h)));

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
