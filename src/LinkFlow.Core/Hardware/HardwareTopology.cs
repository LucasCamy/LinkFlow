namespace LinkFlow.Core;

public sealed record HubRuntimeState
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool Connected { get; init; }
    public string Firmware { get; init; } = string.Empty;
    public int DeviceCount { get; init; }
    public DateTimeOffset? LastRpmUtc { get; init; }
    public DateTimeOffset? LastTemperatureUtc { get; init; }
    public string? Error { get; init; }
    public bool? SpeedAccepted { get; init; }
    public bool ProtectionActive { get; init; }
}

public sealed record HubAcquisition(long RpmTick, DateTimeOffset? RpmUtc, long TemperatureTick, DateTimeOffset? TemperatureUtc);
/// <summary>Streams coalesced animation frames independently; acceptance refers to a native write of the selected program.</summary>
public interface IHubRgbStream
{
    void SelectRgbProgram(long version);
}
public interface IMultiHubSource
{
    IReadOnlyList<HubRuntimeState> Hubs { get; }
    HubAcquisition? AcquisitionFor(int channel);
    bool DiscoveryComplete { get; }
    bool RgbPending { get; }
    byte? AcceptedPercentFor(int channel);
}

public sealed record GpuChoice(string Id, string Name, bool Selectable = true);
public interface IGpuSelectionSource
{
    IReadOnlyList<GpuChoice> GpuChoices { get; }
    string? ActiveGpuId { get; }
    bool SelectGpu(string? id);
}
public interface IGpuRgbTarget
{
    void SelectBus(int? bus);
}

public interface IHardwareGpuPreferences
{
    void SetRgbGpuPreference(string? id);
    IReadOnlyList<GpuChoice> RgbGpuChoices { get; }
}
