using System.IO;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using LinkFlow.Core.Ipc;

namespace LinkFlow.Tests;

public sealed class GpuSelectionTests
{
    private sealed class Settings : ISettings
    {
        public bool Contains(string name) => false;
        public string GetValue(string name, string value) => value;
        public void SetValue(string name, string value) { }
        public void Remove(string name) { }
    }
    private sealed class Control : IControl
    {
        public readonly List<string> Calls = [];
        public bool FailRestore;
        public Identifier Identifier => new("test-control");
        public ISensor Sensor => null!;
        public ControlMode ControlMode => ControlMode.Default;
        public float MinSoftwareValue => 0;
        public float MaxSoftwareValue => 100;
        public float SoftwareValue => 55;
        public void SetDefault() { Calls.Add("auto"); if (FailRestore) throw new IOException("restore"); }
        public void SetSoftware(float value) => Calls.Add("manual:" + value);
    }
    private sealed class Sensor(IHardware hardware, IControl? control, SensorType type) : ISensor
    {
        public IControl Control => control!;
        public IHardware Hardware => hardware;
        public Identifier Identifier => new("test-sensor");
        public int Index => 0;
        public bool IsDefaultHidden => false;
        public float? Min => null;
        public float? Max => null;
        public string Name { get; set; } = "GPU Fan";
        public IReadOnlyList<IParameter> Parameters => [];
        public SensorType SensorType => type;
        public float? Value => type == SensorType.Fan ? 1450 : 55;
        public IEnumerable<SensorValue> Values => [];
        public TimeSpan ValuesTimeWindow { get; set; }
        public void ResetMin() { }
        public void ResetMax() { }
        public void ClearValues() { }
        public void Accept(IVisitor visitor) { }
        public void Traverse(IVisitor visitor) { }
    }
    private sealed class Gpu(string name, string? identity, HardwareType type = HardwareType.GpuNvidia)
        : Hardware(name, new Identifier("managed-gpu", Guid.NewGuid().ToString("N")), new Settings())
    {
        public string? DeviceId => identity;
        public readonly Control Fan = new();
        public int Updates;
        public override HardwareType HardwareType => type;
        public void AddSensors() { ActivateSensor(new Sensor(this, Fan, SensorType.Control)); ActivateSensor(new Sensor(this, null, SensorType.Fan)); }
        public override void Update() => Updates++;
    }

    [Fact]
    public void Manual_sensor_selection_uses_physical_identity_and_restores_the_previous_gpu_first()
    {
        var first = new Gpu("Mesma GPU", "PCI\\first"); var second = new Gpu("Mesma GPU", "PCI\\second");
        first.AddSensors(); second.AddSensors();
        using var monitor = new HardwareMonitor(null, first, null, [second, first]);
        Assert.Equal(2, monitor.GpuChoices.Count);
        Assert.True(monitor.SelectGpu(GpuIdentity.For(first)));
        Assert.True(monitor.SetGpuFanSpeed(62));
        Assert.True(monitor.SelectGpu(GpuIdentity.For(second)));
        Assert.Equal(new[] { "manual:62", "auto" }, first.Fan.Calls);
        Assert.Empty(second.Fan.Calls);
        Assert.True(monitor.SetGpuFanSpeed(71));
        Assert.Equal(new[] { "manual:71" }, second.Fan.Calls);
        var read = monitor.Read(); Assert.Equal(GpuIdentity.For(second), read.ActiveGpuId);
        Assert.Equal(0, first.Updates); Assert.Equal(1, second.Updates);
        var recreated = new Gpu("Nome novo", "pci\\SECOND");
        Assert.Equal(GpuIdentity.For(second), GpuIdentity.For(recreated));
    }

    [Fact]
    public void Missing_manual_gpu_never_falls_back_to_another_installed_gpu()
    {
        var gpu = new Gpu("NVIDIA", "PCI\\first"); gpu.AddSensors();
        using var monitor = new HardwareMonitor(null, gpu);
        Assert.False(monitor.SelectGpu(new string('F', 24)));
        var read = monitor.Read(); Assert.Null(read.GpuName); Assert.Null(read.ActiveGpuId); Assert.Null(read.GpuFanRpm1);
        Assert.False(monitor.SetGpuFanSpeed(90));
        Assert.True(monitor.SelectGpu(null)); Assert.Equal("NVIDIA", monitor.Read().GpuName);
    }

