using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NexusTun.Core;
using NexusTun.Desktop.Controls;
using NexusTun.Desktop.Helpers;
using NexusTun.Desktop.Localization;
using NexusTun.Desktop.Models;
using NexusTun.Desktop.Windows;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Helper;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Entities;

namespace NexusTun.Desktop;

public partial class MainWindow : Window
{
    private readonly EnvironmentCheckResult _envCheck;
    private readonly NexusTunSubscriptionService _subService = new();
    private readonly NexusTunConnectionService _connService = new();
    private readonly NexusTunTelemetryService _telemetry = new();

    private readonly ObservableCollection<ServerItemVm> _allServers = [];
    private readonly ObservableCollection<ServerItemVm> _filteredServers = [];
    private readonly ObservableCollection<SubscriptionItemVm> _subscriptions = [];
    private readonly ObservableCollection<ServerGroupTabVm> _groupTabs = [];
    private readonly ICollectionView _serversCollectionView;
    private readonly List<double> _dlHistory = [];
    private readonly List<double> _ulHistory = [];
    private readonly List<TrafficChartSample> _trafficHistory = [];
    private readonly Stopwatch _trafficClock = Stopwatch.StartNew();
    private static readonly TimeSpan ShortTrafficRange = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongTrafficRange = TimeSpan.FromMinutes(2);
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _subAutoUpdateTimer;
    private bool _subAutoUpdateInFlight;

    private string? _activeSubId;
    private string _selectedGroupFilterId = NexusTunSubscriptionService.AllGroupId;
    private bool _isSyncingQuotaCombo;
    private ServerItemVm? _selectedServer;
    private CancellationTokenSource? _connectCts;
    private CancellationTokenSource? _pingCts;
    private bool _isConnected;
    private bool _isConnecting;
    private bool _motionEnabled = SystemParameters.ClientAreaAnimation;
    private bool _isTunMode = true;
    private bool _isIpMasked;
    private bool _homeChartAutoExpanded;
    private bool _homeChartExpandedInWindow;
    private bool _forceExit;
    private bool _exitRequested;
    private Task _autoUpdateTask = Task.CompletedTask;
    private Task _pingTask = Task.CompletedTask;
    private const int HomeHistoryCapacity = 36;
    private readonly List<double> _pingHistory = [];
    private bool _startupStarted;
    private readonly CancellationTokenSource _lifetime = new();
    private int _connectedPingMs = -1;
    private int _livePingTickCounter;
    private LivePingSession? _livePing;
    private bool _speedTestInFlight;
    private bool _updateCheckInFlight;
    private int? _githubStarsCount;
    private bool _starPromptDismissed;
    private bool _hasConnectedOnce;
    private string _latestReleaseUrl = NexusTunUpdateService.ReleasesUrl;
    private string _latestVersionText = string.Empty;
    private UpdateCheckResult? _latestUpdateResult;
    private string? _directBaselineIp;
    private IpIdentityResult? _currentIpIdentity;
    private DateTime _connectedAt;
    private double _peakMbps;

