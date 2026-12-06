using System.IO;
using System.Text.Json;
using LinkFlow.Core.Ipc;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public sealed class ProfileImportReviewTests
{
    internal static EngineSnapshot Ready() => new()
    {
        IsSimulated = true, Timestamp = DateTime.Now, HubConnected = true, SensorsReady = true, CpuSensorAvailable = true,
        CpuName = "CPU fixture", CpuTemp = 52, GpuName = "GPU fixture", GpuTemp = 44, CoolantTemp = 33, GpuFanControlAvailable = true,
        Hubs = [new() { Id = "local", Connected = true, DeviceCount = 4 }],
        SensorGpuChoices = [new(new string('A', 24), "GPU fixture")], RgbGpuChoices = [new(new string('A', 24), "GPU fixture")],
        Fans = [new() { Key = "hub:local/fan1", DeviceId = "fan1", HubId = "local", PhysicalChannel = 1, Channel = 1, Model = nameof(LinkDeviceModel.FanRxSeries), DefaultName = "Frontal" },
            new() { Key = "hub:local/fan2", DeviceId = "fan2", HubId = "local", PhysicalChannel = 2, Channel = 2, Model = nameof(LinkDeviceModel.FanRxSeries), DefaultName = "Radiador" },
            new() { Key = "hub:local/pump", DeviceId = "pump", HubId = "local", PhysicalChannel = 13, Channel = 13, IsPump = true, Model = nameof(LinkDeviceModel.LiquidCoolerTitanSeries), DefaultName = "Bomba" },
            new() { Key = "hub:local/lcd", DeviceId = "lcd", HubId = "local", PhysicalChannel = 14, Channel = 14, Model = nameof(LinkDeviceModel.PumpLcd), DefaultName = "LCD" }]
    };
    private static ControlConfig Current()
    {
        var c = new ControlConfig { Revision = 7, SensorGpuId = new string('A', 24), RgbGpuId = new string('B', 24), GlobalPercent = 67 };
        c.EditFan("hub:local/fan1").Name = "Entrada local"; c.EditFan("hub:local/fan1").Calibration = new() { MinPercent = 48, MaxRpm = 1900 };
        c.EditFan("hub:local/fan2").Group = "Local";
        c.Safety.CpuCritical = 88; c.Safety.FailSafeEnabled = true;
        c.GroupCurves["Local"] = new() { Source = CurveSource.Cpu, FallbackMinPercent = 85 };
        c.Normalize();
        return c;
    }
    internal static ConfigBackup Backup(bool profiles = true, bool knownRoles = true)
    {
        var c = new ControlConfig { GlobalPercent = 39, GpuFanAuto = false, GpuFanPercent = 95 };
        c.EditFan("foreign-fan").Name = "Saída antiga"; c.EditFan("foreign-fan").Percent = 22; c.EditFan("foreign-fan").Linked = false;
        c.EditFan("foreign-fan").Calibration = new() { MinPercent = 21, MaxRpm = 9999 };
        c.EditFan("foreign-pump").Percent = 22; c.EditFan("foreign-pump").Linked = false;
        if (profiles) c.Profiles.Add(new() { Name = "Meu perfil", Mode = FanControlMode.Fixed, GlobalPercent = 39, GpuFanAuto = false,
            Fans = c.Fans.ToDictionary(p => p.Key, p => p.Value.Clone()) });
        var b = ConfigBackup.Create(c, null, "test", includeMedia: false);
        if (knownRoles) b.Hardware = new() { Devices = [new("foreign-fan", "Ventoinha antiga", nameof(LinkDeviceModel.FanRxSeries), LinkDeviceRole.Fan),
            new("foreign-pump", "Bomba antiga", nameof(LinkDeviceModel.LiquidCoolerTitanSeries), LinkDeviceRole.Pump)] };
        return b;
    }
    private static void Map(ProfileImportReview review)
    {
        foreach (var device in review.Devices) device.TargetKey = device.Role == LinkDeviceRole.Pump ? "hub:local/pump" : "hub:local/fan1";
        foreach (var curve in review.Curves) { curve.TargetSource = CurveSource.Cpu; if (curve.OriginalGroup != null) curve.TargetGroup = "Local"; }
        review.Confirmed = true;
    }
    private static string JsonOf(object value) => JsonSerializer.Serialize(value, Json.Compact);

    [Fact]
    public void A_gpu_source_requires_review_again_when_the_active_gpu_changes_without_a_topology_change()
    {
        var backup = Backup(); backup.Config.Mode = FanControlMode.Curve; backup.Config.Curve.Source = CurveSource.Gpu;
        var current = Current(); var snapshot = Ready(); snapshot.ActiveSensorGpuId = new string('A', 24);
        var review = new ProfileImportReview(backup, current, snapshot, BackupSections.Control) { Confirmed = true };
        string topology = ComputerTopology.Fingerprint(snapshot);
        snapshot.ActiveSensorGpuId = new string('B', 24);
        Assert.Equal(topology, ComputerTopology.Fingerprint(snapshot));
        Assert.Throws<InvalidOperationException>(() => review.Build(current, snapshot, true));
    }

    [Fact]
    public void Oversized_curve_collections_and_invalid_manifest_entries_are_rejected_before_review()
    {
        var backup = Backup();
        backup.Config.GroupCurves = Enumerable.Range(0, 513).ToDictionary(i => "Group " + i, _ => new FanCurveConfig());
        Assert.Throws<InvalidDataException>(() => new ProfileImportReview(backup, Current(), Ready(), BackupSections.Control));
        backup = Backup(); backup.Hardware!.Devices.Add(null!);
        Assert.Throws<InvalidDataException>(() => new ProfileImportReview(backup, Current(), Ready(), BackupSections.Profiles));
    }

    [Fact]
    public void A_global_curve_cannot_bypass_source_review_by_marking_it_as_a_skipped_group()
    {
        var backup = Backup(); backup.Config.Mode = FanControlMode.Curve;
        var current = Current(); var snapshot = Ready();
        var review = new ProfileImportReview(backup, current, snapshot, BackupSections.Control);
        Map(review); review.Curves.Single(c => c.OriginalGroup == null).SkipGroup = true;
        Assert.Throws<InvalidOperationException>(() => review.Build(current, snapshot, true));
    }

    [Fact]
    public void Foreign_names_and_channel_positions_are_not_automatic_correspondences()
    {
        var s = Ready(); var b = Backup(); var review = new ProfileImportReview(b, Current(), s, BackupSections.Profiles | BackupSections.Fans);
        Assert.Equal(2, review.Devices.Count); Assert.All(review.Devices, m => Assert.Null(m.TargetKey));
        Assert.DoesNotContain(review.Targets, t => t.Model == nameof(LinkDeviceModel.PumpLcd));
        Assert.Throws<InvalidOperationException>(() => review.Build(Current(), s, true));
    }

    [Fact]
    public void Exact_identity_is_a_suggestion_that_still_requires_review()
    {
        var c = Current(); var s = Ready(); var b = ConfigBackup.Create(c, null, "test", false, s);
        var review = new ProfileImportReview(b, c, s, BackupSections.Fans);
        Assert.All(review.Devices, m => Assert.True(m.Suggested));
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
        review.Confirmed = true; Assert.Equal(c.Fans.Count, review.Build(c, s, true).Fans.Count);
    }

    [Fact]
    public void Legacy_files_without_a_role_require_explicit_destinations_even_for_matching_keys()
    {
        var c = Current(); var s = Ready(); var b = ConfigBackup.Create(c, null, "test", false);
        var review = new ProfileImportReview(b, c, s, BackupSections.Fans);
        Assert.All(review.Devices, m => { Assert.Null(m.Role); Assert.Null(m.TargetKey); });
        foreach (var m in review.Devices) m.TargetKey = m.SourceKey;
        review.Confirmed = true; Assert.Equal(c.Fans.Count, review.Build(c, s, true).Fans.Count);
    }

    [Fact]
    public void Mapped_settings_keep_local_calibration_and_pump_floor_and_are_independent_copies()
    {
        var c = Current(); var s = Ready(); var b = Backup(); string currentBefore = JsonOf(c), sourceBefore = JsonOf(b);
        var review = new ProfileImportReview(b, c, s, BackupSections.Fans | BackupSections.Profiles); Map(review);
        var next = review.Build(c, s, true);
        Assert.Equal(48, next.Fans["hub:local/fan1"].Percent); Assert.Equal(1900, next.Fans["hub:local/fan1"].Calibration!.MaxRpm);
        Assert.Equal(60, next.Fans["hub:local/pump"].Percent); Assert.Null(next.Fans["hub:local/pump"].Calibration);
        var profile = next.Profiles.Single(); Assert.True(profile.GpuFanAuto); Assert.All(profile.Fans.Values, f => Assert.Null(f.Calibration));
        Assert.DoesNotContain(next.Fans.Keys, k => k.StartsWith("foreign"));
        next.Fans["hub:local/fan1"].Calibration!.Points.Add(new(99, 9999));
        Assert.Equal(currentBefore, JsonOf(c)); Assert.Equal(sourceBefore, JsonOf(b));
        Assert.Equal(JsonOf(review.Build(c, s, true)), JsonOf(review.Build(c, s, true)));
    }

    [Theory]
    [InlineData("foreign-pump", "hub:local/fan1")]
    [InlineData("foreign-fan", "hub:local/pump")]
    [InlineData("foreign-fan", "hub:local/lcd")]
    [InlineData("foreign-fan", "missing")]
    public void Incompatible_or_missing_destinations_are_rejected(string source, string target)
    {
        var c = Current(); var s = Ready(); var review = new ProfileImportReview(Backup(), c, s, BackupSections.Fans); Map(review);
        review.Devices.Single(m => m.SourceKey == source).TargetKey = target;
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
    }

    [Fact]
    public void Two_legacy_devices_cannot_be_assigned_to_one_target()
    {
        var c = Current(); var s = Ready(); var review = new ProfileImportReview(Backup(knownRoles: false), c, s, BackupSections.Fans); Map(review);
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
    }

    [Fact]
    public void Explicit_skip_does_not_modify_settings_and_imported_profiles_preserve_unmapped_manual_outputs()
    {
        var c = Current(); c.EditFan("hub:local/fan2").Linked = false; c.EditFan("hub:local/fan2").Percent = 81;
        var s = Ready(); var review = new ProfileImportReview(Backup(), c, s, BackupSections.Fans | BackupSections.Profiles);
        foreach (var m in review.Devices) m.Skip = true;
        review.Confirmed = true; var result = review.Build(c, s, true);
        Assert.Equal(JsonOf(c.Fans), JsonOf(result.Fans));
        result.Profiles.Single().ApplyTo(result);
        Assert.False(result.Fans["hub:local/fan2"].Linked); Assert.Equal(81, result.Fans["hub:local/fan2"].Percent);
        Assert.Equal("Entrada local", result.Fans["hub:local/fan1"].Name);
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("removed")]
    [InlineData("offline")]
    [InlineData("stale")]
    [InlineData("disconnected")]
    [InlineData("new-gpu")]
    public void Review_is_rejected_if_configuration_topology_or_connection_changes(string change)
    {
        var c = Current(); var s = Ready(); var review = new ProfileImportReview(Backup(), c, s, BackupSections.Fans); Map(review);
        switch (change)
        {
            case "revision": c.Revision++; break;
            case "removed": s.Fans.RemoveAt(0); break;
            case "offline": s.Hubs[0] = s.Hubs[0] with { Connected = false }; break;
            case "stale": s.Timestamp = DateTime.Now.AddSeconds(-9); break;
            case "new-gpu": s.SensorGpuChoices.Add(new(new string('C', 24), "Other")); break;
        }
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, change != "disconnected"));
    }

    [Fact]
    public void Missing_curve_source_needs_explicit_protection_and_cannot_silently_use_another_source()
    {
        var c = Current(); var s = Ready(); s.CoolantTemp = null;
        var b = Backup(false); b.Config.Mode = FanControlMode.Curve; b.Config.Curve.Source = CurveSource.Coolant;
        b.Config.Curve.FallbackPolicy = CurveFallbackPolicy.AllowAnyAvailable; b.Config.Curve.FallbackMinPercent = 20;
        var review = new ProfileImportReview(b, c, s, BackupSections.Control) { Confirmed = true };
        Assert.Null(review.Curves.Single().TargetSource); Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
        review.Curves.Single().KeepWithProtection = true; var result = review.Build(c, s, true);
        Assert.Equal(CurveSource.Coolant, result.Curve.Source); Assert.Equal(CurveFallbackPolicy.SafeSpeed, result.Curve.FallbackPolicy);
        Assert.True(result.Curve.FallbackMinPercent >= 85);
    }

    [Fact]
    public void Freshness_is_checked_again_and_a_different_gpu_needs_protection_until_its_readings_are_known()
    {
        var c = Current(); var s = Ready(); var b = Backup(false); b.Config.Mode = FanControlMode.Curve; b.Config.Curve.Source = CurveSource.Gpu;
        var review = new ProfileImportReview(b, c, s, BackupSections.Control) { Confirmed = true };
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true, gpuChanging: true));
        s.TelemetryHealth.Add(new() { Key = "gpu.temp", Validity = ReadingValidity.Stale });
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
        review.Curves.Single().KeepWithProtection = true; Assert.Equal(CurveSource.Gpu, review.Build(c, s, true).Curve.Source);
    }

    [Fact]
    public void Group_curves_have_explicit_destinations_and_preserve_unmapped_local_groups()
    {
        var c = Current(); var s = Ready(); var b = Backup(false);
        b.Config.GroupCurves["Antigo"] = new() { Source = CurveSource.Coolant };
        var review = new ProfileImportReview(b, c, s, BackupSections.Control) { Confirmed = true };
        var mapping = review.Curves.Single(); Assert.Null(mapping.TargetGroup);
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
        mapping.TargetGroup = "Local"; var result = review.Build(c, s, true);
        Assert.DoesNotContain("Antigo", result.GroupCurves.Keys); Assert.Equal(CurveSource.Coolant, result.GroupCurves["Local"].Source);
        mapping.SkipGroup = true; Assert.Equal(JsonOf(c.GroupCurves), JsonOf(review.Build(c, s, true).GroupCurves));
    }

    [Fact]
    public void Distinct_source_groups_cannot_overwrite_the_same_destination_within_one_profile()
    {
        var c = Current(); var s = Ready(); var b = Backup(false);
        b.Config.GroupCurves["A"] = new(); b.Config.GroupCurves["B"] = new();
        var review = new ProfileImportReview(b, c, s, BackupSections.Control) { Confirmed = true };
        foreach (var curve in review.Curves) curve.TargetGroup = "Local";
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
    }

    [Fact]
    public void Import_preserves_machine_preferences_safety_automation_and_lighting_destinations()
    {
        var c = Current(); var s = Ready(); c.Rgb.SyncRam = false; c.GpuFanAuto = true;
        var b = Backup(false); b.Config.Safety.FailSafeEnabled = false; b.Config.Safety.CpuCritical = 110;
        b.Config.SensorGpuId = new string('F', 24); b.Config.RgbGpuId = new string('F', 24); b.Config.Rgb.R = 130;
        b.Config.Rgb.SyncRam = true;
        var review = new ProfileImportReview(b, c, s, BackupSections.Control | BackupSections.Lighting | BackupSections.Safety);
        var result = review.Build(c, s, true);
        Assert.Equal(JsonOf(c.Safety), JsonOf(result.Safety)); Assert.Equal(JsonOf(c.Automation), JsonOf(result.Automation));
        Assert.Equal(c.SensorGpuId, result.SensorGpuId); Assert.Equal(c.RgbGpuId, result.RgbGpuId); Assert.True(result.GpuFanAuto);
        Assert.False(result.Rgb.SyncRam); Assert.Equal(130, result.Rgb.R); Assert.Equal(39, result.GlobalPercent);
    }

    [Fact]
    public void Name_conflicts_default_to_copies_and_only_explicit_replacement_removes_the_local_profile()
    {
        var c = Current(); c.Profiles.Add(new() { Name = "Meu perfil", GlobalPercent = 91 }); var s = Ready(); var b = Backup();
        var review = new ProfileImportReview(b, c, s, BackupSections.Profiles); Map(review);
        Assert.Equal("Meu perfil (2)", review.Profiles.Single().Name);
        var copied = review.Build(c, s, true); Assert.Equal(2, copied.Profiles.Count); Assert.Equal(91, copied.Profiles[0].GlobalPercent);
        review.Profiles.Single().Name = "meu perfil";
        Assert.Throws<InvalidOperationException>(() => review.Build(c, s, true));
        review.Profiles.Single().Replace = true; var replaced = review.Build(c, s, true);
        Assert.Single(replaced.Profiles); Assert.Equal(39, replaced.Profiles[0].GlobalPercent);
    }

    [Fact]
    public void Excluded_profiles_do_not_create_mapping_requirements_or_affect_local_profiles()
    {
        var c = Current(); var s = Ready(); var b = Backup(); var choices = new[] { new ImportProfileChoice { Index = 0, OriginalName = "Meu perfil", Name = "ignored", Include = false } };
        var review = new ProfileImportReview(b, c, s, BackupSections.Profiles, choices);
        Assert.Empty(review.Devices); Assert.Empty(review.Curves); Assert.Empty(review.Build(c, s, true).Profiles);
    }

    [Fact]
    public void Long_conflicting_names_are_suggested_within_the_limit_and_reserved_presets_are_not_overwritten()
    {
        var c = Current(); var s = Ready(); var b = Backup(); b.Config.Profiles[0].Name = new string('A', 80);
        c.Profiles.Add(new() { Name = b.Config.Profiles[0].Name });
        var review = new ProfileImportReview(b, c, s, BackupSections.Profiles); Map(review);
        Assert.Equal(80, review.Profiles[0].Name.Length); review.ValidateProfileNames(c);
        review.Profiles[0].Name = FanPresets.Balanced; Assert.Throws<InvalidOperationException>(() => review.ValidateProfileNames(c));
    }

    [Fact]
    public void Manifest_roundtrip_keeps_opaque_keys_and_old_files_remain_readable()
    {
        string path = Path.Combine(Path.GetTempPath(), "LinkFlow-mapping-" + Guid.NewGuid().ToString("N") + ".linkflow");
        try
        {
            var b = ConfigBackup.Create(Current(), null, "test", false, Ready()); b.Save(path);
            var loaded = ConfigBackup.Load(path); Assert.Equal(4, loaded.Hardware!.Devices.Count);
            Assert.Equal(LinkDeviceRole.Pump, loaded.Hardware.Devices.Single(d => d.Key.EndsWith("/pump")).Role);
            b.Hardware = null; b.Save(path); Assert.Null(ConfigBackup.Load(path).Hardware);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Oversized_profile_collections_are_rejected_before_creating_mapping_rows()
    {
        var b = Backup(false); b.Config.Profiles = Enumerable.Range(0, 129).Select(i => new FanProfile { Name = "P" + i }).ToList();
        Assert.Throws<InvalidDataException>(() => new ProfileImportReview(b, Current(), Ready(), BackupSections.Profiles));
    }

    [Fact]
    public void Unknown_curve_source_is_rejected_instead_of_becoming_an_unreviewed_default()
    {
        var backup = Backup(false); backup.Config.Curve.Source = (CurveSource)999;
        Assert.Throws<InvalidDataException>(() => new ProfileImportReview(backup, Current(), Ready(), BackupSections.Control));
    }

    [Fact]
    public async Task Reviewed_profile_crosses_the_service_pipe_with_local_keys_without_activating_its_policy()
    {
        using var fixture = new EngineFixture();
        EngineFixture.WaitUntil(() => fixture.Engine.GetSnapshot() is { HubConnected: true, SensorsReady: true, CpuName.Length: > 0 });
        string pipe = "LinkFlow.Setup.Mapping." + Guid.NewGuid().ToString("N");
        await using var server = new PipeEngineServer(fixture.Engine, pipe); server.Start();
        using var client = PipeEngineClient.TryConnect(TimeSpan.FromSeconds(15), pipe);
        Assert.NotNull(client);
        client.Start();
        var current = client.Config.Clone(); var snapshot = client.Snapshot!;
        var review = new ProfileImportReview(Backup(), current, snapshot, BackupSections.Profiles) { Confirmed = true };
        foreach (var map in review.Devices)
            map.TargetKey = snapshot.Fans.First(f => f.CanControlSpeed && (map.Role == LinkDeviceRole.Pump ? f.IsPump : !f.IsPump)).Key;
        var next = review.Build(current, snapshot, true);
        var accepted = await ReviewedConfigSubmission.SubmitAsync(client, next, current.Revision, CancellationToken.None, TimeSpan.FromSeconds(5));
        Assert.True(accepted.State is CommandState.Accepted or CommandState.Applied);
        EngineFixture.WaitUntil(() => fixture.Engine.GetConfig().Profiles.Count == 1 && client.Config.Profiles.Count == 1);
        var actual = fixture.Engine.GetConfig();
        Assert.Equal(current.GlobalPercent, actual.GlobalPercent); Assert.Equal(current.Mode, actual.Mode);
        Assert.All(actual.Profiles[0].Fans.Keys, key => Assert.Contains(snapshot.Fans, f => f.Key == key));
        Assert.Equal(current.Revision + 1, actual.Revision);
    }
}
