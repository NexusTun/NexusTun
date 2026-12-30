using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using NexusTun.Core;
using NexusTun.Desktop.Localization;

namespace NexusTun.Desktop.Models;

public sealed class ServerItemVm : INotifyPropertyChanged
{
    private bool _isSelected;
    private int _pingMs;
    private bool _isTestingPing;
    private ServerRouteKind _routeKind;

    private static readonly SolidColorBrush TunnelBrush = Freeze(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush CloudflareBrush = Freeze(0xFD, 0xBA, 0x74);
    private static readonly SolidColorBrush FastlyBrush = Freeze(0xFC, 0xA5, 0xA5);
    private static readonly SolidColorBrush CloudFrontBrush = Freeze(0x7D, 0xD3, 0xFC);
    private static readonly SolidColorBrush DirectBrush = Freeze(0x6E, 0xE7, 0xB7);

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public required string Id { get; init; }
    public string SubId { get; init; } = string.Empty;
    public string GroupName { get; init; } = string.Empty;
    public ServerKey ActivityKey { get; init; }
    public bool Pinned { get; set; }
    public string Section => Pinned ? Loc.T("سنجاق‌شده‌ها", "Pinned") : GroupName;
    public string ActivityCaption => Pinned ? GroupName : "";
    public Visibility CaptionVisibility => Pinned ? Visibility.Visible : Visibility.Collapsed;
    public string PinAction => Pinned ? Loc.T("برداشتن سنجاق", "Unpin server") : Loc.T("سنجاق کردن", "Pin server");
    public bool IsManual { get; init; }
    public required string DisplayName { get; init; }
    public required string CountryCode { get; init; }
    public required string CountryNameFa { get; init; }
    public bool IsIranTunnel { get; init; }
    public string ProtocolTag { get; init; } = "VLESS";
    public string TransportTag { get; init; } = "tcp";
    public string Address { get; init; } = string.Empty;
    public int Port { get; init; }

    public bool IsTestingPing
    {
        get => _isTestingPing;
        set
        {
            _isTestingPing = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PingText));
            OnPropertyChanged(nameof(PingBrush));
        }
    }

    public int PingMs
    {
        get => _pingMs;
        set
        {
            _pingMs = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PingText));
            OnPropertyChanged(nameof(PingBrush));
        }
    }

    public ServerRouteKind RouteKind
    {
        get => _routeKind;
        set
        {
            if (_routeKind == value) return;
            _routeKind = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RouteTagText));
            OnPropertyChanged(nameof(RouteTagVisibility));
            OnPropertyChanged(nameof(RouteTagBrush));
        }
    }

    public string RouteTagText => _routeKind == ServerRouteKind.Tunnel
        ? Loc.T("تانل", "Tunnel")
        : string.Empty;

    public Visibility RouteTagVisibility => _routeKind == ServerRouteKind.Tunnel ? Visibility.Visible : Visibility.Collapsed;

    public Brush RouteTagBrush => TunnelBrush;

    public string LocalizedCountryName => ServerRemarkParser.GetLocalizedCountryName(CountryCode);

    public string PingText => IsTestingPing ? "⏳ ..." : PingMs > 0 ? $"{PingMs} ms" : PingMs < 0 ? Loc.T("خطا", "Error") : "—";

    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(LocalizedCountryName));
        OnPropertyChanged(nameof(PingText));
        OnPropertyChanged(nameof(RouteTagText));
    }

    public SolidColorBrush PingBrush => IsTestingPing
        ? new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA))
        : PingMs switch
        {
            > 0 and <= 130 => new SolidColorBrush(Color.FromRgb(0x42, 0xE5, 0xC1)),
            > 130 and <= 260 => new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x2E)),
            > 260 or < 0 => new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E)),
            _ => new SolidColorBrush(Color.FromRgb(0x8E, 0x88, 0xA8))
        };

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SubscriptionItemVm : INotifyPropertyChanged
{
    private bool _isActive;
    private int _serverCount;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Url { get; init; }
    public double UsedGb { get; set; }
    public double TotalGb { get; set; }
    public double RemainingGb { get; set; }
    public double UsedPercent { get; set; }
    public SubscriptionQuotaInfo? Quota { get; init; }
    public int? RemainingDays => Quota?.RemainingDays;
    public QuotaWarning Warning => QuotaWarning.Evaluate(Quota, DateTimeOffset.UtcNow);
    public string WarningText => Warning.Message;
    public Visibility WarningVisibility => Warning.Active ? Visibility.Visible : Visibility.Collapsed;
    public bool HasValidQuota { get; set; }
    public double RemainingPercent => Math.Clamp(100 - UsedPercent, 0, 100);

    public int ServerCount
    {
        get => _serverCount;
        set { _serverCount = value; OnPropertyChanged(); OnPropertyChanged(nameof(MetaSummary)); }
    }

    public string MetaSummary => Loc.T($"{ServerCount} سرور", $"{ServerCount} servers")
        + (RemainingDays is > 0
            ? Loc.T($"  •  {RemainingDays} روز", $"  •  {RemainingDays} days")
            : RemainingDays == 0 ? Loc.T("  •  منقضی شده", "  •  Expired") : "");

    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(MetaSummary));
        OnPropertyChanged(nameof(WarningText));
        OnPropertyChanged(nameof(WarningVisibility));
    }

    public string QuotaLabel => $"{RemainingGb:0.#} / {TotalGb:0.#} GB";

    public bool IsActive
    {
        get => _isActive;
        set { _isActive = value; OnPropertyChanged(); }
    }

    public override string ToString() => Name;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ServerGroupTabVm : INotifyPropertyChanged
{
    private bool _isSelected;
    private int _serverCount;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool IsAll { get; init; }
    public bool IsManual { get; init; }
    public bool CanManage => !IsAll && !IsManual;

    public int ServerCount
    {
        get => _serverCount;
        set
        {
            _serverCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LabelWithCount));
        }
    }

    public string LabelWithCount => $"{Name} ({ServerCount})";

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
