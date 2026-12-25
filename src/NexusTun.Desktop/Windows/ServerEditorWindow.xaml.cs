using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexusTun.Core;
using NexusTun.Desktop.Localization;
using ServiceLib.Models.Entities;

namespace NexusTun.Desktop.Windows;

public partial class ServerEditorWindow : Window
{
    public ProfileItem Profile { get; }

    public ServerEditorWindow(ProfileItem profile)
    {
        InitializeComponent();
        Profile = profile;

        ProtocolBadge.Text = profile.ConfigType.ToString().ToUpperInvariant();
        RemarksBox.Text = profile.Remarks ?? string.Empty;
        AddressBox.Text = profile.Address ?? string.Empty;
        PortBox.Text = profile.Port.ToString();
        PasswordBox.Text = profile.Password ?? string.Empty;
        var transportExtra = profile.GetTransportExtra();
        HostBox.Text = transportExtra.Host ?? transportExtra.GrpcAuthority ?? string.Empty;
        PathBox.Text = transportExtra.Path ?? transportExtra.GrpcServiceName ?? string.Empty;
        SniBox.Text = profile.Sni ?? string.Empty;
        AlpnBox.Text = profile.Alpn ?? string.Empty;
        AllowInsecureToggle.IsChecked = string.Equals(profile.AllowInsecure, "true", StringComparison.OrdinalIgnoreCase);

        SelectCombo(NetworkCombo, string.IsNullOrWhiteSpace(profile.Network) ? "raw" : profile.Network);
        SelectCombo(StreamSecCombo, profile.StreamSecurity ?? "");
        SelectCombo(FingerprintCombo, profile.Fingerprint ?? "");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AddressBox.Text))
        {
            NexusTunDialogWindow.ShowInfo(this, Loc.T("خطا", "Error"), Loc.T("آدرس سرور نمی‌تواند خالی باشد.", "Server address cannot be empty."), isWarning: true);
            return;
        }

        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
        {
            NexusTunDialogWindow.ShowInfo(this, Loc.T("خطا", "Error"), Loc.T("پورت باید عددی بین 1 تا 65535 باشد.", "Port must be a number between 1 and 65535."), isWarning: true);
            return;
        }

        Profile.Remarks = RemarksBox.Text.Trim();
        Profile.Address = AddressBox.Text.Trim();
        Profile.Port = port;
        Profile.Password = PasswordBox.Text.Trim();
        Profile.Network = GetCombo(NetworkCombo, "raw");
        Profile.StreamSecurity = GetCombo(StreamSecCombo, "");
        Profile.Fingerprint = GetCombo(FingerprintCombo, "");
        var hostVal = HostBox.Text.Trim();
        var pathVal = PathBox.Text.Trim();
        var extra = Profile.GetTransportExtra();
        if (string.Equals(Profile.Network, "grpc", StringComparison.OrdinalIgnoreCase))
        {
            Profile.SetTransportExtra(extra with { GrpcAuthority = hostVal, GrpcServiceName = pathVal });
        }
        else
        {
            Profile.SetTransportExtra(extra with { Host = hostVal, Path = pathVal });
        }
        Profile.Sni = SniBox.Text.Trim();
        Profile.Alpn = AlpnBox.Text.Trim();
        Profile.AllowInsecure = AllowInsecureToggle.IsChecked == true ? "true" : "false";

        DialogResult = true;
        Close();
    }

    private void CopyUri_Click(object sender, RoutedEventArgs e)
    {
        var uri = NexusTunSubscriptionService.GetShareUri(Profile);
        if (!string.IsNullOrWhiteSpace(uri))
        {
            Clipboard.SetText(uri);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();

    private static void SelectCombo(ComboBox combo, string value)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item)
            {
                var v = item.Tag as string ?? item.Content?.ToString() ?? "";
                if (string.Equals(v, value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string GetCombo(ComboBox combo, string fallback) =>
        combo.SelectedItem is ComboBoxItem item ? (item.Tag as string ?? item.Content?.ToString() ?? fallback) : fallback;
}
