using System.Windows;
using NexusTun.Desktop.Localization;

namespace NexusTun.Desktop.Windows;

public partial class EditSubscriptionWindow : Window
{
    public string SubName => SubNameBox.Text.Trim();
    public string SubUrl => SubUrlBox.Text.Trim();

    public EditSubscriptionWindow(string currentName, string currentUrl)
    {
        InitializeComponent();
        SubNameBox.Text = currentName;
        SubUrlBox.Text = currentUrl;
        Loaded += (_, _) =>
        {
            SubNameBox.Focus();
            SubNameBox.SelectAll();
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var url = SubUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ErrorText.Text = Loc.T(
                "لینک اشتراک معتبر نیست. لینک باید با https:// یا http:// شروع شود.",
                "Invalid subscription URL. It must start with https:// or http://.");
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
