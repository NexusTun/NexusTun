using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexusTun.Core;
using NexusTun.Desktop.Helpers;
using NexusTun.Desktop.Localization;

namespace NexusTun.Desktop.Windows;

public partial class SplitTunnelWindow : Window
{
    private readonly List<SplitTunnelItemVm> _allItems = [];
    private readonly ObservableCollection<SplitTunnelItemVm> _visibleItems = [];
    private SplitTunnelMode _mode;

    public SplitTunnelOptions ResultOptions { get; private set; }

    public SplitTunnelWindow(SplitTunnelOptions current)
    {
        InitializeComponent();
        AppsListControl.ItemsSource = _visibleItems;
        _mode = current.Mode;
        ResultOptions = current;

        ApplyModeVisuals();

        // Seed existing saved items immediately so they stay pinned even if uninstalled/closed
        foreach (var entry in current.Entries)
        {
            var isFolder = entry.Kind == SplitTunnelMatchKind.Folder;
            var iconPath = entry.IconSourcePath ?? entry.Value;
            var icon = WindowsAppDiscovery.ExtractIcon(iconPath, isFolder);
            _allItems.Add(new SplitTunnelItemVm
            {
                Kind = entry.Kind,
                Value = entry.Value,
                DisplayName = entry.DisplayName,
                Subtitle = entry.Value,
                Icon = icon,
                IsRunning = false,
                IsSelected = true,
                IconSourcePath = entry.IconSourcePath
            });
        }

        RefreshFilteredList();
        Loaded += SplitTunnelWindow_Loaded;
    }

    private async void SplitTunnelWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LoadingAppsText.Visibility = _allItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        List<DiscoveredWindowsApp> discovered;
        try
        {
            discovered = await Task.Run(WindowsAppDiscovery.DiscoverApps);
        }
        catch
        {
            discovered = [];
        }
        if (!IsLoaded) return;
        LoadingAppsText.Visibility = Visibility.Collapsed;

        var existingExeNames = _allItems
            .Where(x => x.Kind == SplitTunnelMatchKind.ProcessName)
            .ToDictionary(x => x.Value, StringComparer.OrdinalIgnoreCase);

        foreach (var app in discovered)
        {
            if (existingExeNames.TryGetValue(app.ExeName, out var existing))
            {
                existing.Icon ??= app.Icon;
                existing.IsRunning = app.IsRunning;
                existing.IconSourcePath ??= app.FullPath;
                if (string.Equals(existing.Subtitle, existing.Value, StringComparison.OrdinalIgnoreCase))
                    existing.Subtitle = app.ExeName;
                continue;
            }

            // Also avoid duplicating if already added by ExactPath to the exact same file
            if (_allItems.Any(x => x.Kind == SplitTunnelMatchKind.ExactPath &&
                                   string.Equals(x.Value, app.FullPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            _allItems.Add(new SplitTunnelItemVm
            {
                Kind = SplitTunnelMatchKind.ProcessName,
                Value = app.ExeName,
                DisplayName = app.DisplayName,
                Subtitle = app.ExeName,
                Icon = app.Icon,
                IsRunning = app.IsRunning,
                IsSelected = false,
                IconSourcePath = app.FullPath
            });
        }

        RefreshFilteredList();
    }

    private void ApplyModeVisuals()
    {
        var include = _mode == SplitTunnelMode.Include;
        ModeIncludeBtn.Style = (Style)FindResource(include ? "PurplePillButton" : "GhostIconButton");
        ModeExcludeBtn.Style = (Style)FindResource(!include ? "PurplePillButton" : "GhostIconButton");
        ModeHintText.Text = include
            ? Loc.Get("Str_SplitModeIncludeHint", "فقط برنامه‌های تیک‌خورده از تونل VPN عبور می‌کنند و بقیهٔ ویندوز مستقیم وصل می‌شوند.")
            : Loc.Get("Str_SplitModeExcludeHint", "کل ویندوز از تونل VPN عبور می‌کند، به‌جز برنامه‌های تیک‌خورده که مستقیم به اینترنت عادی وصل می‌شوند.");
    }

    private void ModeInclude_Click(object sender, RoutedEventArgs e)
    {
        _mode = SplitTunnelMode.Include;
        ApplyModeVisuals();
    }

    private void ModeExclude_Click(object sender, RoutedEventArgs e)
    {
        _mode = SplitTunnelMode.Exclude;
        ApplyModeVisuals();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshFilteredList();

    private void RefreshFilteredList()
    {
        var q = SearchBox?.Text?.Trim() ?? string.Empty;
        var filtered = _allItems
            .Where(item => string.IsNullOrEmpty(q)
                || item.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Value.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.IsSelected)
            .ThenByDescending(x => x.Kind != SplitTunnelMatchKind.ProcessName)
            .ThenByDescending(x => x.IsRunning)
            .ThenBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        _visibleItems.Clear();
        foreach (var it in filtered) _visibleItems.Add(it);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var count = _allItems.Count(x => x.IsSelected);
        SelectionSummaryText.Text = count == 0
            ? Loc.T("برنامه‌ای انتخاب نشده", "No apps selected")
            : Loc.T($"{count} مورد انتخاب شده", $"{count} selected");
    }

    private void AppRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d)
        {
            // Let CheckBox handle its own click without double-toggling
            for (var cur = d; cur is not null && cur is not Border { Name: "ItemCard" }; cur = VisualTreeHelper.GetParent(cur))
            {
                if (cur is CheckBox) return;
            }
        }
        if (sender is FrameworkElement { DataContext: SplitTunnelItemVm vm })
        {
            vm.IsSelected = !vm.IsSelected;
            UpdateSummary();
        }
    }

    private void AppCheck_Click(object sender, RoutedEventArgs e) => UpdateSummary();

    private void AddExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("انتخاب فایل اجرایی برنامه یا بازی", "Select App or Game Executable"),
            Filter = Loc.T("برنامه یا بازی (*.exe)|*.exe", "Applications (*.exe)|*.exe"),
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true) return;

