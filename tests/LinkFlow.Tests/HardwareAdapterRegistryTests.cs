using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;
using LinkFlow.Core.Ipc;

namespace LinkFlow.Tests;

public sealed class HardwareAdapterRegistryTests
{
    private sealed class Discovery : IHardwareDiscovery
    {
        public Dictionary<HardwareDiscoveryDomain, HardwareDiscoverySnapshot> Facts { get; } = new();
        public int Reads;
        public Func<HardwareDiscoveryDomain, HardwareDiscoverySnapshot>? OnRead;
        public HardwareDiscoverySnapshot Read(HardwareDiscoveryDomain domain)
        {
            Interlocked.Increment(ref Reads);
            return OnRead?.Invoke(domain) ?? (Facts.TryGetValue(domain, out var facts) ? facts : new() { Domain = domain });
        }
    }
    private sealed class Rig
    {
        public Discovery Discovery { get; } = new();
        public Dictionary<HardwareAdapterRole, int> Created { get; } = new();
        public Dictionary<HardwareAdapterRole, HardwareAdapterTarget?> Targets { get; } = new();
        public SimulatedHub Hub { get; } = new();
        public Dictionary<string, SimulatedHub> Hubs { get; } = new(StringComparer.OrdinalIgnoreCase);
        private SimulatedHub CreateHub(HardwareAdapterTarget target)
        {
            lock (Hubs)
            {
                if (!Hubs.TryGetValue(target.NativeId, out var hub)) Hubs[target.NativeId] = hub = Hubs.Count == 0 ? Hub : new();
                return hub;
            }
        }
        public SimulatedSensors Sensors { get; } = new() { OpenDelay = TimeSpan.Zero };
        public SimulatedLcd Lcd { get; } = new();
        public SimulatedRgb Rgb { get; } = new("registered RGB");
        public HardwareAdapterRegistry Registry { get; }
        public RealHardwareFactory Factory { get; }
        public Rig(bool interactive = true, bool bridge = false, Func<long>? clock = null)
        {
            var registrations = BuiltInHardwareAdapters.Create().Select(r => r with { Create = target =>
            {
                lock (Created) Created[r.Role] = Created.GetValueOrDefault(r.Role) + 1;
                lock (Targets) Targets[r.Role] = target;
                return r.Role switch
                {
                    HardwareAdapterRole.FanHub => CreateHub(target!),
                    HardwareAdapterRole.Sensors => Sensors,
                    HardwareAdapterRole.Lcd => Lcd,
                    _ => (object)Rgb
                };
            } }).ToArray();
            Registry = new(registrations, Discovery, interactive, bridge, TimeSpan.FromSeconds(15), clock ?? Stopwatch.GetTimestamp);
            Factory = new(Registry);
        }
        public void Hid(params HardwareAdapterTarget[] targets) => Discovery.Facts[HardwareDiscoveryDomain.Hid] = new()
            { Domain = HardwareDiscoveryDomain.Hid, Targets = targets };
        public void Graphics(params HardwareAdapterTarget[] targets) => Discovery.Facts[HardwareDiscoveryDomain.Graphics] = new()
            { Domain = HardwareDiscoveryDomain.Graphics, Targets = targets };
        public HardwareAdapterSelection Selection(HardwareAdapterRole role) => Registry.AdapterSelections.Single(s => s.Role == role);
    }

    [Fact]
    public void Construction_and_all_snapshot_getters_do_not_discover_or_load_controllers()
    {
        var rig = new Rig();
        using var hub = rig.Factory.CreateHub();
        using var lcd = rig.Factory.CreateLcd();
        using var gpu = rig.Factory.CreateGpuRgb();
        using var board = rig.Factory.CreateMotherboardRgb();
        using var ram = rig.Factory.CreateRamRgb();
        using var peripherals = rig.Factory.CreatePeripheralsRgb();
        using var sensors = rig.Factory.CreateSensors();
        Assert.False(hub.IsConnected);
        Assert.Empty(hub.SubDevices);
        Assert.False(lcd.IsConnected);
        foreach (var rgb in new[] { gpu, board, ram, peripherals })
        {
            Assert.False(rgb.IsAvailable);
            _ = rgb.Name;
            _ = rgb.Diagnostic;
            _ = rgb.NeedsInitializationRetry;
            _ = ((IRgbControlStatusProvider)rgb).ControlStatus;
        }
        _ = ((IHubTelemetryDiagnostics)hub).GetTelemetryDiagnostics();
        Assert.Equal(0, rig.Discovery.Reads);
        Assert.Empty(rig.Created);
        Assert.Equal(HardwareAdapterSelectionState.Pending, rig.Selection(HardwareAdapterRole.Sensors).State);
    }

