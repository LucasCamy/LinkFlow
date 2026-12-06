namespace LinkFlow.Core;

public enum HardwareAdapterRole { Sensors, FanHub, Lcd, GpuRgb, MotherboardRgb, MemoryRgb, PeripheralsRgb }
public enum HardwareDiscoveryDomain { None, Hid, Graphics, Memory, Logitech }
public enum HardwareAdapterSelectionState { Pending, Selected, NoMatch, DiscoveryUnavailable, MissingDependency, SessionRequired }
[Flags]
public enum HardwareAdapterCapabilities { None = 0, SystemMonitoring = 1, GpuFanControl = 2, FanMonitoring = 4, FanSpeedControl = 8, CoolantMonitoring = 16, Rgb = 32, DisplayFrames = 64 }

/// <summary>A selection decision, not an operational availability or physical-response verdict. No native paths on the wire.</summary>
public sealed record HardwareAdapterSelection
{
    public HardwareAdapterRole Role { get; init; }
    public string? AdapterId { get; init; }
    public string? AdapterName { get; init; }
    public HardwareAdapterSelectionState State { get; init; }
    public string Reason { get; init; } = "not-evaluated";
    public string? TargetId { get; init; }
    public int CandidateCount { get; init; }
    public HardwareAdapterCapabilities Capabilities { get; init; }
    public DateTimeOffset? ObservedAtUtc { get; init; }
}

/// <summary>Owner-process discovery facts. NativeId may contain an HID path and is never added to engine snapshots.</summary>
public sealed record HardwareAdapterTarget(string NativeId, int VendorId, int ProductId, int OutputReportLength = 0,
    int? SubVendorId = null, string? Name = null, int? BusNumber = null);
public sealed record HardwareMemoryIdentity(string Manufacturer, string PartNumber, int MemoryType);
public sealed record HardwareProcessorIdentity(string Manufacturer, string Socket);
public sealed record HardwareUsbIdentifier(int VendorId, int ProductId, int MinimumOutputReportLength = 0);

public sealed record HardwareDiscoverySnapshot
{
    public HardwareDiscoveryDomain Domain { get; init; }
    public bool Succeeded { get; init; } = true;
    public DateTimeOffset ObservedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<HardwareAdapterTarget> Targets { get; init; } = [];
    public IReadOnlyList<HardwareProcessorIdentity> Processors { get; init; } = [];
    public IReadOnlyList<HardwareMemoryIdentity> Memory { get; init; } = [];
    public bool DependencyAvailable { get; init; } = true;
}

public interface IHardwareDiscovery
{
    HardwareDiscoverySnapshot Read(HardwareDiscoveryDomain domain);
}

public sealed record HardwareAdapterMatch(HardwareAdapterSelectionState State, string Reason,
    IReadOnlyList<HardwareAdapterTarget>? Targets = null, int CandidateCount = 0);

/// <summary>Factories run only after a successful match, on the owning hardware lane or a dedicated hub worker.</summary>
public sealed record HardwareAdapterRegistration(string Id, string Name, HardwareAdapterRole Role,
    HardwareDiscoveryDomain Domain, int Priority, Func<HardwareDiscoverySnapshot, HardwareAdapterMatch> Match,
    Func<HardwareAdapterTarget?, object> Create)
{
    public IReadOnlyList<HardwareUsbIdentifier> UsbIdentifiers { get; init; } = [];
    public HardwareAdapterCapabilities Capabilities { get; init; } = Role switch
    {
        HardwareAdapterRole.Sensors => HardwareAdapterCapabilities.SystemMonitoring | HardwareAdapterCapabilities.GpuFanControl,
        HardwareAdapterRole.FanHub => HardwareAdapterCapabilities.FanMonitoring | HardwareAdapterCapabilities.FanSpeedControl | HardwareAdapterCapabilities.CoolantMonitoring | HardwareAdapterCapabilities.Rgb,
        HardwareAdapterRole.Lcd => HardwareAdapterCapabilities.DisplayFrames,
        _ => HardwareAdapterCapabilities.Rgb
    };
}

public interface IHardwareAdapterSelectionProvider
{
    IReadOnlyList<HardwareAdapterSelection> AdapterSelections { get; }
    void InvalidateDiscovery();
}

/// <summary>Interactive SDK extension; keeps resend/cancellation on the already-owned bridge thread.</summary>
public interface IInteractiveRgbDevice : IRgbDevice
{
    (byte R, byte G, byte B, byte Brightness)? Resend(
        Func<(byte R, byte G, byte B, byte Brightness)?> readColor, Action<int, int> onAttempt);
    void Disconnect();
}