        foreach (var file in dlg.FileNames)
        {
            var exeName = Path.GetFileName(file);
            var existing = _allItems.FirstOrDefault(x =>
                (x.Kind == SplitTunnelMatchKind.ExactPath && string.Equals(x.Value, file, StringComparison.OrdinalIgnoreCase)) ||
                (x.Kind == SplitTunnelMatchKind.ProcessName && string.Equals(x.Value, exeName, StringComparison.OrdinalIgnoreCase)));

            if (existing is not null)
            {
                existing.IsSelected = true;
                continue;
            }

            _allItems.Insert(0, new SplitTunnelItemVm
            {
                Kind = SplitTunnelMatchKind.ProcessName,
                Value = exeName,
                DisplayName = WindowsAppDiscovery.GetFriendlyAppName(file, exeName),
                Subtitle = exeName,
                Icon = WindowsAppDiscovery.ExtractIcon(file),
                IsSelected = true,
                IconSourcePath = file
            });
        }

        SearchBox.Clear();
        RefreshFilteredList();
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc.T("انتخاب پوشهٔ کامل بازی یا برنامه (تمام فایل‌های اجرایی داخل پوشه)", "Select App or Game Folder (all executables inside)")
        };
        if (dlg.ShowDialog(this) != true) return;

        var folder = dlg.FolderName.TrimEnd('\\', '/');
        if (string.IsNullOrWhiteSpace(folder)) return;

        var existing = _allItems.FirstOrDefault(x =>
            x.Kind == SplitTunnelMatchKind.Folder &&
            string.Equals(x.Value.TrimEnd('\\', '/'), folder, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.IsSelected = true;
        }
        else
        {
            var folderName = Path.GetFileName(folder);
            _allItems.Insert(0, new SplitTunnelItemVm
            {
                Kind = SplitTunnelMatchKind.Folder,
                Value = folder,
                DisplayName = string.IsNullOrWhiteSpace(folderName) ? folder : Loc.T($"پوشه: {folderName}", $"Folder: {folderName}"),
                Subtitle = folder,
                Icon = WindowsAppDiscovery.ExtractIcon(folder, isFolder: true),
                IsSelected = true,
                IconSourcePath = folder
            });
        }

        SearchBox.Clear();
        RefreshFilteredList();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _allItems) item.IsSelected = false;
        RefreshFilteredList();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allItems
            .Where(x => x.IsSelected)
            .Select(x => new SplitTunnelApp(x.Kind, x.Value, x.DisplayName, x.IconSourcePath))
            .DistinctBy(x => x.NormalizedKey)
            .ToArray();

        ResultOptions = new SplitTunnelOptions(
            Enabled: selected.Length > 0,
            Mode: _mode,
            Apps: selected);

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}

internal sealed class SplitTunnelItemVm : INotifyPropertyChanged
{
    private bool _isSelected;
    private ImageSource? _icon;
    private bool _isRunning;
    private string _subtitle = string.Empty;

    public required SplitTunnelMatchKind Kind { get; init; }
    public required string Value { get; init; }
    public required string DisplayName { get; init; }
    public string? IconSourcePath { get; set; }

    public string Subtitle
    {
        get => _subtitle;
        set { _subtitle = value; OnPropertyChanged(); }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FallbackIconVisibility));
        }
    }

    public Visibility FallbackIconVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            _isRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BadgeText));
            OnPropertyChanged(nameof(BadgeBg));
            OnPropertyChanged(nameof(BadgeBorder));
            OnPropertyChanged(nameof(BadgeFg));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    public string BadgeText => Kind switch
    {
        SplitTunnelMatchKind.Folder => Loc.T("پوشه کامل", "Folder"),
        SplitTunnelMatchKind.ExactPath => Loc.T("مسیر دقیق", "Exact Path"),
        _ => IsRunning ? Loc.T("در حال اجرا", "Running") : Loc.T("برنامه", "App")
    };

    private static readonly SolidColorBrush FolderBg = Freeze(Color.FromArgb(0x28, 0xA8, 0x55, 0xF7));
    private static readonly SolidColorBrush RunningBg = Freeze(Color.FromArgb(0x22, 0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush DefaultBg = Freeze(Color.FromArgb(0x20, 0x64, 0x74, 0x8B));
    private static readonly SolidColorBrush FolderBorder = Freeze(Color.FromArgb(0x66, 0xA8, 0x55, 0xF7));
    private static readonly SolidColorBrush RunningBorder = Freeze(Color.FromArgb(0x55, 0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush DefaultBorder = Freeze(Color.FromArgb(0x44, 0x64, 0x74, 0x8B));
    private static readonly SolidColorBrush FolderFg = Freeze(Color.FromRgb(0xD8, 0xB4, 0xFE));
    private static readonly SolidColorBrush RunningFg = Freeze(Color.FromRgb(0x6E, 0xE7, 0xB7));
    private static readonly SolidColorBrush DefaultFg = Freeze(Color.FromRgb(0x94, 0xA3, 0xB8));

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public Brush BadgeBg => Kind == SplitTunnelMatchKind.Folder ? FolderBg : IsRunning ? RunningBg : DefaultBg;
    public Brush BadgeBorder => Kind == SplitTunnelMatchKind.Folder ? FolderBorder : IsRunning ? RunningBorder : DefaultBorder;
    public Brush BadgeFg => Kind == SplitTunnelMatchKind.Folder ? FolderFg : IsRunning ? RunningFg : DefaultFg;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
