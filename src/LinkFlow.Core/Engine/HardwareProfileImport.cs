using System.Security.Cryptography;
using System.Text;

namespace LinkFlow.Core;

public sealed record BackupDeviceIdentity(string Key, string Name, string Model, LinkDeviceRole? Role);
public sealed class BackupHardwareManifest
{
    public int Version { get; set; } = 1;
    public List<BackupDeviceIdentity> Devices { get; set; } = [];
    public static BackupHardwareManifest Capture(EngineSnapshot snapshot) => new()
    {
        Devices = snapshot.Fans.Take(512).Select(f => new BackupDeviceIdentity(f.Key, f.DefaultName, f.Model,
            f.IsPump ? LinkDeviceRole.Pump : LinkDeviceCatalog.RoleOf(f.Model))).ToList()
    };
}

/// <summary>Pure review facts. Never discovers devices, opens a provider or sends a command.</summary>
public static class ComputerTopology
{
    public static string Fingerprint(EngineSnapshot s)
    {
        var parts = new[] { s.IsSimulated.ToString(), s.CpuName ?? "", s.SensorsReady.ToString() }
            .Concat(s.Hubs.Select(h => $"h:{h.Id}:{h.Connected}"))
            .Concat(s.Fans.Select(f => $"f:{f.Key}:{f.Model}:{f.IsPump}:{f.HubId}"))
            .Concat(s.SensorGpuChoices.Select(g => $"s:{g.Id}:{g.Selectable}"))
            .Concat(s.RgbGpuChoices.Select(g => $"r:{g.Id}:{g.Selectable}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts.Order(StringComparer.Ordinal)))));
    }
    public static bool Current(EngineSnapshot s, bool connected, DateTime? now = null) => connected &&
        (now ?? DateTime.Now) - s.Timestamp is var age && age >= TimeSpan.Zero && age <= TimeSpan.FromSeconds(5);
    public static bool Online(FanState fan, EngineSnapshot snapshot) => snapshot.HubConnected &&
        (fan.HubId == null || snapshot.Hubs.Any(h => h.Id == fan.HubId && h.Connected));
    public static bool HasSource(EngineSnapshot s, CurveSource source)
    {
        bool Fresh(string key, float? value) => value is > 0 and < 150 && float.IsFinite(value.Value) &&
            s.TelemetryHealth.FirstOrDefault(h => h.Key == key)?.Validity is null or ReadingValidity.Fresh;
        bool cpu = s.SensorsReady && s.CpuSensorAvailable && Fresh("cpu.temp", s.CpuTemp);
        bool gpu = s.SensorsReady && Fresh("gpu.temp", s.GpuTemp);
        return source switch { CurveSource.Cpu => cpu, CurveSource.Gpu => gpu, CurveSource.Coolant => s.HubConnected && Fresh("coolant.temp", s.CoolantTemp),
            CurveSource.MaxCpuGpu => cpu || gpu, _ => false };
    }
}

public sealed class ImportDeviceMapping
{
    public required string SourceKey { get; init; }
    public required string Name { get; init; }
    public LinkDeviceRole? Role { get; init; }
    public string? TargetKey { get; set; }
    public bool Skip { get; set; }
    public bool Suggested { get; init; }
}
public sealed class ImportProfileChoice
{
    public int Index { get; init; }
    public required string OriginalName { get; init; }
    public required string Name { get; set; }
    public bool Include { get; set; } = true;
    public bool Replace { get; set; }
}
public sealed class ImportCurveMapping
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public CurveSource OriginalSource { get; init; }
    public CurveSource? TargetSource { get; set; }
    public bool KeepWithProtection { get; set; }
    public string? OriginalGroup { get; init; }
    public string? TargetGroup { get; set; }
    public bool SkipGroup { get; set; }
    internal int? ProfileIndex { get; init; }
}

/// <summary>Detached import plan bound to one revision and one observed topology. Build validates all explicit decisions.</summary>
public sealed class ProfileImportReview
{
    private readonly ControlConfig _source;
    private readonly ControlConfig _baseline;
    private readonly string? _reviewedGpu;
    public long Revision => _baseline.Revision;
    public string Topology { get; }
    public BackupSections Sections { get; }
    public IReadOnlyList<ImportProfileChoice> Profiles { get; }
    public IReadOnlyList<ImportDeviceMapping> Devices { get; }
    public IReadOnlyList<ImportCurveMapping> Curves { get; }
    public IReadOnlyList<FanState> Targets { get; }
    public IReadOnlyList<string> GroupTargets { get; }
    public bool Confirmed { get; set; }

