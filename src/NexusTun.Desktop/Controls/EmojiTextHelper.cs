using System.Collections.Concurrent;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NexusTun.Desktop.Controls;

/// <summary>
/// Attached property for WPF TextBlock that replaces common VPN config emojis
/// (🚀, ✅, ⚡, 🔥, 📱, ⏳, 🗓, 🛡, 💎, 👑, ⭐, 🎮, colored dots/hearts, etc.)
/// with crisp, vibrant HiDPI vector icons instead of monochrome fallback glyphs.
/// </summary>
public static class EmojiTextHelper
{
    public static readonly DependencyProperty RichTextProperty =
        DependencyProperty.RegisterAttached(
            "RichText",
            typeof(string),
            typeof(EmojiTextHelper),
            new PropertyMetadata(null, OnRichTextChanged));

    public static string? GetRichText(DependencyObject obj) => (string?)obj.GetValue(RichTextProperty);
    public static void SetRichText(DependencyObject obj, string? value) => obj.SetValue(RichTextProperty, value);

    private readonly record struct EmojiSpec(string PathData, string FillHex, string? AccentPath = null, string? AccentHex = null, bool IsStrokeOnly = false);

    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushesCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Geometry> GeoCache = new(StringComparer.Ordinal);

    // Keyed by base Unicode scalar value (variation selector U+FE0F is automatically skipped after a match)
    private static readonly Dictionary<int, EmojiSpec> Specs = new()
    {
        // 🚀 Rocket (clean diagonal silhouette + glowing flame)
        [0x1F680] = new("M20.5,3.5 C16.2,3.7 12.6,5.5 9.8,8.3 L8.3,9.8 L4.2,10.5 L2.5,13.2 L6.3,14.2 L9.8,17.7 L10.8,21.5 L13.5,19.8 L14.2,15.7 L15.7,14.2 C18.5,11.4 20.3,7.8 20.5,3.5 Z", "#E2E8F0",
                        "M14.8,7.2 A2,2 0 1,0 14.8,11.2 A2,2 0 1,0 14.8,7.2 Z M5.5,15.5 C3.8,17.2 3,20.5 3,20.5 C3,20.5 6.3,19.7 8,18 Z", "#F97316"),
        // ✅ Check Mark Button & ✔ Heavy Check Mark
        [0x2705] = new("M4,2 H20 A2,2 0 0,1 22,4 V20 A2,2 0 0,1 20,22 H4 A2,2 0 0,1 2,20 V4 A2,2 0 0,1 4,2 Z", "#10B981",
                       "M6.5,12.5 L10.2,16.2 L17.8,8.2", "#FFFFFF", IsStrokeOnly: false),
        [0x2714] = new("M4,12.5 L9.5,18 L20,6.5", "#34D399", IsStrokeOnly: true),
        // ❌ Cross Mark & ✖
        [0x274C] = new("M5,5 L19,19 M19,5 L5,19", "#F43F5E", IsStrokeOnly: true),
        [0x2716] = new("M5,5 L19,19 M19,5 L5,19", "#F43F5E", IsStrokeOnly: true),
        // ⚡ High Voltage
        [0x26A1] = new("M13.5,2 L4.5,13.5 H11.5 L10.5,22 L19.5,10.5 H12.5 Z", "#FACC15"),
        // 🔥 Fire
        [0x1F525] = new("M12,2 C14.5,5.5 19,8.5 19,14 A7,7 0 1,1 5,14 C5,11 6.8,8.5 8.2,7.2 C8,9.2 9,10.2 9.8,10.2 C10.4,7.2 11.2,4.2 12,2 Z", "#F97316",
                        "M12,11.5 C13.5,13.2 15,14.5 15,16.5 A3,3 0 1,1 9,16.5 C9,14.8 10.5,13.2 12,11.5 Z", "#FDE047"),
        // 🛡 Shield
        [0x1F6E1] = new("M12,2 L4,5.2 V11.5 C4,16.8 7.5,20.8 12,22 C16.5,20.8 20,16.8 20,11.5 V5.2 Z", "#38BDF8",
                        "M12,4.4 L17.6,6.6 V11.5 C17.6,15.4 15.1,18.4 12,19.5 Z", "#0284C7"),
        // 💎 Gem / Diamond
        [0x1F48E] = new("M6,4 H18 L22,9.5 L12,21 L2,9.5 Z", "#38BDF8",
                        "M6,4 L9,9.5 L12,21 L15,9.5 L18,4 Z", "#7DD3FC"),
        // 👑 Crown
        [0x1F451] = new("M3,18 L5,7 L9.5,12 L12,5 L14.5,12 L19,7 L21,18 Z M4,19.5 H20 V21.5 H4 Z", "#FBBF24"),
        // ⚜️ Fleur-de-lis
        [0x269C] = new("M12,2 C10,5.2 9.4,8.6 10.6,12.2 C8.5,9.6 5.6,8.8 4,10.2 C2.8,11.3 3.2,13.6 5.2,14.2 C6.4,14.5 7.4,13.8 7.6,12.8 C8.8,13 9.7,13.8 10.2,15 H6.5 V17 H10.5 C10.3,18.6 9.5,20 8.5,21 C10.2,21 11.4,20.2 12,19 C12.6,20.2 13.8,21 15.5,21 C14.5,20 13.7,18.6 13.5,17 H17.5 V15 H13.8 C14.3,13.8 15.2,13 16.4,12.8 C16.6,13.8 17.6,14.5 18.8,14.2 C20.8,13.6 21.2,11.3 20,10.2 C18.4,8.8 15.5,9.6 13.4,12.2 C14.6,8.6 14,5.2 12,2 Z", "#FBBF24",
                       "M6.5,15.3 H17.5 V16.7 H6.5 Z", "#FDE047"),
        // ⭐ Star & 🌟 Glowing Star
        [0x2B50] = new("M12,2.5 L14.9,8.6 L21.5,9.5 L16.7,14.1 L17.9,20.7 L12,17.5 L6.1,20.7 L7.3,14.1 L2.5,9.5 L9.1,8.6 Z", "#FACC15"),
        [0x1F31F] = new("M12,2.5 L14.9,8.6 L21.5,9.5 L16.7,14.1 L17.9,20.7 L12,17.5 L6.1,20.7 L7.3,14.1 L2.5,9.5 L9.1,8.6 Z", "#FDE047"),
        // 🔒 Lock & 🔐 Locked with Key
        [0x1F512] = new("M5,11 H19 A1.5,1.5 0 0,1 20.5,12.5 V20 A1.5,1.5 0 0,1 19,21.5 H5 A1.5,1.5 0 0,1 3.5,20 V12.5 A1.5,1.5 0 0,1 5,11 Z", "#F59E0B",
                        "M8,11 V7.5 A4,4 0 0,1 16,7.5 V11", "#CBD5E1"),
        [0x1F510] = new("M5,11 H19 A1.5,1.5 0 0,1 20.5,12.5 V20 A1.5,1.5 0 0,1 19,21.5 H5 A1.5,1.5 0 0,1 3.5,20 V12.5 A1.5,1.5 0 0,1 5,11 Z", "#F59E0B",
                        "M8,11 V7.5 A4,4 0 0,1 16,7.5 V11", "#CBD5E1"),
        // 🌐 Globe / 🌍 / 🌎 / 🌏
        [0x1F310] = new("M12,2 A10,10 0 1,0 12,22 A10,10 0 1,0 12,2 M2,12 H22 M12,2 C15.2,5.2 15.2,18.8 12,22 C8.8,18.8 8.8,5.2 12,2", "#38BDF8", IsStrokeOnly: true),
        [0x1F30D] = new("M12,2 A10,10 0 1,0 12,22 A10,10 0 1,0 12,2 Z", "#2563EB", "M7,7 C9,6 13,6 15,8 C16,10 14,14 11,15 C8,14 6,10 7,7 Z", "#34D399"),
        [0x1F30E] = new("M12,2 A10,10 0 1,0 12,22 A10,10 0 1,0 12,2 Z", "#2563EB", "M7,7 C9,6 13,6 15,8 C16,10 14,14 11,15 C8,14 6,10 7,7 Z", "#34D399"),
        [0x1F30F] = new("M12,2 A10,10 0 1,0 12,22 A10,10 0 1,0 12,2 Z", "#2563EB", "M7,7 C9,6 13,6 15,8 C16,10 14,14 11,15 C8,14 6,10 7,7 Z", "#34D399"),
        // 📱 Mobile Phone & 📲
        [0x1F4F1] = new("M7,2 H17 A2,2 0 0,1 19,4 V20 A2,2 0 0,1 17,22 H7 A2,2 0 0,1 5,20 V4 A2,2 0 0,1 7,2 Z", "#64748B",
                        "M7,5 H17 V18 H7 Z", "#38BDF8"),
        [0x1F4F2] = new("M7,2 H17 A2,2 0 0,1 19,4 V20 A2,2 0 0,1 17,22 H7 A2,2 0 0,1 5,20 V4 A2,2 0 0,1 7,2 Z", "#64748B",
                        "M7,5 H17 V18 H7 Z", "#38BDF8"),
        // 🎮 Video Game
        [0x1F3AE] = new("M6,7 H18 C20.5,7 22,10 22,15 C22,18 19.5,19 17.5,17 L15.5,15 H8.5 L6.5,17 C4.5,19 2,18 2,15 C2,10 3.5,7 6,7 Z", "#A78BFA",
                        "M6,10 H10 V12 H6 Z M7,9 H9 V13 H7 Z M16,10 A1,1 0 1,0 16,10.01 Z M18,12 A1,1 0 1,0 18,12.01 Z", "#FDE047"),
        // ⏳ Hourglass & ⌛
        [0x23F3] = new("M6,2 H18 V5 L13.5,12 L18,19 V22 H6 V19 L10.5,12 L6,5 Z", "#FBBF24",
                       "M8,19 L12,14 L16,19 Z", "#F59E0B"),
        [0x231B] = new("M6,2 H18 V5 L13.5,12 L18,19 V22 H6 V19 L10.5,12 L6,5 Z", "#FBBF24",
                       "M8,19 L12,14 L16,19 Z", "#F59E0B"),
        // 🗓 Spiral Calendar, 📅 Calendar, 📆 Tear-Off Calendar
        [0x1F5D3] = new("M4,5 H20 A1.5,1.5 0 0,1 21.5,6.5 V20 A1.5,1.5 0 0,1 20,21.5 H4 A1.5,1.5 0 0,1 2.5,20 V6.5 A1.5,1.5 0 0,1 4,5 Z", "#E2E8F0",
                        "M2.5,6.5 A1.5,1.5 0 0,1 4,5 H20 A1.5,1.5 0 0,1 21.5,6.5 V10 H2.5 Z", "#EF4444"),
        [0x1F4C5] = new("M4,5 H20 A1.5,1.5 0 0,1 21.5,6.5 V20 A1.5,1.5 0 0,1 20,21.5 H4 A1.5,1.5 0 0,1 2.5,20 V6.5 A1.5,1.5 0 0,1 4,5 Z", "#E2E8F0",
                        "M2.5,6.5 A1.5,1.5 0 0,1 4,5 H20 A1.5,1.5 0 0,1 21.5,6.5 V10 H2.5 Z", "#EF4444"),
        [0x1F4C6] = new("M4,5 H20 A1.5,1.5 0 0,1 21.5,6.5 V20 A1.5,1.5 0 0,1 20,21.5 H4 A1.5,1.5 0 0,1 2.5,20 V6.5 A1.5,1.5 0 0,1 4,5 Z", "#E2E8F0",
                        "M2.5,6.5 A1.5,1.5 0 0,1 4,5 H20 A1.5,1.5 0 0,1 21.5,6.5 V10 H2.5 Z", "#EF4444"),
        // ⚠ Warning
        [0x26A0] = new("M12,3 L22,20 H2 Z", "#FBBF24", "M11.2,9.5 H12.8 V15 H11.2 Z M11.2,16.5 H12.8 V18.2 H11.2 Z", "#1E1B4B"),
        // 📊 Bar Chart
        [0x1F4CA] = new("M3,13 H7 V21 H3 Z M10,8 H14 V21 H10 Z M17,3 H21 V21 H17 Z", "#38BDF8",
                        "M10,8 H14 V21 H10 Z", "#A78BFA"),
        // 📡 Satellite Antenna
        [0x1F4E1] = new("M12,13 L6,21 H18 Z M6,6 A8.5,8.5 0 0,1 18,6 M9,9 A4.5,4.5 0 0,1 15,9", "#38BDF8", IsStrokeOnly: true),
        // 🔗 Link
        [0x1F517] = new("M10,13 A4,4 0 0,0 15.6,13 L18.5,10 A4,4 0 0,0 12.8,4.4 L11,6.2 M14,11 A4,4 0 0,0 8.4,11 L5.5,14 A4,4 0 0,0 11.2,19.6 L13,17.8", "#94A3B8", IsStrokeOnly: true),
        // ✈ Airplane
        [0x2708] = new("M21,16 V14 L13,9 V3.5 A1.5,1.5 0 0,0 10,3.5 V9 L2,14 V16 L10,13.5 V19 L8,20.5 V22 L11.5,21 L15,22 V20.5 L13,19 V13.5 Z", "#E2E8F0"),
        // ❄ Snowflake
        [0x2744] = new("M12,2 V22 M2,12 H22 M5,5 L19,19 M19,5 L5,19", "#7DD3FC", IsStrokeOnly: true),
        // 🍀 Four Leaf Clover
        [0x1F340] = new("M12,12 A4,4 0 1,1 12,4 A4,4 0 1,1 20,12 A4,4 0 1,1 12,20 A4,4 0 1,1 4,12 Z", "#34D399"),
        // 🎯 Direct Hit
        [0x1F3AF] = new("M12,2 A10,10 0 1,0 12,22 A10,10 0 1,0 12,2 Z", "#EF4444",
                        "M12,6 A6,6 0 1,0 12,18 A6,6 0 1,0 12,6 Z M12,9.5 A2.5,2.5 0 1,0 12,14.5 A2.5,2.5 0 1,0 12,9.5 Z", "#FFFFFF"),
        // 📢 Loudspeaker
        [0x1F4E2] = new("M3,10 V14 H7 L17,19 V5 L7,10 Z M19,9.5 A3.5,3.5 0 0,1 19,14.5", "#F43F5E"),
        // 🔔 Bell
        [0x1F514] = new("M12,3 A6,6 0 0,0 6,9 V15 L4,18 H20 L18,15 V9 A6,6 0 0,0 12,3 Z M10,19 A2,2 0 0,0 14,19 Z", "#FBBF24"),
        // Hearts
        [0x2764] = new("M12,21 L10.5,19.6 C5.4,15 2,11.9 2,8.2 A5.2,5.2 0 0,1 7.2,3 C9,3 10.7,3.8 12,5.2 C13.3,3.8 15,3 16.8,3 A5.2,5.2 0 0,1 22,8.2 C22,11.9 18.6,15 13.5,19.6 Z", "#F43F5E"),
        [0x1F49C] = new("M12,21 L10.5,19.6 C5.4,15 2,11.9 2,8.2 A5.2,5.2 0 0,1 7.2,3 C9,3 10.7,3.8 12,5.2 C13.3,3.8 15,3 16.8,3 A5.2,5.2 0 0,1 22,8.2 C22,11.9 18.6,15 13.5,19.6 Z", "#A855F7"),
        [0x1F49A] = new("M12,21 L10.5,19.6 C5.4,15 2,11.9 2,8.2 A5.2,5.2 0 0,1 7.2,3 C9,3 10.7,3.8 12,5.2 C13.3,3.8 15,3 16.8,3 A5.2,5.2 0 0,1 22,8.2 C22,11.9 18.6,15 13.5,19.6 Z", "#10B981"),
        [0x1F499] = new("M12,21 L10.5,19.6 C5.4,15 2,11.9 2,8.2 A5.2,5.2 0 0,1 7.2,3 C9,3 10.7,3.8 12,5.2 C13.3,3.8 15,3 16.8,3 A5.2,5.2 0 0,1 22,8.2 C22,11.9 18.6,15 13.5,19.6 Z", "#3B82F6"),
        [0x1F49B] = new("M12,21 L10.5,19.6 C5.4,15 2,11.9 2,8.2 A5.2,5.2 0 0,1 7.2,3 C9,3 10.7,3.8 12,5.2 C13.3,3.8 15,3 16.8,3 A5.2,5.2 0 0,1 22,8.2 C22,11.9 18.6,15 13.5,19.6 Z", "#FACC15"),
        [0x1F9E1] = new("M12,21 L10.5,19.6 C5.4,15 2,11.9 2,8.2 A5.2,5.2 0 0,1 7.2,3 C9,3 10.7,3.8 12,5.2 C13.3,3.8 15,3 16.8,3 A5.2,5.2 0 0,1 22,8.2 C22,11.9 18.6,15 13.5,19.6 Z", "#F97316"),
        // Colored Circles
        [0x1F7E2] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#22C55E"), // 🟢
        [0x1F7E1] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#FACC15"), // 🟡
        [0x1F534] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#EF4444"), // 🔴
        [0x1F7E3] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#A855F7"), // 🟣
        [0x1F535] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#3B82F6"), // 🔵
        [0x1F7E0] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#F97316"), // 🟠
        [0x26AA] = new("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z", "#E2E8F0"),  // ⚪
    };

