using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public sealed class MultiHubControlTests
{
    private sealed class Discovery : IHardwareDiscovery
    {
        public HardwareAdapterTarget[] Targets = [new("A", 0x1B1C, 0x0C3F, 512), new("B", 0x1B1C, 0x0C3F, 512)];
        public HardwareDiscoverySnapshot Read(HardwareDiscoveryDomain domain) => new() { Domain = domain, Targets = domain == HardwareDiscoveryDomain.Hid ? Targets : [] };
    }
    private sealed class GatedHub : IFanHub
    {
        public readonly SimulatedHub Native = new();
        public readonly ManualResetEventSlim ReadGate = new(true), SpeedGate = new(true), Reading = new(false), Writing = new(false);
        public readonly ManualResetEventSlim RgbGate = new(true), RgbWriting = new(false);
        public int Disposals;
        public bool IsConnected => Native.IsConnected;
        public string FirmwareVersion => Native.FirmwareVersion;
        public IReadOnlyList<ConnectedSubDevice> SubDevices => Native.SubDevices;
        public bool Connect() => Native.Connect();
        public void Disconnect(bool restoreHardwareMode = true) => Native.Disconnect(restoreHardwareMode);
        public IReadOnlyDictionary<int, int>? ReadSpeeds() { Reading.Set(); ReadGate.Wait(TimeSpan.FromSeconds(12)); return Native.ReadSpeeds(); }
        public IReadOnlyDictionary<int, float>? ReadTemperatures() => Native.ReadTemperatures();
        public bool SetSpeedsPercent(IReadOnlyDictionary<int, byte> speeds) { Writing.Set(); SpeedGate.Wait(TimeSpan.FromSeconds(12)); return Native.SetSpeedsPercent(speeds); }
        public bool RefreshSubDevices() => Native.RefreshSubDevices();
        public bool SetGlobalRgb(byte r, byte g, byte b, byte brightnessPercent)
        { RgbWriting.Set(); RgbGate.Wait(TimeSpan.FromSeconds(12)); return Native.SetGlobalRgb(r, g, b, brightnessPercent); }
        public bool SetRgbLeds(ReadOnlySpan<byte> colors, byte brightnessPercent)
        { RgbWriting.Set(); RgbGate.Wait(TimeSpan.FromSeconds(12)); return Native.SetRgbLeds(colors, brightnessPercent); }
        public void Dispose() { Interlocked.Increment(ref Disposals); Native.Dispose(); }
    }
    private sealed class Rig : IDisposable
    {
        public readonly Discovery Discovery = new();
        public readonly GatedHub A = new(), B = new();
        public readonly SimulatedHardwareFactory Simulated = new();
        public HardwareAdapterRegistry Registry { get; }
        public MultiHubController Hub { get; }
        public Rig()
        {
            Registry = new(BuiltInHardwareAdapters.Create().Select(r => r with { Create = t => r.Role switch
            {
                HardwareAdapterRole.FanHub => t!.NativeId == "A" ? A : B,
                HardwareAdapterRole.Sensors => Simulated.Sensors,
                HardwareAdapterRole.Lcd => Simulated.Lcd,
                _ => Simulated.GpuRgb
            } }), Discovery, cacheLifetime: TimeSpan.Zero);
            Hub = Registry.CreateHub();
        }
        public void Connect()
        {
            Assert.True(Hub.Connect());
            EngineFixture.WaitUntil(() => Hub.Hubs.Count == 2 && Hub.Hubs.All(h => h.Connected) && Hub.SubDevices.Count == 22);
        }
        public Dictionary<int, byte> Speeds(byte a = 45, byte b = 75) => Hub.SubDevices.ToDictionary(d => d.Channel,
            d => d.IsPump ? (byte)70 : d.HubId == HardwareAdapterRegistry.PublicTargetId("A") ? a : b);
        public void Dispose() { A.ReadGate.Set(); A.SpeedGate.Set(); A.RgbGate.Set(); B.ReadGate.Set(); B.SpeedGate.Set(); B.RgbGate.Set(); Hub.Dispose(); }
    }

    [Fact]
    public void Overlapping_native_channels_and_serials_route_to_independent_controllers()
    {
        using var rig = new Rig(); rig.Connect();
        var devices = rig.Hub.SubDevices;
        Assert.Equal(22, devices.Select(FanState.KeyFor).Distinct().Count());
        Assert.Equal(22, devices.Select(d => d.Channel).Distinct().Count());
        Assert.Equal(2, devices.Count(d => d.DeviceId == "SIM-RX-01" && d.PhysicalChannel == 1));
        var speeds = rig.Speeds();
        rig.Hub.SetSpeedsPercent(speeds);
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(speeds));
        Assert.Equal(45, rig.A.Native.LastSpeeds[1]);
        Assert.Equal(75, rig.B.Native.LastSpeeds[1]);
        Assert.False(rig.Hub.SetSpeedsPercent(new Dictionary<int, byte> { [9999] = 55 }));
        Assert.All(rig.Hub.Hubs, h => Assert.True(h.SpeedAccepted));
    }

    [Fact]
    public void A_blocked_command_does_not_block_the_other_hub_or_invent_an_ack()
    {
        using var rig = new Rig(); rig.Connect();
        EngineFixture.WaitUntil(() => rig.A.Native.SetSpeedsCalls > 0);
        rig.A.SpeedGate.Reset(); rig.A.Writing.Reset();
        var speeds = rig.Speeds(42, 69);
        Assert.False(rig.Hub.SetSpeedsPercent(speeds));
        Assert.True(rig.A.Writing.Wait(TimeSpan.FromSeconds(3)));
        EngineFixture.WaitUntil(() => rig.B.Native.LastSpeeds.GetValueOrDefault(1) == 69);
        EngineFixture.WaitUntil(() => rig.Hub.AcceptedPercentFor(257) == 69);
        Assert.False(rig.Hub.SetSpeedsPercent(speeds));
        rig.A.SpeedGate.Set();
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(speeds));
    }

    [Fact]
    public void Rgb_frames_are_split_by_controller_and_wait_for_native_acceptance()
    {
        using var rig = new Rig(); rig.Connect();
        int bytes = 11 * CorsairLinkHub.LedsPerDevice * 3;
        byte[] frame = Enumerable.Repeat((byte)21, bytes).Concat(Enumerable.Repeat((byte)94, bytes)).ToArray();
        rig.Hub.SetRgbLeds(frame, 80);
        EngineFixture.WaitUntil(() => rig.Hub.SetRgbLeds(frame, 80));
        Assert.Equal(Enumerable.Repeat((byte)21, bytes), rig.A.Native.LastLeds);
        Assert.Equal(Enumerable.Repeat((byte)94, bytes), rig.B.Native.LastLeds);
        Assert.False(rig.Hub.SetRgbLeds(frame[..10], 80));
    }

    [Fact]
    public void Removing_one_hub_preserves_its_topology_and_healthy_outputs()
    {
        using var rig = new Rig(); rig.Connect();
        rig.Discovery.Targets = [new("B", 0x1B1C, 0x0C3F, 512)];
        rig.Hub.RefreshSubDevices();
        EngineFixture.WaitUntil(() => !rig.Hub.Hubs.Single(h => h.Id == HardwareAdapterRegistry.PublicTargetId("A")).Connected);
        Assert.True(rig.Hub.IsConnected);
        Assert.Equal(22, rig.Hub.SubDevices.Count);
        var speeds = rig.Speeds(47, 72);
        Assert.False(rig.Hub.SetSpeedsPercent(speeds));
        EngineFixture.WaitUntil(() => rig.B.Native.LastSpeeds.GetValueOrDefault(1) == 72);
        Assert.DoesNotContain(rig.Hub.ReadSpeeds()!.Keys, c => c < 256);
        rig.Discovery.Targets = [new("B", 0x1B1C, 0x0C3F, 512), new("A", 0x1B1C, 0x0C3F, 512)];
        rig.Hub.RefreshSubDevices();
        EngineFixture.WaitUntil(() => rig.Hub.Hubs.All(h => h.Connected));
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(speeds));
        Assert.Equal(47, rig.A.Native.LastSpeeds[1]);
    }

    [Fact]
    public void Cache_reads_never_renew_the_age_of_a_blocked_physical_acquisition()
    {
        using var rig = new Rig(); rig.Connect();
        EngineFixture.WaitUntil(() => rig.Hub.AcquisitionFor(1)?.RpmUtc != null);
        rig.A.ReadGate.Reset(); rig.A.Reading.Reset();
        Assert.True(rig.A.Reading.Wait(TimeSpan.FromSeconds(3)));
        var before = rig.Hub.AcquisitionFor(1);
        for (int i = 0; i < 5; i++) { rig.Hub.ReadSpeeds(); rig.Hub.ReadTemperatures(); }
        Assert.Equal(before, rig.Hub.AcquisitionFor(1));
        EngineFixture.WaitUntil(() => rig.Hub.ReadSpeeds()?.Keys.All(c => c >= 256) == true, 5000);
        Assert.Equal(before, rig.Hub.AcquisitionFor(1));
        Assert.True(rig.Hub.Hubs.Single(h => h.Id == HardwareAdapterRegistry.PublicTargetId("B")).Connected);
    }

    [Fact]
    public void A_blocked_rgb_write_does_not_freeze_other_hubs_animation_or_confirm_a_new_program()
    {
        using var rig = new Rig(); using var engine = Engine(rig); engine.Start();
        EngineFixture.WaitUntil(() => rig.A.Native.LastRgb != null && rig.B.Native.LastRgb != null);
        rig.A.RgbGate.Reset(); rig.A.RgbWriting.Reset();
        var config = engine.GetConfig(); config.Rgb.Effect = RgbEffect.Rainbow;
        var request = new EngineCommandRequest { Kind = LinkFlow.Core.Ipc.PipeProtocol.SetConfig,
            Config = config, ExpectedRevision = config.Revision };
        engine.ExecuteCommand(request);
        Assert.True(rig.A.RgbWriting.Wait(TimeSpan.FromSeconds(3)));
        int before = rig.B.Native.SetLedsCalls;
        EngineFixture.WaitUntil(() => rig.B.Native.SetLedsCalls >= before + 5, 4000);
        Assert.DoesNotContain(engine.GetCommandReceipts().Single(c => c.Id == request.Id).Targets,
            t => t.Target == "rgb.hub" && t.Accepted == true);
        rig.A.RgbGate.Set();
        EngineFixture.WaitUntil(() => engine.GetCommandReceipts().Single(c => c.Id == request.Id).Targets.Any(t => t.Target == "rgb.hub" && t.Accepted == true));
    }

    [Fact]
    public void Pump_low_rpm_threshold_counts_physical_samples_instead_of_cache_polls()
    {
        using var rig = new Rig(); rig.A.Native.StoppedChannels.Add(11);
        using var engine = Engine(rig); engine.Start();
        EngineFixture.WaitUntil(() => engine.GetSnapshot().Fans.Any(f => f.HubId == HardwareAdapterRegistry.PublicTargetId("A") && f.IsPump && f.RpmAvailable && f.Rpm == 0));
        rig.A.ReadGate.Reset(); rig.A.Reading.Reset();
        Assert.True(rig.A.Reading.Wait(TimeSpan.FromSeconds(3)));
        var sample = rig.Hub.AcquisitionFor(11);
        Thread.Sleep(300);
        Assert.Equal(sample, rig.Hub.AcquisitionFor(11));
        Assert.DoesNotContain(engine.GetSnapshot().Alerts, a => a.Key.StartsWith("pump:", StringComparison.Ordinal));
        rig.A.ReadGate.Set();
        EngineFixture.WaitUntil(() => engine.GetSnapshot().Alerts.Any(a => a.Key.StartsWith("pump:", StringComparison.Ordinal)), 8000);
    }

    [Fact]
    public async Task Cleanup_can_only_succeed_after_the_owner_of_a_blocked_native_call_has_exited()
    {
        using var rig = new Rig(); rig.Connect();
        rig.A.ReadGate.Reset(); rig.A.Reading.Reset();
        Assert.True(rig.A.Reading.Wait(TimeSpan.FromSeconds(3)));
        Assert.Throws<InvalidOperationException>(() => rig.Hub.Dispose());
        Assert.Equal(0, rig.A.Disposals);
        var retry = Task.Run(rig.Hub.Dispose);
        try
        {
            await Task.Delay(100);
            Assert.False(retry.IsCompleted);
        }
        finally { rig.A.ReadGate.Set(); }
        await retry.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, rig.A.Disposals);
    }

    [Fact]
    public void Workers_start_with_protection_and_release_every_controller_on_shutdown()
    {
        using var rig = new Rig(); rig.Connect();
        EngineFixture.WaitUntil(() => rig.A.Native.LastSpeeds.Count > 0 && rig.B.Native.LastSpeeds.Count > 0);
        Assert.All(rig.A.Native.LastSpeeds.Values.Concat(rig.B.Native.LastSpeeds.Values), p => Assert.Equal(100, p));
        rig.Hub.Disconnect(); rig.Hub.Dispose();
        Assert.Equal(1, rig.A.Disposals); Assert.Equal(1, rig.B.Disposals);
        Assert.False(rig.A.IsConnected); Assert.False(rig.B.IsConnected);
    }

    [Fact]
    public void Partial_pump_packet_loss_reconnects_only_its_own_controller()
    {
        using var rig = new Rig(); rig.Connect();
        int healthyConnections = rig.B.Native.ConnectCalls;
        rig.A.Native.UnavailableRpmChannels.Add(11);
        EngineFixture.WaitUntil(() => rig.A.Native.ConnectCalls > 1, 6000);
        Assert.Equal(healthyConnections, rig.B.Native.ConnectCalls);
        rig.A.Native.UnavailableRpmChannels.Clear();
        EngineFixture.WaitUntil(() => rig.Hub.ReadSpeeds()?.ContainsKey(11) == true, 6000);
    }

    [Fact]
    public void Every_worker_enters_protection_when_engine_supervision_stops_and_resumes_its_policy_afterward()
    {
        using var rig = new Rig(); rig.Connect(); var speeds = rig.Speeds();
        rig.Hub.ReadSpeeds();
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(speeds));
        EngineFixture.WaitUntil(() => rig.A.Native.LastSpeeds.Values.All(p => p == 100) && rig.B.Native.LastSpeeds.Values.All(p => p == 100), 6500);
        Assert.All(rig.Hub.Hubs, h => Assert.True(h.ProtectionActive));
        Assert.False(rig.Hub.SetSpeedsPercent(speeds));
        rig.Hub.ReadSpeeds();
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(speeds));
        Assert.Equal(45, rig.A.Native.LastSpeeds[1]); Assert.Equal(75, rig.B.Native.LastSpeeds[1]);
    }

    private sealed class EngineFactory(Rig rig) : IHardwareFactory
    {
        public bool IsSimulated => true;
        public IFanHub CreateHub() => rig.Hub;
        public ISensorSource CreateSensors() => rig.Simulated.Sensors;
        public ILcdDisplay CreateLcd() => rig.Simulated.Lcd;
        public IRgbDevice CreateGpuRgb() => rig.Simulated.GpuRgb;
        public IRgbDevice CreateMotherboardRgb() => rig.Simulated.MotherboardRgb;
        public IRgbDevice CreateRamRgb() => rig.Simulated.RamRgb;
        public IRgbDevice CreatePeripheralsRgb() => rig.Simulated.PeripheralsRgb;
    }

    [Fact]
    public void A_partial_speed_command_preserves_other_channels_and_acknowledges_only_requested_outputs()
    {
        using var rig = new Rig(); rig.Connect(); var initial = rig.Speeds();
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(initial));
        var partial = new Dictionary<int, byte> { [1] = 56 };
        EngineFixture.WaitUntil(() => rig.Hub.SetSpeedsPercent(partial));
        Assert.Equal(56, rig.A.Native.LastSpeeds[1]); Assert.Equal(45, rig.A.Native.LastSpeeds[2]);
        Assert.Equal(75, rig.B.Native.LastSpeeds[1]);
    }

    [Fact]
    public void Asynchronous_recovery_after_rescan_is_published_without_waiting_for_a_new_topology()
    {
        using var rig = new Rig(); using var engine = Engine(rig); engine.Start();
        EngineFixture.WaitUntil(() => engine.GetSnapshot().HubConnected && rig.Hub.Hubs.Count == 2);
        int before = rig.A.Native.ConnectCalls;
        engine.RescanDevices();
        EngineFixture.WaitUntil(() => rig.A.Native.ConnectCalls > before, 4000);
        EngineFixture.WaitUntil(() => engine.GetSnapshot() is { HubConnected: true, Fans.Count: 22 } &&
            engine.GetSnapshot().Fans.Where(f => f.HasTachometer).All(f => f.RpmAvailable), 4000);
        int afterRescan = rig.A.Native.ConnectCalls;
        engine.NotifyResume();
        EngineFixture.WaitUntil(() => rig.A.Native.ConnectCalls > afterRescan, 4000);
        EngineFixture.WaitUntil(() => engine.GetSnapshot() is { HubConnected: true, Fans.Count: 22 } &&
            engine.GetSnapshot().Fans.Where(f => f.HasTachometer).All(f => f.RpmAvailable), 4000);
    }
    private static LinkFlowEngine Engine(Rig rig, ControlConfig? config = null) => new(new EngineFactory(rig), new EngineOptions
    {
        ConfigPath = null, TelemetryInterval = TimeSpan.FromMilliseconds(40), SnapshotInterval = TimeSpan.FromMilliseconds(40),
        TelemetryFreshnessTimeout = TimeSpan.FromSeconds(2), SensorLossTimeout = TimeSpan.FromSeconds(3),
        SubDeviceCheckInterval = TimeSpan.FromMilliseconds(40), History = new() { DirectoryPath = null }
    }, config ?? new());

    [Fact]
    public void Engine_uses_the_hottest_pump_and_detects_partial_pump_loss_without_resetting_a_healthy_hub()
    {
        using var rig = new Rig(); rig.A.Native.CoolantTemp = 31; rig.B.Native.CoolantTemp = 47;
        using var engine = Engine(rig); engine.Start();
        EngineFixture.WaitUntil(() => engine.GetSnapshot().CoolantTemp is > 46 and < 48);
        EngineFixture.WaitUntil(() => !engine.GetSnapshot().FailSafeActive);
        int healthyConnections = rig.B.Native.ConnectCalls;
        rig.A.ReadGate.Reset(); rig.A.Reading.Reset();
        Assert.True(rig.A.Reading.Wait(TimeSpan.FromSeconds(3)));
        var sample = engine.GetSnapshot().Fans.First(f => f.HubId == HardwareAdapterRegistry.PublicTargetId("A"));
        EngineFixture.WaitUntil(() => engine.GetSnapshot().FailSafeActive, 8000);
        var stale = engine.GetSnapshot().Fans.Single(f => f.Key == sample.Key);
        Assert.False(stale.RpmAvailable); Assert.Equal(sample.RpmLastSuccessUtc, stale.RpmLastSuccessUtc);
        EngineFixture.WaitUntil(() => rig.B.Native.LastSpeeds.Values.All(p => p == 100));
        Assert.Equal(healthyConnections, rig.B.Native.ConnectCalls);
        rig.A.ReadGate.Set();
    }

    [Fact]
    public void Unique_legacy_keys_migrate_fan_settings_and_profiles_without_changing_values()
    {
        using var rig = new Rig(); rig.Discovery.Targets = [new("A", 0x1B1C, 0x0C3F, 512)];
        var config = new ControlConfig(); config.EditFan("SIM-RX-01").Name = "Radiador";
        config.EditFan("SIM-RX-01").Percent = 63; config.EditFan("SIM-RX-01").Linked = false;
        config.Profiles.Add(FanProfile.Capture("Meu perfil", config));
        string profileBefore = JsonSerializer.Serialize(config.Profiles.Single().Fans["SIM-RX-01"]);
        using var engine = Engine(rig, config); engine.Start();
        string qualified = "hub:" + HardwareAdapterRegistry.PublicTargetId("A") + "/SIM-RX-01";
        EngineFixture.WaitUntil(() => engine.GetConfig().Fans.ContainsKey(qualified));
        var current = engine.GetConfig();
        Assert.False(current.Fans.ContainsKey("SIM-RX-01"));
        Assert.Equal("Radiador", current.Fans[qualified].Name); Assert.Equal(63, current.Fans[qualified].Percent);
        Assert.False(current.Fans[qualified].Linked);
        Assert.Equal(profileBefore, JsonSerializer.Serialize(current.Profiles.Single().Fans[qualified]));
        Assert.False(engine.GetSnapshot().HubSettingsNeedReview);
    }

    [Fact]
    public void Ambiguous_legacy_settings_never_route_to_either_matching_device()
    {
        using var rig = new Rig(); var config = new ControlConfig(); config.EditFan("SIM-RX-01").Name = "Ambíguo";
        using var engine = Engine(rig, config); engine.Start();
        EngineFixture.WaitUntil(() => engine.GetSnapshot().Fans.Count == 22 && rig.Hub.DiscoveryComplete);
        Assert.Equal("Ambíguo", engine.GetConfig().Fans["SIM-RX-01"].Name);
        Assert.DoesNotContain(engine.GetConfig().Fans.Keys, k => k.StartsWith("hub:"));
        Assert.True(engine.GetSnapshot().HubSettingsNeedReview);
    }

    [Fact]
    public void Compatibility_does_not_advertise_a_disconnected_hubs_fans_as_controllable()
    {
        var snapshot = new EngineSnapshot { HubConnected = true,
            Hubs = [new() { Id = "a", Connected = false }, new() { Id = "b", Connected = true, LastRpmUtc = DateTimeOffset.UtcNow }],
            Fans = [new() { Key = "a/f", HubId = "a", Model = nameof(LinkDeviceModel.FanRxSeries) },
                new() { Key = "b/f", HubId = "b", Model = nameof(LinkDeviceModel.FanRxSeries) }] };
        var report = HardwareCompatibility.Build(snapshot, null);
        Assert.False(report.Devices.Single(d => d.Id == "link:a/f").HasControl);
        Assert.True(report.Devices.Single(d => d.Id == "link:b/f").HasControl);
    }
}
