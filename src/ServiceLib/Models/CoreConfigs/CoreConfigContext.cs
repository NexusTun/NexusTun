namespace ServiceLib.Models.CoreConfigs;

public sealed record SplitTunnelSpec(
    bool IsExclude,
    string[] ProcessNames,
    string[] ProcessPaths,
    string[] ProcessPathRegexes)
{
    public bool HasEntries => ProcessNames.Length > 0 || ProcessPaths.Length > 0 || ProcessPathRegexes.Length > 0;
}

public sealed record BackgroundBlockSpec(
    string[] ProcessNames,
    string[] DomainSuffixes)
{
    public bool HasEntries => ProcessNames.Length > 0 || DomainSuffixes.Length > 0;
}

public record CoreConfigContext
{
    public SplitTunnelSpec? SplitTunnel { get; set; }
    public BackgroundBlockSpec? BackgroundBlock { get; set; }
    public required ProfileItem Node { get; init; }
    public required ECoreType RunCoreType { get; init; }
    public RoutingItem? RoutingItem { get; init; }
    public DNSItem? RawDnsItem { get; init; }
    public SimpleDNSItem SimpleDnsItem { get; init; } = new();
    public Dictionary<string, ProfileItem> AllProxiesMap { get; init; } = new();
    public Config AppConfig { get; init; } = new();
    public FullConfigTemplateItem? FullConfigTemplate { get; init; } = new();

    public Dictionary<string, string> CustomOutboundContent { get; init; } = new();

    // Test ServerTestItem Map
    public Dictionary<string, string> ServerTestItemMap { get; init; } = new();

    // TUN Compatibility
    public bool IsTunEnabled { get; init; } = false;
    public HashSet<string> ProtectDomainList { get; init; } = [];
    // Typically, it is the core of the outbound chain
    public HashSet<ECoreType> ProtectCoreTypeList { get; init; } = [];

    public bool IsWindows { get; init; }
    public bool IsMacOS { get; init; }
    public bool IsLinux { get; init; }

    // Defaults to true so that a context built without this flag keeps routing IPv6 into the
    // tunnel; only a positive detection of the host having no global IPv6 address turns it off.
    public bool HasGlobalIPv6Address { get; init; } = true;

    // Generation Context
    public Dictionary<object, string> CustomOutboundMap { get; init; } = new();
}
