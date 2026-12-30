using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexusTun.Core;
using NexusTun.Desktop.Helpers;
using NexusTun.Desktop.Localization;
using NexusTun.Desktop.Windows;

namespace NexusTun.Desktop;

public partial class MainWindow
{
    private bool _gamingMode, _recalibrate;
    private GamingQuality _quality = new();
    private SplitTunnelOptions _splitTunnel = new();
    private int _homeNoticeVersion;

    private async void ShowHomeNotice(string message)
    {
        var version = ++_homeNoticeVersion;
        HomeNoticeToastText.Text = message;
        HomeNoticeToast.Visibility = Visibility.Visible;
        try
        {
            await Task.Delay(4500, _lifetime.Token);
            if (_homeNoticeVersion == version)
                HomeNoticeToast.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
    }

    private void LoadGaming(GamingOptions options)
    {
        GameCore.IsChecked = options.AutoCore;
        GameMtu.IsChecked = options.AutoMtu;
        GameUdp.IsChecked = options.NativeUdp;
        GameRemember.IsChecked = options.Remember;
        GameLimit.IsChecked = options.LimitWindows;
        if (HomeGameLimitToggle is not null)
            HomeGameLimitToggle.IsChecked = options.LimitWindows;
    }

    private GamingOptions ReadGaming() => new(
        AutoCore: GameCore.IsChecked == true,
        AutoMtu: GameMtu.IsChecked == true,
        NativeUdp: GameUdp.IsChecked == true,
        GamesOnly: false,
        Games: null,
        LimitWindows: GameLimit.IsChecked == true,
        Remember: GameRemember.IsChecked == true);

    private void LoadSplitTunnel(SplitTunnelOptions? options)
    {
        _splitTunnel = options ?? new();
        SplitTunnelToggle.IsChecked = _splitTunnel.IsActive;
        RefreshSplitTunnelUi();
    }

    private string _splitIconsSignature = string.Empty;

    private void RefreshSplitTunnelUi()
    {
        if (SplitTunnelPanel is null) return;
        SplitTunnelPanel.Visibility = _isTunMode ? Visibility.Visible : Visibility.Collapsed;
        SplitTunnelToggle.IsEnabled = !_isConnecting;
        SplitTunnelBadgeBtn.IsEnabled = !_isConnecting;

        var entries = _splitTunnel.Entries;
        var count = entries.Length;
        SplitTunnelBadgeText.Text = count == 0
            ? Loc.T("انتخاب", "Select")
            : _splitTunnel.Mode == SplitTunnelMode.Exclude
                ? Loc.T($"به‌جز {count}", $"Excl. {count}")
                : Loc.T($"{count} برنامه", count == 1 ? "1 app" : $"{count} apps");

        var sig = string.Join('|', entries.Select(e => e.NormalizedKey + ":" + e.IconSourcePath));
        if (sig != _splitIconsSignature)
        {
            _splitIconsSignature = sig;
            SplitTunnelIconsStrip.Children.Clear();

            const int maxIcons = 6;
            foreach (var app in entries.Take(maxIcons))
            {
                var isFolder = app.Kind == SplitTunnelMatchKind.Folder;
                var icon = WindowsAppDiscovery.ExtractIcon(app.IconSourcePath ?? app.Value, isFolder);
                var tile = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x16, 0x36)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x2C, 0x66)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 5, 0),
                    ToolTip = app.DisplayName
                };
                if (icon is not null)
                {
                    var img = new Image
                    {
                        Source = icon,
                        Width = 15,
                        Height = 15,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    tile.Child = img;
                }
                else
                {
                    tile.Child = new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(app.DisplayName) ? "•" : app.DisplayName[..1].ToUpperInvariant(),
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0xB9, 0xFF)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                SplitTunnelIconsStrip.Children.Add(tile);
            }

