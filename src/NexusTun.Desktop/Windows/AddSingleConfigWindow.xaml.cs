using System.Windows;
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
    }

    private void PasteClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                ConfigUriBox.Text = Clipboard.GetText().Trim();
                ErrorText.Visibility = Visibility.Collapsed;
            }
        }
        catch
        {
            // Ignore clipboard lock errors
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
