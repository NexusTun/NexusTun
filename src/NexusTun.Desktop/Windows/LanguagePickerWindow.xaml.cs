using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace NexusTun.Desktop.Windows;

public partial class LanguagePickerWindow : Window
{
    public string SelectedLanguage { get; private set; } =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("fa", StringComparison.OrdinalIgnoreCase)
            ? "fa"
            : "en";

    public LanguagePickerWindow()
    {
        InitializeComponent();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void SelectPersian_Click(object sender, RoutedEventArgs e)
    {
        SelectedLanguage = "fa";
        DialogResult = true;
        Close();
    }

    private void SelectEnglish_Click(object sender, RoutedEventArgs e)
    {
        SelectedLanguage = "en";
        DialogResult = true;
        Close();
    }
}
