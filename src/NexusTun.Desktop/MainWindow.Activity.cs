using System.Windows;
using System.Windows.Controls;
using NexusTun.Core;
using NexusTun.Desktop.Localization;
using NexusTun.Desktop.Models;

namespace NexusTun.Desktop;

public partial class MainWindow
{
    private readonly ServerActivity _activity = new();
    private bool _activityReady;

    private void RefreshActivity()
    {
        ApplyServerFilter();
        if (!_activity.Saved)
            ShowHomeNotice(Loc.T("تغییرات فقط تا پایان این اجرا نگه داشته می‌شوند.", "Changes could only be saved for this session."));
    }


    private void PinServer_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var item = sender switch { Button b => b.CommandParameter, MenuItem m => m.CommandParameter, _ => null };
        if (item is not ServerItemVm vm) return;
        _activity.TogglePin(vm.ActivityKey);
        RefreshActivity();
        if (_activity.Pinned(vm.ActivityKey)) ServerScroll.ScrollToTop();
    }

    private void CheckQuotaAlerts()
    {
        if (!_activityReady || _exitRequested || UpdateCoordinator.CheckingHealth || UpdateCoordinator.CheckingRollback) return;
        var now = DateTimeOffset.UtcNow;
        var pending = new List<SubscriptionItemVm>();
        foreach (var sub in _subscriptions)
        {
            sub.RefreshLocalizedProperties();
            if (_activity.ShouldNotify(sub.Id, sub.Quota, now)) pending.Add(sub);
        }
        if (HomeQuotaSubCombo.Visibility == Visibility.Visible && HomeQuotaSubCombo.SelectedItem is SubscriptionItemVm selected)
            UpdateQuotaDisplay(selected);
        if (pending.Count == 0) return;
        var message = pending.Count == 1 ? pending[0].WarningText :
            Loc.T($"حجم یا اعتبار {pending.Count} اشتراک رو به پایان است.", $"Check data or expiry for {pending.Count} subscriptions.");
        ShowHomeNotice(pending.Count == 1 ? $"{pending[0].Name} — {message}" : message);
        try
        {
            TrayIcon.ShowNotification(Loc.T("هشدار اشتراک نکسوس", "NexusTun subscription alert"), message,
                H.NotifyIcon.Core.NotificationIcon.Warning);
        }
        catch (Exception) { /* The in-app badges remain available without a Windows tray. */ }
    }
}
