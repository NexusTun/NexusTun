using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.IO;
using Microsoft.Win32;
using NexusTun.Core;
using NexusTun.Desktop.Localization;

namespace NexusTun.Desktop.Windows;

public partial class AddSingleConfigWindow : Window
{
    public string ConfigUriText => ConfigUriBox.Text.Trim();
    public string? CustomServerName => string.IsNullOrWhiteSpace(CustomNameBox.Text) ? null : CustomNameBox.Text.Trim();

    public bool IsSubscriptionUrl
    {
        get
        {
            var lines = ConfigUriText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length == 1 &&
                   (lines[0].StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    lines[0].StartsWith("http://", StringComparison.OrdinalIgnoreCase));
        }
    }

    public AddSingleConfigWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => ConfigUriBox.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || !ConfigUriBox.IsKeyboardFocused) return;
            try
            {
                if (!Clipboard.ContainsImage()) return;
                e.Handled = true;
                if (PasteButton.IsEnabled) PasteClipboard_Click(this, new RoutedEventArgs());
            }
            catch { QrError(); }
        };
    }

    private async void QrFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "PNG, JPEG, BMP, WebP|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (picker.ShowDialog(this) == true)
        {
            var path = picker.FileName;
            await DecodeAsync(() => ScreenshotQr.ReadFile(path));
        }
    }

    private void QrError()
    {
        ErrorText.Text = Loc.T("لینک معتبری پیدا نشد. تصویر واضح یک کد QR یا متن لینک را وارد کنید.",
            "No supported link found. Use a clear image of one QR code or paste the link.");
        ErrorText.Visibility = Visibility.Visible;
    }

    private async Task DecodeAsync(Func<string?> read)
    {
        PasteButton.IsEnabled = QrButton.IsEnabled = ConfirmButton.IsEnabled = false;
        ConfigUriBox.IsReadOnly = true;
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var link = await Task.Run(read);
            if (!IsLoaded) return;
            if (link == null) { QrError(); return; }
            ConfigUriBox.Text = link;
            ConfigUriBox.Focus();
        }
        catch { QrError(); }
        finally
        {
            ConfigUriBox.IsReadOnly = false;
            PasteButton.IsEnabled = QrButton.IsEnabled = ConfirmButton.IsEnabled = true;
        }
    }

    private async void PasteClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                if (!ScreenshotQr.Fits(image.PixelWidth, image.PixelHeight)) { QrError(); return; }
                // Windows screenshots can carry unused zero alpha in clipboard bitmaps.
                var opaque = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgr24, null, 0);
                opaque.Freeze();
                await DecodeAsync(() =>
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(opaque));
                    using var stream = new MemoryStream();
                    encoder.Save(stream);
                    return ScreenshotQr.Read(stream.ToArray());
                });
            }
            else if (Clipboard.ContainsText())
            {
                ConfigUriBox.Text = Clipboard.GetText().Trim();
                ErrorText.Visibility = Visibility.Collapsed;
            }
        }
        catch
        {
            QrError();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ConfigUriBox.Text))
        {
            ErrorText.Text = Loc.T(
                "لطفاً ابتدا لینک کانفیگ را وارد یا از کلیپ‌بورد جای‌گذاری کنید.",
                "Please enter or paste a subscription or config link first.");
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