    public MainWindow(EnvironmentCheckResult check, MigrationCheck? migration = null)
    {
        InitializeComponent();
        HomePage.SizeChanged += (_, _) => UpdateHomeLayout();
        VersionLabel.Text = $"V{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        WindowWorkAreaHelper.Attach(this);
        _envCheck = check;
        RefreshCoreDiagnosticsText();
        UpdateLanguageToggleButtons();
        Loc.LanguageChanged += OnAppLanguageChanged;
        Closed += (_, _) => Loc.LanguageChanged -= OnAppLanguageChanged;

        _connService.OnCoreLog += _ =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                CoreLogsBox.Text = _connService.GetRecentLogsText();
                CoreLogsBox.ScrollToEnd();
            });
        };

        _serversCollectionView = CollectionViewSource.GetDefaultView(_filteredServers);
        _serversCollectionView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ServerItemVm.Section)));
        ServerListControl.ItemsSource = _serversCollectionView;
        ServerGroupTabsControl.ItemsSource = _groupTabs;
        SubscriptionListControl.ItemsSource = _subscriptions;
        HomeQuotaSubCombo.ItemsSource = _subscriptions;
        DashQuotaSubCombo.ItemsSource = _subscriptions;

        ResetChartBars();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        _subAutoUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _subAutoUpdateTimer.Tick += (_, _) =>
        {
            CheckQuotaAlerts();
            if (!UpdateCoordinator.CheckingHealth && !UpdateCoordinator.CheckingRollback && _autoUpdateTask.IsCompleted)
                _autoUpdateTask = RunAutoSubscriptionUpdateAsync();
        };


        Loaded += async (_, _) =>
        {
            UpdateMotion();
            if (_startupStarted) return;
            _startupStarted = true;
            try { await InitializeWorkspaceAsync(migration); }
            catch when (UpdateCoordinator.CheckingHealth || UpdateCoordinator.CheckingRollback) { Application.Current.Shutdown(1); }
            finally { migration = null; }
        };
        IsVisibleChanged += (_, _) => UpdateMotion();
    }

    private void ResetChartBars()
    {
        StopLivePing();
        _dlHistory.Clear();
        _ulHistory.Clear();
        _pingHistory.Clear();
        _trafficHistory.Clear();
        for (var i = 0; i < HomeHistoryCapacity; i++)
        {
            _dlHistory.Add(0);
            _ulHistory.Add(0);
            _pingHistory.Add(double.NaN);
        }
        PushChartsToUi();
    }

    private void PushChartsToUi()
    {
        HomeDlSpark.SetSingleSeries(_dlHistory);
        HomeUlSpark.SetSingleSeries(_ulHistory);
        HomePingSpark.SetSingleSeries(_pingHistory);
        PushHomeTraffic();
        DashTraffic.SetTrafficSeries(_trafficHistory, ShortTrafficRange);
    }

    private void PushHomeTraffic() => HomeTraffic?.SetTrafficSeries(_trafficHistory,
        HomeTrafficRange.SelectedIndex == 1 ? LongTrafficRange : ShortTrafficRange);

    private void HomeTrafficRangeChanged(object sender, SelectionChangedEventArgs e) => PushHomeTraffic();

    private async Task InitializeWorkspaceAsync(MigrationCheck? migration)
    {
        var restored = await _connService.InitializeAsync();
        if (!restored && UpdateCoordinator.CheckingHealth) throw new InvalidOperationException("Network recovery failed.");
        if (!restored)
        {
            if (UpdateCoordinator.CheckingRollback) IsEnabled = true;
            NexusTunDialogWindow.ShowInfo(this, Loc.T("بازیابی شبکه", "Network Recovery"), NexusTunConnectionService.RecoveryWarning);
        }
        await LoadCoreSettingsIntoUiAsync();
        await LoadFromDatabaseAsync();
        if (UpdateCoordinator.CheckingHealth)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (migration == null) throw new InvalidOperationException("Missing migration check.");
            await Task.Run(() => migration.Verify(AppContext.BaseDirectory));
            if (!IsLoaded || _exitRequested) throw new InvalidOperationException("Startup was interrupted.");
            var reconnect = await Task.Run(UpdateCoordinator.ConfirmStartup);
            IsEnabled = true;
            await RestoreUpdateConnectionAsync(reconnect);
        }
        else if (restored && IsLoaded && !_exitRequested)
        {
            var args = Environment.GetCommandLineArgs();
            var launchId = args is [_, "--update-rolled-back", var id] && Guid.TryParseExact(id, "N", out _) ? id : null;
            if (UpdateCoordinator.CheckingRollback || UpdateCoordinator.HasRetainedBackups || launchId != null)
            {
                UpdateReconnect? request;
                try
                {
                    if (!string.Equals(System.IO.Path.TrimEndingDirectorySeparator(Utils.StartupPath()),
                            System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
                        throw new System.IO.IOException("Unexpected configuration location.");
                    request = await Task.Run(() => MigrationCheck.ConfirmRestoredStartup(launchId));
                }
                catch (Exception)
                {
                    IsEnabled = true;
                    NexusTunDialogWindow.ShowInfo(this, Loc.T("بازیابی آپدیت", "Update recovery"),
                        Loc.T("صحت اطلاعات بازیابی‌شده تأیید نشد. نسخهٔ پشتیبان حفظ شد و اتصال خودکار انجام نشد.",
                              "Restored data could not be verified. Backups retained. Automatic reconnection skipped."), isWarning: true);
                    return;
                }
                IsEnabled = true;
                if (launchId != null)
                    ShowHomeNotice(Loc.T("نصب کامل نشد. نسخهٔ قبلی در حال اجراست.", "Update did not finish. Running the previous version."));
                await RestoreUpdateConnectionAsync(request);
            }
        }
        _activityReady = true;
        CheckQuotaAlerts();
        if (UpdateCoordinator.HasRelocatedBackup)
            ShowHomeNotice(Loc.T("پوشهٔ برنامه جابه‌جا شده است. پشتیبان قبلی بدون تغییر باقی ماند.",
                "Portable folder moved. The previous backup was left untouched."));
        if (!_isConnected) _ = RefreshIpIdentityAsync(useProxy: false, explicitPort: null, captureAsDirectBaseline: true);
        _ = CheckForAppUpdateAsync(manual: false);
        _ = RefreshGitHubStarsAsync();

        if (_exitRequested) return;
        if (!_envCheck.IsAdministrator && _isTunMode)
        {
            if (await PromptRestartAsAdministratorAsync())
            {
                return;
            }
        }

        // Test cached profiles immediately, even if a subscription provider is unavailable.
        var existing = _allServers.Select(PingIdentity).ToHashSet();
        if (!_isConnected) await RunPingAsync(_allServers.ToArray());
        if (_exitRequested || _forceExit) return;
        _subAutoUpdateTimer.Start();
        _autoUpdateTask = RunAutoSubscriptionUpdateAsync(startup: true);
        await _autoUpdateTask;
        if (!_isConnected && !_exitRequested)
            await RunPingAsync(_allServers.Where(s => !existing.Contains(PingIdentity(s))).ToArray());
    }

    private async Task RunAutoSubscriptionUpdateAsync(bool startup = false)
    {
        if (_exitRequested || _subAutoUpdateInFlight || _isConnecting || !_pingTask.IsCompleted || _subscriptions.Count == 0) return;
        _subAutoUpdateInFlight = true;
        try
        {
            int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;
            var intervalMultiplier = (_gamingMode && _isConnected) ? 3 : 1;
            var (attempted, updated) = await _subService.RefreshScheduledAsync(startup, proxyPort, _lifetime.Token, intervalMultiplier);
            if (_exitRequested || attempted == 0) return;
            if (updated > 0) await LoadFromDatabaseAsync();
            DashAutoUpdateStatus.Text = updated == attempted
                ? Loc.T($"به‌روزرسانی خودکار: {DateTime.Now:HH:mm}", $"Auto-updated: {DateTime.Now:HH:mm}")
                : Loc.T($"به‌روزرسانی خودکار: {updated} از {attempted} موفق", $"Auto-update: {updated}/{attempted} succeeded");
        }
        catch (OperationCanceledException) when (_exitRequested) { }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTun.AutoUpdate", ex);
            DashAutoUpdateStatus.Text = Loc.T("به‌روزرسانی خودکار ناموفق بود", "Auto-update failed");
        }
        finally
        {
            _subAutoUpdateInFlight = false;
        }
    }

    private async Task<bool> PromptRestartAsAdministratorAsync()
    {
        var restart = NexusTunDialogWindow.ShowConfirm(
            this,
            Loc.T("دسترسی مدیر سیستم (Administrator)", "Administrator Privileges"),
            Loc.T(
                "برای اجرای حالت TUN یا Gaming، برنامه به دسترسی مدیر نیاز دارد.\n\nبا تأیید شما، برنامه بسته می‌شود و با دسترسی مدیر دوباره باز می‌شود.",
                "TUN and Gaming modes require Administrator privileges.\n\nConfirm to close and relaunch NexusTun as Administrator."),
            isDanger: false,
            confirmText: Loc.T("اجرا با دسترسی مدیر", "Run as Administrator"),
            cancelText: Loc.T("ادامه با حالت Proxy", "Continue in Proxy Mode"));

        if (restart)
        {
            return await DisconnectAndRelaunchAsAdministratorAsync();
        }
        else
        {
            _isTunMode = false;
            ModeProxyBtn.Style = (Style)FindResource("PurplePillButton");
            ModeTunBtn.Style = (Style)FindResource("GhostIconButton");
            RefreshBoundUi();
        }

        return false;
    }

    private async Task<bool> DisconnectAndRelaunchAsAdministratorAsync()
    {
        if (_isConnected || _isConnecting)
        {
            _connectCts?.Cancel();
            StopLivePing();
            await _connService.DisconnectAsync();
            _isConnected = false;
        }
        if (NexusTunConnectionService.RelaunchAsAdministrator())
        {
            _forceExit = true;
            TrayIcon.Dispose();
            Application.Current.Shutdown();
            return true;
        }
        return false;
    }

    private async Task LoadCoreSettingsIntoUiAsync()
    {
        var cfg = ConfigState.Instance.Current;
        var inbound = cfg.Inbound.FirstOrDefault();

        try
        {
            var options = ConnectionOptions.Load();
            AutoDnsToggle.IsChecked = options.AutoDns;
            AutoTunFallbackToggle.IsChecked = options.AutoTunFallback;
            LoadGaming(options.Gaming ?? new());
            LoadSplitTunnel(options.SplitTunnel);
            TunKillSwitchToggle.IsChecked = options.TunKillSwitch && !_splitTunnel.IsActive;
            _starPromptDismissed = options.StarPromptDismissed;
            UpdateGitHubStarPromptUi();
        }
        catch (Exception ex) when (!UpdateCoordinator.CheckingHealth && !UpdateCoordinator.CheckingRollback) { Logging.SaveLog("NexusTun.LoadOptions", ex); }
        AutoStartToggle.IsChecked = cfg.GuiItem.AutoRun;
        CfgLocalPortBox.Text = (inbound?.LocalPort ?? NexusTunBootstrap.DefaultNexusTunLocalPort).ToString();
        CfgUdpToggle.IsChecked = inbound?.UdpEnabled ?? true;
        CfgSniffingToggle.IsChecked = inbound?.SniffingEnabled ?? true;
        CfgRouteOnlyToggle.IsChecked = inbound?.RouteOnly ?? false;
        CfgAllowLanToggle.IsChecked = inbound?.AllowLANConn ?? false;

        SelectComboByString(CfgLogLevelCombo, cfg.CoreBasicItem.Loglevel ?? "warning");
        SelectComboByString(CfgFingerprintCombo, cfg.CoreBasicItem.DefFingerprint ?? "");
        SelectComboByString(CfgSboxMuxCombo, cfg.Mux4SboxItem.Protocol ?? "");

        CfgFragmentToggle.IsChecked = cfg.CoreBasicItem.EnableFragment;
        SelectComboByString(CfgFragPacketsCombo, cfg.Fragment4RayItem?.Packets ?? "tlshello");
        var fragLens = Utils.List2String(cfg.Fragment4RayItem?.Lengths);
        var fragDels = Utils.List2String(cfg.Fragment4RayItem?.Delays);
        CfgFragLenBox.Text = string.IsNullOrWhiteSpace(fragLens) ? "50-100" : fragLens;
        CfgFragDelayBox.Text = string.IsNullOrWhiteSpace(fragDels) ? "10-20" : fragDels;

        CfgTunAutoRoute.IsChecked = cfg.TunModeItem.AutoRoute;
        CfgTunStrictRoute.IsChecked = cfg.TunModeItem.StrictRoute;
        CfgTunLegacyProtect.IsChecked = cfg.TunModeItem.EnableLegacyProtect;
        CfgTunIpv6.IsChecked = cfg.TunModeItem.EnableIPv6Address;
        SelectComboByString(CfgTunStackCombo, cfg.TunModeItem.Stack ?? "gvisor");
        SelectComboByString(CfgTunMtuCombo, (cfg.TunModeItem.Mtu > 0 ? cfg.TunModeItem.Mtu : 1408).ToString());
        SelectComboByString(CfgTunIcmpCombo, cfg.TunModeItem.IcmpRouting ?? "rule");
        CfgTunExcludeBox.Text = Utils.List2String(cfg.TunModeItem.RouteExcludeAddress, false);

        var routings = await SQLiteHelper.Instance.TableAsync<RoutingItem>().ToListAsync() ?? [];
        var activeRouting = routings.FirstOrDefault(r => r.IsActive);
        RoutingModeCombo.SelectedIndex = activeRouting?.Remarks == NexusTunBootstrap.IranRoutingRemark ? 1 : 0;

        SelectComboByString(CoreVlessCombo, GetCoreTypeFor(cfg, EConfigType.VLESS));
        SelectComboByString(CoreVmessCombo, GetCoreTypeFor(cfg, EConfigType.VMess));
        SelectComboByString(CoreTrojanCombo, GetCoreTypeFor(cfg, EConfigType.Trojan));
        SelectComboByString(CoreSsCombo, GetCoreTypeFor(cfg, EConfigType.Shadowsocks));
        SelectComboByString(CoreHy2Combo, GetCoreTypeFor(cfg, EConfigType.Hysteria2));

        CfgPingUrlBox.Text = string.IsNullOrWhiteSpace(cfg.SpeedTestItem.SpeedPingTestUrl)
            ? "https://www.gstatic.com/generate_204"
            : cfg.SpeedTestItem.SpeedPingTestUrl;
        CfgNotProxyLocalToggle.IsChecked = cfg.SystemProxyItem.NotProxyLocalAddress;
    }

    private async void SaveAllCoreSettings_Click(object sender, RoutedEventArgs e)
    {
        try { ReadGaming().Validate(); }
        catch (InvalidOperationException ex) { ShowSettingsToast(ex.Message, true); return; }
        var cfg = ConfigState.Instance.Current;
        var inbound = cfg.Inbound.First();

        inbound.UdpEnabled = CfgUdpToggle.IsChecked == true;
        inbound.SniffingEnabled = CfgSniffingToggle.IsChecked == true;
        inbound.DestOverride = inbound.SniffingEnabled ? ["http", "tls", "quic"] : [];
        inbound.RouteOnly = CfgRouteOnlyToggle.IsChecked == true;
        inbound.AllowLANConn = CfgAllowLanToggle.IsChecked == true;

        cfg.CoreBasicItem.Loglevel = GetComboString(CfgLogLevelCombo, "warning");
        cfg.CoreBasicItem.DefFingerprint = GetComboString(CfgFingerprintCombo, "");
        cfg.Mux4SboxItem.Protocol = GetComboString(CfgSboxMuxCombo, "");

        cfg.CoreBasicItem.EnableFragment = CfgFragmentToggle.IsChecked == true;
        cfg.Fragment4RayItem ??= new();
        cfg.Fragment4RayItem.Packets = GetComboString(CfgFragPacketsCombo, "tlshello");
        cfg.Fragment4RayItem.Lengths = Utils.String2List(CfgFragLenBox.Text.Trim()) ?? ["50-100"];
        cfg.Fragment4RayItem.Delays = Utils.String2List(CfgFragDelayBox.Text.Trim()) ?? ["10-20"];

        cfg.TunModeItem.AutoRoute = CfgTunAutoRoute.IsChecked == true;
        cfg.TunModeItem.StrictRoute = CfgTunStrictRoute.IsChecked == true;
        cfg.TunModeItem.EnableLegacyProtect = CfgTunLegacyProtect.IsChecked == true;
        cfg.TunModeItem.EnableIPv6Address = CfgTunIpv6.IsChecked == true;
        cfg.TunModeItem.Stack = GetComboString(CfgTunStackCombo, "gvisor");
        cfg.TunModeItem.Mtu = int.TryParse(GetComboString(CfgTunMtuCombo, "1408"), out var mtu) ? mtu : 1408;
        cfg.TunModeItem.IcmpRouting = GetComboString(CfgTunIcmpCombo, "rule");
        cfg.TunModeItem.RouteExcludeAddress = Utils.String2List(CfgTunExcludeBox.Text.Trim()) ?? [];

        SetCoreTypeFor(cfg, EConfigType.VLESS, GetComboString(CoreVlessCombo, "Xray"));
        SetCoreTypeFor(cfg, EConfigType.VMess, GetComboString(CoreVmessCombo, "Xray"));
        SetCoreTypeFor(cfg, EConfigType.Trojan, GetComboString(CoreTrojanCombo, "Xray"));
        SetCoreTypeFor(cfg, EConfigType.Shadowsocks, GetComboString(CoreSsCombo, "Xray"));
        SetCoreTypeFor(cfg, EConfigType.Hysteria2, GetComboString(CoreHy2Combo, "sing_box"));

        cfg.SpeedTestItem.SpeedPingTestUrl = string.IsNullOrWhiteSpace(CfgPingUrlBox.Text)
            ? "https://www.gstatic.com/generate_204"
            : CfgPingUrlBox.Text.Trim();
        cfg.SystemProxyItem.NotProxyLocalAddress = CfgNotProxyLocalToggle.IsChecked == true;

        var routings = await SQLiteHelper.Instance.TableAsync<RoutingItem>().ToListAsync() ?? [];
        var targetRemark = RoutingModeCombo.SelectedIndex == 1 ? NexusTunBootstrap.IranRoutingRemark : NexusTunBootstrap.GlobalRoutingRemark;
        var targetRouting = routings.FirstOrDefault(r => r.Remarks == targetRemark);
        if (targetRouting is not null)
        {
            await ConfigDbHandler.SetDefaultRouting(targetRouting);
        }

        try
        {
            new ConnectionOptions(AutoDnsToggle.IsChecked == true, AutoTunFallbackToggle.IsChecked == true, ReadGaming(), TunKillSwitchToggle.IsChecked == true, _splitTunnel, Loc.CurrentLanguage, _starPromptDismissed).Save();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTun.SaveOptions", ex);
            ShowSettingsToast(Loc.T("ذخیرهٔ تنظیمات خودکار انجام نشد.", "Failed to save connection options."), true);
            return;
        }
        await ConfigTextHandler.SaveConfig();

        if (_isConnected && _selectedServer is not null)
        {
            ShowSettingsToast(Loc.T("تنظیمات ذخیره شد — در حال اعمال روی اتصال فعال...", "Settings saved — reconnecting active session..."), isError: false);
            await ExecuteConnectToSelectedServerAsync();
        }
        else
        {
            ShowSettingsToast(Loc.T("تمام تنظیمات هسته، TUN و مسیریابی با موفقیت ذخیره شدند.", "All core, TUN, and routing settings saved."), isError: false);
        }
    }

    private void ShowSettingsToast(string text, bool isError)
    {
        SettingsSaveToast.Text = text;
        SettingsSaveToast.Foreground = isError ? BrushFromHex("#F43F5E") : BrushFromHex("#10B981");
    }

    private async Task LoadFromDatabaseAsync(string? preferSelectServerId = null)
    {
        try
        {
            var subs = await _subService.GetSubscriptionsAsync();
            var manualCount = await _subService.GetManualConfigCountAsync();

            _isSyncingQuotaCombo = true;
            _subscriptions.Clear();

            foreach (var s in subs)
            {
                var q = s.Quota;
                _subscriptions.Add(new SubscriptionItemVm
                {
                    Id = s.Id,
                    Name = s.Name,
                    Url = s.Url,
                    ServerCount = s.ServerCount,
                    UsedGb = q?.UsedGb ?? 0,
                    TotalGb = q?.TotalGb ?? 0,
                    RemainingGb = q?.RemainingGb ?? 0,
                    UsedPercent = q?.UsedPercent ?? 0,
                    Quota = q,
                    HasValidQuota = q is { TotalBytes: > 0 },
                    IsActive = false
                });
            }
            _isSyncingQuotaCombo = false;

            // Rebuild multi-subscription & manual group filter tabs
            _groupTabs.Clear();
            var totalServerCount = _subscriptions.Sum(s => s.ServerCount) + manualCount;
            _groupTabs.Add(new ServerGroupTabVm
            {
                Id = NexusTunSubscriptionService.AllGroupId,
                Name = Loc.T("همه", "All"),
                IsAll = true,
                ServerCount = totalServerCount
            });

            foreach (var s in _subscriptions)
            {
                _groupTabs.Add(new ServerGroupTabVm
                {
                    Id = s.Id,
                    Name = s.Name,
                    ServerCount = s.ServerCount
                });
            }

            if (manualCount > 0)
            {
                _groupTabs.Add(new ServerGroupTabVm
                {
                    Id = NexusTunSubscriptionService.ManualGroupId,
                    Name = NexusTunSubscriptionService.ManualGroupDisplayName,
                    IsManual = true,
                    ServerCount = manualCount
                });
            }

            if (_groupTabs.All(t => t.Id != _selectedGroupFilterId))
            {
                _selectedGroupFilterId = NexusTunSubscriptionService.AllGroupId;
            }
            foreach (var tab in _groupTabs)
            {
                tab.IsSelected = tab.Id == _selectedGroupFilterId;
            }

            // Show filter tabs whenever there are multiple sources (2+ subs or sub + manual configs)
            ServerGroupTabsScroller.Visibility = _groupTabs.Count > 2 ? Visibility.Visible : Visibility.Collapsed;

            await LoadAllServersAsync(preferSelectServerId);

            // Sync active quota subscription (auto-follows selected server's subscription)
            SyncQuotaToActiveContext();
            CheckQuotaAlerts();

            RefreshBoundUi();
        }
        catch (Exception ex)
        {
            _isSyncingQuotaCombo = false;
            if (UpdateCoordinator.CheckingHealth || UpdateCoordinator.CheckingRollback) throw;
            ShowSubStatus(Loc.T($"خطا در خواندن دیتابیس: {ex.Message}", $"Database error: {ex.Message}"), isError: true);
        }
    }

    private static (string, string, string, int, string, string) PingIdentity(ServerItemVm s) =>
        (s.SubId, s.DisplayName, s.Address, s.Port, s.ProtocolTag, s.TransportTag);

    private async Task LoadAllServersAsync(string? preferSelectServerId = null)
    {
        var nodes = await _subService.GetServersAsync(null);
        _activity.Reconcile(nodes.Select(ServerKey.From));
        var prevSelectedId = preferSelectServerId ?? _selectedServer?.Id ?? ConfigState.Instance.Current.IndexId;
        var prevSelectedName = _selectedServer?.DisplayName;
        var prevSubId = _selectedServer?.SubId;

        // Imports may regenerate profile IDs. Never carry latency between subscriptions.
        var previousPings = _allServers.GroupBy(PingIdentity)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().PingMs);
        _allServers.Clear();
        _filteredServers.Clear();

        foreach (var n in nodes)
        {
            var vm = new ServerItemVm
            {
                ActivityKey = ServerKey.From(n),
                Id = n.IndexId,
                SubId = n.SubId,
                GroupName = n.GroupName,
                IsManual = n.IsManual,
                DisplayName = n.DisplayName,
                CountryCode = n.CountryCode,
                CountryNameFa = n.CountryNameFa,
                IsIranTunnel = n.IsIranTunnel,
                ProtocolTag = n.Protocol,
                TransportTag = n.Transport,
                Address = n.Address,
                Port = n.Port,
                RouteKind = string.Equals(n.CountryCode, "IR", StringComparison.OrdinalIgnoreCase)
                    ? ServerRouteKind.Unknown
                    : ServerRouteClassifier.ClassifyImmediate(n.Address, remarkSuggestsTunnel: false)
            };
            vm.PingMs = previousPings.GetValueOrDefault(PingIdentity(vm));
            _allServers.Add(vm);
        }

        ApplyServerFilter();

        _selectedServer = _allServers.FirstOrDefault(s => s.Id == prevSelectedId)
            ?? (!string.IsNullOrWhiteSpace(prevSelectedName)
                ? _allServers.FirstOrDefault(s => s.SubId == prevSubId && string.Equals(s.DisplayName, prevSelectedName, StringComparison.OrdinalIgnoreCase))
                : null)
            ?? _filteredServers.FirstOrDefault()
            ?? _allServers.FirstOrDefault();

        if (_selectedServer is not null)
        {
            _selectedServer.IsSelected = true;
        }

        EmptyServersPanel.Visibility = _allServers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshBoundUi();

        // Resolve domain-based server routes asynchronously in the background without blocking UI
        var snapshot = _allServers.ToArray();
        _ = ResolveServerRoutesAsync(snapshot, _lifetime.Token);
    }

    private async Task ResolveServerRoutesAsync(ServerItemVm[] servers, CancellationToken ct)
    {
        var tasks = servers
            .Where(s => !string.Equals(s.CountryCode, "IR", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(s.Address) &&
                        !System.Net.IPAddress.TryParse(s.Address.Trim('[', ']'), out _))
            .Select(async vm =>
            {
                try
                {
                    var kind = await ServerRouteClassifier.ClassifyAsync(vm.Address, remarkSuggestsTunnel: false, ct);
                    if (ct.IsCancellationRequested || kind == vm.RouteKind) return;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        vm.RouteKind = kind;
                        if (ReferenceEquals(vm, _selectedServer))
                        {
                            RefreshBoundUi();
                        }
                    });
                }
                catch { }
            });
        await Task.WhenAll(tasks);
    }

    private void SyncQuotaToActiveContext(string? explicitSubId = null)
    {
        SubscriptionItemVm? targetSub = null;
        var isManualSelected = _selectedServer is { IsManual: true } && explicitSubId is null;

        if (!string.IsNullOrEmpty(explicitSubId))
        {
            targetSub = _subscriptions.FirstOrDefault(x => x.Id == explicitSubId);
        }
        else if (_selectedServer is { IsManual: false } && !string.IsNullOrEmpty(_selectedServer.SubId))
        {
            targetSub = _subscriptions.FirstOrDefault(x => x.Id == _selectedServer.SubId);
        }

        targetSub ??= _subscriptions.FirstOrDefault(x => x.Id == _activeSubId) ?? _subscriptions.FirstOrDefault();

        _activeSubId = targetSub?.Id;
        foreach (var s in _subscriptions)
        {
            s.IsActive = targetSub is not null && s.Id == targetSub.Id;
        }

        _isSyncingQuotaCombo = true;
        HomeQuotaSubCombo.SelectedItem = targetSub;
        DashQuotaSubCombo.SelectedItem = targetSub;
        _isSyncingQuotaCombo = false;

        var hasSubs = _subscriptions.Count > 0;
        var hasMultiSubs = _subscriptions.Count > 1;

        HomeQuotaSubCombo.Visibility = hasSubs && !isManualSelected ? Visibility.Visible : Visibility.Collapsed;
        HomeManualConfigLabel.Visibility = isManualSelected || !hasSubs ? Visibility.Visible : Visibility.Collapsed;
        HomeManualConfigLabel.Text = isManualSelected
            ? Loc.T("تک کانفیگ دستی", "Manual Config")
            : Loc.T("بدون اشتراک", "No Subscription");

        DashQuotaSubCombo.Visibility = hasMultiSubs ? Visibility.Visible : Visibility.Collapsed;
        DashAccountName.Visibility = hasMultiSubs ? Visibility.Collapsed : Visibility.Visible;

        if (isManualSelected)
        {
            UpdateQuotaDisplay(null, isManualConfig: true);
        }
        else
        {
            UpdateQuotaDisplay(targetSub, isManualConfig: false);
        }
    }

    private async Task RefreshIpIdentityAsync(bool useProxy, int? explicitPort, bool captureAsDirectBaseline = false)
    {
        HomeIpText.Text = Loc.T("در حال استعلام...", "Checking...");
        DashIpAddressText.Text = Loc.T("در حال استعلام...", "Checking...");

        var detected = await _telemetry.DetectIpIdentityAsync(useProxy, explicitPort);
        if (detected is not null)
        {
            _currentIpIdentity = detected;
            if (captureAsDirectBaseline && !_isConnected)
            {
                _directBaselineIp = detected.IpAddress;
            }
        }
        RefreshBoundUi();
    }

    private async void RefreshIpManual_Click(object sender, RoutedEventArgs e)
    {
        var useProxy = _isConnected && (!_connService.IsTunActive || _connService.SplitGaming);
        int? explicitPort = useProxy ? _connService.ActiveLocalPort : null;
        await RefreshIpIdentityAsync(useProxy, explicitPort, captureAsDirectBaseline: !_isConnected);
    }

    private void UpdateQuotaDisplay(SubscriptionItemVm? sub, bool isManualConfig = false)
    {
        HomeSubStatusBadge.ToolTip = DashSubStatusBadge.ToolTip = sub?.Warning.Active == true ? sub.WarningText : null;
        HomeSubStatusBadgeText.Foreground = BrushFromHex(sub?.Warning.Active == true ? "#FFCA62" : "#E2D2F6");
        if (sub is null)
        {
            EmojiTextHelper.SetRichText(DashAccountName, isManualConfig ? Loc.T("تک کانفیگ دستی", "Manual Config") : Loc.T("بدون اشتراک", "No Subscription"));
            HomeRemainingGbText.Text = isManualConfig ? Loc.T("دستی", "Manual") : "—";
            HomeRemainingDaysText.Text = isManualConfig ? Loc.T("نامحدود", "Unlimited") : "—";
            HomeSubStatusBadgeText.Text = Loc.T("دستی", "Manual");
            HomeSubStatusBadge.Visibility = isManualConfig ? Visibility.Visible : Visibility.Collapsed;
            DashSubStatusBadge.Visibility = HomeSubStatusBadge.Visibility;
            HomeQuotaTrack.Value = 0;
            DashDonut.Percentage = 0;
            DashDonutPct.Text = "—";
            DashUsedGb.Text = "—";
            DashRemGb.Text = "—";
            DashTotalGb.Text = "—";
            DashExpiryText.Text = isManualConfig
                ? Loc.T("حالت اتصال: کانفیگ دستی مستقل", "Mode: Standalone Manual Config")
                : Loc.T("اعتبار باقی‌مانده: نامشخص", "Expiry: Unknown");
            return;
        }

        HomeSubStatusBadge.Visibility = Visibility.Visible;
        DashSubStatusBadge.Visibility = Visibility.Visible;
        HomeSubStatusBadgeText.Text = sub.RemainingDays switch
        {
            0 => Loc.T("منقضی", "Expired"),
            null => Loc.T("نامشخص", "Unknown"),
            _ => Loc.T("فعال", "Active")
        };
        var badgeColor = sub.RemainingDays is > 0 ? "#2210B981" : "#38BE8738";
        if (sub.Warning.Active)
        {
            badgeColor = "#48DA7510";
            HomeSubStatusBadgeText.Text = sub.Warning switch
            {
                { Expiry: 3 } => Loc.T("منقضی", "Expired"),
                { Traffic: 2 } => Loc.T("اتمام حجم", "No data left"),
                { Expiry: > 0 } => Loc.T("نزدیک انقضا", "Expires soon"),
                _ => Loc.T("حجم کم", "Low data")
            };
        }
        HomeSubStatusBadge.Background = BrushFromHex(badgeColor);
        DashSubStatusBadge.Background = BrushFromHex(badgeColor);
        EmojiTextHelper.SetRichText(DashAccountName, sub.Name);
        if (sub.HasValidQuota)
        {
            HomeRemainingGbText.Text = $"{sub.RemainingGb:0.#} / {sub.TotalGb:0.#} GB";
            HomeQuotaTrack.Value = 100 - sub.UsedPercent;
            DashDonut.Percentage = sub.UsedPercent;
            DashDonutPct.Text = $"{Math.Round(sub.UsedPercent)}%";
            DashUsedGb.Text = $"{sub.UsedGb:0.0} GB";
            DashRemGb.Text = $"{sub.RemainingGb:0.0} GB";
            DashTotalGb.Text = $"{sub.TotalGb:0.0} GB";
        }
        else
        {
            HomeRemainingGbText.Text = Loc.T("نامحدود / نامشخص", "Unlimited / Unknown");
            HomeQuotaTrack.Value = 0;
            DashDonut.Percentage = 0;
            DashDonutPct.Text = "—";
            DashUsedGb.Text = "—";
            DashRemGb.Text = "—";
            DashTotalGb.Text = "—";
        }

        var daysStr = sub.RemainingDays switch
        {
            null => Loc.T("نامحدود / نامشخص", "Unlimited / Unknown"),
            0 => Loc.T("منقضی شده", "Expired"),
            var d => Loc.T($"{d} روز", d == 1 ? "1 day" : $"{d} days")
        };
        HomeRemainingDaysText.Text = daysStr;
        DashExpiryText.Text = Loc.T($"اعتبار باقی‌مانده: {daysStr}", $"Expiry: {daysStr}");
    }

    private void UpdatePowerButtonVisualState()
    {
        if (_isConnecting)
        {
            var amber = BrushFromHex("#F59E0B");
            ConnectButton.BorderBrush = amber;
            ConnectButton.Foreground = amber;
            PowerMidRing.Stroke = BrushFromHex("#66F59E0B");
            PowerOuterRing.Stroke = BrushFromHex("#44F59E0B");
            PowerOuterRing.Fill = BrushFromHex("#12F59E0B");
            HeroGlowStopInner.Color = (Color)ColorConverter.ConvertFromString("#F59E0B");
            PowerSweepStop1.Color = (Color)ColorConverter.ConvertFromString("#FFFBBF24");
            PowerSweepStop2.Color = (Color)ColorConverter.ConvertFromString("#00F59E0B");
        }
        else if (_isConnected)
        {
            // Violet power ring indicates an established connection.
            var emerald = BrushFromHex("#9E69F7");
            var brightEmerald = BrushFromHex("#E7D3FF");
            ConnectButton.BorderBrush = emerald;
            ConnectButton.Foreground = brightEmerald;
            PowerMidRing.Stroke = BrushFromHex("#77AC7CFF");
            PowerOuterRing.Stroke = BrushFromHex("#4D9E69F7");
            PowerOuterRing.Fill = BrushFromHex("#16AC7CFF");
            HeroGlowStopInner.Color = (Color)ColorConverter.ConvertFromString("#9E69F7");
            PowerSweepStop1.Color = (Color)ColorConverter.ConvertFromString("#FFE7D3FF");
            PowerSweepStop2.Color = (Color)ColorConverter.ConvertFromString("#009E69F7");

        }
        else
        {
            // Signature Gold + Royal Violet when ready/disconnected
            var gold = BrushFromHex("#FFC42E");
            ConnectButton.BorderBrush = gold;
            ConnectButton.Foreground = gold;
            PowerMidRing.Stroke = BrushFromHex("#4DFFC42E");
            PowerOuterRing.Stroke = BrushFromHex("#388B5CF6");
            PowerOuterRing.Fill = BrushFromHex("#0D8B5CF6");
            HeroGlowStopInner.Color = (Color)ColorConverter.ConvertFromString("#FFC42E");
            PowerSweepStop1.Color = (Color)ColorConverter.ConvertFromString("#FFFFE27A");
            PowerSweepStop2.Color = (Color)ColorConverter.ConvertFromString("#00FFC42E");

        }
        PlexusBg.SetConnectionState(_isConnected, _isConnecting);
    }

    private void RefreshBoundUi()
    {
        TunKillSwitchPanel.Visibility = _isTunMode && !_gamingMode ? Visibility.Visible : Visibility.Collapsed;
        TunKillSwitchToggle.IsEnabled = !_isConnecting;
        GamingLimitPanel.Visibility = _isTunMode && _gamingMode ? Visibility.Visible : Visibility.Collapsed;
        HomeGameLimitToggle.IsEnabled = !_isConnecting;
        RefreshSplitTunnelUi();
        UpdatePowerButtonVisualState();

        if (_selectedServer is not null)
        {
            HomeServerFlag.CountryCode = _selectedServer.CountryCode;
            EmojiTextHelper.SetRichText(HomeServerName, _selectedServer.DisplayName);
            HomeTunnelBadge.Visibility = _selectedServer.RouteTagVisibility;
            HomeTunnelBadgeText.Text = _selectedServer.RouteTagText;
            HomeTunnelBadgeText.Foreground = _selectedServer.RouteTagBrush;
            HomeServerProtocolText.Text = string.IsNullOrWhiteSpace(_selectedServer.ProtocolTag) ? "—" : _selectedServer.ProtocolTag;
        }
        else
        {
            HomeServerFlag.CountryCode = "UN";
            EmojiTextHelper.SetRichText(HomeServerName, Loc.T("سروری انتخاب نشده", "No server selected"));
            HomeTunnelBadge.Visibility = Visibility.Collapsed;
            HomeServerProtocolText.Text = "—";
        }

        var rawIp = _currentIpIdentity?.IpAddress ?? Loc.T("در حال بررسی...", "Checking...");
        var shownIp = _isIpMasked && _currentIpIdentity is not null ? MaskIp(rawIp) : rawIp;
        var flagCode = _currentIpIdentity?.CountryCode ?? "UN";
        var countryOnly = _currentIpIdentity?.CountryNameFa ?? Loc.T("نامشخص", "Unknown");

        HomeIpFlag.CountryCode = flagCode;
        HomeIpText.Text = shownIp;
        HomeIpDot.Fill = _isConnected ? BrushFromHex("#10B981") : BrushFromHex("#FFC42E");

        DashIpFlag.CountryCode = flagCode;
        DashCountryOnlyText.Text = countryOnly;
        DashIpAddressText.Text = shownIp;
        DashProtectionText.Text = _connService.IsSplitTunnelActive
            ? (_connService.IsSplitIncludeActive
                ? Loc.T("تونل اختصاصی (فقط انتخابی‌ها)", "Split Tunnel (Selected Only)")
                : Loc.T("تونل اختصاصی (به‌جز انتخابی‌ها)", "Split Tunnel (Exclude)"))
            : _isConnected ? Loc.T("محافظت‌شده (آی‌پی مخفی)", "Protected (IP Hidden)") : Loc.T("محافظت‌نشده", "Unprotected");
        DashProtectionText.Foreground = _isConnected ? BrushFromHex("#10B981") : BrushFromHex("#FFC42E");
        DashProtectionBadge.Background = _isConnected ? BrushFromHex("#2210B981") : BrushFromHex("#22FFC42E");

        var activePing = _isConnected ? _connectedPingMs : (_selectedServer?.PingMs ?? 0);
        RefreshGameStatus();
        var modeLabel = _gamingMode ? "Gaming" : _isConnected ? (_connService.IsTunActive ? "TUN" : "Proxy") : (_isTunMode ? "TUN" : "Proxy");
        DashModeChipText.Text = Loc.T($"حالت {modeLabel}", $"{modeLabel} Mode");

        if (activePing > 0)
        {
            DashPingChipText.Text = Loc.T($"پینگ: {activePing} ms", $"Ping: {activePing} ms");

            if (activePing <= 130)
            {
                HomePerfText.Text = _isConnected
                    ? Loc.T("عملکرد عالی! اتصال پایدار", "Great performance! Stable connection")
                    : Loc.T("سرور آماده و پرسرعت", "Server ready & fast");
                HomePerfDot.Fill = BrushFromHex("#10B981");
            }
            else if (activePing <= 230)
            {
                HomePerfText.Text = _isConnected
                    ? Loc.T("اتصال پایدار و مناسب", "Stable connection")
                    : Loc.T("سرور آماده اتصال", "Server ready");
                HomePerfDot.Fill = BrushFromHex("#FFC42E");
            }
            else
            {
                HomePerfText.Text = Loc.T("پینگ بالا — پیشنهاد تغییر سرور", "High ping — try another server");
                HomePerfDot.Fill = BrushFromHex("#F43F5E");
            }
        }
        else
        {
            HomePerfText.Text = _isConnected
                ? Loc.T("در انتظار پاسخ پینگ", "Waiting for ping")
                : Loc.T("آماده اتصال پایدار", "Ready for stable connection");
            HomePerfDot.Fill = BrushFromHex("#FFC42E");
            DashPingChipText.Text = Loc.T("پینگ: —", "Ping: —");
        }

        var activeModeTag = _gamingMode ? "Gaming" : _isConnected ? (_connService.IsTunActive ? "TUN" : "Proxy") : (_isTunMode ? "TUN" : "Proxy");
        HeaderStatusText.Text = _isConnecting
            ? Loc.T("در حال اتصال...", "Connecting...")
            : _isConnected ? Loc.T($"متصل • {activeModeTag}", $"Connected • {activeModeTag}") : Loc.T($"آماده اتصال • {activeModeTag}", $"Ready • {activeModeTag}");
        HeaderStatusDot.Fill = _isConnecting ? BrushFromHex("#FFC42E") : _isConnected ? BrushFromHex("#10B981") : BrushFromHex("#8E88A8");

        if (!_isConnecting)
        {
            HeroStatusLabel.Text = _isConnected
                ? (_gamingMode
                    ? (_connService.IsSplitTunnelActive
                        ? Loc.T("متصل • بازی (تونل اختصاصی)", "Connected • Gaming (Split Tunnel)")
                        : Loc.T("متصل • حالت بازی", "Connected • Gaming Mode"))
                    : _connService.IsTunActive
                        ? (_connService.IsSplitTunnelActive
                            ? (_connService.IsSplitIncludeActive
                                ? Loc.T("متصل • تونل برنامه‌های انتخابی", "Connected • Split Tunnel (Selected)")
                                : Loc.T("متصل • تونل (به‌جز انتخابی‌ها)", "Connected • Split Tunnel (Exclude)"))
                            : Loc.T("متصل و ایمن — \u200ETUN\u200E", "Connected & Secure (TUN)"))
                        : Loc.T($"متصل (حالت Proxy:{_connService.ActiveLocalPort})", $"Connected (Proxy:{_connService.ActiveLocalPort})"))
                : Loc.T("آماده اتصال", "Ready to Connect");
            HeroStatusDot.Fill = _isConnected ? BrushFromHex("#10B981") : BrushFromHex("#8E88A8");
            ConnectButton.Content = _isConnected ? Loc.T("قطع اتصال", "Disconnect") : Loc.T("اتصال", "Connect");
        }

        if (_connService.TunTrafficBlocked && !_isConnecting)
        {
            HeaderStatusText.Text = Loc.T("اینترنت مسدود است", "Internet Blocked");
            HeroStatusLabel.Text = Loc.T("تونل قطع است • اینترنت مسدود است", "Tunnel down • Internet blocked");
        }

        TrayIcon.ToolTipText = _isConnected && _selectedServer is not null
            ? Loc.T($"NexusTun — متصل ({_selectedServer.DisplayName})", $"NexusTun — Connected ({_selectedServer.DisplayName})")
            : Loc.T("NexusTun — آماده اتصال", "NexusTun — Ready");
        TrayToggleMenu.Header = _isConnected ? Loc.T("قطع اتصال", "Disconnect") : Loc.T("اتصال سریع", "Quick Connect");
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        if (_isConnecting || !_isConnected || _selectedServer is null)
        {
            return;
        }

        if (_connService.TunTrafficBlocked)
        {
            StopLivePing();
            RefreshBoundUi();
            return;
        }

        if (_gamingMode && _connService.GamingCoreStopped)
        {
            ConnectButton_Click(ConnectButton, new RoutedEventArgs());
            return;
        }

        var elapsed = DateTime.Now - _connectedAt;
        HeroTimerText.Text = elapsed.ToString(@"hh\:mm\:ss");

        var sample = _telemetry.SampleTraffic(_connService.IsTunActive);

        // Sample HTTP latency independently of the one-second traffic bars.
        _livePingTickCounter++;
        if (_livePingTickCounter >= 3 && _livePing?.Busy != true)
        {
            _livePingTickCounter = 0;
            _ = RefreshLivePingAsync();
        }

        if (sample.DownloadMbps > _peakMbps && sample.DownloadMbps <= 2000)
        {
            _peakMbps = sample.DownloadMbps;
            PeakSpeedText.Text = $"{_peakMbps:0.0} Mbps";
            PeakSpeedBar.Width = Math.Clamp((_peakMbps / 100.0) * 320.0, 14, 320);
        }

        _dlHistory.RemoveAt(0);
        _dlHistory.Add(sample.DownloadMbps);
        _ulHistory.RemoveAt(0);
        _ulHistory.Add(sample.UploadMbps);
        var sampleTime = _trafficClock.Elapsed;
        var historyCutoff = sampleTime - LongTrafficRange;
        while (_trafficHistory.Count > 0 && _trafficHistory[0].Time < historyCutoff)
            _trafficHistory.RemoveAt(0);
        _trafficHistory.Add(new(sampleTime, sample.DownloadMbps, sample.UploadMbps));
        PushChartsToUi();

        var dlFormatted = GlowingWaveChart.FormatSpeed(sample.DownloadMbps);
        var ulFormatted = GlowingWaveChart.FormatSpeed(sample.UploadMbps);
        HomeDlText.Text = dlFormatted;
        HomeUlText.Text = ulFormatted;
        DashDlText.Text = dlFormatted;
        DashUlText.Text = ulFormatted;
        DashSessionUsage.Text = Loc.T($"مصرف این نشست: {sample.TotalSessionMb:0.0} MB", $"Session usage: {sample.TotalSessionMb:0.0} MB");
    }

    private void StopLivePing()
    {
        var old = _livePing;
        _livePing = null;
        old?.Dispose();
        _connectedPingMs = -1;
        HomePingText.Text = "—";
    }

    private async Task RefreshLivePingAsync()
    {
        if (_exitRequested || !_isConnected || _isConnecting || !_connService.IsConnected ||
            _connService.TunTrafficBlocked || _livePing?.Busy == true) return;

        var session = _livePing ??= new LivePingSession(_connService.ActiveLocalPort);
        var measured = await session.MeasureAsync();
        if (session != _livePing || _isConnecting || !_isConnected || _exitRequested) return;
        if (!_connService.IsConnected || _connService.TunTrafficBlocked || _connService.GamingCoreStopped)
            measured = -1;

        _connectedPingMs = measured;
        HomePingText.Text = measured > 0 ? $"{measured} ms" : "—";
        _pingHistory.RemoveAt(0);
        _pingHistory.Add(measured);
        HomePingSpark.SetSingleSeries(_pingHistory);
        if (_gamingMode) _quality.Add(measured);
        RefreshBoundUi();
    }
    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isConnecting)
        {
            if (_connectCts != null)
            {
                HeroStatusLabel.Text = Loc.T("در حال لغو اتصال...", "Canceling...");
                _connectCts.Cancel();
            }
            return;
        }

        if (_isConnected)
        {
            _isConnecting = true;
            ConnectButton.Content = Loc.T("در حال قطع...", "Disconnecting...");
            UpdatePowerButtonVisualState();
            await DisconnectWithFeedbackAsync();
            _isConnected = false;
            _isConnecting = false;
            _connectedPingMs = -1;
            _peakMbps = 0;
            PeakSpeedText.Text = "0.0 Mbps";
            PeakSpeedBar.Width = 12;
            HeroTimerText.Text = "00:00:00";
            var zeroSpeed = GlowingWaveChart.FormatSpeed(0);
            HomeDlText.Text = HomeUlText.Text = DashDlText.Text = DashUlText.Text = zeroSpeed;
            ResetChartBars();
            TunFallbackBanner.Visibility = Visibility.Collapsed;
            RefreshBoundUi();
            _ = RefreshIpIdentityAsync(useProxy: false, explicitPort: null, captureAsDirectBaseline: true);
            return;
        }

        await ExecuteConnectToSelectedServerAsync();
    }

    private async Task DisconnectWithFeedbackAsync()
    {
        StopLivePing();
        if (!await _connService.DisconnectAsync())
            NexusTunDialogWindow.ShowInfo(this, Loc.T("بازیابی شبکه", "Network Recovery"), NexusTunConnectionService.RecoveryWarning);
    }

    private async Task RestoreUpdateConnectionAsync(UpdateReconnect? request)
    {
        if (request == null || _exitRequested || _isConnecting || _isConnected) return;
        var server = _allServers.FirstOrDefault(x => x.Id == request.ProfileId);
        if (server == null || request.Tun && !_envCheck.IsAdministrator)
        {
            ShowHomeNotice(Loc.T("اتصال قبلی در دسترس نیست. لطفاً دستی متصل شوید.", "Previous connection unavailable. Please reconnect manually."));
            return;
        }
        foreach (var item in _allServers) item.IsSelected = ReferenceEquals(item, server);
        _selectedServer = server;
        SyncQuotaToActiveContext();
        await SelectModeAsync(request.Tun, request.Gaming);
        await ExecuteConnectToSelectedServerAsync(request);
    }

    private async Task ExecuteConnectToSelectedServerAsync(UpdateReconnect? restore = null)
    {
        if (_isConnecting || _forceExit || _exitRequested) return;
        if (_selectedServer is null)
        {
            SubscriptionsTab.IsChecked = true;
            NavSettings.IsChecked = true;
            ShowSubStatus(Loc.T(
                "ابتدا یک لینک اشتراک اضافه کنید تا لیست سرورها بارگذاری شود.",
                "Add a subscription link first to load your servers."), isError: false);
            return;
        }

        if (_isTunMode && !_envCheck.IsAdministrator)
        {
            if (await PromptRestartAsAdministratorAsync())
            {
                return;
            }
        }

        // Cancel any ongoing ping test so SpeedtestService never collides with CoreManager
        try { _pingCts?.Cancel(); } catch { }
        _connectCts = new CancellationTokenSource();
        var ct = _connectCts.Token;

        _isConnecting = true;
        TunFallbackBanner.Visibility = Visibility.Collapsed;
        ConnectButton.Content = Loc.T("لغو اتصال", "Cancel");
        HeroStatusDot.Fill = BrushFromHex("#FFC42E");
        HeroStatusLabel.Text = Loc.T("در حال اتصال…", "Connecting…");
        RefreshBoundUi();

        ConnectionAttemptResult result;
        try
        {
            if (!_pingTask.IsCompleted)
            {
                try { await _pingTask.WaitAsync(ct); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (Exception ex) when (ex is not OperationCanceledException) { Logging.SaveLog("NexusTun.StopPing", ex); }
            }
            ct.ThrowIfCancellationRequested();
            _quality = new();
            result = await _connService.ConnectAsync(
                serverIndexId: _selectedServer.Id,
                wantTunMode: _isTunMode,
                enableAutoTunFallback: restore == null && AutoTunFallbackToggle.IsChecked == true,
                enableAutoDns: AutoDnsToggle.IsChecked == true,
                preConnectDirectIp: _directBaselineIp,
                onProgress: msg => Dispatcher.BeginInvoke(() =>
                {
                    if (_connectCts?.Token == ct && !ct.IsCancellationRequested) HeroStatusLabel.Text = msg;
                }),
                ct: ct, gaming: _gamingMode ? ReadGaming() with { Calibrate = _recalibrate } : null,
                useTunKillSwitch: TunKillSwitchToggle.IsChecked == true,
                splitTunnel: _splitTunnel, restore: restore);
        }
        catch (OperationCanceledException)
        {
            result = new(false, false, false, -1, 0, Loc.T("اتصال لغو شد.", "Connection canceled."));
        }
        catch (Exception ex)
        {
            result = new(false, false, false, -1, 0, Loc.T($"خطای غیرمنتظره: {ex.Message}", $"Unexpected error: {ex.Message}"));
        }
        finally
        {
            _connectCts.Dispose();
            _connectCts = null;
        }

        _isConnecting = false;
        if (_exitRequested) return;
        _isConnected = result.Success;
        if (_gamingMode && result.Success) _recalibrate = false;

        if (!string.IsNullOrWhiteSpace(result.WarningBanner))
        {
            TunFallbackBannerText.Text = result.WarningBanner;
            TunFallbackBanner.Visibility = Visibility.Visible;
        }

        if (result.Success)
        {
            _connectedAt = DateTime.Now;
            _peakMbps = 0;
            _livePingTickCounter = 0;
            PeakSpeedText.Text = "0.0 Mbps";
            PeakSpeedBar.Width = 12;
            _telemetry.ResetSession();
            ResetChartBars();
            RefreshBoundUi();

            var useProxyForIpCheck = !result.IsTunActive || _connService.SplitGaming;
            int? explicitPort = useProxyForIpCheck ? result.ActiveLocalPort : null;
            _ = RefreshIpIdentityAsync(useProxy: useProxyForIpCheck, explicitPort: explicitPort);
            _ = RefreshLivePingAsync();
            _hasConnectedOnce = true;
            UpdateGitHubStarPromptUi();
            if (_githubStarsCount is null) _ = RefreshGitHubStarsAsync();
        }
        else
        {
            ConnectButton.Content = Loc.T("اتصال", "Connect");
            RefreshBoundUi();
            HeroStatusLabel.Text = Loc.T("اتصال برقرار نشد", "Connection Failed");
            TunFallbackBannerText.Text = string.IsNullOrWhiteSpace(result.WarningBanner)
                ? result.StatusMessage : $"{result.StatusMessage}\n{result.WarningBanner}";
            TunFallbackBanner.Visibility = Visibility.Visible;
            HeroStatusDot.Fill = BrushFromHex("#F43F5E");
        }
    }

    private async void ServerItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isConnecting) return;

        if (sender is FrameworkElement fe && fe.DataContext is ServerItemVm clicked)
        {
            var changed = !ReferenceEquals(_selectedServer, clicked);
            foreach (var s in _allServers)
            {
                s.IsSelected = ReferenceEquals(s, clicked);
            }

            _selectedServer = clicked;
            SyncQuotaToActiveContext();
            RefreshBoundUi();

            if (changed && _isConnected)
            {
                await ExecuteConnectToSelectedServerAsync();
            }
        }
    }

    private void ServerGroupTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ServerGroupTabVm tab)
        {
            _selectedGroupFilterId = tab.Id;
            foreach (var t in _groupTabs) t.IsSelected = t.Id == tab.Id;
            ApplyServerFilter();

            if (!tab.IsAll && !tab.IsManual)
            {
                SyncQuotaToActiveContext(explicitSubId: tab.Id);
            }
        }
    }

    private void ServerGroupTab_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ServerGroupTabVm tab && !tab.CanManage)
        {
            e.Handled = true;
        }
    }

    private async void SubTabCtxRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerGroupTabVm tab && tab.CanManage)
        {
            await RefreshSubscriptionByIdAsync(tab.Id);
        }
    }

    private async void SubTabCtxEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerGroupTabVm tab && tab.CanManage)
        {
            await EditSubscriptionByIdAsync(tab.Id);
        }
    }

    private async void SubTabCtxCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerGroupTabVm tab && tab.CanManage)
        {
            var sub = await _subService.GetSubscriptionAsync(tab.Id);
            if (!string.IsNullOrWhiteSpace(sub?.Url))
            {
                Clipboard.SetText(sub.Url);
            }
        }
    }

    private async void SubTabCtxDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerGroupTabVm tab && tab.CanManage)
        {
            await DeleteSubscriptionByIdAsync(tab.Id, tab.Name);
        }
    }

    private void QuotaSubCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingQuotaCombo) return;
        if (sender is ComboBox combo && combo.SelectedItem is SubscriptionItemVm selectedSub)
        {
            SyncQuotaToActiveContext(explicitSubId: selectedSub.Id);
        }
    }

    private void ServerSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyServerFilter();

    private void ApplyServerFilter()
    {
        var q = ServerSearchBox.Text.Trim();
        _filteredServers.Clear();
        foreach (var s in _allServers.OrderByDescending(s => _activity.Pinned(s.ActivityKey)))
        {
            s.Pinned = _activity.Pinned(s.ActivityKey);
            var matchesGroup = _selectedGroupFilterId == NexusTunSubscriptionService.AllGroupId
                || (_selectedGroupFilterId == NexusTunSubscriptionService.ManualGroupId && s.IsManual)
                || (!s.IsManual && s.SubId == _selectedGroupFilterId);

            if (!matchesGroup) continue;

            if (string.IsNullOrEmpty(q) ||
                s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.CountryNameFa.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.CountryCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.GroupName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _filteredServers.Add(s);
            }
        }

        _serversCollectionView.Refresh();
    }

    private async void PingAll_Click(object sender, RoutedEventArgs e) => await RunPingAsync(_filteredServers.ToArray());

    private async Task RunPingAsync(ServerItemVm[] targets)
    {
        if (_exitRequested || targets.Length == 0 || !PingAllBtn.IsEnabled || _isConnecting) return;

        try { _pingCts?.Cancel(); _pingCts?.Dispose(); } catch { }
        _pingCts = new CancellationTokenSource();
        var ct = _pingCts.Token;

        PingAllBtn.IsEnabled = false;
        PingAllBtnText.Text = Loc.T("در حال تست…", "Testing…");
        foreach (var s in targets)
        {
            s.PingMs = 0;
            s.IsTestingPing = true;
        }

        try
        {
            var ids = targets.Select(s => s.Id).ToArray();
            _pingTask = NexusTunPingService.RunRealTunnelPingAllAsync(ids, (id, ms) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (ct.IsCancellationRequested || _exitRequested) return;
                    var vm = _allServers.FirstOrDefault(x => x.Id == id);
                    if (vm is not null)
                    {
                        vm.IsTestingPing = false;
                        vm.PingMs = ms;
                        if (ReferenceEquals(vm, _selectedServer))
                        {
                            RefreshBoundUi();
                        }
                    }
                });
            }, ct);
            await _pingTask;
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Logging.SaveLog("NexusTun.Ping", ex); }
        finally
        {
            foreach (var s in _allServers) s.IsTestingPing = false;
            PingAllBtnText.Text = Loc.T("تست پینگ", "Ping Test");
            PingAllBtn.IsEnabled = true;
            RefreshBoundUi();
        }
    }

    private async void ServerCtxConnect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerItemVm vm)
        {
            foreach (var s in _allServers) s.IsSelected = ReferenceEquals(s, vm);
            _selectedServer = vm;
            SyncQuotaToActiveContext();
            RefreshBoundUi();
            await ExecuteConnectToSelectedServerAsync();
        }
    }

    private async void ServerCtxEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerItemVm vm)
        {
            var raw = await _subService.GetRawProfileAsync(vm.Id);
            if (raw is null) return;

            var editor = new ServerEditorWindow(raw) { Owner = this };
            if (editor.ShowDialog() == true)
            {
                await _subService.SaveProfileAsync(editor.Profile);
                await LoadFromDatabaseAsync(preferSelectServerId: vm.Id);
                if (_isConnected && _selectedServer?.Id == vm.Id)
                {
                    await ExecuteConnectToSelectedServerAsync();
                }
            }
        }
    }

    private async void ServerCtxCopyUri_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerItemVm vm)
        {
            var raw = await _subService.GetRawProfileAsync(vm.Id);
            if (raw is null) return;
            var uri = NexusTunSubscriptionService.GetShareUri(raw);
            if (!string.IsNullOrWhiteSpace(uri))
            {
                Clipboard.SetText(uri);
            }
        }
    }

    private async void ServerCtxDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.CommandParameter is ServerItemVm vm)
        {
            var confirm = NexusTunDialogWindow.ShowConfirm(
                this,
                Loc.T("حذف سرور", "Delete Server"),
                Loc.T($"آیا از حذف سرور «{vm.DisplayName}» مطمئن هستید؟", $"Are you sure you want to delete \"{vm.DisplayName}\"?"),
                isDanger: true,
                confirmText: Loc.T("بله، حذف شود", "Yes, Delete"));

            if (!confirm) return;

            if (_isConnected && _selectedServer?.Id == vm.Id)
            {
                await DisconnectWithFeedbackAsync();
                _isConnected = false;
                ResetChartBars();
            }

            await _subService.DeleteServerAsync(vm.Id);
            await LoadFromDatabaseAsync();
        }
    }

    private async void RefreshServers_Click(object sender, RoutedEventArgs e)
    {
        if (_subscriptions.Count == 0) return;
        int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;

        if (_selectedGroupFilterId != NexusTunSubscriptionService.AllGroupId &&
            _selectedGroupFilterId != NexusTunSubscriptionService.ManualGroupId)
        {
            ShowSubStatus(Loc.T("در حال بروزرسانی اشتراک انتخاب‌شده...", "Refreshing selected subscription..."), isError: false);
            var res = await _subService.RefreshSubscriptionAsync(_selectedGroupFilterId, fallbackProxyPort: proxyPort);
            ShowSubStatus(res.Message, isError: !res.Success);
            if (!res.Success)
            {
                TunFallbackBannerText.Text = res.Message;
                TunFallbackBanner.Visibility = Visibility.Visible;
            }
            else
            {
                DashAutoUpdateStatus.Text = Loc.T($"بروزرسانی: {DateTime.Now:HH:mm}", $"Updated: {DateTime.Now:HH:mm}");
            }
        }
        else
        {
            ShowSubStatus(Loc.T("در حال بروزرسانی تمام اشتراک‌ها...", "Refreshing all subscriptions..."), isError: false);
            var updated = await _subService.RefreshAllEnabledSubscriptionsAsync(fallbackProxyPort: proxyPort);
            if (updated > 0)
            {
                ShowSubStatus(Loc.T($"{updated} اشتراک با موفقیت بروزرسانی شد.", $"{updated} subscription(s) refreshed."), isError: false);
                DashAutoUpdateStatus.Text = Loc.T($"بروزرسانی: {DateTime.Now:HH:mm}", $"Updated: {DateTime.Now:HH:mm}");
            }
            else
            {
                ShowSubStatus(Loc.T("بروزرسانی اشتراک‌ها ناموفق بود.", "Failed to refresh subscriptions."), isError: true);
            }
        }

        await LoadFromDatabaseAsync();
    }

    private async void OpenAddSingleConfig_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddSingleConfigWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;

        if (dialog.IsSubscriptionUrl)
        {
            ShowSubStatus(Loc.T("در حال دریافت و پردازش لینک اشتراک...", "Fetching subscription..."), isError: false);
            try
            {
                int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;
                var (sub, refresh) = await _subService.AddAndFetchSubscriptionAsync(
                    dialog.CustomServerName ?? string.Empty,
                    dialog.ConfigUriText,
                    fallbackProxyPort: proxyPort);

                _activeSubId = sub.Id;
                _selectedGroupFilterId = NexusTunSubscriptionService.AllGroupId;
                var filteredNote = refresh.FilteredDummyCount > 0
                    ? Loc.T($" ({refresh.FilteredDummyCount} نود نمایشی فیلتر شد)", $" ({refresh.FilteredDummyCount} info nodes filtered)")
                    : "";
                ShowSubStatus(refresh.Message + filteredNote, isError: !refresh.Success);
                await LoadFromDatabaseAsync();
                SyncQuotaToActiveContext(explicitSubId: sub.Id);

                if (!refresh.Success)
                {
                    NexusTunDialogWindow.ShowInfo(this, Loc.T("وضعیت افزودن اشتراک", "Subscription Status"), refresh.Message);
                }
            }
            catch (Exception ex)
            {
                ShowSubStatus(ex.Message, isError: true);
                NexusTunDialogWindow.ShowInfo(this, Loc.T("خطا در افزودن اشتراک", "Add Subscription Error"), ex.Message);
            }
            return;
        }

        var res = await _subService.AddSingleConfigAsync(dialog.ConfigUriText, dialog.CustomServerName);
        if (res.Success)
        {
            await LoadFromDatabaseAsync(preferSelectServerId: res.FirstAddedIndexId);
            ShowSingleConfigStatus(res.Message, isError: false);
        }
        else
        {
            NexusTunDialogWindow.ShowInfo(this, Loc.T("خطا در افزودن تک کانفیگ", "Add Config Error"), res.Message);
        }
    }

    private void PasteSingleConfigSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                SingleConfigUriBox.Text = Clipboard.GetText().Trim();
            }
        }
        catch { }
    }

    private async void AddSingleConfigSettings_Click(object sender, RoutedEventArgs e)
    {
        var raw = SingleConfigUriBox.Text.Trim();
        var customName = SingleConfigNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowSingleConfigStatus(Loc.T(
                "لطفاً لینک کانفیگ (vless://، vmess://، trojan:// و...) را وارد کنید.",
                "Please enter a config link (vless://, vmess://, trojan://, etc.)."), isError: true);
            return;
        }

        AddSingleConfigBtn.IsEnabled = false;
        try
        {
            var res = await _subService.AddSingleConfigAsync(raw, customName);
            ShowSingleConfigStatus(res.Message, isError: !res.Success);
            if (res.Success)
            {
                SingleConfigNameBox.Clear();
                SingleConfigUriBox.Clear();
                await LoadFromDatabaseAsync(preferSelectServerId: res.FirstAddedIndexId);
            }
        }
        finally
        {
            AddSingleConfigBtn.IsEnabled = true;
        }
    }

    private void ShowSingleConfigStatus(string message, bool isError)
    {
        SingleConfigStatusText.Text = message;
        SingleConfigStatusText.Foreground = isError ? BrushFromHex("#F43F5E") : BrushFromHex("#10B981");
        SingleConfigStatusText.Visibility = Visibility.Visible;
    }

    private void OpenTelegramChannel_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://t.me/NexusTun") { UseShellExecute = true });
        }
        catch { }
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(NexusTunUpdateService.RepoUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private async void OpenUpdateRelease_Click(object sender, RoutedEventArgs e)
    {
        var current = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.5.0";
        var updateInfo = _latestUpdateResult ?? new UpdateCheckResult(
            HasUpdate: true,
            CurrentVersion: current,
            LatestVersion: _latestVersionText,
            ReleaseUrl: _latestReleaseUrl);

        var samePortableStorage = string.Equals(
            System.IO.Path.TrimEndingDirectorySeparator(Utils.StartupPath()),
            System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            StringComparison.OrdinalIgnoreCase);
        var canInstall = UpdateCoordinator.IsPortable && samePortableStorage && NexusTunSelfUpdater.CanWriteInstallDirectory();
        var dlg = new UpdateWindow(updateInfo, _connService.UpdateProxyPort, canInstall) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.StagedPackage is { } staged)
        {
            await ApplyStagedUpdateAndRestartAsync(staged, _connService.CaptureUpdateConnection(dlg.ReconnectRequested));
        }
    }

    private async Task ApplyStagedUpdateAndRestartAsync(StagedUpdatePackage staged, UpdateReconnect? reconnect)
    {
        if (_exitRequested) { NexusTunSelfUpdater.Discard(staged); return; }
        _exitRequested = true;
        StopLivePing();
        _uiTimer.Stop();
        _subAutoUpdateTimer.Stop();
        IsEnabled = false;
        HeroStatusLabel.Text = Loc.T("در حال نصب آپدیت و راه‌اندازی مجدد…", "Installing update and restarting…");
        var safelyDisconnected = false;

        try
        {
            if (_isConnecting) _connectCts?.Cancel();
            if (!_pingTask.IsCompleted) _pingCts?.Cancel();
            var background = Task.WhenAll(_pingTask, _autoUpdateTask);
            try { await background.WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (OperationCanceledException) when (background.IsCanceled) { }

            async Task<bool> DisconnectAtInstallAsync()
            {
                try
                {
                    return safelyDisconnected = await _connService.DisconnectForUpdateAsync() &&
                        !_connService.IsConnected && !_connService.IsTunActive;
                }
                finally { _isConnected = _connService.IsConnected; }
            }
            await UpdateCoordinator.PrepareAsync(staged,
                () => Dispatcher.InvokeAsync(DisconnectAtInstallAsync).Task.Unwrap(), reconnect);
        }
        catch (Exception ex)
        {
            NexusTunSelfUpdater.Discard(staged);
            Logging.SaveLog("NexusTun.ApplyUpdate", ex);
            _exitRequested = false;
            IsEnabled = true;
            if (safelyDisconnected) await RestoreUpdateConnectionAsync(reconnect);
            _uiTimer.Start();
            _subAutoUpdateTimer.Start();
            RefreshBoundUi();
            NexusTunDialogWindow.ShowInfo(
                this,
                Loc.T("خطا در اجرای آپدیت", "Update Launch Failed"),
                Loc.T(
                    $"اجرای خودکار آپدیت با خطا مواجه شد: {ex.Message}\nمی‌توانید نسخه جدید را مستقیم از گیت‌هاب دانلود کنید.",
                    $"Could not launch the automatic updater: {ex.Message}\nYou can download the latest release directly from GitHub."));
            return;
        }

        // After GO the workspace belongs to the helper. Shutdown errors must never
        // re-enable the old UI or delete the helper's input.
        _forceExit = true;
        try { _lifetime.Cancel(); _pingCts?.Dispose(); TrayIcon.Dispose(); }
        catch (Exception ex) { Logging.SaveLog("NexusTun.UpdateShutdown", ex); }
        finally { Application.Current.Shutdown(); }
    }

    private void UpdateGitHubStarPromptUi()
    {
        if (GitHubStarCard is null || GitHubStarPill is null) return;
        var showCard = _hasConnectedOnce && !_starPromptDismissed;
        GitHubStarCard.Visibility = showCard ? Visibility.Visible : Visibility.Collapsed;
        GitHubStarPill.Visibility = showCard ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PersistStarPromptDismissed()
    {
        _starPromptDismissed = true;
        UpdateGitHubStarPromptUi();
        try
        {
            var current = ConnectionOptions.Load();
            (current with { StarPromptDismissed = true }).Save();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTun.SaveStarPrompt", ex);
        }
    }

    private void StarCardSupport_Click(object sender, RoutedEventArgs e)
    {
        PersistStarPromptDismissed();
        OpenGitHubRepo_Click(sender, e);
        ShowHomeNotice(Loc.T("ممنون از حمایتت! ⭐", "Thank you for your support! ⭐"));
    }

    private void StarCardDismiss_Click(object sender, RoutedEventArgs e)
    {
        PersistStarPromptDismissed();
    }

    private async Task RefreshGitHubStarsAsync()
    {
        if (_exitRequested) return;
        try
        {
            int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;
            var stars = await NexusTunUpdateService.FetchGitHubStarsAsync(fallbackProxyPort: proxyPort, ct: _lifetime.Token);
            if (_exitRequested || stars is null) return;

            _githubStarsCount = stars;
            var formatted = NexusTunUpdateService.FormatStarCount(stars.Value);
            GitHubStarCountText.Text = formatted;
            GitHubStarCountBadge.Visibility = Visibility.Visible;
            GitHubStarCardCountText.Text = formatted;
            GitHubStarCardCountBadge.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private async void RollbackBackups_Click(object sender, RoutedEventArgs e)
    {
        var title = Loc.T("پشتیبان‌های بازیابی", "Rollback backups");
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            var backups = await Task.Run(() => UpdateCoordinator.RollbackBackups().ToList());
            if (backups.Count == 0)
                NexusTunDialogWindow.ShowInfo(this, title, Loc.T("پشتیبان تأییدشده‌ای در این مسیر نیست.", "No verified backups at this location."));
            foreach (var backup in backups)
            {
                var sizeText = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{backup.Bytes / 1048576d:0.0} MB");
                var details = $"{backup.Verified.LocalDateTime:g}   ·   {sizeText}   ·   {backup.Id[..8]}\n";
                if (DateTimeOffset.UtcNow - backup.Verified < TimeSpan.FromHours(24))
                {
                    NexusTunDialogWindow.ShowInfo(this, title, details + Loc.T("تا ۲۴ ساعت پس از تأیید بازیابی محفوظ است.",
                        "Protected for 24 hours after rollback verification."));
                    continue;
                }
                if (!NexusTunDialogWindow.ShowConfirm(this, title, details + Loc.T(
                    "فایل‌های نصب و نسخهٔ قبلی برنامه حذف شوند؟ نسخهٔ پشتیبان تنظیمات و اشتراک‌ها در پوشهٔ آرشیو می‌ماند.",
                    "Remove the installer and old program files? Settings and subscriptions will stay in the archive."),
                    isDanger: true, confirmText: Loc.T("آزاد کردن فضا", "Free space"))) continue;
                await Task.Run(() => UpdateCoordinator.ArchiveRollback(backup));
                NexusTunDialogWindow.ShowInfo(this, title, Loc.T("محل آرشیو تنظیمات", "Settings archive") +
                    $"\n.nexustun-archive-{backup.Id}\\original-config");
            }
        }
        catch (Exception)
        {
            NexusTunDialogWindow.ShowInfo(this, title, Loc.T("بررسی یا آرشیو پشتیبان کامل نشد. پوشه‌های بازیابی را نگه دارید.",
                "Backup verification or archiving did not finish. Keep the recovery folders."), isWarning: true);
        }
        finally { button.IsEnabled = true; }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckForAppUpdateAsync(manual: true);
    }

    private async Task CheckForAppUpdateAsync(bool manual)
    {
        if (_updateCheckInFlight || _exitRequested) return;
        _updateCheckInFlight = true;
        try
        {
            var result = await NexusTunUpdateService.CheckForUpdateAsync(fallbackProxyPort: _connService.UpdateProxyPort, ct: _lifetime.Token);
            if (_exitRequested) return;

            if (result is { HasUpdate: true })
            {
                _latestUpdateResult = result;
                _latestReleaseUrl = result.ReleaseUrl;
                _latestVersionText = result.LatestVersion;
                UpdateAvailableText.Text = Loc.T($"آپدیت جدید V{result.LatestVersion}", $"Update V{result.LatestVersion}");
                UpdateAvailableBtn.Visibility = Visibility.Visible;
                if (manual)
                {
                    OpenUpdateRelease_Click(this, new RoutedEventArgs());
                }
            }
            else
            {
                if (result != null)
                {
                    _latestUpdateResult = null;
                    UpdateAvailableBtn.Visibility = Visibility.Collapsed;
                }
                if (!manual) return;
                var msg = result is null
                    ? Loc.T("بررسی نسخه جدید انجام نشد. اتصال اینترنت را بررسی کنید.", "Could not check for updates. Please check your internet connection.")
                    : Loc.T($"شما از آخرین نسخه \u200ENexusTun V{result.CurrentVersion}\u200E استفاده می‌کنید.", $"You are running the latest version (NexusTun V{result.CurrentVersion}).");
                NexusTunDialogWindow.ShowInfo(this, Loc.T("بررسی به‌روزرسانی", "Check for Updates"), msg);
            }
        }
        catch (OperationCanceledException) when (_exitRequested) { }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTun.UpdateCheck", ex);
        }
        finally
        {
            _updateCheckInFlight = false;
        }
    }

    private async void AddSubscription_Click(object sender, RoutedEventArgs e)
    {
        var url = NewSubUrlBox.Text.Trim();
        var name = NewSubNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowSubStatus(Loc.T("لطفاً آدرس اشتراک (https://...) را وارد کنید.", "Please enter a subscription URL (https://...)."), isError: true);
            return;
        }

        AddSubBtn.IsEnabled = false;
        ShowSubStatus(Loc.T("در حال دریافت و پردازش لینک اشتراک...", "Fetching subscription..."), isError: false);
        try
        {
            int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;
            var (sub, refresh) = await _subService.AddAndFetchSubscriptionAsync(name, url, fallbackProxyPort: proxyPort);
            _activeSubId = sub.Id;
            _selectedGroupFilterId = NexusTunSubscriptionService.AllGroupId;
            NewSubNameBox.Clear();
            NewSubUrlBox.Clear();
            var filteredNote = refresh.FilteredDummyCount > 0
                ? Loc.T($" ({refresh.FilteredDummyCount} نود نمایشی فیلتر شد)", $" ({refresh.FilteredDummyCount} info nodes filtered)")
                : "";
            ShowSubStatus(refresh.Message + filteredNote, isError: !refresh.Success);
            await LoadFromDatabaseAsync();
            SyncQuotaToActiveContext(explicitSubId: sub.Id);
        }
        catch (Exception ex)
        {
            ShowSubStatus(ex.Message, isError: true);
        }
        finally
        {
            AddSubBtn.IsEnabled = true;
        }
    }

    private void SelectSub_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            _activeSubId = id;
            _selectedGroupFilterId = id;
            foreach (var t in _groupTabs) t.IsSelected = t.Id == id;
            ApplyServerFilter();
            SyncQuotaToActiveContext(explicitSubId: id);
            NavHome.IsChecked = true;
        }
    }

    private async void EditSub_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            await EditSubscriptionByIdAsync(id);
        }
    }

    private async void RefreshSub_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            await RefreshSubscriptionByIdAsync(id);
        }
    }

    private async void DeleteSub_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            var subName = _subscriptions.FirstOrDefault(x => x.Id == id)?.Name ?? Loc.T("این اشتراک", "this subscription");
            await DeleteSubscriptionByIdAsync(id, subName);
        }
    }

    private async Task RefreshSubscriptionByIdAsync(string id)
    {
        ShowSubStatus(Loc.T("در حال بروزرسانی اشتراک...", "Refreshing subscription..."), isError: false);
        int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;
        var res = await _subService.RefreshSubscriptionAsync(id, fallbackProxyPort: proxyPort);
        ShowSubStatus(res.Message, isError: !res.Success);
        if (res.Success) DashAutoUpdateStatus.Text = Loc.T($"بروزرسانی: {DateTime.Now:HH:mm}", $"Updated: {DateTime.Now:HH:mm}");
        await LoadFromDatabaseAsync();
    }

    private async Task EditSubscriptionByIdAsync(string id)
    {
        var sub = await _subService.GetSubscriptionAsync(id);
        if (sub is null) return;

        var dialog = new EditSubscriptionWindow(sub.Remarks ?? string.Empty, sub.Url ?? string.Empty) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        ShowSubStatus(Loc.T("در حال ذخیره تغییرات اشتراک...", "Saving subscription changes..."), isError: false);
        int? proxyPort = (_isConnected && !_connService.IsTunActive) ? _connService.ActiveLocalPort : null;
        var (ok, msg) = await _subService.UpdateSubscriptionAsync(id, dialog.SubName, dialog.SubUrl, fallbackProxyPort: proxyPort);
        ShowSubStatus(msg, isError: !ok);
        await LoadFromDatabaseAsync();
        SyncQuotaToActiveContext(explicitSubId: id);
    }

    private async Task DeleteSubscriptionByIdAsync(string id, string displayName)
    {
        var confirm = NexusTunDialogWindow.ShowConfirm(
            this,
            Loc.T("حذف اشتراک", "Delete Subscription"),
            Loc.T(
                $"آیا از حذف اشتراک «{displayName}» و تمام سرورهای آن مطمئن هستید؟",
                $"Are you sure you want to delete \"{displayName}\" and all its servers?"),
            isDanger: true,
            confirmText: Loc.T("بله، حذف شود", "Yes, Delete"));

        if (!confirm) return;

        if (_isConnected && _selectedServer is not null && _selectedServer.SubId == id)
        {
            await DisconnectWithFeedbackAsync();
            _isConnected = false;
            ResetChartBars();
        }

        await _subService.DeleteSubscriptionAsync(id);
        if (_activeSubId == id) _activeSubId = null;
        if (_selectedGroupFilterId == id) _selectedGroupFilterId = NexusTunSubscriptionService.AllGroupId;
        ShowSubStatus(Loc.T($"اشتراک «{displayName}» حذف شد.", $"Subscription \"{displayName}\" deleted."), isError: false);
        await LoadFromDatabaseAsync();
    }

    private async void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        var enabled = AutoStartToggle.IsChecked == true;
        await _connService.SetAutoStartupAsync(enabled);
    }

    private async void RecoverNetwork_Click(object sender, RoutedEventArgs e)
    {
        _connectCts?.Cancel();
        StopLivePing();
        var msg = await _connService.RecoverNetworkAsync();
        _isConnected = false;
        ResetChartBars();
        RefreshBoundUi();
        NexusTunDialogWindow.ShowInfo(this, Loc.T("بازیابی شبکه", "Network Recovery"), msg);
    }

    private async void SpeedTest_Click(object sender, RoutedEventArgs e)
    {
        if (_speedTestInFlight) return;
        _speedTestInFlight = true;
        try
        {
            PeakSpeedText.Text = Loc.T("در حال تست...", "Testing...");
            var useProxy = _isConnected && (!_connService.IsTunActive || _connService.SplitGaming);
            int? port = useProxy ? _connService.ActiveLocalPort : null;
            var speed = await _telemetry.RunDownloadSpeedTestAsync(useProxy, port);
            if (speed > 0)
            {
                _peakMbps = Math.Max(_peakMbps, speed);
                PeakSpeedText.Text = $"{_peakMbps:0.0} Mbps";
                PeakSpeedBar.Width = Math.Clamp((_peakMbps / 100.0) * 320.0, 16, 320);
            }
            else
            {
                PeakSpeedText.Text = _peakMbps > 0 ? $"{_peakMbps:0.0} Mbps" : Loc.T("ناموفق", "Failed");
            }
        }
        finally
        {
            _speedTestInFlight = false;
        }
    }

    private async void RelaunchAdmin_Click(object sender, RoutedEventArgs e)
    {
        await DisconnectAndRelaunchAsAdministratorAsync();
    }

    private void DismissWarning_Click(object sender, RoutedEventArgs e) => TunFallbackBanner.Visibility = Visibility.Collapsed;

    private void ShowSubStatus(string message, bool isError)
    {
        SubStatusText.Text = message;
        SubStatusText.Foreground = isError ? BrushFromHex("#F43F5E") : BrushFromHex("#10B981");
        SubStatusText.Visibility = Visibility.Visible;
    }

    private void ToggleIpMask_Click(object sender, RoutedEventArgs e)
    {
        _isIpMasked = !_isIpMasked;
        RefreshBoundUi();
    }

    private void CopyIp_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIpIdentity is null) return;
        try
        {
            Clipboard.SetText(_currentIpIdentity.IpAddress);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("NexusTun.CopyIp", ex);
        }
    }

    private void ToggleMotion_Click(object sender, RoutedEventArgs e)
    {
        _motionEnabled = !_motionEnabled;
        UpdateMotion();
    }

    private void UpdateMotion()
    {
        if (!IsLoaded || MotionButton is null) return;
        var animate = _motionEnabled && !_gamingMode && IsVisible && WindowState != WindowState.Minimized;
        PlexusBg.SetPaused(!animate);
        MotionIcon.Data = Geometry.Parse(_motionEnabled
            ? "M6,4 H9 V20 H6 Z M15,4 H18 V20 H15 Z"
            : "M6,3 L21,12 L6,21 Z");
        var motionLabel = _motionEnabled
            ? Loc.T("توقف جلوه‌های متحرک", "Pause background animations")
            : Loc.T("پخش جلوه‌های متحرک", "Resume background animations");
        MotionButton.ToolTip = motionLabel;
        System.Windows.Automation.AutomationProperties.SetName(MotionButton, motionLabel);

        static DoubleAnimation LimitFrames(DoubleAnimation animation)
        {
            Timeline.SetDesiredFrameRate(animation, 24);
            return animation;
        }

        var easing = new SineEase { EasingMode = EasingMode.EaseInOut };
        BrandFloat.BeginAnimation(TranslateTransform.YProperty, animate ? LimitFrames(new DoubleAnimation(0, -3, TimeSpan.FromSeconds(2.5))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easing,
        }) : null);
        PowerSweepRotate.BeginAnimation(RotateTransform.AngleProperty, animate && HomePage.IsVisible
            ? LimitFrames(new DoubleAnimation(0, 360, TimeSpan.FromSeconds(7)) { RepeatBehavior = RepeatBehavior.Forever }) : null);
        HeroAmbientStateGlow.BeginAnimation(OpacityProperty, animate && HomePage.IsVisible
            ? LimitFrames(new DoubleAnimation(.18, .38, TimeSpan.FromSeconds(2.2))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easing,
            }) : null);

        if (BrandTitle.Foreground is LinearGradientBrush gradient)
        {
            var brush = gradient.IsFrozen ? gradient.Clone() : gradient;
            BrandTitle.Foreground = brush;
            brush.GradientStops[1].BeginAnimation(GradientStop.OffsetProperty, animate
                ? LimitFrames(new DoubleAnimation(.15, .81, TimeSpan.FromSeconds(3.1))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = easing,
                }) : null);
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (HomePage is null || DashboardPage is null || SettingsPage is null) return;
        HomePage.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DashboardPage.Visibility = NavDashboard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateMotion();

        FrameworkElement page = NavHome.IsChecked == true ? HomePage : NavDashboard.IsChecked == true ? DashboardPage : SettingsPage;
        page.BeginAnimation(OpacityProperty, _motionEnabled && IsLoaded
            ? new DoubleAnimation(.5, 1, TimeSpan.FromMilliseconds(210)) : null);

    }

    private void GoToDashboard_Click(object sender, RoutedEventArgs e) => NavDashboard.IsChecked = true;
    private void GoToSettings_Click(object sender, RoutedEventArgs e)
    {
        SubscriptionsTab.IsChecked = true;
        NavSettings.IsChecked = true;
    }

    private void BackToHome_Click(object sender, RoutedEventArgs e) => NavHome.IsChecked = true;

    private void MainWindow_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        PlexusBg?.UpdatePointer(e.GetPosition(PlexusBg));
    }

    private void MainWindow_MouseLeave(object sender, MouseEventArgs e)
    {
        PlexusBg?.UpdatePointer(null);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        var isMax = WindowState == WindowState.Maximized;
        RootFrame.CornerRadius = isMax ? new CornerRadius(0) : new CornerRadius(18);
        TopBarBorder.CornerRadius = isMax ? new CornerRadius(0) : new CornerRadius(18, 18, 0, 0);
        MaxBtnGlyph.Data = Geometry.Parse(isMax ? "M1 4 H10 V13 H1 Z M4 4 V1 H13 V10 H10" : "M1 1 H12 V12 H1 Z");
        UpdateMotion();
        UpdateHomeLayout();
    }

    private void UpdateHomeLayout()
    {
        if (HomePage.ActualWidth <= 0 || WindowState == WindowState.Minimized) return;

        var sidebarWidth = Math.Clamp(HomePage.ActualWidth - 670, 280, 334);
        HomeServerColumn.Width = new GridLength(sidebarWidth);
        var contentWidth = HomePage.ActualWidth - sidebarWidth - 18;
        var compact = contentWidth < 660 || HomePage.ActualHeight < 600;
        HeroSurface.MinHeight = compact ? 305 : 365;
        HomeConnectionContent.Margin = compact ? new Thickness(14, 26, 14, 9) : new Thickness(14, 42, 14, 14);
        HomeConnectionGraphic.Height = compact ? 146 : 184;
        HomeNetworkSummary.Margin = new Thickness(0, compact ? 10 : 13, 0, 0);
        HomeNetworkSummary.Padding = new Thickness(16, compact ? 8 : 12, 16, compact ? 8 : 12);
        HomeDlSpark.Height = HomeUlSpark.Height = HomePingSpark.Height = compact ? 22 : 32;
        var autoExpand = WindowState == WindowState.Maximized ||
            (contentWidth >= 700 && HomePage.ActualHeight >= 775);
        if (_homeChartAutoExpanded != autoExpand)
        {
            _homeChartAutoExpanded = autoExpand;
            HomeTrafficExpander.IsExpanded = autoExpand || _homeChartExpandedInWindow;
        }

        HomeTrafficRow.Height = HomeTrafficExpander.IsExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        HomeTrafficExpander.Margin = new Thickness(0, compact ? 9 : 13, 0, 0);
    }

    private void HomeTrafficExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander expander || !ReferenceEquals(e.OriginalSource, expander)) return;
        if (!_homeChartAutoExpanded)
            _homeChartExpandedInWindow = expander.IsExpanded;
        UpdateHomeLayout();
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Maximize_Click(sender, e); return; }
        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void TrayIcon_LeftClick(object sender, RoutedEventArgs e) => RestoreFromTray();

    public void RestoreFromTray()
    {
        if (_exitRequested) return;
        Show();
        WindowState = WindowState.Normal;
        UpdateMotion();
        Activate();
    }

    public void ShutdownGracefullyOnSystemExit()
    {
        _forceExit = true;
        _connectCts?.Cancel();
        try
        {
            Task.Run(() => _connService.DisconnectAsync()).Wait(TimeSpan.FromSeconds(3));
        }
        catch { }
        try { TrayIcon.Dispose(); } catch { }
    }

    private void TrayShow_Click(object sender, RoutedEventArgs e) => TrayIcon_LeftClick(sender, e);

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_forceExit) return;
        e.Cancel = true;
        if (_exitRequested) return;
        _exitRequested = true;
        // Let WPF finish the cancelled Closing event before Shutdown closes this window.
        await Task.Yield();
        StopLivePing();
        _uiTimer.Stop();
        _subAutoUpdateTimer.Stop();
        _lifetime.Cancel();
        IsEnabled = false;
        HeroStatusLabel.Text = Loc.T("در حال خروج…", "Exiting…");
        try
        {
            try { _connectCts?.Cancel(); }
            catch (Exception ex) { Logging.SaveLog("NexusTun.CancelConnect", ex); }
            try
            {
                _pingCts?.Cancel();
                await Task.WhenAll(_pingTask, _autoUpdateTask).WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Logging.SaveLog("NexusTun.StopPing", ex); }

            // Disconnect waits for the active connection transition and restores DNS and proxy.
            await DisconnectWithFeedbackAsync();
        }
        catch (Exception ex) { Logging.SaveLog("NexusTun.Shutdown", ex); }
        finally
        {
            _forceExit = true;
            _pingCts?.Dispose();
            try { TrayIcon.Dispose(); }
            finally { Application.Current.Shutdown(); }
        }
    }

    private static string GetCoreTypeFor(Config cfg, EConfigType type) =>
        cfg.CoreTypeItem?.FirstOrDefault(x => x.ConfigType == type)?.CoreType.ToString() ?? "Xray";

    private static void SetCoreTypeFor(Config cfg, EConfigType type, string coreName)
    {
        cfg.CoreTypeItem ??= [];
        var parsed = Enum.TryParse<ECoreType>(coreName, true, out var c) ? c : ECoreType.Xray;
        var existing = cfg.CoreTypeItem.FirstOrDefault(x => x.ConfigType == type);
        if (existing is not null) existing.CoreType = parsed;
        else cfg.CoreTypeItem.Add(new CoreTypeItem { ConfigType = type, CoreType = parsed });
    }

    private static void SelectComboByString(ComboBox combo, string value)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item)
            {
                var itemVal = item.Tag as string ?? item.Content?.ToString() ?? "";
                if (string.Equals(itemVal, value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string GetComboString(ComboBox combo, string fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item)
        {
            return item.Tag as string ?? item.Content?.ToString() ?? fallback;
        }
        return fallback;
    }

    private static string MaskIp(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.•••.•••" : "•••.•••.•••.•••";
    }

    private static SolidColorBrush BrushFromHex(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
