using LinkFlow.Core;

namespace LinkFlow.App.ViewModels;

public sealed class ImportSectionItem(BackupSections section, string title, string description, bool available) : ObservableObject
{
    private bool _isChecked = available;
    public BackupSections Section => section;
    public string Title => title;
    public string Description => description;
    public bool IsAvailable { get; } = available;
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

public sealed record SetupGpuOption(string? Id, string Label, bool Selectable = true)
{
    public override string ToString() => Label;
}
public sealed class SetupDeviceRow : ObservableObject
{
    private string _name, _group;
    public SetupDeviceRow(FanState device, ControlConfig config)
    {
        Device = device; var settings = config.GetFan(device.Key);
        _name = settings.Name ?? device.DefaultName; _group = settings.Group ?? string.Empty;
    }
    public FanState Device { get; }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Group { get => _group; set => SetProperty(ref _group, value); }
    public string Detail => (Device.IsPump ? SetupUiText.Pump : SetupUiText.Fan) + " · " +
        (Device.HubId is { } hub ? "LINK " + hub[..Math.Min(6, hub.Length)] + " · " : "") + HardwareRoutingText.Channel + " " + (Device.PhysicalChannel ?? Device.Channel);
}
public sealed class SetupIntegrationRow(string name, bool available, bool selected, Action<ControlConfig, bool> apply) : ObservableObject
{
    private bool _selected = selected;
    public string Name => name;
    public bool Available => available;
    public bool Selected { get => _selected; set { if (available) SetProperty(ref _selected, value); } }
    public string Detail => available ? CompatibilityUiText.Available : SetupUiText.Unavailable;
    public void Apply(ControlConfig config) => apply(config, Selected);
}
public sealed class SetupProfileRow(ImportProfileChoice choice) : ObservableObject
{
    public ImportProfileChoice Choice { get; } = choice;
    public string OriginalName => Choice.OriginalName;
    public string Name { get => Choice.Name; set { Choice.Name = value; OnPropertyChanged(); } }
    public bool Include { get => Choice.Include; set { Choice.Include = value; OnPropertyChanged(); } }
    public bool Replace { get => Choice.Replace; set { Choice.Replace = value; OnPropertyChanged(); } }
}
public sealed record SetupTargetOption(string Label, string? Key = null, bool Skip = false)
{
    public override string ToString() => Label;
}
public sealed class SetupMappingRow : ObservableObject
{
    private SetupTargetOption _selected;
    private readonly Action _changed;
    public SetupMappingRow(ImportDeviceMapping mapping, IReadOnlyList<FanState> targets, ControlConfig current, Action changed)
    {
        Mapping = mapping; _changed = changed;
        Options = new[] { new SetupTargetOption(SetupUiText.Unresolved), new SetupTargetOption(SetupUiText.Skip, Skip: true) }
            .Concat(targets.Where(t => ProfileImportReview.Compatible(mapping.Role, t)).Select(t => new SetupTargetOption(
                (current.GetFan(t.Key).Name ?? t.DefaultName) + " · " + (t.IsPump ? SetupUiText.Pump : SetupUiText.Fan) + " · " +
                HardwareRoutingText.Channel + " " + (t.PhysicalChannel ?? t.Channel) +
                (t.HubId is { } hub ? " · LINK " + hub[..Math.Min(6, hub.Length)] : ""), t.Key))).ToArray();
        _selected = Options.FirstOrDefault(o => o.Key != null && o.Key == mapping.TargetKey) ?? Options[0];
    }
    public ImportDeviceMapping Mapping { get; }
    public string Name => Mapping.Name;
    public string Detail => Mapping.Role == null ? SetupUiText.UnknownRole : Mapping.Suggested ? SetupUiText.Suggestion : Mapping.Role == LinkDeviceRole.Pump ? SetupUiText.Pump : Mapping.Role == LinkDeviceRole.Fan ? SetupUiText.Fan : SetupUiText.Unknown;
    public IReadOnlyList<SetupTargetOption> Options { get; }
    public SetupTargetOption Selected
    {
        get => _selected;
        set { if (!SetProperty(ref _selected, value)) return; Mapping.TargetKey = value.Key; Mapping.Skip = value.Skip; _changed(); }
    }
}
public sealed record SetupSourceOption(string Label, CurveSource? Source = null, bool Protection = false)
{
    public override string ToString() => Label;
}
public sealed class SetupCurveRow : ObservableObject
{
    private SetupSourceOption _selected;
    private readonly Action _changed;
    private SetupTargetOption _group;
    public SetupCurveRow(ImportCurveMapping mapping, EngineSnapshot snapshot, bool gpuChanging, IReadOnlyList<string> groups, Action changed)
    {
        Mapping = mapping; _changed = changed;
        Options = new[] { new SetupSourceOption(SetupUiText.Unresolved) }.Concat(Enum.GetValues<CurveSource>()
            .Where(s => ComputerTopology.HasSource(snapshot, s) && !(gpuChanging && s is CurveSource.Gpu or CurveSource.MaxCpuGpu))
            .Select(s => new SetupSourceOption(SetupUiText.Source(s), s)))
            .Append(new SetupSourceOption(SetupUiText.ProtectedSource, mapping.OriginalSource, true)).ToArray();
        _selected = Options.FirstOrDefault(o => !o.Protection && o.Source != null && o.Source == mapping.TargetSource) ?? Options[0];
        Mapping.TargetSource = _selected.Source;
        GroupOptions = new[] { new SetupTargetOption(SetupUiText.Unresolved), new SetupTargetOption(SetupUiText.Skip, Skip: true) }
            .Concat(groups.Select(g => new SetupTargetOption(g, g))).ToArray();
        _group = GroupOptions.FirstOrDefault(o => o.Key != null && o.Key == mapping.TargetGroup) ?? GroupOptions[0];
    }
    public ImportCurveMapping Mapping { get; }
    public string Name => Mapping.Name;
    public string Original => SetupUiText.Source(Mapping.OriginalSource);
    public bool IsGroup => Mapping.OriginalGroup != null;
    public IReadOnlyList<SetupTargetOption> GroupOptions { get; }
    public SetupTargetOption Group
    {
        get => _group;
        set { if (!SetProperty(ref _group, value)) return; Mapping.TargetGroup = value.Key; Mapping.SkipGroup = value.Skip; _changed(); }
    }
    public IReadOnlyList<SetupSourceOption> Options { get; }
    public SetupSourceOption Selected
    {
        get => _selected;
        set { if (!SetProperty(ref _selected, value)) return; Mapping.TargetSource = value.Source; Mapping.KeepWithProtection = value.Protection; _changed(); }
    }
}
