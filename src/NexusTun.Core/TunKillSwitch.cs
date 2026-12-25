using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using ServiceLib.Common;

namespace NexusTun.Core;

// This dynamic WFP session belongs to the desktop process, independently of either VPN core.
internal sealed unsafe class TunKillSwitch : IDisposable
{
    private static readonly Guid Packet4 = new("1e5c9fae-8a84-4135-a331-950b54229ecd");
    private static readonly Guid Packet6 = new("a3b3ab6b-3564-488c-9117-f34e82142763");
    private static readonly Guid Connect4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid Interface = new("4cd62a49-59c3-4969-b7f3-bda5d32890a4");
    private static readonly Guid RemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    private static readonly Guid RemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");
    private static readonly Guid Flags = new("632ce23b-5167-435c-86d7-e903684aa80c");
    private static readonly Guid App = new("d78e1e87-8644-4ea5-9437-d809ecefc971");

    private readonly Guid _layer = Guid.NewGuid();
    private nint _engine;
    private ulong _tun4;
    private ulong _tun6;

    public TunKillSwitch(IPAddress server, int port)
    {
        if (server.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || port is < 1 or > 65535)
            throw new ArgumentException("Kill Switch requires an IPv4 server endpoint.");

        var corePaths = new[] { Utils.GetBinPath("xray.exe", "Xray"), Utils.GetBinPath("sing-box.exe", "sing_box") }
            .Where(File.Exists)
            .ToArray();
        if (corePaths.Length == 0)
            throw new FileNotFoundException(AppLanguage.T(
                "فایل‌های اجرایی هسته (xray.exe یا sing-box.exe) برای فعال‌سازی Kill Switch یافت نشدند.",
                "Core binaries (xray.exe or sing-box.exe) were not found for Kill Switch."));

        var session = new Session { Flags = 1, Timeout = 3000 };
        Check(FwpmEngineOpen0(null, 10, 0, ref session, out _engine));
        try
        {
            Transaction(() =>
            {
                var layer = new Sublayer { Key = _layer, Display = new() { Name = "NexusTun TUN Kill Switch" }, Weight = ushort.MaxValue };
                Check(FwpmSubLayerAdd0(_engine, ref layer, 0));
                var address = new Condition(RemoteAddress, 0, new(3, (nint)BinaryPrimitives.ReadUInt32BigEndian(server.GetAddressBytes())));
                foreach (var packetLayer in new[] { Packet4, Packet6 })
                {
                    Add(packetLayer, false, 1, []);
                    Add(packetLayer, true, 14, [new(Flags, 6, new(3, 1))]); // Loopback.
                }
                // The packet filter covers route changes even on previously established flows.
                // ALE narrows the physical endpoint exception to the bundled cores and configured port.
                Add(Packet4, true, 14, [address]);
                Add(Connect4, false, 1, [address]);
                foreach (var path in corePaths)
                {
                    Check(FwpmGetAppIdFromFileName0(path, out var appId));
                    try
                    {
                        Add(Connect4, true, 14, [address, new(RemotePort, 0, new(2, port)), new(App, 0, new(12, appId))]);
                    }
                    finally { FwpmFreeMemory0(ref appId); }
                }
            });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void SetTunnel(NetworkInterface? adapter)
    {
        if (adapter is null && _tun4 == 0 && _tun6 == 0) return;
        ulong next4 = 0, next6 = 0;
        Transaction(() =>
        {
            if (_tun4 != 0) Check(FwpmFilterDeleteById0(_engine, _tun4));
            if (_tun6 != 0) Check(FwpmFilterDeleteById0(_engine, _tun6));
            if (adapter is null) return;

            var id = Guid.Parse(adapter.Id);
            Check(ConvertInterfaceGuidToLuid(ref id, out var luid));
            var condition = new Condition(Interface, 0, new(4, (nint)(&luid)));
            next4 = Add(Packet4, true, 14, [condition]);
            next6 = Add(Packet6, true, 14, [condition]);
        });
        _tun4 = next4;
        _tun6 = next6;
    }

    private ulong Add(Guid layer, bool allow, int weight, ReadOnlySpan<Condition> conditions)
    {
        fixed (Condition* pointer = conditions)
        {
            var filter = new Filter
            {
                Display = new() { Name = allow ? "NexusTun TUN allowance" : "NexusTun TUN block" },
                Layer = layer,
                Sublayer = _layer,
                Weight = new(1, weight),
                ConditionCount = (uint)conditions.Length,
                Conditions = (nint)pointer,
                Action = new() { Type = allow ? 0x1002u : 0x1001u },
            };
            Check(FwpmFilterAdd0(_engine, ref filter, 0, out var id));
            return id;
        }
    }

    private void Transaction(Action change)
    {
        Check(FwpmTransactionBegin0(_engine, 0));
        try
        {
            change();
            Check(FwpmTransactionCommit0(_engine));
        }
        catch
        {
            _ = FwpmTransactionAbort0(_engine);
            throw;
        }
    }

    public void Dispose()
    {
        if (_engine == 0) return;
        var engine = _engine;
        _engine = 0;
        Check(FwpmEngineClose0(engine));
    }

    private static void Check(uint status)
    {
        if (status != 0) throw new Win32Exception(unchecked((int)status), $"WFP operation failed (0x{status:X8}).");
    }

    [StructLayout(LayoutKind.Sequential)] private struct Display
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Description;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Session
    {
        public Guid Key;
        public Display Display;
        public uint Flags, Timeout, Pid;
        public nint Sid, UserName;
        public int KernelMode;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public uint Size; public nint Data; }

    [StructLayout(LayoutKind.Sequential)] private struct Sublayer
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public nint Provider;
        public Blob Data;
        public ushort Weight;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Value(uint type, nint data)
    {
        public readonly uint Type = type;
        public readonly nint Data = data;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Condition(Guid key, uint match, Value value)
    {
        public readonly Guid Key = key;
        public readonly uint Match = match;
        public readonly Value Value = value;
    }

    [StructLayout(LayoutKind.Sequential)] private struct FilterAction { public uint Type; public Guid Key; }

    [StructLayout(LayoutKind.Explicit)] private struct Context
    {
        [FieldOffset(0)] public ulong Raw;
        [FieldOffset(0)] public Guid Key;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Filter
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public nint Provider;
        public Blob Data;
        public Guid Layer, Sublayer;
        public Value Weight;
        public uint ConditionCount;
        public nint Conditions;
        public FilterAction Action;
        public Context Context;
        public nint Reserved;
        public ulong Id;
        public Value EffectiveWeight;
    }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmEngineOpen0(string? server, uint authService, nint identity, ref Session session, out nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerAdd0(nint engine, ref Sublayer layer, nint security);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterAdd0(nint engine, ref Filter filter, nint security, out ulong id);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterDeleteById0(nint engine, ulong id);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionBegin0(nint engine, uint flags);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionCommit0(nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionAbort0(nint engine);
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmGetAppIdFromFileName0(string path, out nint appId);
    [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref nint memory);
    [DllImport("iphlpapi.dll")] private static extern uint ConvertInterfaceGuidToLuid(ref Guid guid, out ulong luid);
}

