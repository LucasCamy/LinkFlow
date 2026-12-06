using LinkFlow.App.Resources;
using LinkFlow.App.ViewModels;
using LinkFlow.Core;

namespace LinkFlow.App.Services;

internal enum HardwareCapabilityKind { Inventory, Monitoring, Control }
internal enum HardwareCapabilityState { Available, Unavailable, Unsupported, NotApplicable, Checking, OnDemand, Unknown }
internal enum HardwareDetectionState { Detected, NotDetected, Unknown, Checking }
internal enum HardwareCompatibilityFilter { All, Control, Attention }

internal sealed record HardwareCapability(string Id, string Name, HardwareCapabilityKind Kind,
    HardwareCapabilityState State, string Detail, bool HasIssue = false)
{
    public string StateLabel => HasIssue ? CompatibilityUiText.OutputFailed : State switch
    {
        HardwareCapabilityState.Available => CompatibilityUiText.Available,
        HardwareCapabilityState.Unavailable => CompatibilityUiText.Unavailable,
        HardwareCapabilityState.Unsupported => CompatibilityUiText.Unsupported,
        HardwareCapabilityState.NotApplicable => CompatibilityUiText.NotApplicable,
        HardwareCapabilityState.Checking => CompatibilityUiText.Checking,
        HardwareCapabilityState.OnDemand => CompatibilityUiText.OnDemand,
        _ => CompatibilityUiText.Unknown
    };
    public string Color => HasIssue ? "#F59E0B" : State switch
    {
        HardwareCapabilityState.Available => "#10B981",
        HardwareCapabilityState.Unavailable => "#F59E0B",
        HardwareCapabilityState.Checking or HardwareCapabilityState.OnDemand => "#60A5FA",
        _ => "#94A3B8"
    };
    public bool ShowDetail => HasIssue || State != HardwareCapabilityState.Available || Kind == HardwareCapabilityKind.Control;
}

internal sealed record HardwareCompatibilityDevice(string Id, string Name, string Category, string Icon,
    string Source, HardwareDetectionState Detection, IReadOnlyList<HardwareCapability> Capabilities, string? Note = null)
{
    public string DetectionLabel => Detection switch
    {
        HardwareDetectionState.Detected => CompatibilityUiText.Detected,
        HardwareDetectionState.NotDetected => CompatibilityUiText.NotDetected,
        HardwareDetectionState.Checking => CompatibilityUiText.Checking,
        _ => CompatibilityUiText.DetectionUnknown
    };
    public bool HasMonitoring => Capabilities.Any(c => c.Kind == HardwareCapabilityKind.Monitoring && c.State == HardwareCapabilityState.Available);
    public bool HasControl => Capabilities.Any(c => c.Kind == HardwareCapabilityKind.Control && c.State == HardwareCapabilityState.Available);
    public bool NeedsAttention => Capabilities.Any(c => c.HasIssue || c.State is HardwareCapabilityState.Unavailable or HardwareCapabilityState.Unknown ||
        c.State == HardwareCapabilityState.Unsupported && Detection == HardwareDetectionState.Detected);
    public bool Matches(string search, HardwareCompatibilityFilter filter) =>
        (filter != HardwareCompatibilityFilter.Control || HasControl) &&
        (filter != HardwareCompatibilityFilter.Attention || NeedsAttention) &&
        (string.IsNullOrWhiteSpace(search) || string.Join(" ", new[] { Name, Category, Source, Note, DetectionLabel }
            .Concat(Capabilities.SelectMany(c => new[] { c.Name, c.StateLabel, c.Detail })))
            .Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase));
}

internal sealed record HardwareCompatibilityReport(IReadOnlyList<HardwareCompatibilityDevice> Devices, bool EngineCurrent)
{
    public int DetectedCount => Devices.Count(d => d.Detection == HardwareDetectionState.Detected);
    public int MonitoringCount => Devices.Count(d => d.HasMonitoring);
    public int ControlCount => Devices.Count(d => d.HasControl);
    // Stable across identical snapshots: no RPM values, wall-clock ages or acquisition timestamps in the visual tree.
    public string Signature => System.Text.Json.JsonSerializer.Serialize(Devices, Json.Compact);
}

