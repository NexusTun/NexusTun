using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// Smooth, low-CPU interactive Particle Constellation / Plexus Network background
/// matching the NexusTun web dashboard:
/// - Floating luminous nodes drift gently across the entire viewport.
/// - Nearby nodes automatically connect with delicate distance-faded lines.
/// - Moving the mouse anywhere over the window magnetically connects nearby nodes to the cursor.
/// - Automatically pauses when hidden/minimized for 0% background CPU usage.
/// </summary>
public sealed class PlexusNetworkBackground : FrameworkElement
{
    private sealed class Node
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Radius;
        public bool IsAccent;
    }

    private readonly List<Node> _nodes = [];
    private readonly Random _rng = new();
    private readonly DispatcherTimer _timer;
    private Point? _mousePos;
    private bool _isConnectedAccent;
    private bool _initialized;

    // Cached frozen brushes/pens for crisp, GC-friendly rendering
    private static readonly SolidColorBrush VioletNodeBrush = CreateFrozenBrush(Color.FromArgb(185, 167, 139, 250));
    private static readonly SolidColorBrush GoldNodeBrush = CreateFrozenBrush(Color.FromArgb(190, 255, 196, 46));
    private static readonly SolidColorBrush EmeraldNodeBrush = CreateFrozenBrush(Color.FromArgb(200, 52, 211, 153));
    private static readonly SolidColorBrush SoftWhiteNodeBrush = CreateFrozenBrush(Color.FromArgb(135, 226, 232, 240));

    public PlexusNetworkBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        FlowDirection = FlowDirection.LeftToRight;

        // ~33 FPS is silky smooth for gentle ambient particle drift while keeping CPU near 0%
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _timer.Tick += OnTick;

        Loaded += (_, _) =>
        {
            EnsureNodes();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
        SizeChanged += (_, _) => EnsureNodes();
    }

    public void SetConnectedState(bool isConnected)
    {
        _isConnectedAccent = isConnected;
    }

    public void SetPaused(bool paused)
    {
        if (paused) _timer.Stop();
        else if (IsLoaded) _timer.Start();
    }

    public void UpdatePointer(Point? pointRelativeToThis)
    {
        _mousePos = pointRelativeToThis;
    }

    private void EnsureNodes()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40) return;

        // Responsive node density: ~48 nodes in compact window, ~72 in fullscreen
        var targetCount = Math.Clamp((int)((w * h) / 18500.0), 42, 76);

        if (!_initialized)
        {
            _nodes.Clear();
            for (var i = 0; i < targetCount; i++)
            {
                _nodes.Add(CreateRandomNode(w, h));
            }
            _initialized = true;
            return;
        }

        while (_nodes.Count < targetCount)
        {
            _nodes.Add(CreateRandomNode(w, h));
        }

        if (_nodes.Count > targetCount)
        {
            _nodes.RemoveRange(targetCount, _nodes.Count - targetCount);
        }

        // Keep existing nodes inside new bounds after resize
        foreach (var n in _nodes)
        {
            if (n.X > w) n.X = _rng.NextDouble() * w;
            if (n.Y > h) n.Y = _rng.NextDouble() * h;
        }
    }

    private Node CreateRandomNode(double w, double h)
    {
        var angle = _rng.NextDouble() * Math.PI * 2.0;
        var speed = 0.22 + _rng.NextDouble() * 0.42;
        return new Node
        {
            X = _rng.NextDouble() * w,
            Y = _rng.NextDouble() * h,
            Vx = Math.Cos(angle) * speed,
            Vy = Math.Sin(angle) * speed,
            Radius = 1.15 + _rng.NextDouble() * 1.25,
            IsAccent = _rng.NextDouble() < 0.26
        };
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40 || _nodes.Count == 0) return;

        foreach (var n in _nodes)
        {
            n.X += n.Vx;
            n.Y += n.Vy;

            // Gentle mouse attraction when pointer is nearby
            if (_mousePos is Point mp)
            {
                var dx = mp.X - n.X;
                var dy = mp.Y - n.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq > 225 && distSq < 28900) // 15px .. 170px
                {
                    var dist = Math.Sqrt(distSq);
                    n.X += (dx / dist) * 0.14;
                    n.Y += (dy / dist) * 0.14;
                }
            }

            // Soft wrap around edges
            if (n.X < -10) n.X = w + 10;
            else if (n.X > w + 10) n.X = -10;

            if (n.Y < -10) n.Y = h + 10;
            else if (n.Y > h + 10) n.Y = -10;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40 || _nodes.Count == 0) return;

        const double linkDist = 138.0;
        const double linkDistSq = linkDist * linkDist;
        const double mouseLinkDist = 178.0;
        const double mouseLinkDistSq = mouseLinkDist * mouseLinkDist;

        var count = _nodes.Count;

        // 1. Node-to-node constellation lines
        for (var i = 0; i < count; i++)
        {
            var a = _nodes[i];
            for (var j = i + 1; j < count; j++)
            {
                var b = _nodes[j];
                var dx = a.X - b.X;
                var dy = a.Y - b.Y;
                var dSq = dx * dx + dy * dy;
                if (dSq >= linkDistSq) continue;

                var dist = Math.Sqrt(dSq);
                var ratio = 1.0 - (dist / linkDist);
                var alpha = (byte)Math.Clamp(ratio * 92.0, 6, 92);

                Color lineColor;
                if (_isConnectedAccent && (a.IsAccent || b.IsAccent))
                {
                    lineColor = Color.FromArgb(alpha, 52, 211, 153); // Emerald link
                }
                else
                {
                    lineColor = Color.FromArgb(alpha, 139, 92, 246); // Signature NexusTun Violet link
                }

                var pen = new Pen(new SolidColorBrush(lineColor), 0.85);
                dc.DrawLine(pen, new Point(a.X, a.Y), new Point(b.X, b.Y));
            }
        }

        // 2. Interactive mouse-to-node constellation lines (connects when hovering!)
        if (_mousePos is Point mp && mp.X >= 0 && mp.Y >= 0 && mp.X <= w && mp.Y <= h)
        {
            for (var i = 0; i < count; i++)
            {
                var n = _nodes[i];
                var dx = mp.X - n.X;
                var dy = mp.Y - n.Y;
                var dSq = dx * dx + dy * dy;
                if (dSq >= mouseLinkDistSq) continue;

                var dist = Math.Sqrt(dSq);
                var ratio = 1.0 - (dist / mouseLinkDist);
                var alpha = (byte)Math.Clamp(ratio * 165.0, 12, 165);

                var hoverColor = _isConnectedAccent
                    ? Color.FromArgb(alpha, 52, 211, 153)   // Connected Emerald glow
                    : Color.FromArgb(alpha, 167, 139, 250); // Ready Violet-Lavender glow

                var pen = new Pen(new SolidColorBrush(hoverColor), 1.05);
                dc.DrawLine(pen, mp, new Point(n.X, n.Y));
            }

            // Tiny luminous cursor anchor dot
            var cursorColor = _isConnectedAccent
                ? Color.FromArgb(145, 52, 211, 153)
                : Color.FromArgb(145, 196, 181, 253);
            dc.DrawEllipse(new SolidColorBrush(cursorColor), null, mp, 2.2, 2.2);
        }

        // 3. Draw luminous constellation nodes
        for (var i = 0; i < count; i++)
        {
            var n = _nodes[i];
            Brush brush;
            if (n.IsAccent)
            {
                brush = _isConnectedAccent ? EmeraldNodeBrush : GoldNodeBrush;
            }
            else
            {
                brush = (i % 3 == 0) ? SoftWhiteNodeBrush : VioletNodeBrush;
            }

            dc.DrawEllipse(brush, null, new Point(n.X, n.Y), n.Radius, n.Radius);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
