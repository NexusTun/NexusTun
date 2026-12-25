using NexusTun.Core;
using System.Windows;

namespace NexusTun.Desktop;

public partial class MainWindow
{
    private bool _gamingMode, _recalibrate;
    private GamingQuality _quality = new();

    private void LoadGaming(GamingOptions options)
    {
        GameCore.IsChecked = options.AutoCore;
        GameMtu.IsChecked = options.AutoMtu;
        GameUdp.IsChecked = options.NativeUdp;
        GameRemember.IsChecked = options.Remember;
        GameLimit.IsChecked = options.LimitWindows;
        GameOnly.IsChecked = options.GamesOnly;
        GamePaths.Items.Clear();
        foreach (var path in options.Games ?? []) GamePaths.Items.Add(path);
    }

    private GamingOptions ReadGaming() => new(GameCore.IsChecked == true, GameMtu.IsChecked == true,
        GameUdp.IsChecked == true, GameOnly.IsChecked == true, GamePaths.Items.Cast<string>().ToArray(),
        GameLimit.IsChecked == true, GameRemember.IsChecked == true);

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Game (*.exe)|*.exe", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames)
            if (!GamePaths.Items.Cast<string>().Contains(file, StringComparer.OrdinalIgnoreCase)) GamePaths.Items.Add(file);
        GameOnly.IsChecked = true;
    }

    private void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (GamePaths.SelectedIndex >= 0) GamePaths.Items.RemoveAt(GamePaths.SelectedIndex);
    }

    private void CalibrateGame_Click(object sender, RoutedEventArgs e)
    {
        _recalibrate = true;
        ShowSettingsToast("در اتصال بعدی بازی، تنظیمات دوباره مقایسه می‌شوند.", false);
    }

    private void OpenGaming_Click(object sender, RoutedEventArgs e)
    {
        GamingTab.IsChecked = true;
        NavSettings.IsChecked = true;
    }

    private void RefreshGameStatus()
    {
        GameStatus.Visibility = _gamingMode ? Visibility.Visible : Visibility.Collapsed;
        GameStatus.Content = _isConnected && !_isConnecting && _connService.ActiveGamingProfile is { } profile
            ? $"{profile.Label}   •   " + (_quality.Count < 2 ? "سنجش کیفیت…" :
                $"نوسان {_quality.Jitter:F0} ms   •   جهش {_quality.Spikes}   •   خطا {_quality.Failures}")
            : "تنظیمات بازی  ←";
    }

    private async void TunKillSwitch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            (ConnectionOptions.Load() with { TunKillSwitch = TunKillSwitchToggle.IsChecked == true }).Save();
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog("NexusTun.SaveTunKillSwitch", ex);
        }
        if (_isConnected) await ExecuteConnectToSelectedServerAsync();
    }

    private async void ModeTun_Click(object sender, RoutedEventArgs e) => await SelectModeAsync(true, false);
    private async void ModeGaming_Click(object sender, RoutedEventArgs e) => await SelectModeAsync(true, true);
    private async void ModeProxy_Click(object sender, RoutedEventArgs e) => await SelectModeAsync(false, false);

    private async Task SelectModeAsync(bool tun, bool gaming)
    {
        if (_isConnecting || (_isTunMode == tun && _gamingMode == gaming)) return;
        if (tun && !_envCheck.IsAdministrator) { await PromptRestartAsAdministratorAsync(); return; }
        _isTunMode = tun;
        _gamingMode = gaming;
        Style Pill(bool selected) => (Style)FindResource(selected ? "PurplePillButton" : "GhostIconButton");
        ModeTunBtn.Style = Pill(tun && !gaming);
        ModeProxyBtn.Style = Pill(!tun);
        ModeGamingBtn.Style = Pill(gaming);
        UpdateMotion();
        RefreshBoundUi();
        if (_isConnected) await ExecuteConnectToSelectedServerAsync();
    }
}
