using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// High-contrast glowing candlestick (شمعی) performance chart for live Download & Upload traffic.
/// Dynamically auto-scales down to Kbps (e.g. 50 Kbps ceiling) when traffic is below 1 Mbps,
/// so even light web/chat browsing shows lively, clearly visible candles instead of a flat line.
/// </summary>
public sealed class CandlestickChart : FrameworkElement
{
    private readonly List<double> _download = [];
    private readonly List<double> _upload = [];
    private readonly List<double> _ping = [];
    private int _hoveredIndex = -1;

    private static readonly SolidColorBrush GridBrush = new(Color.FromArgb(26, 148, 163, 184));
    private static readonly SolidColorBrush AxisTextBrush = new(Color.FromRgb(0x7B, 0x74, 0x99));
    private static readonly SolidColorBrush HoverBgBrush = new(Color.FromArgb(24, 139, 92, 246));
    private static readonly SolidColorBrush TooltipBgBrush = new(Color.FromArgb(244, 16, 12, 30));
    private static readonly Pen TooltipBorderPen = new(new SolidColorBrush(Color.FromRgb(0x5B, 0x3F, 0xD9)), 1);

    private static readonly LinearGradientBrush DownloadCandleBrush = CreateGradient("#67E8F9", "#22D3EE", "#0E7490");
    private static readonly LinearGradientBrush UploadCandleBrush = CreateGradient("#DDD6FE", "#A78BFA", "#6D28D9");

    static CandlestickChart()
    {
        GridBrush.Freeze();
        AxisTextBrush.Freeze();
        HoverBgBrush.Freeze();
        TooltipBgBrush.Freeze();
        TooltipBorderPen.Freeze();
    }

