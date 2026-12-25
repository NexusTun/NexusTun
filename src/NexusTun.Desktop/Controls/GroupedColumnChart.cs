using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

public sealed record TelemetryBarPoint(double DownloadMbps, double UploadMbps, int PingMs);

/// <summary>
/// Interactive high-contrast grouped vertical column chart:
/// - Download: Radiant Gold (#FFC42E)
/// - Upload:   Coral-Rose   (#F43F5E)
/// - Ping:     Electric Cyan (#22D3EE)
/// Shows exact live numbers in a floating tooltip when hovering over any column group.
/// </summary>
public sealed class GroupedColumnChart : FrameworkElement
{
    private readonly List<TelemetryBarPoint> _points = [];
    private int _hoveredIndex = -1;

    private static readonly SolidColorBrush GridBrush = new(Color.FromArgb(30, 148, 163, 184));
    private static readonly SolidColorBrush HoverBgBrush = new(Color.FromArgb(26, 139, 92, 246));
    private static readonly SolidColorBrush TooltipBgBrush = new(Color.FromArgb(242, 16, 12, 30));
    private static readonly Pen TooltipBorderPen = new(new SolidColorBrush(Color.FromRgb(0x5B, 0x3F, 0xD9)), 1);

    private static readonly LinearGradientBrush DownloadBrush = CreateBarBrush("#FFE27A", "#FFC42E", "#B45309");
    private static readonly LinearGradientBrush UploadBrush = CreateBarBrush("#FDA4AF", "#F43F5E", "#9F1239");
    private static readonly LinearGradientBrush PingBrush = CreateBarBrush("#67E8F9", "#22D3EE", "#0E7490");

    public GroupedColumnChart()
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

    public void SetData(IEnumerable<TelemetryBarPoint> points)
    {
        _points.Clear();
        _points.AddRange(points);
        InvalidateVisual();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_points.Count == 0 || ActualWidth <= 0)
        {
            return;
        }

        var pos = e.GetPosition(this);
        var slotWidth = ActualWidth / _points.Count;
        var idx = Math.Clamp((int)(pos.X / slotWidth), 0, _points.Count - 1);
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
        if (w <= 10 || h <= 10)
        {
            return;
        }

        // Subtle horizontal guide lines
        var gridPen = new Pen(GridBrush, 1) { DashStyle = DashStyles.Dash };
        for (var i = 1; i <= 3; i++)
        {
            var y = h * (i / 4.0);
            dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
        }

        if (_points.Count == 0)
        {
            return;
        }

        var maxSpeed = Math.Max(5.0, _points.Max(p => Math.Max(p.DownloadMbps, p.UploadMbps)) * 1.25);
        var maxPing = Math.Max(200.0, _points.Max(p => p.PingMs) * 1.25);
        var count = _points.Count;
        var slotW = w / count;
        var barW = Math.Clamp((slotW - 8) / 3.0, 3.0, 10.0);
        var gap = 2.0;
        var groupW = barW * 3 + gap * 2;
        var bottomPad = 4.0;
        var topPad = 8.0;
        var usableH = Math.Max(10, h - bottomPad - topPad);

        for (var i = 0; i < count; i++)
        {
            var pt = _points[i];
            var slotX = i * slotW;
            var startX = slotX + (slotW - groupW) / 2.0;

            if (i == _hoveredIndex)
            {
                dc.DrawRoundedRectangle(HoverBgBrush, null, new Rect(slotX + 1, 0, Math.Max(2, slotW - 2), h), 6, 6);
            }

            // 1. Download bar (Gold)
            var dlH = pt.DownloadMbps <= 0.01 ? 2.5 : Math.Max(5.0, (pt.DownloadMbps / maxSpeed) * usableH);
            dc.DrawRoundedRectangle(DownloadBrush, null,
                new Rect(startX, h - bottomPad - dlH, barW, dlH), barW / 2.2, barW / 2.2);

            // 2. Upload bar (Coral-Rose)
            var ulH = pt.UploadMbps <= 0.01 ? 2.5 : Math.Max(5.0, (pt.UploadMbps / maxSpeed) * usableH);
            dc.DrawRoundedRectangle(UploadBrush, null,
                new Rect(startX + barW + gap, h - bottomPad - ulH, barW, ulH), barW / 2.2, barW / 2.2);

            // 3. Ping bar (Electric Cyan)
            var pgH = pt.PingMs <= 0 ? 2.5 : Math.Max(5.0, (pt.PingMs / maxPing) * usableH * 0.65);
            dc.DrawRoundedRectangle(PingBrush, null,
                new Rect(startX + (barW + gap) * 2, h - bottomPad - pgH, barW, pgH), barW / 2.2, barW / 2.2);
        }

        // Hover Tooltip Card
        if (_hoveredIndex >= 0 && _hoveredIndex < count)
        {
            var pt = _points[_hoveredIndex];
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var line1 = new FormattedText($"↓ {pt.DownloadMbps:0.0} Mbps   ↑ {pt.UploadMbps:0.0} Mbps", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, Brushes.White, dpi);
            var line2 = new FormattedText($"Ping: {pt.PingMs} ms", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)), dpi);

            var tipW = Math.Max(line1.Width, line2.Width) + 20;
            var tipH = line1.Height + line2.Height + 14;
            var centerX = (_hoveredIndex + 0.5) * slotW;
            var tipX = Math.Clamp(centerX - tipW / 2, 4, Math.Max(4, w - tipW - 4));
            var tipY = 4.0;

            dc.DrawRoundedRectangle(TooltipBgBrush, TooltipBorderPen, new Rect(tipX, tipY, tipW, tipH), 8, 8);
            dc.DrawText(line1, new Point(tipX + 10, tipY + 6));
            dc.DrawText(line2, new Point(tipX + 10, tipY + 6 + line1.Height + 2));
        }
    }

    private static LinearGradientBrush CreateBarBrush(string top, string mid, string bot)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(top), 0.0));
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(mid), 0.5));
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(bot), 1.0));
        b.Freeze();
        return b;
    }
}
