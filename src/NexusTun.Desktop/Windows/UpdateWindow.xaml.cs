using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using NexusTun.Core;
using NexusTun.Desktop.Localization;

namespace NexusTun.Desktop.Windows;

public partial class UpdateWindow : Window
{
    private readonly UpdateCheckResult _update;
    private readonly int? _proxyPort;
    private CancellationTokenSource? _downloadCts;
    private bool _isUpdating;

    public StagedUpdatePackage? StagedPackage { get; private set; }

    public bool ReconnectRequested => AutoChoice.IsChecked == true && Reconnect.IsChecked == true;

    public UpdateWindow(UpdateCheckResult update, int? proxyPort, bool canInstall)
    {
        InitializeComponent();
        _update = update;
        _proxyPort = proxyPort;
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height - 12);

        CurrentVersionText.Text = $"V{update.CurrentVersion}";
        LatestVersionText.Text = $"V{update.LatestVersion}";

        MethodHeader.Text = Loc.T("روش به‌روزرسانی را انتخاب کنید", "Choose how to update");
        AutoTitle.Text = Loc.T("به‌روزرسانی خودکار", "Automatic update");
        ManualTitle.Text = Loc.T("به‌روزرسانی دستی", "Manual update");
        RecommendedText.Text = Loc.T("پیشنهادی", "Recommended");
        AutoChoice.IsEnabled = canInstall && update.CanAutoUpdate;
        Recommended.Visibility = AutoChoice.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        AutoDescription.Text = AutoChoice.IsEnabled
            ? Loc.T("نصب با حفظ تنظیمات و اشتراک‌ها. در صورت نیاز بستهٔ کامل دانلود می‌شود.", "Install in the app and keep settings and subscriptions. Downloads the full package if needed.")
            : Loc.T("نصب خودکار به نسخهٔ پرتابل قابل نوشتن و بستهٔ معتبر نیاز دارد.", "Requires a writable portable installation and a verified package.");
        ManualDescription.Text = Loc.T("بستهٔ کامل را ذخیره کنید. پس از دانلود، برنامه را ببندید و فایل‌ها را جایگزین کنید.", "Save the full ZIP. After downloading, close NexusTun and replace the application files.");
        AutoSize.Text = update.AssetSizeBytes > 0 ? FormatBytes(update.AssetSizeBytes) : "—";
        ManualSize.Text = update.GetManualPackage() is { AssetSizeBytes: > 0 } full ? FormatBytes(full.AssetSizeBytes) : "—";
        Reconnect.Content = Loc.T("پس از نصب دوباره به سرور فعلی متصل شو", "Reconnect to the current server after installation");
        var displayNotes = NexusTunUpdateService.SelectReleaseNotesForLanguage(update.ReleaseNotes, Loc.IsPersian);
        ReleaseNotesText.Text = string.IsNullOrWhiteSpace(displayNotes)
            ? Loc.T("جزئیات این نسخه در صفحهٔ گیت‌هاب قابل مشاهده است.", "See the GitHub release page for full details.")
            : displayNotes;
        ReleaseNotesText.FlowDirection = NexusTunUpdateService.IsRtlText(ReleaseNotesText.Text)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        (AutoChoice.IsEnabled ? AutoChoice : ManualChoice).IsChecked = true;
    }

    private void MethodChanged(object sender, RoutedEventArgs e)
    {
        if (_update == null) return;
        bool auto = AutoChoice.IsChecked == true;
        Reconnect.Visibility = auto && _proxyPort.HasValue ? Visibility.Visible : Visibility.Collapsed;
        InstallBtnText.Text = auto ? Loc.T("دانلود و نصب خودکار", "Download & install")
            : _update.GetManualPackage() != null ? Loc.T("دانلود بستهٔ کامل", "Download full ZIP")
            : Loc.T("دریافت از گیت‌هاب", "Download from GitHub");
        SafetyNote.Text = auto
            ? Loc.T("اتصال هنگام دانلود و بررسی SHA-256 حفظ می‌شود. فقط برای نصب VPN قطع و از تنظیمات پشتیبان گرفته می‌شود.",
                "Your connection stays active through download and SHA-256 verification. Installation disconnects the VPN and backs up settings.")
            : Loc.T("اتصال قطع نمی‌شود. پوشه‌های guiConfigs و guiLogs را حذف نکنید.", "The VPN stays connected. Keep guiConfigs and guiLogs intact.");
        ErrorBanner.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Collapsed;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_update.ReleaseUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void LaterOrCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating)
        {
            _downloadCts?.Cancel();
            return;
        }

        DialogResult = false;
        Close();
    }

    private void UpdateWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_isUpdating)
        {
            e.Cancel = true;
            _downloadCts?.Cancel();
        }
    }

    private async void StartDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating) return;
        string? destination = null;
        if (ManualChoice.IsChecked == true)
        {
            if (_update.GetManualPackage() == null) { OpenGitHub_Click(sender, e); return; }
            var picker = new Microsoft.Win32.SaveFileDialog
            {
                FileName = _update.GetManualPackage()?.AssetFileName ?? $"NexusTun-v{_update.LatestVersion}-Portable-win-x64.zip",
                Filter = "ZIP (*.zip)|*.zip", DefaultExt = ".zip", OverwritePrompt = true
            };
            if (picker.ShowDialog(this) != true) return;
            destination = picker.FileName;
        }
        _isUpdating = true;
        Methods.IsEnabled = false;
        ProgressDetailText.ToolTip = null;
        _downloadCts = new CancellationTokenSource();

        ErrorBanner.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        InstallBtn.IsEnabled = false;
        LaterBtn.Content = Loc.T("توقف دانلود", "Pause");
        BodyScroll.ScrollToEnd();
        ProgressStatusText.Text = Loc.T("در حال اتصال به سرور دانلود...", "Connecting to download server...");
        ProgressPercentText.Text = "0%";
        ProgressDetailText.Text = "";
        UpdateProgressBar(0);

        var progress = new Progress<UpdateDownloadProgress>(OnDownloadProgress);
        try
        {
            if (destination != null)
            {
                await NexusTunSelfUpdater.DownloadPortableAsync(_update, destination, _proxyPort, progress, _downloadCts.Token);
                _isUpdating = false;
                InstallBtn.IsEnabled = true;
                LaterBtn.Content = Loc.T("بستن", "Close");
                ProgressStatusText.Text = Loc.T("بستهٔ کامل ذخیره و تأیید شد", "Full ZIP saved and verified");
                ProgressDetailText.Text = destination;
                ProgressDetailText.ToolTip = destination;
                ProgressPercentText.Text = "100%";
                UpdateProgressBar(100);
                return;
            }
            var staged = await NexusTunSelfUpdater.DownloadAndStageAsync(
                _update,
                fallbackProxyPort: _proxyPort,
                progress: progress,
                ct: _downloadCts.Token);

            StagedPackage = staged;
            ProgressStatusText.Text = Loc.T("آماده نصب! برنامه بسته و مجدداً اجرا می‌شود...", "Ready! Restarting to apply update...");
            ProgressPercentText.Text = "100%";
            UpdateProgressBar(100);
            await Task.Delay(350, _downloadCts.Token);

            _isUpdating = false;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException) when (_downloadCts.IsCancellationRequested)
        {
            var finishedDownload = StagedPackage != null || ProgressPercentText.Text == "100%";
            if (StagedPackage != null) NexusTunSelfUpdater.Discard(StagedPackage);
            StagedPackage = null;
            InstallBtnText.Text = finishedDownload ? Loc.T("تلاش مجدد", "Retry") : Loc.T("ادامهٔ دانلود", "Resume download");
            _isUpdating = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
            InstallBtn.IsEnabled = true;
            LaterBtn.Content = Loc.T("بعداً", "Later");
        }
        catch (Exception ex)
        {
            _isUpdating = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
            InstallBtn.IsEnabled = true;
            InstallBtnText.Text = Loc.T("تلاش مجدد", "Retry");
            LaterBtn.Content = Loc.T("بعداً", "Later");
            ErrorText.Text = Loc.T(
                $"دانلود یا بررسی آپدیت ناموفق بود: {ex.Message}\nمی‌توانید دوباره تلاش کنید یا فایل را مستقیم از گیت‌هاب بگیرید.",
                $"Update failed: {ex.Message}\nYou can retry or download the release directly from GitHub.");
            ErrorBanner.Visibility = Visibility.Visible;
            BodyScroll.ScrollToEnd();
        }
        finally
        {
            Methods.IsEnabled = true;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void OnDownloadProgress(UpdateDownloadProgress p)
    {
        if (!_isUpdating) return;
        switch (p.Stage)
        {
            case UpdateStage.Downloading:
                ProgressStatusText.Text = Loc.T("در حال دانلود نسخه جدید...", "Downloading new version...");
                ProgressPercentText.Text = string.Create(CultureInfo.InvariantCulture, $"{p.Percent:0}%");
                UpdateProgressBar(p.Percent);
                if (AutoChoice.IsChecked == true && p.TotalBytes > 0) AutoSize.Text = FormatBytes(p.TotalBytes);
                var downloaded = FormatBytes(p.BytesDownloaded);
                var total = p.TotalBytes > 0 ? FormatBytes(p.TotalBytes) : "?";
                var speed = p.BytesPerSecond > 0 ? $"  •  {FormatBytes((long)p.BytesPerSecond)}/s" : "";
                ProgressDetailText.Text = $"{downloaded} / {total}{speed}";
                break;

            case UpdateStage.Verifying:
                LaterBtn.Content = Loc.T("لغو", "Cancel");
                ProgressStatusText.Text = Loc.T("در حال بررسی یکپارچگی فایل (SHA-256)...", "Verifying file integrity (SHA-256)...");
                ProgressPercentText.Text = "100%";
                UpdateProgressBar(100);
                ProgressDetailText.Text = "SHA-256";
                break;

            case UpdateStage.Extracting:
                ProgressStatusText.Text = Loc.T("در حال استخراج فایل‌های آپدیت...", "Extracting update files...");
                ProgressPercentText.Text = "100%";
                UpdateProgressBar(100);
                ProgressDetailText.Text = Loc.T("تنظیمات و اشتراک‌های شما حفظ می‌شوند", "Your settings and subscriptions are preserved");
                break;

            case UpdateStage.ReadyToInstall:
                ProgressStatusText.Text = Loc.T("آماده نصب...", "Ready to install...");
                ProgressPercentText.Text = "100%";
                UpdateProgressBar(100);
                break;
        }
    }

    private void UpdateProgressBar(double percent)
    {
        if (ProgressFill.Parent is FrameworkElement track && track.ActualWidth > 0)
        {
            ProgressFill.Width = track.ActualWidth * Math.Clamp(percent, 0, 100) / 100.0;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MiB");
        if (bytes >= 1024L)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
    }
}
