using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

internal readonly record struct TrafficChartSample(TimeSpan Time, double DownloadMbps, double UploadMbps);

/// <summary>
/// High-visibility glowing smooth area wave chart (inspired by modern telemetry monitors).
/// Supports BOTH single-series mini sparkline mode (Download / Upload / Ping cards)
/// and a timestamped traffic chart with download and upload on a shared speed scale.
/// </summary>
public sealed class GlowingWaveChart : FrameworkElement
{
    public static readonly DependencyProperty PrimaryColorProperty =
        DependencyProperty.Register(nameof(PrimaryColor), typeof(Color), typeof(GlowingWaveChart),
            new FrameworkPropertyMetadata((Color)ColorConverter.ConvertFromString("#22D3EE"), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryColorProperty =
        DependencyProperty.Register(nameof(SecondaryColor), typeof(Color), typeof(GlowingWaveChart),
            new FrameworkPropertyMetadata((Color)ColorConverter.ConvertFromString("#8B5CF6"), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowAxesAndTooltipProperty =
        DependencyProperty.Register(nameof(ShowAxesAndTooltip), typeof(bool), typeof(GlowingWaveChart),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public Color PrimaryColor
    {
        get => (Color)GetValue(PrimaryColorProperty);
        set => SetValue(PrimaryColorProperty, value);
    }

    public Color SecondaryColor
    {
        get => (Color)GetValue(SecondaryColorProperty);
        set => SetValue(SecondaryColorProperty, value);
    }

    public bool ShowAxesAndTooltip
    {
        get => (bool)GetValue(ShowAxesAndTooltipProperty);
        set => SetValue(ShowAxesAndTooltipProperty, value);
    }

    private const double AxisLeft = 64;
    private const double AxisRight = 14;
    private const double AxisTop = 13;
    private const double AxisBottom = 23;
    private static readonly double[] SpeedSteps = [1, 2, 2.5, 5, 10];
    private static readonly Typeface ChartTypeface = new("Segoe UI");
    private readonly List<double> _primary = [];
    private readonly List<double> _secondary = [];
    private readonly List<double> _timePositions = [];
    private TimeSpan _timeRange = TimeSpan.FromSeconds(30);
    private double? _hoverX;

    private static readonly SolidColorBrush GridBrush = new(Color.FromArgb(44, 183, 154, 236));
    private static readonly SolidColorBrush AxisTextBrush = new(Color.FromRgb(0xB3, 0xA5, 0xCD));
    private static readonly SolidColorBrush TooltipBgBrush = new(Color.FromArgb(242, 16, 12, 32));
    private static readonly Pen TooltipBorderPen = new(new SolidColorBrush(Color.FromRgb(0x5B, 0x3F, 0xD9)), 1);

    private static readonly Pen GridPen = new(GridBrush, 1) { DashStyle = DashStyles.Dash };
    private static readonly Pen CrosshairPen = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);

    public GlowingWaveChart()
    {
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = true;
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) =>
        {
            if (_hoverX.HasValue)
            {
                _hoverX = null;
                InvalidateVisual();
            }
        };
    }

    public void SetSingleSeries(IEnumerable<double> values)
    {
        _primary.Clear();
        _primary.AddRange(values);
        _secondary.Clear();
        _timePositions.Clear();
        InvalidateVisual();
    }

    internal void SetTrafficSeries(IReadOnlyList<TrafficChartSample> samples, TimeSpan range)
    {
        _primary.Clear();
        _secondary.Clear();
        _timePositions.Clear();
        _timeRange = range;
        if (samples.Count > 0)
        {
            var start = samples[^1].Time - range;
            foreach (var sample in samples)
            {
                if (sample.Time < start) continue;
                _timePositions.Add((sample.Time - start).TotalSeconds / range.TotalSeconds);
                _primary.Add(Math.Max(0, sample.DownloadMbps));
                _secondary.Add(Math.Max(0, sample.UploadMbps));
            }
        }
        InvalidateVisual();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!ShowAxesAndTooltip) return;
        var position = e.GetPosition(this);
        _hoverX = position.Y >= AxisTop && position.Y <= ActualHeight - AxisBottom ? position.X : null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ShowAxesAndTooltip)
        {
            DrawTraffic(dc);
            return;
        }

        if (ActualWidth <= 12 || ActualHeight <= 12 || _primary.Count < 2) return;
        if (_primary.Any(v => !double.IsFinite(v) || v < 0))
        {
            DrawPartialSeries(dc);
            return;
        }
        var peak = _primary.Max();
        if (peak <= 0)
        {
            var idle = new Pen(new SolidColorBrush(Color.FromArgb(85, PrimaryColor.R, PrimaryColor.G, PrimaryColor.B)), 1.1);
            dc.DrawLine(idle, new Point(2, ActualHeight - 4), new Point(ActualWidth - 2, ActualHeight - 4));
            return;
        }

        DrawSmoothWave(dc, _primary, PrimaryColor, 2, 4, ActualWidth - 4, ActualHeight - 6,
            Math.Max(0.06, peak * 1.32), strokeWidth: 2, fillAlpha: 96);
    }

    // Missing history is NaN, failed probes are negative. Neither is zero latency.
    private void DrawPartialSeries(DrawingContext dc)
    {
        var first = _primary.FindIndex(double.IsFinite);
        if (first < 0) return;
        var step = (ActualWidth - 4) / Math.Max(1, _primary.Count - first - 1);
        var scale = Math.Max(.06, _primary.Where(double.IsFinite).Max() * 1.32);
        double X(int i) => ActualWidth - 2 - (_primary.Count - 1 - i) * step;
        for (var i = first; i < _primary.Count; i++)
        {
            if (!double.IsFinite(_primary[i])) continue;
            if (_primary[i] < 0)
            {
                dc.DrawEllipse(Brushes.LightCoral, null, new Point(X(i), ActualHeight - 4), 2, 2);
                continue;
            }
            var start = i;
            while (i + 1 < _primary.Count && double.IsFinite(_primary[i + 1]) && _primary[i + 1] >= 0)
                i++;
            if (start == i)
            {
                var y = ActualHeight - 2 - Math.Max(2, _primary[i] / scale * (ActualHeight - 6));
                dc.DrawEllipse(new SolidColorBrush(PrimaryColor), null, new Point(X(i), y), 2, 2);
            }
            else
                DrawSmoothWave(dc, _primary.GetRange(start, i - start + 1), PrimaryColor,
                    X(start), 4, X(i) - X(start), ActualHeight - 6, scale, strokeWidth: 2, fillAlpha: 96);
        }
    }

    private void DrawTraffic(DrawingContext dc)
    {
        var width = ActualWidth - AxisLeft - AxisRight;
        var height = ActualHeight - AxisTop - AxisBottom;
        if (width <= 12 || height <= 12) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var plot = new Rect(AxisLeft, AxisTop, width, height);
        const int speedDivisions = 4;
        var peak = Math.Max(_primary.DefaultIfEmpty().Max(), _secondary.DefaultIfEmpty().Max());
        var targetStep = Math.Max(0.0025, peak * 1.08 / speedDivisions);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(targetStep)));
        var step = SpeedSteps.First(candidate => candidate * magnitude >= targetStep) * magnitude;
        var maximum = step * speedDivisions;
        var scale = maximum < 1 ? 1000 : 1;
        var unit = scale == 1000 ? "kbps" : "Mbps";