    public ProfileImportReview(ConfigBackup backup, ControlConfig current, EngineSnapshot snapshot, BackupSections sections,
        IEnumerable<ImportProfileChoice>? selectedProfiles = null)
    {
        ValidateSize(backup);
        _source = backup.Config.Clone(); _source.Normalize(); _baseline = current.Clone();
        _reviewedGpu = snapshot.ActiveSensorGpuId;
        void ValidSource(FanCurveConfig curve)
        {
            if (!Enum.IsDefined(curve.Source)) throw new InvalidDataException("Fonte de curva inválida no backup.");
        }
        ValidSource(_source.Curve);
        foreach (var curve in _source.GroupCurves.Values) ValidSource(curve);
        foreach (var profile in _source.Profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 80) throw new InvalidDataException("Nome de perfil inválido no backup.");
            profile.Curve ??= new(); profile.Curve.Normalize();
            ValidSource(profile.Curve);
            if (!Enum.IsDefined(profile.Mode)) profile.Mode = FanControlMode.Fixed;
            foreach (var curve in profile.GroupCurves?.Select(kv => kv.Value) ?? []) { curve.Normalize(); ValidSource(curve); }
            profile.GlobalPercent = Math.Clamp(profile.GlobalPercent, (byte)FanLimits.MinPercent, (byte)100);
        }
        Topology = ComputerTopology.Fingerprint(snapshot);
        Sections = sections & ~BackupSections.Safety;
        var existing = current.Profiles.Select(p => p.Name).Concat(FanPresets.All.Select(p => p.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Profiles = selectedProfiles?.Select(p => new ImportProfileChoice { Index = p.Index, OriginalName = p.OriginalName, Name = p.Name, Include = p.Include, Replace = p.Replace }).ToArray()
            ?? _source.Profiles.Select((p, i) =>
            {
                string name = p.Name; int suffix = 1;
                while (existing.Contains(name)) { string tail = " (" + ++suffix + ")"; name = p.Name[..Math.Min(p.Name.Length, 80 - tail.Length)] + tail; }
                existing.Add(name); return new ImportProfileChoice { Index = i, OriginalName = p.Name, Name = name };
            }).ToArray();
        if (Profiles.Any(p => p.Index < 0 || p.Index >= _source.Profiles.Count) || Profiles.Select(p => p.Index).Distinct().Count() != Profiles.Count)
            throw new InvalidDataException("Seleção de perfis inválida.");
        Targets = snapshot.Fans.Where(f => f.CanControlSpeed && ComputerTopology.Online(f, snapshot)).ToArray();
        var sourceFans = new List<KeyValuePair<string, FanOverride>>();
        if (sections.HasFlag(BackupSections.Fans)) sourceFans.AddRange(_source.Fans);
        if (sections.HasFlag(BackupSections.Profiles))
            sourceFans.AddRange(Profiles.Where(p => p.Include).SelectMany(p => _source.Profiles[p.Index].Fans));
        var keys = sourceFans.GroupBy(p => p.Key, StringComparer.Ordinal).ToArray();
        if (keys.Length > 512) throw new InvalidDataException("O backup contém dispositivos demais para uma revisão.");
        if (keys.Any(k => string.IsNullOrWhiteSpace(k.Key) || k.Key.Length > 512)) throw new InvalidDataException("Identificador de dispositivo inválido no backup.");
        var manifest = backup.Hardware is { Version: 1 } m ? (m.Devices ?? []).Take(513).GroupBy(d => d.Key).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal) : new Dictionary<string, BackupDeviceIdentity>();
        Devices = keys.Select(group =>
        {
            manifest.TryGetValue(group.Key, out var identity);
            var role = identity?.Role is { } known && Enum.IsDefined(known) ? (LinkDeviceRole?)known : null;
            var exact = role == null ? [] : Targets.Where(t => t.Key == group.Key && Compatible(role, t)).ToArray();
            string name = group.First().Value.Name ?? (_source.Fans.TryGetValue(group.Key, out var sourceSettings) ? sourceSettings.Name : null) ?? identity?.Name ?? group.Key;
            name = name[..Math.Min(name.Length, 256)];
            return new ImportDeviceMapping { SourceKey = group.Key, Name = name, Role = role,
                TargetKey = exact.Length == 1 ? exact[0].Key : null, Suggested = exact.Length == 1 };
        }).ToArray();
        GroupTargets = current.Fans.Values.Select(f => f.Group).Concat(sections.HasFlag(BackupSections.Fans) ? _source.Fans.Values.Select(f => f.Group) : [])
            .Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var curves = new List<ImportCurveMapping>();
        void Add(string id, string name, FanCurveConfig curve, int? profile = null, string? group = null) => curves.Add(new ImportCurveMapping
        { Id = id, Name = name, OriginalSource = curve.Source, TargetSource = ComputerTopology.HasSource(snapshot, curve.Source) ? curve.Source : null,
            ProfileIndex = profile, OriginalGroup = group, TargetGroup = group != null && GroupTargets.Contains(group) ? group : null });
        if (sections.HasFlag(BackupSections.Control))
        {
            if (_source.Mode == FanControlMode.Curve) Add("control", "Global", _source.Curve);
            foreach (var (group, curve) in _source.GroupCurves) Add("group:" + group, group, curve, group: group);
        }
        if (sections.HasFlag(BackupSections.Profiles))
            foreach (var profile in Profiles.Where(p => p.Include))
            {
                var p = _source.Profiles[profile.Index];
                if (p.Mode == FanControlMode.Curve) Add($"profile:{profile.Index}", profile.Name, p.Curve, profile.Index);
                foreach (var (group, curve) in p.GroupCurves ?? []) Add($"profile:{profile.Index}/group:{group}", profile.Name + " · " + group, curve, profile.Index, group);
            }
        Curves = curves;
    }