    public CandlestickChart()
    {
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = false;
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) =>
        {
            if (_hoveredIndex != -1)
            {
                _hoveredIndex = -1;
                InvalidateVisual();
            }
        };
    }

    public void SetSeries(IEnumerable<double> download, IEnumerable<double> upload, IEnumerable<double>? ping = null)
    {
        _download.Clear();
        _download.AddRange(download);
        _upload.Clear();
        _upload.AddRange(upload);
        _ping.Clear();
        if (ping is not null) _ping.AddRange(ping);
        InvalidateVisual();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_download.Count == 0 || ActualWidth <= 44) return;
        const double leftPad = 40.0;
        var plotW = Math.Max(10, ActualWidth - leftPad - 6);
        var pos = e.GetPosition(this);
        var relX = Math.Clamp(pos.X - leftPad, 0, plotW);
        var slotW = plotW / _download.Count;
        var idx = Math.Clamp((int)(relX / slotW), 0, _download.Count - 1);
        if (idx != _hoveredIndex)
        {
            _hoveredIndex = idx;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 44 || h <= 16 || _download.Count == 0) return;

        const double leftPad = 40.0;
        const double rightPad = 6.0;
        const double topPad = 6.0;
        const double bottomPad = 6.0;
        var plotW = Math.Max(10, w - leftPad - rightPad);
        var plotH = Math.Max(10, h - topPad - bottomPad);

        var rawMax = Math.Max(
            _download.Count > 0 ? _download.Max() : 0,
            _upload.Count > 0 ? _upload.Max() : 0);

        // Dynamic auto-scale: supports Kbps (< 1 Mbps) seamlessly so light traffic is always visible!
        double maxVal;
        if (rawMax < 0.05) maxVal = 0.06;        // 60 Kbps ceiling
        else if (rawMax < 0.25) maxVal = 0.30;   // 300 Kbps ceiling
        else if (rawMax < 0.8) maxVal = 1.0;     // 1 Mbps ceiling
        else if (rawMax < 4.0) maxVal = Math.Ceiling(rawMax * 1.3);
        else maxVal = Math.Ceiling(rawMax * 1.25 / 5.0) * 5.0;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var axisTypeface = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var gridPen = new Pen(GridBrush, 1) { DashStyle = DashStyles.Dash };

        for (var i = 0; i <= 3; i++)
        {
            var ratio = i / 3.0;
            var y = topPad + plotH * (1.0 - ratio);
            dc.DrawLine(gridPen, new Point(leftPad, y), new Point(w - rightPad, y));

            var val = maxVal * ratio;
            var labelText = FormatAxisSpeed(val);
            var lbl = new FormattedText(labelText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, axisTypeface, 9.2, AxisTextBrush, dpi);
            dc.DrawText(lbl, new Point(Math.Max(0, leftPad - lbl.Width - 6), y - lbl.Height / 2.0));
        }

        var count = _download.Count;
        var slotW = plotW / count;
        var colW = Math.Clamp((slotW - 5.0) / 2.1, 4.0, 13.0);
        var pairGap = 2.5;
        var pairW = colW * 2 + pairGap;
        var baseY = topPad + plotH;

        for (var i = 0; i < count; i++)
        {
            var dl = _download[i];
            var ul = i < _upload.Count ? _upload[i] : 0;

            var slotX = leftPad + i * slotW;
            var startX = slotX + (slotW - pairW) / 2.0;

            if (i == _hoveredIndex)
            {
                dc.DrawRoundedRectangle(HoverBgBrush, null, new Rect(slotX + 1, topPad - 2, Math.Max(2, slotW - 2), plotH + 4), 5, 5);
            }

            DrawColumn(dc, startX, colW, baseY, plotH, maxVal, dl, DownloadCandleBrush);
            DrawColumn(dc, startX + colW + pairGap, colW, baseY, plotH, maxVal, ul, UploadCandleBrush);
        }

        // Interactive Hover Tooltip with smart Kbps/Mbps formatting
        if (_hoveredIndex >= 0 && _hoveredIndex < count)
        {
            var dl = _download[_hoveredIndex];
            var ul = _hoveredIndex < _upload.Count ? _upload[_hoveredIndex] : 0;
            var pg = _hoveredIndex < _ping.Count ? _ping[_hoveredIndex] : 0;

            var tipTypeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var line1 = new FormattedText($"↓ {FormatTooltipSpeed(dl)}   ↑ {FormatTooltipSpeed(ul)}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tipTypeface, 10.5, Brushes.White, dpi);
            var line2Text = pg > 0 ? $"Ping: {pg:0} ms" : "Ping: —";
            var line2 = new FormattedText(line2Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tipTypeface, 10, new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)), dpi);

            var tipW = Math.Max(line1.Width, line2.Width) + 18;
            var tipH = line1.Height + line2.Height + 12;
            var centerX = leftPad + (_hoveredIndex + 0.5) * slotW;
            var tipX = Math.Clamp(centerX - tipW / 2.0, leftPad + 2, Math.Max(leftPad + 2, w - tipW - 4));
            var tipY = 2.0;

            dc.DrawRoundedRectangle(TooltipBgBrush, TooltipBorderPen, new Rect(tipX, tipY, tipW, tipH), 7, 7);
            dc.DrawText(line1, new Point(tipX + 9, tipY + 5));
            dc.DrawText(line2, new Point(tipX + 9, tipY + 5 + line1.Height + 1));
        }
    }

    private static string FormatAxisSpeed(double mbps)
    {
        if (mbps <= 0.0001) return "0";
        if (mbps < 1.0) return $"{Math.Round(mbps * 1000.0):0}K";
        return mbps >= 10 ? $"{mbps:0}M" : $"{mbps:0.#}M";
    }

    private static string FormatTooltipSpeed(double mbps)
    {
        if (mbps <= 0.0005) return "0 Kbps";
        if (mbps < 1.0) return $"{Math.Round(mbps * 1000.0):0} Kbps";
        return $"{mbps:0.0} Mbps";
    }

    private static void DrawColumn(
        DrawingContext dc,
        double x,
        double colW,
        double baseY,
        double plotH,
        double maxVal,
        double current,
        Brush fillBrush)
    {
        if (current <= 0.0005)
        {
            dc.DrawRoundedRectangle(fillBrush, null, new Rect(x, baseY - 3.0, colW, 3.0), 1.5, 1.5);
            return;
        }

        var colHeight = Math.Clamp((current / maxVal) * plotH, 5.0, plotH);
        var topY = baseY - colHeight;
        var radius = Math.Min(3.5, colW / 2.3);
        dc.DrawRoundedRectangle(fillBrush, null, new Rect(x, topY, colW, colHeight), radius, radius);
    }

    private static LinearGradientBrush CreateGradient(string top, string mid, string bot)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(top), 0.0));
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(mid), 0.5));
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(bot), 1.0));
        b.Freeze();
        return b;
    }
}