    [Fact]
    public void Unrelated_hardware_never_constructs_brand_specific_adapters()
    {
        var rig = new Rig();
        rig.Hid(new HardwareAdapterTarget("other-hid", 0x1234, 0x5678, 1024));
        rig.Graphics(new HardwareAdapterTarget("other-gpu", 0x10DE, 0x1234, SubVendorId: 0x1462));
        using var hub = rig.Factory.CreateHub();
        using var lcd = rig.Factory.CreateLcd();
        using var gpu = rig.Factory.CreateGpuRgb();
        using var board = rig.Factory.CreateMotherboardRgb();
        using var ram = rig.Factory.CreateRamRgb();
        Assert.False(hub.Connect());
        Assert.False(lcd.Connect());
        gpu.Initialize(); board.Initialize(); ram.Initialize();
        Assert.Empty(rig.Created);
        Assert.Equal(HardwareAdapterSelectionState.NoMatch, rig.Selection(HardwareAdapterRole.GpuRgb).State);
        Assert.Equal(HardwareAdapterSelectionState.NoMatch, rig.Selection(HardwareAdapterRole.MotherboardRgb).State);
    }

    [Theory]
    [InlineData(0x1B1C, 0x0C3F, 512, true)]
    [InlineData(0x1B1C, 0x0C3F, 511, false)]
    [InlineData(0x1B1C, 0x0C4E, 1024, false)]
    [InlineData(0x1234, 0x0C3F, 1024, false)]
    public void Fan_hub_requires_matching_identifiers_and_report_shape(int vendor, int product, int report, bool expected)
    {
        var rig = new Rig();
        rig.Hid(new HardwareAdapterTarget("exact-hid-path", vendor, product, report));
        using var hub = rig.Factory.CreateHub();
        Assert.Equal(expected, hub.Connect());
        Assert.Equal(expected, rig.Created.ContainsKey(HardwareAdapterRole.FanHub));
        if (expected) Assert.Equal("exact-hid-path", rig.Targets[HardwareAdapterRole.FanHub]!.NativeId);
    }

