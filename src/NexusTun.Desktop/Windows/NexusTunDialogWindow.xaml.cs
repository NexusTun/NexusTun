using System.Windows;
using System.Windows.Media;
using NexusTun.Desktop.Localization;

namespace NexusTun.Desktop.Windows;

public partial class NexusTunDialogWindow : Window
{
    public NexusTunDialogWindow(string title, string message, bool isConfirm, bool isDanger = false, string? confirmText = null, string? cancelText = null)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmBtn.Content = confirmText ?? (isConfirm ? Loc.T("بله، مطمئنم", "Confirm") : Loc.T("متوجه شدم", "Got it"));
        if (!string.IsNullOrWhiteSpace(cancelText))
        {
            CancelBtn.Content = cancelText;
        }
        CancelBtn.Visibility = isConfirm ? Visibility.Visible : Visibility.Collapsed;

        if (isDanger)
        {
            IconBadge.Background = new SolidColorBrush(Color.FromArgb(40, 244, 63, 94));
            IconGlyph.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
            IconGlyph.Text = "!";
            ConfirmBtn.Background = new SolidColorBrush(Color.FromRgb(0xE1, 0x1D, 0x48));
        }
        else if (!isConfirm)
        {
            IconBadge.Background = new SolidColorBrush(Color.FromArgb(40, 16, 185, 129));
            IconGlyph.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            IconGlyph.Text = "✓";
        }
    }

    public static bool ShowConfirm(Window? owner, string title, string message, bool isDanger = false, string? confirmText = null, string? cancelText = null)
    {
        var effectiveConfirm = confirmText ?? Loc.T("بله، حذف شود", "Yes, Delete");
        var dlg = new NexusTunDialogWindow(title, message, isConfirm: true, isDanger: isDanger, confirmText: effectiveConfirm, cancelText: cancelText);
        if (owner is not null && owner.IsLoaded) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dlg.ShowDialog() == true;
    }

    public static void ShowInfo(Window? owner, string title, string message, bool isWarning = false)
    {
        var dlg = new NexusTunDialogWindow(title, message, isConfirm: false, isDanger: isWarning);
        if (owner is not null && owner.IsLoaded) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
