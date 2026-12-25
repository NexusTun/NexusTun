using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NexusTun.Desktop.Controls;

/// <summary>Animated star field and violet ribbons behind the connection controls.</summary>
public sealed class VioletSky : FrameworkElement
{
    private readonly record struct Star(double X, double Y, double Phase, double Radius, bool Gold);
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(66) };
    private readonly Star[] _stars;
    private static readonly Brush Violet = FrozenBrush(Color.FromRgb(218, 183, 255));
    private static readonly Brush Gold = FrozenBrush(Color.FromRgb(255, 213, 133));
    private static readonly Pen[] Ribbons = CreateRibbons();
    private Point? _pointer;
    private bool _paused;
    private bool _connected;
    private bool _connecting;

    public VioletSky()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        FlowDirection = FlowDirection.LeftToRight;
        var random = new Random(291);
        _stars = Enumerable.Range(0, 130).Select(i => new Star(
            random.NextDouble(), random.NextDouble(), random.NextDouble() * Math.Tau,
            .6 + Math.Pow(random.NextDouble(), 4) * 2.2, i % 4 == 0)).ToArray();
        _timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => { _timer.Stop(); _clock.Stop(); };
        IsVisibleChanged += (_, _) => UpdateTimer();
    }

    public void SetConnectionState(bool connected, bool connecting)
    {
        if (_connected == connected && _connecting == connecting) return;
        _connected = connected;
        _connecting = connecting;
        _timer.Interval = TimeSpan.FromMilliseconds(connecting ? 42 : connected ? 50 : 66);
        InvalidateVisual();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        UpdateTimer();
    }

    public void UpdatePointer(Point? position)
    {
        _pointer = position;
    }

    private void UpdateTimer()
    {
        if (!_paused && IsLoaded && IsVisible)
        {
            _clock.Start();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _clock.Stop();
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        var time = _clock.Elapsed.TotalSeconds;
        var speed = _connecting ? 1.5 : _connected ? .85 : .45;
        var drift = _pointer is Point p && !_paused
            ? new Vector((Math.Clamp(p.X, 0, width) / width - .5) * 15,
                         (Math.Clamp(p.Y, 0, height) / height - .5) * 11)
            : new Vector();
        foreach (var star in _stars)
        {
            var x = star.X * width + Math.Sin(time * .35 + star.Phase) * 5 + drift.X;
            var y = star.Y * height + Math.Cos(time * .4 + star.Phase) * 6 + drift.Y;
            var brush = star.Gold ? Gold : Violet;
            dc.PushOpacity(.35 + .26 * Math.Sin(time * 1.4 + star.Phase));
            dc.DrawEllipse(brush, null, new Point(x, y), star.Radius, star.Radius);
            if (star.Radius > 2.25)
            {
                dc.DrawRectangle(brush, null, new Rect(x - 5, y - .35, 10, .7));
                dc.DrawRectangle(brush, null, new Rect(x - .35, y - 5, .7, 10));
            }
            dc.Pop();
        }

        dc.PushOpacity(_connected || _connecting ? .98 : .64);
        // Compute shared samples once per side. Only the second wave varies by ribbon.
        const int steps = 48;
        Span<double> spread = stackalloc double[steps];
        Span<double> wave = stackalloc double[steps];
        Span<double> sin = stackalloc double[steps];
        Span<double> cos = stackalloc double[steps];
        for (var side = -1; side <= 1; side += 2)
        {
            var phase = side * .85 + time * .63 * speed;
            for (int i = 0; i < steps; i++)
            {
                var ratio = (i + 1.0) / steps;
                spread[i] = .25 + .22 * Math.Cos(ratio * 8 - phase);
                wave[i] = .145 * Math.Sin(ratio * 6.8 + phase);
                (sin[i], cos[i]) = Math.SinCos(ratio * 10 + phase);
            }
            for (var ribbon = 0; ribbon < Ribbons.Length; ribbon++)
            {
                var depth = ribbon / (Ribbons.Length - 1.0);
                var (sinDepth, cosDepth) = Math.SinCos(depth * 3);
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(new Point(width / 2, height * .48), false, false);
                    for (int i = 0; i < steps; i++)
                    {
                        var ratio = (i + 1.0) / steps;
                        var offset = (depth - .5) * spread[i] + wave[i] +
                                     .058 * (sin[i] * cosDepth + cos[i] * sinDepth);
                        var y = height * (.48 + ratio * offset) + ratio * drift.Y;
                        ctx.LineTo(new Point(width * (.5 + side * ratio * .51), y), true, false);
                    }
                }
                geometry.Freeze();
                dc.DrawGeometry(null, Ribbons[ribbon], geometry);
            }
        }
        dc.Pop();
    }

    private static Pen[] CreateRibbons() => Enumerable.Range(0, 26).Select(i =>
    {
        var isGold = i == 14;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, .2),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, 126, 69, 239), 0),
                new GradientStop(isGold ? Color.FromArgb(145, 255, 206, 126) : Color.FromArgb(54, 185, 122, 255), .36),
                new GradientStop(isGold ? Color.FromArgb(210, 255, 211, 121) : Color.FromArgb(68, 153, 85, 255), .72),
                new GradientStop(Color.FromArgb(18, 168, 102, 248), 1)
            ]
        };
        var pen = new Pen(brush, isGold ? 1.25 : .85);
        pen.Freeze();
        return pen;
    }).ToArray();

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