        for (var i = 0; i <= speedDivisions; i++)
        {
            var y = plot.Bottom - plot.Height * i / speedDivisions;
            dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var value = i * step * scale;
            var text = i == speedDivisions
                ? string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {unit}")
                : string.Create(CultureInfo.InvariantCulture, $"{value:0.##}");
            var label = ChartText(text, AxisTextBrush);
            dc.DrawText(label, new Point(plot.Left - label.Width - 7, y - label.Height / 2));
        }

        var timeDivisions = width >= 480 ? 6 : width >= 220 ? 3 : 2;
        for (var i = 0; i <= timeDivisions; i++)
        {
            var fraction = (double)i / timeDivisions;
            var x = plot.Left + fraction * plot.Width;
            dc.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var label = ChartText(TimeLabel(fraction), AxisTextBrush);
            var labelX = Math.Clamp(x - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width));
            dc.DrawText(label, new Point(labelX, plot.Bottom + 5));
        }

        DrawTrafficSeries(dc, _secondary, SecondaryColor, plot, maximum);
        DrawTrafficSeries(dc, _primary, PrimaryColor, plot, maximum);
        if (_hoverX is { } hover && _timePositions.Count > 0)
            DrawTooltip(dc, plot, maximum, hover);
    }

    private void DrawTrafficSeries(DrawingContext dc, List<double> values, Color color, Rect plot, double maximum)
    {
        if (values.Count == 0) return;
        var brush = new SolidColorBrush(color);
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            for (var i = 0; i < values.Count; i++)
            {
                var point = SamplePoint(i, values, plot, maximum);
                var startsSegment = i == 0 || GapSeconds(i - 1, i) > 2.5;
                if (startsSegment)
                {
                    path.BeginFigure(point, isFilled: false, isClosed: false);
                    if (i == values.Count - 1 || GapSeconds(i, i + 1) > 2.5)
                        dc.DrawEllipse(brush, null, point, 2.5, 2.5);
                }
                else
                {
                    path.LineTo(point, isStroked: true, isSmoothJoin: true);
                }
            }
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(brush, 2) { LineJoin = PenLineJoin.Round }, line);
    }

    private double GapSeconds(int first, int next) =>
        (_timePositions[next] - _timePositions[first]) * _timeRange.TotalSeconds;

    private Point SamplePoint(int index, List<double> values, Rect plot, double maximum) =>
        new(plot.Left + _timePositions[index] * plot.Width, plot.Bottom - values[index] / maximum * plot.Height);

    private void DrawTooltip(DrawingContext dc, Rect plot, double maximum, double hover)
    {
        var ratio = (hover - plot.Left) / plot.Width;
        var index = _timePositions.BinarySearch(ratio);
        if (index < 0)
        {
            index = ~index;
            if (index == _timePositions.Count ||
                (index > 0 && ratio - _timePositions[index - 1] < _timePositions[index] - ratio))
                index--;
        }

        var down = SamplePoint(index, _primary, plot, maximum);
        var up = SamplePoint(index, _secondary, plot, maximum);
        var hitTolerance = Math.Max(8, plot.Width * 1.5 / _timeRange.TotalSeconds);
        if (Math.Abs(hover - down.X) > hitTolerance || hover < plot.Left - 3 || hover > plot.Right + 3) return;
        var downloadBrush = new SolidColorBrush(PrimaryColor);
        var uploadBrush = new SolidColorBrush(SecondaryColor);
        dc.DrawLine(CrosshairPen, new Point(down.X, plot.Top), new Point(down.X, plot.Bottom));
        dc.DrawEllipse(uploadBrush, null, up, 3.5, 3.5);
        dc.DrawEllipse(downloadBrush, null, down, 3.5, 3.5);

        var time = ChartText(TimeLabel(_timePositions[index]), AxisTextBrush);
        var download = ChartText($"↓ {FormatSpeed(_primary[index])}", downloadBrush);
        var upload = ChartText($"↑ {FormatSpeed(_secondary[index])}", uploadBrush);
        var tipWidth = Math.Max(time.Width, Math.Max(download.Width, upload.Width)) + 18;
        var tipHeight = time.Height + download.Height + upload.Height + 15;
        var tipX = down.X + 10 + tipWidth <= plot.Right ? down.X + 10 : Math.Max(0, down.X - tipWidth - 10);
        var tipY = plot.Top + 5;
        dc.DrawRoundedRectangle(TooltipBgBrush, TooltipBorderPen, new Rect(tipX, tipY, tipWidth, tipHeight), 8, 8);
        dc.DrawText(time, new Point(tipX + 9, tipY + 5));
        dc.DrawText(download, new Point(tipX + 9, tipY + 7 + time.Height));
        dc.DrawText(upload, new Point(tipX + 9, tipY + 9 + time.Height + download.Height));
    }

    private string TimeLabel(double fraction)
    {
        var seconds = _timeRange.TotalSeconds * (1 - fraction);
        return seconds < 0.05 ? "0 s" : string.Create(CultureInfo.InvariantCulture, $"−{seconds:0.#} s");
    }

    private FormattedText ChartText(string text, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ChartTypeface, 11, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    internal static string FormatSpeed(double mbps) =>
        mbps < 1
            ? string.Create(CultureInfo.InvariantCulture, $"{mbps * 1000:0.#} kbps")
            : string.Create(CultureInfo.InvariantCulture, $"{mbps:0.##} Mbps");

    private static void DrawSmoothWave(DrawingContext dc, List<double> values, Color color, double left, double top, double width, double height, double maxVal, double strokeWidth, byte fillAlpha)
    {
        var count = values.Count;
        var pts = new Point[count];
        var stepX = width / (count - 1);
        for (var i = 0; i < count; i++)
        {
            var v = Math.Max(0, values[i]);
            var y = top + height - Math.Max(2.0, (v / maxVal) * height);
            pts[i] = new Point(left + i * stepX, Math.Clamp(y, top, top + height - 1));
        }

        // Build smooth Catmull-Rom / cubic Bezier path
        var lineFig = new PathFigure { StartPoint = pts[0], IsClosed = false };
        var areaFig = new PathFigure { StartPoint = new Point(pts[0].X, top + height), IsClosed = true };
        areaFig.Segments.Add(new LineSegment(pts[0], false));

        for (var i = 0; i < count - 1; i++)
        {
            var p0 = pts[Math.Max(0, i - 1)];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = pts[Math.Min(count - 1, i + 2)];

            var cp1 = new Point(p1.X + (p2.X - p0.X) / 6.0, Math.Clamp(p1.Y + (p2.Y - p0.Y) / 6.0, top, top + height));
            var cp2 = new Point(p2.X - (p3.X - p1.X) / 6.0, Math.Clamp(p2.Y - (p3.Y - p1.Y) / 6.0, top, top + height));

            lineFig.Segments.Add(new BezierSegment(cp1, cp2, p2, true));
            areaFig.Segments.Add(new BezierSegment(cp1, cp2, p2, true));
        }

        areaFig.Segments.Add(new LineSegment(new Point(pts[^1].X, top + height), false));

        var areaGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        areaGrad.GradientStops.Add(new GradientStop(Color.FromArgb(fillAlpha, color.R, color.G, color.B), 0.0));
        areaGrad.GradientStops.Add(new GradientStop(Color.FromArgb(18, color.R, color.G, color.B), 0.65));
        areaGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0));
        areaGrad.Freeze();

        dc.DrawGeometry(areaGrad, null, new PathGeometry([areaFig]));

        // Soft outer glow stroke + crisp inner core stroke
        var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(42, color.R, color.G, color.B)), strokeWidth + 2.2) { LineJoin = PenLineJoin.Round };
        var corePen = new Pen(new SolidColorBrush(color), strokeWidth) { LineJoin = PenLineJoin.Round };
        var lineGeom = new PathGeometry([lineFig]);
        dc.DrawGeometry(null, glowPen, lineGeom);
        dc.DrawGeometry(null, corePen, lineGeom);
    }
}