    private static void OnRichTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;
        var text = e.NewValue as string ?? string.Empty;

        tb.Inlines.Clear();
        if (string.IsNullOrEmpty(text)) return;

        // Fast path: check if any supported emoji exists before allocating UI containers
        var hasMatch = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Specs.ContainsKey(rune.Value))
            {
                hasMatch = true;
                break;
            }
        }

        if (!hasMatch)
        {
            tb.Inlines.Add(new Run(text));
            return;
        }

        var runes = text.EnumerateRunes().ToArray();
        var buf = new StringBuilder(text.Length);
        var iconSize = Math.Max(12, Math.Round(tb.FontSize * 1.05));

        for (var i = 0; i < runes.Length; i++)
        {
            var cp = runes[i].Value;
            if (Specs.TryGetValue(cp, out var spec))
            {
                if (buf.Length > 0)
                {
                    tb.Inlines.Add(new Run(buf.ToString()));
                    buf.Clear();
                }

                // Skip trailing variation selector-16 (U+FE0F) if present
                if (i + 1 < runes.Length && runes[i + 1].Value == 0xFE0F)
                {
                    i++;
                }

                var container = new InlineUIContainer(CreateIcon(spec, iconSize))
                {
                    BaselineAlignment = BaselineAlignment.Center
                };
                tb.Inlines.Add(container);
            }
            else
            {
                buf.Append(runes[i].ToString());
            }
        }

        if (buf.Length > 0)
        {
            tb.Inlines.Add(new Run(buf.ToString()));
        }
    }

    private static UIElement CreateIcon(EmojiSpec spec, double size)
    {
        var canvas = new Grid
        {
            Width = size,
            Height = size,
            Margin = new Thickness(1, 0, 1, -1.5),
            FlowDirection = FlowDirection.LeftToRight
        };

        var viewbox = new Viewbox { Stretch = Stretch.Uniform };
        var inner = new Canvas { Width = 24, Height = 24 };

        var mainPath = new Path
        {
            Data = ParseGeo(spec.PathData),
            SnapsToDevicePixels = false
        };
        if (spec.IsStrokeOnly)
        {
            mainPath.Stroke = GetBrush(spec.FillHex);
            mainPath.StrokeThickness = 2.4;
            mainPath.StrokeStartLineCap = PenLineCap.Round;
            mainPath.StrokeEndLineCap = PenLineCap.Round;
            mainPath.StrokeLineJoin = PenLineJoin.Round;
        }
        else
        {
            mainPath.Fill = GetBrush(spec.FillHex);
        }
        inner.Children.Add(mainPath);

        if (!string.IsNullOrEmpty(spec.AccentPath) && !string.IsNullOrEmpty(spec.AccentHex))
        {
            var accent = new Path
            {
                Data = ParseGeo(spec.AccentPath),
                SnapsToDevicePixels = false
            };
            // Checkmark inside green box or lock shackle uses stroke
            if (spec.AccentPath.StartsWith("M6.5,12.5") || spec.AccentPath.StartsWith("M8,11"))
            {
                accent.Stroke = GetBrush(spec.AccentHex);
                accent.StrokeThickness = 2.4;
                accent.StrokeStartLineCap = PenLineCap.Round;
                accent.StrokeEndLineCap = PenLineCap.Round;
                accent.StrokeLineJoin = PenLineJoin.Round;
            }
            else
            {
                accent.Fill = GetBrush(spec.AccentHex);
            }
            inner.Children.Add(accent);
        }

        viewbox.Child = inner;
        canvas.Children.Add(viewbox);
        return canvas;
    }

    private static SolidColorBrush GetBrush(string hex) =>
        BrushesCache.GetOrAdd(hex, static h =>
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
            b.Freeze();
            return b;
        });

    private static Geometry ParseGeo(string data) =>
        GeoCache.GetOrAdd(data, static d =>
        {
            var g = Geometry.Parse(d);
            g.Freeze();
            return g;
        });
}