    [Fact]
    public void All_matching_hubs_are_selected_with_stable_channels_and_opaque_identities()
    {
        var rig = new Rig();
        rig.Hid(new("hid-C", 0x1B1C, 0x0C3F, 512), new("hid-B", 0x1B1C, 0x0C3F, 512));
        using var hub = rig.Factory.CreateHub();
        Assert.True(hub.Connect());
        EngineFixture.WaitUntil(() => rig.Created.GetValueOrDefault(HardwareAdapterRole.FanHub) == 2 && hub.SubDevices.Count == 22);
        Assert.Equal(2, rig.Selection(HardwareAdapterRole.FanHub).CandidateCount);
        var first = hub.SubDevices.ToDictionary(d => FanState.KeyFor(d), d => d.Channel);
        rig.Hid(new("hid-A", 0x1B1C, 0x0C3F, 512), new("HID-B", 0x1B1C, 0x0C3F, 512), new("hid-C", 0x1B1C, 0x0C3F, 512));
        rig.Registry.InvalidateDiscovery();
        hub.Disconnect();
        Assert.True(hub.Connect());
        EngineFixture.WaitUntil(() => rig.Created.GetValueOrDefault(HardwareAdapterRole.FanHub) == 3 && hub.SubDevices.Count == 33);
        Assert.All(hub.SubDevices.Where(d => first.ContainsKey(FanState.KeyFor(d))), d => Assert.Equal(first[FanState.KeyFor(d)], d.Channel));
        Assert.Null(rig.Selection(HardwareAdapterRole.FanHub).TargetId);
        Assert.DoesNotContain("hid-", JsonSerializer.Serialize(rig.Registry.AdapterSelections, Json.Compact), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hid_failures_are_partial_and_never_block_independent_sensor_or_graphics_resolution()
    {
        var rig = new Rig();
        rig.Discovery.Facts[HardwareDiscoveryDomain.Hid] = new()
        {
            Domain = HardwareDiscoveryDomain.Hid, Succeeded = false,
            Targets = [new("known-hub", 0x1B1C, 0x0C3F, 512)]
        };
        rig.Graphics(new HardwareAdapterTarget("asus-nvidia", 0x10DE, 0x1234, SubVendorId: 0x1043));
        using var hub = rig.Factory.CreateHub();
        using var board = rig.Factory.CreateMotherboardRgb();
        using var gpu = rig.Factory.CreateGpuRgb();
        using var sensors = rig.Factory.CreateSensors();
        Assert.True(hub.Connect());
        board.Initialize(); gpu.Initialize(); sensors.Open();
        Assert.Equal(HardwareAdapterSelectionState.DiscoveryUnavailable, rig.Selection(HardwareAdapterRole.MotherboardRgb).State);
        Assert.True(gpu.IsAvailable);
        Assert.True(sensors.IsOpen);
    }

    [Theory]
    [InlineData(0x10DE, 0x1043, true)]
    [InlineData(0x10DE, 0x1462, false)]
    [InlineData(0x1002, 0x1043, false)]
    public void Aura_requires_both_gpu_vendor_and_subvendor(int vendor, int subvendor, bool selected)
    {
        var rig = new Rig();
        rig.Graphics(new HardwareAdapterTarget("gpu", vendor, 0x1234, SubVendorId: subvendor));
        using var gpu = rig.Factory.CreateGpuRgb();
        gpu.Initialize();
        Assert.Equal(selected, rig.Created.ContainsKey(HardwareAdapterRole.GpuRgb));
        Assert.Equal(selected, gpu.IsAvailable);
        Assert.Null(rig.Selection(HardwareAdapterRole.GpuRgb).TargetId); // Aura has no shared physical identity with telemetry.
    }

    [Theory]
    [InlineData("AuthenticAMD", "AM5", "Corsair", 34, true, "Selected")]
    [InlineData("GenuineIntel", "LGA1700", "Corsair", 34, true, "NoMatch")]
    [InlineData("AuthenticAMD", "AM4", "Corsair", 26, true, "NoMatch")]
    [InlineData("AuthenticAMD", "AM5", "Other vendor", 34, true, "NoMatch")]
    [InlineData("AuthenticAMD", "AM5", "Corsair", 34, false, "MissingDependency")]
    [InlineData("AuthenticAMD", "", "Corsair", 34, true, "DiscoveryUnavailable")]
    [InlineData("AuthenticAMD", "AM5", "Corsair", 0, true, "DiscoveryUnavailable")]
    public void Ram_adapter_is_never_loaded_outside_verified_platform_and_dependency_evidence(string cpu, string socket, string memory, int type, bool pawnio, string expected)
    {
        var rig = new Rig();
        rig.Discovery.Facts[HardwareDiscoveryDomain.Memory] = new()
        {
            Domain = HardwareDiscoveryDomain.Memory, Processors = [new(cpu, socket)],
            Memory = [new(memory, "part", type)], DependencyAvailable = pawnio
        };
        using var ram = rig.Factory.CreateRamRgb();
        ram.Initialize();
        Assert.Equal(expected, rig.Selection(HardwareAdapterRole.MemoryRgb).State.ToString());
        Assert.Equal(expected == "Selected", rig.Created.ContainsKey(HardwareAdapterRole.MemoryRgb));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Service_or_bridged_engine_does_not_discover_or_create_a_second_logitech_sdk(bool interactive, bool bridge)
    {
        var rig = new Rig(interactive, bridge);
        using var peripheral = rig.Factory.CreatePeripheralsRgb();
        peripheral.Initialize();
        Assert.Equal(0, rig.Discovery.Reads);
        Assert.Empty(rig.Created);
        Assert.Equal(HardwareAdapterSelectionState.SessionRequired, rig.Selection(HardwareAdapterRole.PeripheralsRgb).State);
    }

    [Fact]
    public void Cache_is_per_domain_and_invalidation_rechecks_without_reconstructing_a_selected_adapter()
    {
        long now = 100 * Stopwatch.Frequency;
        var rig = new Rig(clock: () => now);
        rig.Hid(new("hub", 0x1B1C, 0x0C3F, 512), new("lcd", 0x1B1C, 0x0C4E, 1024));
        using var hub = rig.Factory.CreateHub();
        using var lcd = rig.Factory.CreateLcd();
        Assert.True(hub.Connect());
        Assert.True(lcd.Connect());
        Assert.Equal(1, rig.Discovery.Reads);
        now += 16 * Stopwatch.Frequency;
        Assert.True(hub.Connect());
        Assert.Equal(2, rig.Discovery.Reads);
        rig.Registry.InvalidateDiscovery();
        Assert.True(hub.Connect());
        Assert.Equal(3, rig.Discovery.Reads);
        Assert.Equal(1, rig.Created[HardwareAdapterRole.FanHub]);
    }

    [Fact]
    public void New_hardware_can_be_selected_after_an_initial_no_match()
    {
        var rig = new Rig();
        using var gpu = rig.Factory.CreateGpuRgb();
        gpu.Initialize();
        Assert.False(gpu.IsAvailable);
        rig.Graphics(new HardwareAdapterTarget("new-gpu", 0x10DE, 0x1234, SubVendorId: 0x1043));
        rig.Registry.InvalidateDiscovery();
        gpu.Initialize();
        Assert.True(gpu.IsAvailable);
        Assert.Equal(1, rig.Created[HardwareAdapterRole.GpuRgb]);
    }

    [Fact]
    public async Task Cached_status_does_not_wait_for_blocked_discovery_or_load_an_ineligible_gpu_worker()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var discovery = new Discovery { OnRead = d => { entered.Set(); gate.Wait(); return new() { Domain = d }; } };
        int workers = 0;
        var registry = new HardwareAdapterRegistry(BuiltInHardwareAdapters.Create(() => { Interlocked.Increment(ref workers); return new SimulatedRgb("GPU"); }), discovery);
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb();
        var initialization = Task.Run(gpu.Initialize);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var read = Task.Run(() => (((IRgbControlStatusProvider)gpu).ControlStatus, registry.AdapterSelections));
            var result = await read.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(result.Item1.ControlAvailable);
            Assert.Equal(0, workers);
        }
        finally { gate.Set(); await initialization.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.Equal(0, workers);
    }

    [Fact]
    public void Duplicate_ids_are_rejected_and_higher_priority_matches_win()
    {
        var discovery = new Discovery();
        var low = new HardwareAdapterRegistration("low", "Low", HardwareAdapterRole.GpuRgb, HardwareDiscoveryDomain.None, 1,
            _ => new(HardwareAdapterSelectionState.Selected, "test"), _ => new SimulatedRgb("low"));
        var high = low with { Id = "high", Name = "High", Priority = 10, Create = _ => new SimulatedRgb("high") };
        Assert.Throws<ArgumentException>(() => new HardwareAdapterRegistry([low, low with { Id = "LOW" }], discovery));
        using var gpu = new RealHardwareFactory(new HardwareAdapterRegistry([low, high], discovery)).CreateGpuRgb();
        gpu.Initialize();
        Assert.Equal("high", gpu.Name);
        Assert.Equal(0, discovery.Reads);
    }

    [Fact]
    public void Plain_rgb_adapters_keep_controller_acceptance_evidence_without_implementing_a_native_journal()
    {
        var rig = new Rig();
        rig.Graphics(new HardwareAdapterTarget("gpu", 0x10DE, 0x1234, SubVendorId: 0x1043));
        using var gpu = rig.Factory.CreateGpuRgb();
        gpu.Initialize();
        Assert.Null(((IRgbControlStatusProvider)gpu).ControlStatus.LastOutputAccepted);
        Assert.True(gpu.SetColor(1, 2, 3, 50));
        var status = ((IRgbControlStatusProvider)gpu).ControlStatus;
        Assert.True(status.LastOutputAccepted);
        Assert.NotNull(status.LastOutputAcceptedUtc);
        Assert.Equal("asus.nvidia.aura", status.Source);
    }

    [Fact]
    public void Sensor_factory_and_discovery_are_deferred_until_open_and_recovery_can_reopen()
    {
        var rig = new Rig();
        using var sensors = rig.Factory.CreateSensors();
        Assert.Empty(rig.Created);
        Assert.False(sensors.IsOpen);
        sensors.Open();
        Assert.True(sensors.IsOpen);
        Assert.NotNull(sensors.Read().CpuName);
        sensors.Dispose();
        Assert.False(sensors.IsOpen);
        sensors.Open();
        Assert.True(sensors.IsOpen);
        Assert.Equal(2, rig.Created[HardwareAdapterRole.Sensors]);
        Assert.Equal(2, rig.Sensors.OpenCalls);
        Assert.Equal(0, rig.Discovery.Reads);
    }

    [Fact]
    public void An_extensible_sensor_registration_cannot_accidentally_discover_from_the_engine_constructor()
    {
        var discovery = new Discovery();
        var registration = new HardwareAdapterRegistration("sensor.test", "Sensors", HardwareAdapterRole.Sensors, HardwareDiscoveryDomain.Hid, 1,
            _ => new(HardwareAdapterSelectionState.Selected, "test"), _ => new SimulatedSensors { OpenDelay = TimeSpan.Zero });
        using var sensors = new RealHardwareFactory(new HardwareAdapterRegistry([registration], discovery)).CreateSensors();
        Assert.Equal(0, discovery.Reads);
        sensors.Open();
        Assert.Equal(1, discovery.Reads);
        Assert.True(sensors.IsOpen);
    }

    private sealed class ReleaseRgb(string name) : IRgbDevice
    {
        public string Name => name;
        public bool IsAvailable { get; private set; }
        public bool FailRelease { get; set; }
        public int Disposals { get; private set; }
        public int Writes { get; private set; }
        public void Initialize() => IsAvailable = true;
        public bool SetColor(byte r, byte g, byte b, byte brightness) { Writes++; return IsAvailable; }
        public void Dispose() { Disposals++; if (FailRelease) throw new IOException("native release pending"); IsAvailable = false; }
    }

    [Fact]
    public void Replacement_waits_for_release_of_the_previous_owner_even_after_a_disposal_failure()
    {
        var discovery = new Discovery();
        var first = new ReleaseRgb("one") { FailRelease = true };
        var second = new ReleaseRgb("two");
        int constructions = 0;
        var registration = new HardwareAdapterRegistration("test.rgb", "Test", HardwareAdapterRole.GpuRgb, HardwareDiscoveryDomain.Hid, 1,
            s => new(HardwareAdapterSelectionState.Selected, "test", s.Targets), t => { constructions++; return t!.NativeId == "one" ? first : second; });
        var registry = new HardwareAdapterRegistry([registration], discovery);
        discovery.Facts[HardwareDiscoveryDomain.Hid] = new() { Domain = HardwareDiscoveryDomain.Hid, Targets = [new("one", 1, 1)] };
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb();
        gpu.Initialize();
        discovery.Facts[HardwareDiscoveryDomain.Hid] = new() { Domain = HardwareDiscoveryDomain.Hid, Targets = [new("two", 1, 1)] };
        registry.InvalidateDiscovery();
        Assert.Throws<IOException>(gpu.Initialize);
        Assert.Equal(1, constructions);
        Assert.False(gpu.SetColor(1, 2, 3, 50));
        Assert.Equal(0, first.Writes);
        Assert.Equal("adapter-release-failed", registry.AdapterSelections.Single(s => s.Role == HardwareAdapterRole.GpuRgb).Reason);
        first.FailRelease = false;
        gpu.Initialize();
        Assert.Equal(2, constructions);
        Assert.Equal(2, first.Disposals);
        Assert.Equal("two", gpu.Name);
    }

    [Fact]
    public void Incompatible_factories_are_reported_without_advertising_control()
    {
        var registration = new HardwareAdapterRegistration("bad", "Bad", HardwareAdapterRole.GpuRgb, HardwareDiscoveryDomain.None, 1,
            _ => new(HardwareAdapterSelectionState.Selected, "test"), _ => new SimulatedLcd());
        var registry = new HardwareAdapterRegistry([registration], new Discovery());
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb();
        Assert.Throws<InvalidOperationException>(gpu.Initialize);
        Assert.False(gpu.IsAvailable);
        Assert.Equal("adapter-construction-failed", registry.AdapterSelections.Single(s => s.Role == HardwareAdapterRole.GpuRgb).Reason);
    }

    [Fact]
    public void A_throwing_discovery_source_remains_unknown_instead_of_becoming_absent_hardware()
    {
        var discovery = new Discovery { OnRead = _ => throw new UnauthorizedAccessException() };
        var registry = new HardwareAdapterRegistry(BuiltInHardwareAdapters.Create(), discovery);
        using var gpu = new RealHardwareFactory(registry).CreateGpuRgb();
        gpu.Initialize();
        Assert.Equal(HardwareAdapterSelectionState.DiscoveryUnavailable, registry.AdapterSelections.Single(s => s.Role == HardwareAdapterRole.GpuRgb).State);
        Assert.False(gpu.IsAvailable);
    }

    [Theory]
    [InlineData("PCI\\VEN_10DE&DEV_2704&SUBSYS_88B31043&REV_A1\\4&1", 0x10DE, 0x1043)]
    [InlineData("pci\\ven_1002&dev_744c&subsys_0e3a1043", 0x1002, 0x1043)]
    public void Pci_parser_uses_subvendor_position_in_subsystem_identifiers(string pnp, int vendor, int subvendor)
    {
        var target = WindowsHardwareDiscovery.ParsePci(pnp);
        Assert.NotNull(target);
        Assert.Equal(vendor, target.VendorId);
        Assert.Equal(subvendor, target.SubVendorId);
        Assert.Null(WindowsHardwareDiscovery.ParsePci("not-a-pci-device"));
    }

    [Fact]
    public void Compatibility_displays_selection_reasons_without_promoting_candidates_to_working_controls()
    {
        var s = new EngineSnapshot { SensorsReady = true, RgbDevicesReady = true,
            AdapterSelections = [new() { Role = HardwareAdapterRole.GpuRgb, AdapterName = "Aura", State = HardwareAdapterSelectionState.NoMatch,
                Reason = "hardware-identifiers-not-matched" }, new() { Role = HardwareAdapterRole.MemoryRgb, AdapterName = "RAM",
                State = HardwareAdapterSelectionState.MissingDependency, Reason = "pawnio-missing" }] };
        var report = HardwareCompatibility.Build(s, null);
        var gpu = report.Devices.Single(d => d.Id == "gpu-rgb");
        Assert.Equal(HardwareCapabilityState.Unsupported, gpu.Capabilities.Single().State);
        Assert.Contains("Aura", gpu.Note);
        Assert.False(gpu.HasControl);
        Assert.Contains("PawnIO", report.Devices.Single(d => d.Id == "memory").Note);
        s.AdapterSelections[0] = s.AdapterSelections[0] with { State = HardwareAdapterSelectionState.Selected };
        Assert.False(HardwareCompatibility.Build(s, null).Devices.Single(d => d.Id == "gpu-rgb").HasControl);
        var copy = JsonSerializer.Deserialize<EngineSnapshot>(JsonSerializer.Serialize(s, Json.Compact), Json.Compact)!;
        Assert.Equal(s.AdapterSelections, copy.AdapterSelections);
        Assert.Empty(JsonSerializer.Deserialize<EngineSnapshot>("{}", Json.Compact)!.AdapterSelections);
    }

    [Fact]
    public async Task Selection_evidence_is_delivered_over_the_existing_pipe()
    {
        using var f = new EngineFixture();
        string pipe = "LinkFlow.Test.AdapterRegistry." + Guid.NewGuid().ToString("N");
        await using var server = new PipeEngineServer(f.Engine, pipe);
        server.Start();
        using var client = PipeEngineClient.TryConnect(TimeSpan.FromSeconds(15), pipe);
        Assert.NotNull(client);
        Assert.Equal(7, client.Snapshot!.AdapterSelections.Count);
        Assert.Single(client.Snapshot.SensorGpuChoices);
        Assert.Equal(SimulatedSensors.Choices[0].Id, client.Snapshot.ActiveSensorGpuId);
        Assert.Single(client.Snapshot.Hubs);
        Assert.All(client.Snapshot.AdapterSelections, selection => Assert.Equal("simulated-provider", selection.Reason));
    }

    private sealed class SimulatedRegisteredFactory(RealHardwareFactory real) : IHardwareFactory, IHardwareAdapterSelectionProvider
    {
        public bool IsSimulated => true;
        public IFanHub CreateHub() => real.CreateHub();
        public ISensorSource CreateSensors() => real.CreateSensors();
        public ILcdDisplay CreateLcd() => real.CreateLcd();
        public IRgbDevice CreateGpuRgb() => real.CreateGpuRgb();
        public IRgbDevice CreateMotherboardRgb() => real.CreateMotherboardRgb();
        public IRgbDevice CreateRamRgb() => real.CreateRamRgb();
        public IRgbDevice CreatePeripheralsRgb() => real.CreatePeripheralsRgb();
        public IReadOnlyList<HardwareAdapterSelection> AdapterSelections => real.AdapterSelections;
        public void InvalidateDiscovery() => real.InvalidateDiscovery();
    }

    [Fact]
    public void Engine_controls_and_safety_continue_through_registered_providers_without_changing_configuration()
    {
        var rig = new Rig();
        rig.Hid(new("hub", 0x1B1C, 0x0C3F, 512), new("lcd", 0x1B1C, 0x0C4E, 1024));
        rig.Graphics(new HardwareAdapterTarget("gpu", 0x10DE, 0x1234, SubVendorId: 0x1043));
        using var engine = new LinkFlowEngine(new SimulatedRegisteredFactory(rig.Factory), new EngineOptions
        {
            ConfigPath = null, TelemetryInterval = TimeSpan.FromMilliseconds(30), SnapshotInterval = TimeSpan.FromMilliseconds(30),
            ReconnectInterval = TimeSpan.FromMilliseconds(30), HubRgbMinInterval = TimeSpan.FromMilliseconds(30)
        }, new ControlConfig { GlobalPercent = 50 });
        engine.Start();
        EngineFixture.WaitUntil(() => engine.GetSnapshot() is { HubConnected: true, SensorsReady: true, GpuFanControlAvailable: true });
        EngineFixture.WaitUntil(() => rig.Hub.LastSpeeds.GetValueOrDefault(1) == 50);
        Assert.EndsWith("/SIM-RX-01", engine.GetSnapshot().Fans.First(f => f.Channel == 1).Key);
        string config = JsonSerializer.Serialize(engine.GetConfig(), Json.Compact);
        engine.RescanDevices();
        EngineFixture.WaitUntil(() => engine.GetSnapshot().HubConnected && rig.Hub.LastSpeeds.GetValueOrDefault(1) == 50);
        Assert.Equal(config, JsonSerializer.Serialize(engine.GetConfig(), Json.Compact));
        rig.Sensors.ForcedCpuTemp = 101;
        EngineFixture.WaitUntil(() => engine.GetSnapshot().FailSafeActive && rig.Hub.LastSpeeds.Values.All(v => v == 100));
        Assert.Equal(config, JsonSerializer.Serialize(engine.GetConfig(), Json.Compact));
    }
}
