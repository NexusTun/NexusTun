using System.Windows;
using System.Windows.Media;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// Sleek circular progress ring (Donut) for subscription data usage.
/// </summary>
public sealed class DonutRingControl : FrameworkElement
{
    public static readonly DependencyProperty PercentageProperty =
        DependencyProperty.Register(nameof(Percentage), typeof(double), typeof(DonutRingControl),
            new FrameworkPropertyMetadata(28.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(DonutRingControl),
            new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty =
        DependencyProperty.Register(nameof(AccentBrush), typeof(Brush), typeof(DonutRingControl),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x2E)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percentage
    {
        get => (double)GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public DonutRingControl()
    {
        FlowDirection = FlowDirection.LeftToRight;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= StrokeThickness * 2)
        {
            return;
        }

        var radius = (size - StrokeThickness) / 2.0;
        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);

        // Track
        var trackPen = new Pen(new SolidColorBrush(Color.FromRgb(0x25, 0x1F, 0x3E)), StrokeThickness);
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        // Arc
        var pct = Math.Clamp(Percentage, 0, 100);
        if (pct <= 0.1)
        {
            return;
        }

        var angle = pct >= 99.9 ? 359.9 : (pct / 100.0) * 360.0;
        var startRad = -Math.PI / 2.0;
        var endRad = startRad + (angle * Math.PI / 180.0);

        var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
        var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment(endPt, new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise, true));
        var geom = new PathGeometry([fig]);

        var activePen = new Pen(AccentBrush, StrokeThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        dc.DrawGeometry(null, activePen, geom);
    }
}