    [Fact]
    public void Failed_restore_does_not_apply_policy_to_the_new_gpu_and_can_recover()
    {
        var a = new Gpu("A", "A"); var b = new Gpu("B", "B"); a.AddSensors(); b.AddSensors();
        using var monitor = new HardwareMonitor(null, a, null, [a, b]);
        a.Fan.FailRestore = true;
        Assert.False(monitor.SelectGpu(GpuIdentity.For(b))); Assert.Null(monitor.Read().GpuName); Assert.Empty(b.Fan.Calls);
        a.Fan.FailRestore = false;
        Assert.True(monitor.SelectGpu(GpuIdentity.For(b))); Assert.Equal("B", monitor.Read().GpuName);
    }

    [Fact]
    public void Duplicate_or_missing_sensor_identities_cannot_be_selected_manually()
    {
        var a = new Gpu("A", "duplicate"); var b = new Gpu("B", "duplicate"); var c = new Gpu("C", null);
        using var monitor = new HardwareMonitor(null, a, null, [a, b, c]);
        Assert.Empty(monitor.GpuChoices);
        Assert.False(monitor.SelectGpu(GpuIdentity.For(a)));
        Assert.True(monitor.SelectGpu(null));
    }

    [Fact]
    public void Preferences_survive_serialization_and_are_independent_of_fan_profiles()
    {
        var config = new ControlConfig { SensorGpuId = new string('a', 24), RgbGpuId = new string('b', 24) };
        config.Normalize();
        var copy = JsonSerializer.Deserialize<ControlConfig>(JsonSerializer.Serialize(config, Json.Compact), Json.Compact)!;
        Assert.Equal(new string('A', 24), copy.SensorGpuId); Assert.Equal(new string('B', 24), copy.RgbGpuId);
        var profile = FanProfile.Capture("teste", config); copy.SensorGpuId = new string('C', 24); profile.ApplyTo(copy);
        Assert.Equal(new string('C', 24), copy.SensorGpuId); Assert.Equal(config.RgbGpuId, copy.RgbGpuId);
        Assert.Null(JsonSerializer.Deserialize<ControlConfig>("{}", Json.Compact)!.SensorGpuId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("PCI\\unsafe")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public void Invalid_preferences_are_rejected_before_saving(string id) =>
        Assert.Throws<InvalidDataException>(() => new ControlConfig { SensorGpuId = id }.Normalize());

    [Fact]
    public void Old_clients_cannot_erase_the_machine_preferences()
    {
        using var fixture = new EngineFixture();
        fixture.Engine.UpdateConfig(c => c.SensorGpuId = new string('A', 24));
        var old = fixture.Engine.GetConfig(); old.SchemaVersion = 2; old.SensorGpuId = null;
        var receipt = fixture.Engine.ExecuteCommand(new() { Kind = PipeProtocol.SetConfig, ExpectedRevision = old.Revision, Config = old });
        Assert.Equal(CommandState.Rejected, receipt.State); Assert.Equal(new string('A', 24), fixture.Engine.GetConfig().SensorGpuId);
    }

    private sealed class Discovery : IHardwareDiscovery
    {
        public HardwareAdapterTarget[] Gpus = [];
        public HardwareDiscoverySnapshot Read(HardwareDiscoveryDomain domain) => new() { Domain = domain, Targets = Gpus };
    }
    private sealed class Rgb : IRgbDevice, IGpuRgbTarget
    {
        public int? Bus;
        public int Disposals;
        public string Name => "GPU";
        public bool IsAvailable { get; private set; }
        public void SelectBus(int? bus) => Bus = bus;
        public void Initialize() => IsAvailable = true;
        public bool SetColor(byte r, byte g, byte b, byte brightnessPercent) => IsAvailable;
        public void Dispose() { Disposals++; IsAvailable = false; }
    }

    [Fact]
    public void Rgb_preference_binds_the_unique_pci_bus_and_releases_the_old_device_before_switching()
    {
        var discovery = new Discovery { Gpus = [new("one", 0x10DE, 1, SubVendorId: 0x1043, Name: "GPU A", BusNumber: 1),
            new("two", 0x10DE, 1, SubVendorId: 0x1043, Name: "GPU B", BusNumber: 2)] };
        var devices = new List<Rgb>();
        var registrations = BuiltInHardwareAdapters.Create(() => { Assert.All(devices, d => Assert.Equal(1, d.Disposals)); var rgb = new Rgb(); devices.Add(rgb); return rgb; });
        var registry = new HardwareAdapterRegistry(registrations, discovery);
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb();
        registry.SetRgbGpuPreference(HardwareAdapterRegistry.PublicTargetId("two")); gpu.Initialize();
        Assert.Equal(2, Assert.Single(devices).Bus);
        registry.SetRgbGpuPreference(HardwareAdapterRegistry.PublicTargetId("one")); gpu.Initialize();
        Assert.Equal(1, devices[0].Disposals); Assert.Equal(1, devices[1].Bus);
        registry.SetRgbGpuPreference(new string('F', 24)); gpu.Initialize(); Assert.False(gpu.IsAvailable); Assert.Equal(2, devices.Count);
        Assert.Equal("manual-gpu-unavailable", registry.AdapterSelections.Single(s => s.Role == HardwareAdapterRole.GpuRgb).Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public void Unknown_or_ambiguous_pci_bus_never_constructs_a_manual_rgb_provider(int? bus)
    {
        var discovery = new Discovery { Gpus = [new("one", 0x10DE, 1, SubVendorId: 0x1043, BusNumber: bus), new("two", 0x10DE, 1, SubVendorId: 0x1043, BusNumber: bus)] };
        int created = 0;
        var registry = new HardwareAdapterRegistry(BuiltInHardwareAdapters.Create(() => { created++; return new Rgb(); }), discovery);
        registry.SetRgbGpuPreference(HardwareAdapterRegistry.PublicTargetId("one"));
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb(); gpu.Initialize();
        Assert.Equal(0, created); Assert.False(gpu.IsAvailable); Assert.All(registry.RgbGpuChoices, c => Assert.False(c.Selectable));
    }

    [Fact]
    public void Native_rgb_probes_only_the_explicit_bus_even_when_another_gpu_is_first()
    {
        var backend = new FakeAsusGpuRgbBackend { PhysicalGpuCount = 2 };
        using var gpu = new AsusGpuRgb(backend); gpu.SelectBus(2); gpu.Initialize();
        Assert.True(gpu.IsAvailable); Assert.Equal(new IntPtr(1001), backend.LastTransferHandle);
        Assert.True(gpu.SetColor(40, 50, 60, 70)); Assert.Equal(new IntPtr(1001), backend.LastTransferHandle);
    }

    [Fact]
    public void A_provider_without_manual_target_support_cannot_probe_an_implicitly_selected_gpu()
    {
        var device = new SimulatedRgb("no target selection");
        var discovery = new Discovery { Gpus = [new("one", 0x10DE, 1, SubVendorId: 0x1043, BusNumber: 1)] };
        var registry = new HardwareAdapterRegistry(BuiltInHardwareAdapters.Create(() => device), discovery);
        registry.SetRgbGpuPreference(HardwareAdapterRegistry.PublicTargetId("one"));
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb();
        Assert.Throws<InvalidOperationException>(gpu.Initialize);
        Assert.False(device.IsAvailable);
    }

    [Theory]
    [InlineData(3, 0)]
    [InlineData(1, -1)]
    public void Absent_bus_or_failed_native_bus_query_never_probes_the_other_gpu(int bus, int status)
    {
        var backend = new FakeAsusGpuRgbBackend { PhysicalGpuCount = 2, BusStatus = status };
        using var gpu = new AsusGpuRgb(backend); gpu.SelectBus(bus); gpu.Initialize();
        Assert.False(gpu.IsAvailable); Assert.Equal(0, backend.TransferCalls);
    }
}