    private static void ValidateSize(ConfigBackup backup)
    {
        var config = backup.Config;
        if (config.Profiles?.Count > 128) throw new InvalidDataException("O backup contém perfis demais para uma revisão.");
        int curves = 1;
        void CheckGroups(IReadOnlyDictionary<string, FanCurveConfig>? groups)
        {
            curves += groups?.Count ?? 0;
            if (curves > 512) throw new InvalidDataException("O backup contém curvas demais para uma revisão.");
            if (groups?.Keys.Any(g => string.IsNullOrWhiteSpace(g) || g.Length > 80) == true)
                throw new InvalidDataException("Nome de grupo inválido no backup.");
        }
        void CheckFans(IReadOnlyDictionary<string, FanOverride>? fans)
        {
            if (fans?.Count > 512) throw new InvalidDataException("O backup contém dispositivos demais para uma revisão.");
        }
        CheckGroups(config.GroupCurves); CheckFans(config.Fans);
        foreach (var profile in config.Profiles ?? [])
        {
            if (profile == null) continue;
            CheckGroups(profile.GroupCurves); CheckFans(profile.Fans);
            if (++curves > 512) throw new InvalidDataException("O backup contém curvas demais para uma revisão.");
        }
        if (backup.Hardware is { Version: 1, Devices: { } devices } &&
            (devices.Count > 512 || devices.Any(d => d == null || string.IsNullOrWhiteSpace(d.Key) || d.Key.Length > 512)))
            throw new InvalidDataException("Manifesto de dispositivos inválido no backup.");
    }

    public static bool Compatible(LinkDeviceRole? role, FanState target) => target.CanControlSpeed && role switch
    { LinkDeviceRole.Pump => target.IsPump, LinkDeviceRole.Fan => !target.IsPump && LinkDeviceCatalog.IsFan(target.Model), null => true, _ => false };

