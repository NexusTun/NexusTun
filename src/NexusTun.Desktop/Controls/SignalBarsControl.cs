using System.Windows;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// Crisp 4-bar ascending ping signal strength icon (inspired by modern VPN clients).
/// 4 green bars <= 130ms, 3 gold bars <= 260ms, 2 orange bars <= 380ms, 1 red bar > 380ms.
/// </summary>
public sealed class SignalBarsControl : FrameworkElement
{
    public static readonly DependencyProperty PingMsProperty =
        DependencyProperty.Register(nameof(PingMs), typeof(int), typeof(SignalBarsControl),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int PingMs
    {
        get => (int)GetValue(PingMsProperty);
        set => SetValue(PingMsProperty, value);
    }

    public SignalBarsControl()
    {
        FlowDirection = FlowDirection.LeftToRight;
        Width = 18;
        Height = 13;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth > 0 ? ActualWidth : 18;
        var h = ActualHeight > 0 ? ActualHeight : 13;

        var activeBars = PingMs switch
        {
            > 0 and <= 130 => 4,
            > 130 and <= 260 => 3,
            > 260 and <= 400 => 2,
            > 400 => 1,
            _ => 0
        };

        var activeBrush = PingMs switch
        {
            > 0 and <= 130 => new SolidColorBrush(Color.FromRgb(0x42, 0xE5, 0xC1)),
            > 130 and <= 260 => new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x2E)),
            > 260 => new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E)),
            _ => new SolidColorBrush(Color.FromRgb(0x3B, 0x33, 0x5E))
        };

        var inactiveBrush = new SolidColorBrush(Color.FromRgb(0x2D, 0x26, 0x4D));
        const int barCount = 4;
        var gap = 2.0;
        var barW = (w - gap * (barCount - 1)) / barCount;

        for (var i = 0; i < barCount; i++)
        {
            var barH = h * (0.32 + 0.22 * i);
            var x = i * (barW + gap);
            var y = h - barH;
            var brush = i < activeBars ? activeBrush : inactiveBrush;
            dc.DrawRoundedRectangle(brush, null, new Rect(x, y, barW, barH), 1.1, 1.1);
        }
    }
}
