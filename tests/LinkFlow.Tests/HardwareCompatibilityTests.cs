using System.Text.Json;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;
using LinkFlow.Core.Ipc;

namespace LinkFlow.Tests;

public sealed class HardwareCompatibilityTests
{
    private static EngineSnapshot Snapshot() => new()
    {
        SensorsReady = true, RgbDevicesReady = true, CpuName = "AMD CPU", GpuName = "NVIDIA GPU",
        CpuSensorAvailable = true, CpuTemp = 42, CpuLoad = 0, GpuTemp = 48, GpuLoad = 0,
        GpuFanRpm1 = 0, RamUsage = 30, RamUsedGb = 12, StorageMonitoringActive = false
    };

    private static HardwareCompatibilityDevice Device(HardwareCompatibilityReport report, string id) =>
        Assert.Single(report.Devices, d => d.Id == id);
    private static HardwareCapability Feature(HardwareCompatibilityReport report, string id, string feature) =>
        Assert.Single(Device(report, id).Capabilities, c => c.Id == feature);
    private static HardwareInventoryResult Inventory(params HardwareKind[] kinds) => new(
        kinds.Select(k => new HardwareComponent(k, "Identified " + k, [], [])).ToArray(), []);

    [Fact]
    public void Computer_without_link_hub_keeps_independent_monitoring_and_has_no_link_controls()
    {
        var report = HardwareCompatibility.Build(Snapshot(), Inventory(HardwareKind.Processor, HardwareKind.Graphics));
        Assert.True(Device(report, "cpu").HasMonitoring);
        Assert.True(Device(report, "gpu").HasMonitoring);
        Assert.False(Device(report, "link").HasControl);
        Assert.Equal(HardwareDetectionState.Unknown, Device(report, "link").Detection);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "link", "link.rgb").State);
        Assert.Equal(HardwareCapabilityState.Unsupported, Feature(report, "motherboard", "board.speed").State);
    }

    [Theory]
    [InlineData(true, nameof(HardwareCapabilityState.Available))]
    [InlineData(false, nameof(HardwareCapabilityState.Unavailable))]
    [InlineData(null, nameof(HardwareCapabilityState.Unknown))]
    public void Gpu_speed_control_requires_explicit_provider_evidence_even_with_rpm(bool? evidence, string expected)
    {
        var s = Snapshot();
        s.GpuFanRpm1 = 1500;
        s.GpuFanPercent = 60;
        s.GpuFanControlAvailable = evidence;
        var report = HardwareCompatibility.Build(s, null);
        Assert.Equal(HardwareCapabilityState.Available, Feature(report, "gpu", "gpu.rpm").State);
        Assert.Equal(expected, Feature(report, "gpu", "gpu.speed").State.ToString());
    }

    [Fact]
    public void Identifying_a_model_or_brand_does_not_invent_telemetry_or_rgb_support()
    {
        var s = new EngineSnapshot { SensorsReady = true, RgbDevicesReady = true, CpuName = "AMD CPU", GpuName = "ASUS GPU" };
        var report = HardwareCompatibility.Build(s, Inventory(HardwareKind.Processor, HardwareKind.Graphics, HardwareKind.Motherboard, HardwareKind.Memory));
        Assert.Equal(HardwareDetectionState.Detected, Device(report, "cpu").Detection);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "cpu", "cpu.temp").State);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "gpu-rgb", "gpu.rgb").State);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "memory", "ram.rgb").State);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "motherboard", "board.rgb").State);
    }

    [Theory]
    [InlineData(ReadingValidity.Stale)]
    [InlineData(ReadingValidity.Invalid)]
    [InlineData(ReadingValidity.Unavailable)]
    [InlineData(ReadingValidity.NotSupported)]
    public void Positive_values_with_unusable_acquisition_quality_are_not_available(ReadingValidity validity)
    {
        var s = Snapshot();
        s.TelemetryHealth.Add(new() { Key = "cpu.temp", Validity = validity });
        var report = HardwareCompatibility.Build(s, null);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "cpu", "cpu.temp").State);
        Assert.Equal(HardwareCapabilityState.Available, Feature(report, "cpu", "cpu.load").State);
    }

    [Fact]
    public void Zero_load_and_zero_rpm_are_valid_while_nonfinite_values_are_not()
    {
        var s = Snapshot();
        s.CpuPower = float.NaN;
        s.GpuClockMhz = float.PositiveInfinity;
        var report = HardwareCompatibility.Build(s, null);
        Assert.Equal(HardwareCapabilityState.Available, Feature(report, "cpu", "cpu.load").State);
        Assert.Equal(HardwareCapabilityState.Available, Feature(report, "gpu", "gpu.rpm").State);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "cpu", "cpu.power").State);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "gpu", "gpu.clock").State);
    }

    [Fact]
    public void Disconnected_or_stale_snapshots_do_not_advertise_current_monitoring_or_control()
    {
        var s = Snapshot();
        s.GpuFanControlAvailable = true;
        s.GpuRgbAvailable = true;
        s.HubConnected = true;
        foreach (var report in new[]
        {
            HardwareCompatibility.Build(s, Inventory(HardwareKind.Processor), engineConnected: false),
            HardwareCompatibility.Build(s, Inventory(HardwareKind.Processor), now: s.Timestamp.AddSeconds(6)),
            HardwareCompatibility.Build(s, Inventory(HardwareKind.Processor), now: s.Timestamp.AddSeconds(-1))
        })
        {
            Assert.False(report.EngineCurrent);
            Assert.Equal(0, report.MonitoringCount);
            Assert.Equal(0, report.ControlCount);
            Assert.Equal(HardwareCapabilityState.Available, Feature(report, "cpu", "inventory").State);
        }
    }

    [Fact]
    public void Pending_and_failed_inventory_remain_distinct_without_hiding_engine_evidence()
    {
        var s = Snapshot();
        var pending = HardwareCompatibility.Build(s, null);
        var failed = HardwareCompatibility.Build(s, new([], [HardwareKind.Processor, HardwareKind.Motherboard]));
        Assert.Equal(HardwareCapabilityState.Checking, Feature(pending, "cpu", "inventory").State);
        Assert.Equal(HardwareCapabilityState.Unknown, Feature(failed, "cpu", "inventory").State);
        Assert.Equal(HardwareDetectionState.Unknown, Device(failed, "motherboard").Detection);
        Assert.Equal(HardwareDetectionState.Detected, Device(failed, "cpu").Detection);
        Assert.True(Device(failed, "cpu").HasMonitoring);
    }

    [Fact]
    public void Storage_distinguishes_inactive_collection_from_active_but_missing_metrics()
    {
        var s = Snapshot();
        s.Volumes.Add(new() { Letter = "C:", TotalGb = 1000, FreeGb = 250 });
        var inactive = HardwareCompatibility.Build(s, Inventory(HardwareKind.Storage));
        Assert.Equal(HardwareCapabilityState.Available, Feature(inactive, "storage", "storage.capacity").State);
        Assert.Equal(HardwareCapabilityState.OnDemand, Feature(inactive, "storage", "disk.temp").State);
        Assert.Null(s.Disks); // Projection must not enable collection or mutate its input.
        s.StorageMonitoringActive = true;
        s.Disks = [new() { Index = 0, Name = "Disk", ReadBytesPerSec = 0, ActivityPercent = 0 }];
        var active = HardwareCompatibility.Build(s, null);
        Assert.Equal(HardwareCapabilityState.Available, Feature(active, "storage", "disk.activity").State);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(active, "storage", "disk.temp").State);
        s.StorageMonitoringActive = null;
        s.Disks = null;
        Assert.Equal(HardwareCapabilityState.Unknown, Feature(HardwareCompatibility.Build(s, null), "storage", "disk.temp").State);
    }

    [Fact]
    public void Network_requires_an_adapter_and_storage_requires_usable_metric_evidence()
    {
        var s = Snapshot();
        s.Network = new();
        s.StorageMonitoringActive = true;
        s.Disks = [new() { Index = 0, Name = "Disk", Temperature = 40 }];
        s.TelemetryHealth.Add(new() { Key = "disk:0", Validity = ReadingValidity.Stale });
        var report = HardwareCompatibility.Build(s, null);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "network", "network.traffic").State);
        Assert.Equal(CompatibilityUiText.MissingReading, Feature(report, "network", "network.traffic").Detail);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(report, "storage", "disk.temp").State);
    }

    [Theory]
    [InlineData(LinkDeviceModel.FanRxSeries, true)]
    [InlineData(LinkDeviceModel.LiquidCoolerHSeries, true)]
    [InlineData(LinkDeviceModel.PumpLcd, false)]
    [InlineData(LinkDeviceModel.WaterBlockXc7Series, false)]
    [InlineData(LinkDeviceModel.Unknown, false)]
    public void Link_channels_only_offer_speed_for_catalogued_fans_and_pumps(LinkDeviceModel model, bool controllable)
    {
        var s = Snapshot();
        s.HubConnected = true;
        s.Fans.Add(new() { Key = "device-1", DefaultName = "LINK device", Model = model.ToString(), Rpm = 1200 });
        var report = HardwareCompatibility.Build(s, null);
        Assert.Equal(controllable, Device(report, "link:device-1").HasControl);
        var state = Feature(report, "link:device-1", "link.speed").State;
        if (controllable) Assert.Equal(HardwareCapabilityState.Available, state);
        else Assert.Contains(state, new[] { HardwareCapabilityState.NotApplicable, HardwareCapabilityState.Unsupported });
        s.HubConnected = false;
        Assert.False(Device(HardwareCompatibility.Build(s, null), "link:device-1").HasControl);
    }

    [Fact]
    public void Recognized_modules_without_motors_do_not_raise_attention_for_expected_missing_speed_controls()
    {
        var s = Snapshot();
        s.HubConnected = true;
        s.Fans.Add(new() { Key = "lcd-module", DefaultName = "Pump LCD", Model = nameof(LinkDeviceModel.PumpLcd) });
        var module = Device(HardwareCompatibility.Build(s, null), "link:lcd-module");
        Assert.All(module.Capabilities, c => Assert.Equal(HardwareCapabilityState.NotApplicable, c.State));
        Assert.False(module.NeedsAttention);
    }

    [Fact]
    public void Session_sdk_evidence_is_independent_of_the_service_and_disabled_sdk_is_unconfirmed()
    {
        var s = Snapshot();
        s.PeripheralsRgbAvailable = false;
        var sdk = new PeripheralRgbDiagnosticSnapshot { SyncPeripherals = true, BackendAvailable = true };
        Assert.True(Device(HardwareCompatibility.Build(s, null, localPeripheral: sdk), "peripherals").HasControl);
        var disabled = HardwareCompatibility.Build(s, null, localPeripheral: sdk with { SyncPeripherals = false });
        Assert.Equal(HardwareCapabilityState.Unknown, Feature(disabled, "peripherals", "peripherals.rgb").State);
        var stopped = HardwareCompatibility.Build(s, null, localPeripheral: sdk with { WorkerStopped = true });
        Assert.Equal(HardwareCapabilityState.Unknown, Feature(stopped, "peripherals", "peripherals.rgb").State);
        var unavailable = HardwareCompatibility.Build(s, null, localPeripheral: sdk with { BackendAvailable = false });
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(unavailable, "peripherals", "peripherals.rgb").State);
    }

    [Fact]
    public void Filters_preserve_failed_outputs_as_attention_without_erasing_the_exposed_interface()
    {
        var s = Snapshot();
        s.GpuRgbAvailable = true;
        s.GpuRgbApplied = false;
        var report = HardwareCompatibility.Build(s, null);
        var gpu = Device(report, "gpu-rgb");
        Assert.True(gpu.HasControl);
        Assert.True(gpu.NeedsAttention);
        Assert.True(Feature(report, "gpu-rgb", "gpu.rgb").HasIssue);
        Assert.True(gpu.Matches("NVIDIA", HardwareCompatibilityFilter.Control));
        Assert.False(gpu.Matches("unrelated-device", HardwareCompatibilityFilter.All));
        Assert.True(gpu.Matches("", HardwareCompatibilityFilter.Attention));
        Assert.False(Device(report, "cpu").Matches("", HardwareCompatibilityFilter.Control));
    }

    [Fact]
    public void Report_signature_ignores_metric_fluctuations_but_changes_with_capabilities()
    {
        var s = Snapshot();
        var initial = HardwareCompatibility.Build(s, null);
        s.CpuTemp = 58;
        s.GpuFanRpm1 = 900;
        Assert.Equal(initial.Signature, HardwareCompatibility.Build(s, null).Signature);
        s.GpuFanControlAvailable = true;
        Assert.NotEqual(initial.Signature, HardwareCompatibility.Build(s, null).Signature);
    }

    [Fact]
    public void Rgb_controller_is_not_assigned_to_the_telemetry_gpu_without_a_shared_physical_identity()
    {
        var s = Snapshot();
        s.GpuName = "Monitored GPU from another vendor";
        s.GpuRgbName = "ASUS Aura controller";
        s.GpuRgbAvailable = true;
        var report = HardwareCompatibility.Build(s, Inventory(HardwareKind.Graphics));
        Assert.DoesNotContain(Device(report, "gpu").Capabilities, c => c.Id == "gpu.rgb");
        Assert.Equal("ASUS Aura controller", Device(report, "gpu-rgb").Name);
        Assert.True(Device(report, "gpu-rgb").HasControl);
        Assert.False(Device(report, "gpu").HasControl);
    }

    [Fact]
    public void Optional_snapshot_fields_round_trip_and_older_services_remain_unknown()
    {
        var s = Snapshot();
        s.GpuFanControlAvailable = false;
        var copy = JsonSerializer.Deserialize<EngineSnapshot>(JsonSerializer.Serialize(s, Json.Compact), Json.Compact)!;
        Assert.False(copy.GpuFanControlAvailable);
        Assert.False(copy.StorageMonitoringActive);
        var older = JsonSerializer.Deserialize<EngineSnapshot>("{}", Json.Compact)!;
        Assert.Null(older.GpuFanControlAvailable);
        Assert.Null(older.StorageMonitoringActive);
    }

    [Fact]
    public void Capability_expires_when_sensor_acquisition_stalls()
    {
        using var f = new EngineFixture(configure: o => o.TelemetryFreshnessTimeout = TimeSpan.FromMilliseconds(100));
        EngineFixture.WaitUntil(() => f.Engine.GetSnapshot().GpuFanControlAvailable == true);
        f.Hw.Sensors.ReadGate.Reset();
        try
        {
            EngineFixture.WaitUntil(() => f.Hw.Sensors.IsReadWaiting);
            EngineFixture.WaitUntil(() => f.Engine.GetSnapshot().GpuFanControlAvailable == null);
        }
        finally { f.Hw.Sensors.ReadGate.Set(); }
    }

    [Fact]
    public async Task Provider_capability_changes_reach_the_interface_over_the_real_local_pipe()
    {
        using var f = new EngineFixture();
        string pipe = "LinkFlow.Test.Compatibility." + Guid.NewGuid().ToString("N");
        await using var server = new PipeEngineServer(f.Engine, pipe);
        server.Start();
        using var client = PipeEngineClient.TryConnect(TimeSpan.FromSeconds(15), pipe);
        Assert.NotNull(client);
        client.Start();
        EngineFixture.WaitUntil(() => client.Snapshot?.GpuFanControlAvailable == true);
        f.Hw.Sensors.GpuFanControlAvailable = false;
        EngineFixture.WaitUntil(() => client.Snapshot?.GpuFanControlAvailable == false);
        Assert.Equal(HardwareCapabilityState.Unavailable, Feature(HardwareCompatibility.Build(client.Snapshot!, null), "gpu", "gpu.speed").State);
        f.Hw.Sensors.ThrowOnRead = true;
        EngineFixture.WaitUntil(() => client.Snapshot?.GpuFanControlAvailable == null);
    }
}