            if (count > maxIcons)
            {
                SplitTunnelIconsStrip.Children.Add(new Border
                {
                    Height = 22,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromRgb(0x28, 0x1E, 0x4A)),
                    Padding = new Thickness(6, 0, 6, 0),
                    Child = new TextBlock
                    {
                        Text = $"+{count - maxIcons}",
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0xB9, 0xFF)),
                        VerticalAlignment = VerticalAlignment.Center,
                        FlowDirection = FlowDirection.LeftToRight
                    }
                });
            }
        }

        SplitTunnelIconsBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SplitTunnelIconsBar.Opacity = _splitTunnel.IsActive ? 1.0 : 0.55;
    }

    private void SplitTunnelIconsBar_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_isConnecting) OpenSplitTunnelDialog_Click(sender, e);
    }

    private void SplitTunnelPanel_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isConnecting) return;
        if (e.OriginalSource is DependencyObject d)
        {
            for (var cur = d; cur is not null && !ReferenceEquals(cur, SplitTunnelPanel); cur = VisualTreeHelper.GetParent(cur))
            {
                if (cur is System.Windows.Controls.Primitives.ButtonBase) return;
            }
        }
        OpenSplitTunnelDialog_Click(sender, e);
    }

    private void PersistQuickToggles()
    {
        try
        {
            var current = ConnectionOptions.Load();
            (current with
            {
                TunKillSwitch = TunKillSwitchToggle.IsChecked == true,
                SplitTunnel = _splitTunnel,
                Gaming = ReadGaming()
            }).Save();
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog("NexusTun.SaveQuickToggles", ex);
        }
    }

    private async void SplitTunnelToggle_Click(object sender, RoutedEventArgs e)
    {
        var wantOn = SplitTunnelToggle.IsChecked == true;
        if (wantOn && _splitTunnel.Entries.Length == 0)
        {
            var configured = ShowSplitTunnelDialog();
            if (!configured || _splitTunnel.Entries.Length == 0)
            {
                SplitTunnelToggle.IsChecked = false;
                _splitTunnel = _splitTunnel with { Enabled = false };
                RefreshSplitTunnelUi();
                return;
            }
        }
        else
        {
            _splitTunnel = _splitTunnel with { Enabled = wantOn && _splitTunnel.Entries.Length > 0 };
        }

        if (_splitTunnel.IsActive && TunKillSwitchToggle.IsChecked == true)
        {
            TunKillSwitchToggle.IsChecked = false;
            ShowHomeNotice(Loc.T(
                "Kill Switch خاموش شد؛ استفاده همزمان با تونل برنامه‌ها ممکن نیست.",
                "Kill Switch turned off — cannot be used with Split Tunnel."));
        }

        PersistQuickToggles();
        RefreshBoundUi();
        if (_isConnected) await ExecuteConnectToSelectedServerAsync();
    }

    private async void OpenSplitTunnelDialog_Click(object sender, RoutedEventArgs e)
    {
        var prev = _splitTunnel;
        if (!ShowSplitTunnelDialog()) return;

        if (_splitTunnel.IsActive && TunKillSwitchToggle.IsChecked == true)
        {
            TunKillSwitchToggle.IsChecked = false;
            ShowHomeNotice(Loc.T(
                "Kill Switch خاموش شد؛ استفاده همزمان با تونل برنامه‌ها ممکن نیست.",
                "Kill Switch turned off — cannot be used with Split Tunnel."));
        }

        PersistQuickToggles();
        RefreshBoundUi();

        if (_isConnected && (prev.IsActive != _splitTunnel.IsActive || prev.Mode != _splitTunnel.Mode ||
                             !prev.Entries.Select(x => x.NormalizedKey).SequenceEqual(_splitTunnel.Entries.Select(x => x.NormalizedKey))))
        {
            await ExecuteConnectToSelectedServerAsync();
        }
    }

    private bool ShowSplitTunnelDialog()
    {
        var dlg = new SplitTunnelWindow(_splitTunnel) { Owner = this };
        if (dlg.ShowDialog() != true) return false;
        _splitTunnel = dlg.ResultOptions;
        SplitTunnelToggle.IsChecked = _splitTunnel.IsActive;
        RefreshSplitTunnelUi();
        return true;
    }

    private void CalibrateGame_Click(object sender, RoutedEventArgs e)
    {
        _recalibrate = true;
        ShowSettingsToast(Loc.T("در اتصال بعدی بازی، تنظیمات دوباره مقایسه می‌شوند.", "Profiles will be recalibrated on the next Gaming connect."), false);
    }

    private void OpenGaming_Click(object sender, RoutedEventArgs e)
    {
        GamingTab.IsChecked = true;
        NavSettings.IsChecked = true;
    }

    private void RefreshGameStatus()
    {
        GameStatus.Visibility = _gamingMode ? Visibility.Visible : Visibility.Collapsed;
        GameProfileLabel.Text = Loc.T("پروفایل بازی", "Game profile");
        var profile = _connService.ActiveGamingProfile;
        var active = _gamingMode && _isConnected && !_isConnecting && profile != null;
        GameStatus.ToolTip = active ? profile!.Label : Loc.T("تنظیمات بازی", "Gaming settings");
        GameMetrics.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) return;

        NetJitter.Text = _quality.HasJitter ? $"{_quality.Jitter:F0} ms" : "—";
        NetSpikes.Text = _quality.Count - _quality.Failures >= 3 ? _quality.Spikes.ToString() : "—";
        NetErrors.Text = _quality.Count > 0 ? _quality.Failures.ToString() : "—";
    }

    private async void HomeGameLimit_Click(object sender, RoutedEventArgs e)
    {
        GameLimit.IsChecked = HomeGameLimitToggle.IsChecked == true;
        PersistQuickToggles();
        RefreshBoundUi();
        if (_isConnected && _gamingMode)
        {
            await ExecuteConnectToSelectedServerAsync();
        }
    }

    private void SettingsGameLimit_Click(object sender, RoutedEventArgs e)
    {
        if (HomeGameLimitToggle is not null)
            HomeGameLimitToggle.IsChecked = GameLimit.IsChecked == true;
    }

    private async void TunKillSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (TunKillSwitchToggle.IsChecked == true && _splitTunnel.IsActive)
        {
            _splitTunnel = _splitTunnel with { Enabled = false };
            SplitTunnelToggle.IsChecked = false;
            ShowHomeNotice(Loc.T(
                "تونل برنامه‌ها خاموش شد؛ استفاده همزمان با Kill Switch ممکن نیست.",
                "Split Tunnel turned off — cannot be used with Kill Switch."));
        }
        PersistQuickToggles();
        RefreshBoundUi();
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

    private void SelectPersianLanguage_Click(object sender, RoutedEventArgs e) => SwitchAppLanguage("fa");
    private void SelectEnglishLanguage_Click(object sender, RoutedEventArgs e) => SwitchAppLanguage("en");

    private void SwitchAppLanguage(string langCode)
    {
        var normalized = AppLanguage.Normalize(langCode);
        if (string.Equals(Loc.CurrentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
        {
            UpdateLanguageToggleButtons();
            return;
        }

        try
        {
            var current = ConnectionOptions.Load();
            (current with { Language = normalized }).Save();
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog("NexusTun.SaveLanguage", ex);
        }

        Loc.Apply(normalized, notify: true);
    }

    private void UpdateLanguageToggleButtons()
    {
        if (LangFaBtn is null || LangEnBtn is null) return;
        var isEn = Loc.IsEnglish;
        LangFaBtn.Style = (Style)FindResource(isEn ? "GhostIconButton" : "PurplePillButton");
        LangEnBtn.Style = (Style)FindResource(isEn ? "PurplePillButton" : "GhostIconButton");
    }

    private void RefreshCoreDiagnosticsText()
    {
        if (CoreDiagnosticsText is null) return;
        var ok = Loc.T("آماده", "Ready");
        var missing = Loc.T("ناقص", "Missing");
        CoreDiagnosticsText.Text =
            $"{Loc.T("موتور ServiceLib", "ServiceLib")}: {_envCheck.ServiceLibVersion}  |  " +
            $"Xray: {(_envCheck.HasXrayBinary ? ok : missing)}  |  " +
            $"sing-box: {(_envCheck.HasSingboxBinary ? ok : missing)}  |  " +
            $"Wintun: {(_envCheck.HasWintunDll ? ok : missing)}  |  " +
            $"Geo/SRS: {(_envCheck.HasGeoIpDat && _envCheck.HasSrsRulesets ? ok : missing)}  |  " +
            $"Admin: {(_envCheck.IsAdministrator ? Loc.T("بله (دسترسی کامل TUN)", "Yes (Full TUN access)") : Loc.T("خیر (نیاز به Admin برای TUN)", "No (Admin required for TUN)"))}";
    }

    private void OnAppLanguageChanged()
    {
        UpdateLanguageToggleButtons();
        RefreshCoreDiagnosticsText();

        foreach (var s in _allServers) s.RefreshLocalizedProperties();
        ApplyServerFilter();
        foreach (var sub in _subscriptions) sub.RefreshLocalizedProperties();

        var allTab = _groupTabs.FirstOrDefault(t => t.IsAll);
        if (allTab is not null)
        {
            var idx = _groupTabs.IndexOf(allTab);
            _groupTabs[idx] = new NexusTun.Desktop.Models.ServerGroupTabVm
            {
                Id = allTab.Id,
                Name = Loc.T("همه", "All"),
                IsAll = true,
                ServerCount = allTab.ServerCount,
                IsSelected = allTab.IsSelected
            };
        }
        var manualTab = _groupTabs.FirstOrDefault(t => t.IsManual);
        if (manualTab is not null)
        {
            var idx = _groupTabs.IndexOf(manualTab);
            _groupTabs[idx] = new NexusTun.Desktop.Models.ServerGroupTabVm
            {
                Id = manualTab.Id,
                Name = NexusTunSubscriptionService.ManualGroupDisplayName,
                IsManual = true,
                ServerCount = manualTab.ServerCount,
                IsSelected = manualTab.IsSelected
            };
        }

        if (_currentIpIdentity is not null)
        {
            _currentIpIdentity = _currentIpIdentity with
            {
                CountryNameFa = ServerRemarkParser.GetLocalizedCountryName(_currentIpIdentity.CountryCode)
            };
        }

        SyncQuotaToActiveContext();
        RefreshBoundUi();
        UpdateMotion();
        if (!string.IsNullOrWhiteSpace(_latestVersionText))
        {
            UpdateAvailableText.Text = Loc.T($"آپدیت جدید V{_latestVersionText}", $"Update V{_latestVersionText}");
        }
        SettingsSaveToast.Text = Loc.Get("Str_SettingsSaveHint", SettingsSaveToast.Text);
        SettingsSaveToast.Foreground = (Brush)FindResource("TextMutedBrush");
    }
}