    public void Validate(ControlConfig current, EngineSnapshot snapshot, bool connected, bool gpuChanging = false)
    {
        if (!ComputerTopology.Current(snapshot, connected)) throw new InvalidOperationException("Aguardando uma conexão e leituras atuais do motor.");
        if (current.Revision != Revision || ComputerTopology.Fingerprint(snapshot) != Topology)
            throw new InvalidOperationException("Configuração ou hardware mudou. Recomece a revisão.");
        if (_reviewedGpu != snapshot.ActiveSensorGpuId && Curves.Any(c => !c.KeepWithProtection &&
            c.TargetSource is CurveSource.Gpu or CurveSource.MaxCpuGpu))
            throw new InvalidOperationException("Configuração ou hardware mudou. Recomece a revisão.");
        if ((Devices.Count > 0 || Curves.Count > 0) && !Confirmed) throw new InvalidOperationException("Confirme a revisão dos mapeamentos.");
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mapping in Devices)
        {
            if (mapping.Skip) { if (mapping.TargetKey != null) throw new InvalidOperationException("Mapeamento ignorado com destino."); continue; }
            var target = snapshot.Fans.SingleOrDefault(f => f.Key == mapping.TargetKey);
            if (target == null || !ComputerTopology.Online(target, snapshot) || !Compatible(mapping.Role, target))
                throw new InvalidOperationException("Escolha um destino compatível ou ignore cada dispositivo explicitamente.");
            if (!mapped.Add(target.Key)) throw new InvalidOperationException("Dois dispositivos de origem não podem usar o mesmo destino.");
        }
        var groupDestinations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var curve in Curves)
        {
            if (curve.OriginalGroup == null && curve.SkipGroup)
                throw new InvalidOperationException("A curva global não pode ser ignorada como um grupo.");
            if (curve.OriginalGroup != null)
            {
                if (curve.SkipGroup) continue;
                if (curve.TargetGroup == null || !GroupTargets.Contains(curve.TargetGroup) || !groupDestinations.Add($"{curve.ProfileIndex}:{curve.TargetGroup}"))
                    throw new InvalidOperationException("Escolha grupos de destino distintos ou ignore a curva de grupo.");
            }
            if (!curve.KeepWithProtection && (curve.TargetSource == null || !ComputerTopology.HasSource(snapshot, curve.TargetSource.Value) ||
                gpuChanging && curve.TargetSource is CurveSource.Gpu or CurveSource.MaxCpuGpu))
                throw new InvalidOperationException("Revise a fonte da curva ou escolha manter a fonte com proteção.");
        }
        ValidateProfileNames(current);
    }

    public void ValidateProfileNames(ControlConfig current)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Profiles.Where(p => p.Include && Sections.HasFlag(BackupSections.Profiles)))
        {
            if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim().Length > 80 || !names.Add(p.Name.Trim()) || FanPresets.All.Any(preset => preset.Key.Equals(p.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Escolha nomes únicos de até 80 caracteres para os perfis.");
            if (!p.Replace && current.Profiles.Any(existing => existing.Name.Equals(p.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Já existe um perfil com esse nome. Renomeie ou escolha substituí-lo.");
        }
    }

    public ControlConfig Build(ControlConfig current, EngineSnapshot snapshot, bool connected, bool gpuChanging = false)
    {
        Validate(current, snapshot, connected, gpuChanging);
        var source = _source.Clone();
        if (source.Mode != FanControlMode.Curve) source.Curve = current.Curve.Clone();
        var reviewedGroups = new Dictionary<string, Dictionary<string, FanCurveConfig>>(StringComparer.Ordinal);
        foreach (var mapping in Curves)
        {
            if (mapping.SkipGroup) continue;
            var profile = mapping.ProfileIndex is { } index ? source.Profiles[index] : null;
            var curve = mapping.OriginalGroup is { } group ? (profile == null ? source.GroupCurves : profile.GroupCurves!)[group] : profile?.Curve ?? source.Curve;
            curve.Source = mapping.KeepWithProtection ? mapping.OriginalSource : mapping.TargetSource!.Value;
            curve.FallbackPolicy = CurveFallbackPolicy.SafeSpeed;
            byte localFloor = _baseline.GroupCurves.Values.Select(g => g.FallbackMinPercent).Append(_baseline.Curve.FallbackMinPercent).Max();
            curve.FallbackMinPercent = Math.Max((byte)70, Math.Max(localFloor, curve.FallbackMinPercent));
            if (mapping.OriginalGroup != null)
            {
                string container = mapping.ProfileIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "control";
                if (!reviewedGroups.TryGetValue(container, out var groups)) reviewedGroups[container] = groups = [];
                groups[mapping.TargetGroup!] = curve;
            }
        }
        Dictionary<string, FanCurveConfig> Groups(string container)
        {
            var result = current.GroupCurves.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
            if (reviewedGroups.TryGetValue(container, out var imported)) foreach (var (key, curve) in imported) result[key] = curve;
            return result;
        }
        source.GroupCurves = Groups("control");
        foreach (var choice in Profiles.Where(p => p.Include)) source.Profiles[choice.Index].GroupCurves = Groups(choice.Index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Dictionary<string, FanOverride> Map(IReadOnlyDictionary<string, FanOverride> fans)
        {
            var result = new Dictionary<string, FanOverride>(StringComparer.Ordinal);
            foreach (var mapping in Devices.Where(m => !m.Skip))
            {
                if (!fans.TryGetValue(mapping.SourceKey, out var value)) continue;
                var target = Targets.Single(t => t.Key == mapping.TargetKey);
                var next = value.Clone(); next.Calibration = current.GetFan(target.Key).Calibration?.Clone();
                next.Percent = Math.Clamp(Math.Max(next.Percent, (byte)(target.IsPump ? FanLimits.PumpMinPercent : next.Calibration?.MinPercent ?? FanLimits.MinPercent)), (byte)FanLimits.MinPercent, (byte)100);
                result[target.Key] = next;
            }
            return result;
        }
        source.Fans = Sections.HasFlag(BackupSections.Fans) ? Map(source.Fans) : [];
        source.Profiles = Sections.HasFlag(BackupSections.Profiles) ? Profiles.Where(p => p.Include).Select(choice =>
        {
            var profile = source.Profiles[choice.Index]; profile.Name = choice.Name.Trim(); profile.Fans = Map(profile.Fans);
            // Existing manual outputs outside the imported map must not be relinked by FanProfile.ApplyTo.
            foreach (string key in current.Fans.Keys.Concat(Targets.Select(t => t.Key)).Distinct(StringComparer.Ordinal))
                if (!profile.Fans.ContainsKey(key))
                {
                    var local = current.GetFan(key); profile.Fans[key] = new() { Linked = local.Linked, Percent = local.Percent };
                }
            foreach (var value in profile.Fans.Values) { value.Calibration = null; value.Name = null; value.Group = null; }
            if (profile.Mode != FanControlMode.Curve) profile.Curve = current.Curve.Clone();
            profile.Curve.FallbackPolicy = CurveFallbackPolicy.SafeSpeed;
            profile.Curve.FallbackMinPercent = Math.Max((byte)70, Math.Max(current.Curve.FallbackMinPercent, profile.Curve.FallbackMinPercent));
            profile.GpuFanAuto = true; return profile;
        }).ToList() : [];
        source.Safety = current.Safety.Clone(); source.Automation = current.Automation.Clone();
        if (Sections.HasFlag(BackupSections.Control)) source.ActivePreset = "Personalizado";
        source.GpuFanAuto = current.GpuFanAuto; source.GpuFanPercent = current.GpuFanPercent;
        source.Rgb.RxColors = new(current.Rgb.RxColors);
        source.Rgb.SyncHub = current.Rgb.SyncHub; source.Rgb.SyncLcd = current.Rgb.SyncLcd;
        source.Rgb.SyncGpu = current.Rgb.SyncGpu; source.Rgb.SyncMotherboard = current.Rgb.SyncMotherboard;
        source.Rgb.SyncRam = current.Rgb.SyncRam; source.Rgb.SyncPeripherals = current.Rgb.SyncPeripherals;
        var nextConfig = current.Clone();
        if (Sections.HasFlag(BackupSections.Profiles))
            foreach (var choice in Profiles.Where(p => p.Include && p.Replace)) nextConfig.Profiles.RemoveAll(p => p.Name.Equals(choice.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        ConfigBackup.ApplyTo(nextConfig, source, Sections);
        nextConfig.Normalize(); return nextConfig;
    }
}