/// <summary>
/// Pure projection of existing observations. Does not enumerate hardware, open providers, change demand or send commands.
/// Inventory identity, live readings and provider control interfaces remain independent evidence.
/// </summary>
internal static class HardwareCompatibility
{
    internal static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromSeconds(5);
    internal static bool IsCurrent(EngineSnapshot snapshot, bool connected) => connected &&
        DateTime.Now - snapshot.Timestamp is var age && age >= TimeSpan.Zero && age <= SnapshotMaxAge;

    public static HardwareCompatibilityReport Build(EngineSnapshot s, HardwareInventoryResult? inventory,
        bool engineConnected = true, PeripheralRgbDiagnosticSnapshot? localPeripheral = null,
        DateTime? now = null)
    {
        var age = (now ?? DateTime.Now) - s.Timestamp;
        bool current = engineConnected && age <= SnapshotMaxAge && age >= TimeSpan.Zero;
        var devices = new List<HardwareCompatibilityDevice>();

        HardwareComponent? Part(HardwareKind kind) => inventory?.Unavailable.Contains(kind) != true
            ? inventory?.Components.FirstOrDefault(c => c.Kind == kind) : null;
        HardwareDetectionState Detection(HardwareKind kind, bool observed = false) => observed || Part(kind) != null
            ? HardwareDetectionState.Detected : inventory == null ? HardwareDetectionState.Checking
            : inventory.Unavailable.Contains(kind) ? HardwareDetectionState.Unknown : HardwareDetectionState.NotDetected;
        string Name(HardwareKind kind, string? observed, string fallback) =>
            !string.IsNullOrWhiteSpace(observed) ? observed : Part(kind)?.Name ?? fallback;
        HardwareCapability Identify(HardwareKind kind) => new("inventory", CompatibilityUiText.Inventory, HardwareCapabilityKind.Inventory,
            Part(kind) != null ? HardwareCapabilityState.Available : inventory == null ? HardwareCapabilityState.Checking
            : inventory.Unavailable.Contains(kind) ? HardwareCapabilityState.Unknown : HardwareCapabilityState.Unavailable,
            Part(kind) != null ? CompatibilityUiText.InventoryOnly : inventory == null || inventory.Unavailable.Contains(kind)
                ? CompatibilityUiText.InventoryUnknown : CompatibilityUiText.InventoryAbsent);

        HardwareCapability Read(string id, string label, params (string Key, float? Value)[] readings)
        {
            if (!current) return new(id, label, HardwareCapabilityKind.Monitoring, HardwareCapabilityState.Unknown, CompatibilityUiText.EngineMissing);
            var health = readings.Select(r => s.TelemetryHealth.FirstOrDefault(h => h.Key == r.Key)).ToArray();
            bool available = readings.Select((r, i) => r.Value is { } v && float.IsFinite(v) &&
                (health[i] == null || health[i]!.Validity == ReadingValidity.Fresh)).Any(v => v);
            bool expired = health.Any(h => h?.Validity is ReadingValidity.Stale or ReadingValidity.Invalid);
            return new(id, label, HardwareCapabilityKind.Monitoring, available ? HardwareCapabilityState.Available
                : !s.SensorsReady ? HardwareCapabilityState.Checking : HardwareCapabilityState.Unavailable,
                available ? CompatibilityUiText.FreshReading : !s.SensorsReady ? CompatibilityUiText.ProviderChecking
                : expired ? CompatibilityUiText.ExpiredReading : CompatibilityUiText.MissingReading);
        }

        HardwareCapability Control(string id, string label, bool? available, bool ready, string detail, bool? accepted = null)
        {
            var state = !current ? HardwareCapabilityState.Unknown : !ready ? HardwareCapabilityState.Checking
                : available == true ? HardwareCapabilityState.Available : available == false ? HardwareCapabilityState.Unavailable
                : HardwareCapabilityState.Unknown;
            return new(id, label, HardwareCapabilityKind.Control, state,
                !current ? CompatibilityUiText.EngineMissing : !ready ? CompatibilityUiText.ProviderChecking
                : accepted == false && available == true ? CompatibilityUiText.ControlRejected + " " + detail : detail,
                current && ready && available == true && accepted == false);
        }

        devices.Add(new("cpu", Name(HardwareKind.Processor, s.CpuName, Strings.Dash_Cpu), Strings.Dash_Cpu, "\uE950",
            "Windows · LibreHardwareMonitor", Detection(HardwareKind.Processor, !string.IsNullOrWhiteSpace(s.CpuName)),
            [Identify(HardwareKind.Processor), Read("cpu.temp", CompatibilityUiText.Temperature, ("cpu.temp", s.CpuSensorAvailable ? s.CpuTemp : null)),
             Read("cpu.load", CompatibilityUiText.Load, ("cpu.load", s.CpuLoad)),
             Read("cpu.power", CompatibilityUiText.Power, ("cpu.power", s.CpuPower)),
             Read("cpu.clock", CompatibilityUiText.Clock, ("cpu.clock", s.CpuClockMhz))], CompatibilityUiText.ServicePermissions));

        devices.Add(new("gpu", Name(HardwareKind.Graphics, s.GpuName, Strings.Dash_Gpu), Strings.Dash_Gpu, "\uE7F4",
            "Windows · LibreHardwareMonitor", Detection(HardwareKind.Graphics, !string.IsNullOrWhiteSpace(s.GpuName)),
            [Identify(HardwareKind.Graphics), Read("gpu.temp", CompatibilityUiText.Temperature, ("gpu.temp", s.GpuTemp)),
             Read("gpu.load", CompatibilityUiText.Load, ("gpu.load", s.GpuLoad)),
             Read("gpu.power", CompatibilityUiText.Power, ("gpu.power", s.GpuPower)),
             Read("gpu.clock", CompatibilityUiText.Clock, ("gpu.clock", s.GpuClockMhz)),
             Read("gpu.vram", CompatibilityUiText.Vram, ("gpu.vram_used", s.GpuVramUsedGb)),
             Read("gpu.rpm", CompatibilityUiText.FanReadings, ("gpu.fan1", s.GpuFanRpm1), ("gpu.fan2", s.GpuFanRpm2)),
             Control("gpu.speed", CompatibilityUiText.FanControl, s.GpuFanControlAvailable, s.SensorsReady,
                 s.GpuFanControlAvailable == true ? CompatibilityUiText.GpuControl : s.GpuFanControlAvailable == false
                     ? CompatibilityUiText.GpuNoControl : CompatibilityUiText.GpuControlUnknown)],
            CompatibilityUiText.GpuScope));

        // Telemetry and Aura choose their own adapters. Without a shared physical identity, never assign Aura to the monitored GPU.
        devices.Add(new("gpu-rgb", string.IsNullOrWhiteSpace(s.GpuRgbName) ? "ASUS/NVIDIA Aura" : s.GpuRgbName,
            CompatibilityUiText.GpuRgb, "\uE790", "ASUS/NVIDIA Aura I2C",
            s.GpuRgbAvailable || s.GpuRgbControl?.AdapterObservation == RgbAdapterObservation.Present
                ? HardwareDetectionState.Detected : HardwareDetectionState.Unknown,
            [Control("gpu.rgb", CompatibilityUiText.Rgb, s.GpuRgbAvailable,
                s.RgbDevicesReady && s.GpuRgbControl?.Initializing != true,
                CompatibilityUiText.GpuRgbScope + Diagnostic(s.GpuRgbDiagnosticText, s.GpuRgbDiagnostic), s.GpuRgbApplied)],
            CompatibilityUiText.GpuRgbIdentity));

        devices.Add(new("memory", Name(HardwareKind.Memory, null, Strings.Dash_Memory), Strings.Dash_Memory, "\uE964",
            "Windows · LibreHardwareMonitor · Corsair DDR5/AM5", Detection(HardwareKind.Memory, s.RamTotalGb > 0),
            [Identify(HardwareKind.Memory), Read("ram.usage", CompatibilityUiText.MemoryUsage, ("ram.usage", s.RamUsage), ("ram.used", s.RamUsedGb)),
             Control("ram.rgb", CompatibilityUiText.Rgb, s.RamRgbAvailable, s.RgbDevicesReady, CompatibilityUiText.RamRgbScope)]));

        devices.Add(new("motherboard", Name(HardwareKind.Motherboard, null, Strings.Hw_CatMotherboard), Strings.Hw_CatMotherboard, "\uE7F8",
            "Windows · MSI Mystic Light HID", Detection(HardwareKind.Motherboard, s.MotherboardRgbAvailable),
            [Identify(HardwareKind.Motherboard), new("board.speed", CompatibilityUiText.FanControl, HardwareCapabilityKind.Control,
                HardwareCapabilityState.Unsupported, CompatibilityUiText.BoardFanScope),
             Control("board.rgb", CompatibilityUiText.Rgb, s.MotherboardRgbAvailable, s.RgbDevicesReady, CompatibilityUiText.BoardRgbScope)]));

        var diskReadings = s.Disks ?? [];
        HardwareCapability DiskMetric(string id, string label, Func<DiskIoState, bool> hasMetric)
        {
            bool available = diskReadings.Any(d => hasMetric(d) &&
                s.TelemetryHealth.FirstOrDefault(h => h.Key == $"disk:{d.Index}")?.Validity is null or ReadingValidity.Fresh);
            var state = !current ? HardwareCapabilityState.Unknown : available ? HardwareCapabilityState.Available
                : s.StorageMonitoringActive == false ? HardwareCapabilityState.OnDemand
                : s.StorageMonitoringActive == null ? HardwareCapabilityState.Unknown
                : !s.SensorsReady ? HardwareCapabilityState.Checking : HardwareCapabilityState.Unavailable;
            return new(id, label, HardwareCapabilityKind.Monitoring, state, !current ? CompatibilityUiText.EngineMissing
                : state == HardwareCapabilityState.OnDemand ? CompatibilityUiText.DiskDemand
                : available ? CompatibilityUiText.FreshReading : CompatibilityUiText.MissingReading);
        }
        bool capacityAvailable = s.Volumes.Any(v => double.IsFinite(v.TotalGb) && double.IsFinite(v.FreeGb) &&
            v.TotalGb > 0 && v.FreeGb >= 0 && v.FreeGb <= v.TotalGb &&
            s.TelemetryHealth.FirstOrDefault(h => h.Key == $"vol:{v.Letter}")?.Validity is null or ReadingValidity.Fresh);
        var capacity = new HardwareCapability("storage.capacity", CompatibilityUiText.Capacity, HardwareCapabilityKind.Monitoring,
            !current ? HardwareCapabilityState.Unknown : capacityAvailable ? HardwareCapabilityState.Available : HardwareCapabilityState.Unavailable,
            !current ? CompatibilityUiText.EngineMissing : capacityAvailable ? CompatibilityUiText.FreshReading : CompatibilityUiText.MissingReading);
        devices.Add(new("storage", Name(HardwareKind.Storage, null, Strings.Dash_Storage), Strings.Dash_Storage, "\uEDA2",
            "Windows · LibreHardwareMonitor", Detection(HardwareKind.Storage, s.Volumes.Count > 0 || diskReadings.Count > 0),
            [Identify(HardwareKind.Storage), capacity,
             DiskMetric("disk.activity", CompatibilityUiText.DiskActivity, d => Finite(d.ActivityPercent) || Finite(d.ReadBytesPerSec) || Finite(d.WriteBytesPerSec)),
             DiskMetric("disk.temp", CompatibilityUiText.Temperature, d => Finite(d.Temperature))]));

        bool networkAvailable = s.Network is { Adapter.Length: > 0 } && double.IsFinite(s.Network.DownBytesPerSec) && double.IsFinite(s.Network.UpBytesPerSec) &&
            s.Network.DownBytesPerSec >= 0 && s.Network.UpBytesPerSec >= 0 &&
            s.TelemetryHealth.FirstOrDefault(h => h.Key == "network")?.Validity is null or ReadingValidity.Fresh;
        var network = new HardwareCapability("network.traffic", CompatibilityUiText.NetworkTraffic, HardwareCapabilityKind.Monitoring,
            !current ? HardwareCapabilityState.Unknown : networkAvailable ? HardwareCapabilityState.Available : HardwareCapabilityState.Unavailable,
            !current ? CompatibilityUiText.EngineMissing : networkAvailable ? CompatibilityUiText.FreshReading : CompatibilityUiText.MissingReading);
        devices.Add(new("network", Name(HardwareKind.Network, s.Network?.Adapter, Strings.Dash_Network), Strings.Dash_Network, "\uE968",
            "Windows", Detection(HardwareKind.Network, s.Network != null), [Identify(HardwareKind.Network), network]));

        devices.Add(new("link", CompatibilityUiText.Hub, "Corsair iCUE LINK", "\uEC4A", "Corsair iCUE LINK HID",
            s.HubConnected ? HardwareDetectionState.Detected : HardwareDetectionState.Unknown,
            [Read("link.coolant", CompatibilityUiText.Coolant, ("coolant.temp", s.HubConnected ? s.CoolantTemp : null)),
             Control("link.rgb", CompatibilityUiText.Rgb, s.HubConnected, true,
                 s.HubConnected ? CompatibilityUiText.HubScope : CompatibilityUiText.HubMissing)], CompatibilityUiText.HubScope));

        // Only catalogued fan/pump roles declare speed control. Unknown devices and LCD modules remain explicit.
        foreach (var fan in s.Fans)
        {
            bool fanConnected = s.HubConnected && (fan.HubId == null || s.Hubs.Any(h => h.Id == fan.HubId && h.Connected &&
                h.LastRpmUtc is { } at && DateTimeOffset.UtcNow - at < TimeSpan.FromSeconds(5)));
            var role = LinkDeviceCatalog.RoleOf(fan.Model);
            bool speed = role is LinkDeviceRole.Fan or LinkDeviceRole.Pump;
            var noSpeedState = role == LinkDeviceRole.Module ? HardwareCapabilityState.NotApplicable : HardwareCapabilityState.Unsupported;
            var rpm = speed ? Read("link.rpm", CompatibilityUiText.FanReadings,
                ($"fan:{fan.Key}", fanConnected && fan.RpmAvailable && fan.RpmValidity == ReadingValidity.Fresh ? fan.Rpm : null))
                : new HardwareCapability("link.rpm", CompatibilityUiText.FanReadings, HardwareCapabilityKind.Monitoring,
                    noSpeedState, CompatibilityUiText.ModuleNoSpeed);
            devices.Add(new("link:" + fan.Key, fan.DefaultName, "Corsair iCUE LINK", "\uEC4A", "Corsair iCUE LINK HID",
                fanConnected ? HardwareDetectionState.Detected : HardwareDetectionState.Unknown,
                [rpm, speed ? Control("link.speed", CompatibilityUiText.FanControl, fanConnected, true, CompatibilityUiText.HubScope)
                    : new("link.speed", CompatibilityUiText.FanControl, HardwareCapabilityKind.Control,
                        noSpeedState, CompatibilityUiText.ModuleNoSpeed)]));
        }

        devices.Add(new("lcd", "Corsair iCUE LINK LCD", Strings.Hw_CatLcd, "\uE7F4", "Corsair LCD HID",
            s.LcdConnected ? HardwareDetectionState.Detected : HardwareDetectionState.Unknown,
            [Control("lcd.display", CompatibilityUiText.Display, s.LcdConnected, true, CompatibilityUiText.LcdScope)]));

        // The interactive SDK is authoritative in service mode. The service cannot certify the user's G HUB session.
        bool? peripherals = localPeripheral != null
            ? localPeripheral.SyncPeripherals && !localPeripheral.WorkerStopped ? localPeripheral.BackendAvailable : null
            : s.PeripheralsRgbAvailable ? true : null;
        string peripheralDetail = CompatibilityUiText.LogitechScope;
        if (peripherals == null) peripheralDetail = CompatibilityUiText.LogitechSession + " " + peripheralDetail;
        if (localPeripheral?.SyncPeripherals == false) peripheralDetail = CompatibilityUiText.LogitechDisabled + " " + peripheralDetail;
        else if (localPeripheral is { HasIssue: true, StatusText: { } status }) peripheralDetail += " " + status;
        devices.Add(new("peripherals", Name(HardwareKind.Peripherals, null, Strings.Hw_CatPeripherals), Strings.Hw_CatPeripherals, "\uE765",
            "Windows · Logitech G HUB (LIGHTSYNC)", Detection(HardwareKind.Peripherals),
            [Identify(HardwareKind.Peripherals), Control("peripherals.rgb", CompatibilityUiText.Rgb, peripherals,
                localPeripheral != null || s.RgbDevicesReady, peripheralDetail,
                localPeripheral != null ? localPeripheral.LastCompleted?.SdkAccepted : s.PeripheralsRgbApplied)]));

        foreach (var kind in new[] { HardwareKind.Audio, HardwareKind.Monitor, HardwareKind.OperatingSystem })
        {
            if (inventory == null) continue;
            string category = HardwareVisuals.Title(kind);
            devices.Add(new("inventory:" + kind, Name(kind, null, category), category, "\uE7F8", "Windows",
                Detection(kind), [Identify(kind)]));
        }

        var selections = s.AdapterSelections.GroupBy(a => a.Role).ToDictionary(g => g.Key, g => g.Last());
        if (localPeripheral?.AdapterSelection is { } sessionSelection) selections[HardwareAdapterRole.PeripheralsRgb] = sessionSelection;
        devices = devices.Select(device =>
        {
            HardwareAdapterRole[] roles = device.Id switch
            {
                "cpu" or "gpu" => [HardwareAdapterRole.Sensors],
                "memory" => [HardwareAdapterRole.MemoryRgb],
                "motherboard" => [HardwareAdapterRole.MotherboardRgb],
                "gpu-rgb" => [HardwareAdapterRole.GpuRgb],
                "link" => [HardwareAdapterRole.FanHub],
                "lcd" => [HardwareAdapterRole.Lcd],
                "peripherals" => [HardwareAdapterRole.PeripheralsRgb],
                _ => []
            };
            var evidence = roles.Where(selections.ContainsKey).Select(r => selections[r]).ToArray();
            if (evidence.Length == 0) return device;
            var capabilities = device.Capabilities.Select(capability =>
            {
                if (!current || capability.Kind != HardwareCapabilityKind.Control || capability.State == HardwareCapabilityState.Available || capability.State == HardwareCapabilityState.Unsupported)
                    return capability;
                var decision = evidence.First();
                var state = decision.State switch
                {
                    HardwareAdapterSelectionState.NoMatch when decision.Reason == "manual-gpu-unavailable" => HardwareCapabilityState.Unavailable,
                    HardwareAdapterSelectionState.NoMatch => HardwareCapabilityState.Unsupported,
                    HardwareAdapterSelectionState.DiscoveryUnavailable or HardwareAdapterSelectionState.SessionRequired => HardwareCapabilityState.Unknown,
                    HardwareAdapterSelectionState.MissingDependency => HardwareCapabilityState.Unavailable,
                    HardwareAdapterSelectionState.Pending => HardwareCapabilityState.Checking,
                    _ => capability.State
                };
                return capability with { State = state };
            }).ToArray();
            string note = string.Join(" ", new[] { device.Note }.Concat(evidence.Select(CompatibilityUiText.AdapterDecision)).Where(n => !string.IsNullOrWhiteSpace(n)));
            return device with { Capabilities = capabilities, Note = note };
        }).ToList();
        return new(devices, current);
    }

    private static bool Finite(float? value) => value is { } v && float.IsFinite(v);
    private static string Diagnostic(EngineText? text, string? fallback) => fallback == null ? string.Empty
        : " " + EngineTextUi.Localize(text, fallback);
}
