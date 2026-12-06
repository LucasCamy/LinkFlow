using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.ViewModels;

public sealed class ComputerSetupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly bool _importOnly;
    private ControlConfig _baseline = new();
    private string _topology = string.Empty;
    private ConfigBackup? _backup;
    private ProfileImportReview? _review;
    private CommandReceipt? _accepted;
    private string _fileName = SetupUiText.NoFile, _error = string.Empty, _status = string.Empty;
    private int _step;
    private bool _busy, _confirmed;
    private SetupGpuOption _sensorGpu = new(null, HardwareRoutingText.Auto), _rgbGpu = new(null, HardwareRoutingText.Auto);
    public ComputerSetupViewModel(MainViewModel main, ConfigBackup? backup = null, bool importOnly = false)
    {
        _main = main; _importOnly = importOnly;
        NextCommand = new RelayCommand(Next, () => CanNext);
        BackCommand = new RelayCommand(Back, () => CanBack);
        RestartCommand = new RelayCommand(Restart, () => !IsBusy && Step < 5);
        SkipUnmatchedCommand = new RelayCommand(() => { foreach (var row in Mappings.Where(m => m.Selected.Key == null && !m.Selected.Skip)) row.Selected = row.Options.First(o => o.Skip); });
        ClearFileCommand = new RelayCommand(() => { _backup = null; FileName = SetupUiText.NoFile; ConfigureImport(); });
        Restart();
        if (backup != null) SetBackup(backup, backup.Machine ?? SetupUiText.Profiles);
    }
    public string Title => _importOnly ? SetupUiText.ImportTitle : SetupUiText.Title;
    public string Stage => _importOnly ? SetupUiText.ImportStage(Step) : SetupUiText.Stage(Step);
    public int Step { get => _step; private set { _step = value; Error = ""; Notify(); } }
    public bool IsComputer => Step == 0;
    public bool IsDevices => Step == 1;
    public bool IsImport => Step == 2;
    public bool IsMapping => Step == 3;
    public bool IsReview => Step == 4;
    public bool IsDone => Step == 5;
    public bool CanInteract => !IsBusy;
    public bool ShowNext => !IsDone;
    public string CloseLabel => IsDone ? SetupUiText.Close : SetupUiText.Cancel;
    public bool IsBusy { get => _busy; private set { SetProperty(ref _busy, value); Notify(); } }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string CompletionDetails
    {
        get
        {
            if (_accepted == null) return string.Empty;
            var receipt = _main.Engine.Operations.FirstOrDefault(c => c.Id == _accepted.Id) ?? _accepted;
            var saved = _main.Engine.Persistence;
            var state = saved.SavedRevision >= receipt.Revision ? PersistenceState.Saved : saved.State == PersistenceState.NotRequired ? PersistenceState.NotRequired :
                saved.State == PersistenceState.Failed && saved.ActiveRevision >= receipt.Revision ? PersistenceState.Failed : PersistenceState.Pending;
            return SetupUiText.Persistence + ": " + OperationalText.Persistence(state) + "\n" + SetupUiText.Confirmation + ": " +
                OperationalText.Command(receipt.State) + " · " + OperationalText.Confirmation(receipt.Confirmation) + "\n" + OperationalText.ConfirmationHint;
        }
    }
    public string FileName { get => _fileName; private set => SetProperty(ref _fileName, value); }
    public bool HasBackup => _backup != null;
    public bool HasMappings => Mappings.Count + Curves.Count > 0;
    public bool HasProfiles => Profiles.Count > 0;
    public bool ShowCalibration => IsDone && !_importOnly && _main.Snapshot.Fans.Any(f => !f.IsPump && f.CanControlSpeed && ComputerTopology.Online(f, _main.Snapshot));
    public bool CanBack => !IsBusy && Step > (_importOnly ? 2 : 0) && Step < 5;
    public bool Stale => _main.Engine.Config.Revision != _baseline.Revision || ComputerTopology.Fingerprint(_main.Snapshot) != _topology;
    public string Notice => _main.Snapshot.IsSimulated ? CompatibilityUiText.Simulation : string.Empty;
    public string StateNotice => !ComputerTopology.Current(_main.Snapshot, _main.Engine.IsConnected) || !_main.CanControl ? SetupUiText.ReadOnly : Stale && !IsDone ? SetupUiText.Stale : string.Empty;
    public bool CanNext => !IsBusy && !IsDone && !_main.UiWorkStopped && StateNotice.Length == 0 &&
        (Step != 2 || !_importOnly || HasBackup) && (Step != 2 || !HasBackup || Sections != BackupSections.None) &&
        (Step != 2 || Sections != BackupSections.Profiles || Profiles.Any(p => p.Include)) &&
        (Step is not (3 or 4) || MappingIssue.Length == 0);
    public bool CanApply => Step == 4 && CanNext;
    public string NextLabel => Step == 4 ? SetupUiText.Apply : SetupUiText.Next;
    public string HardwareSummary => string.Join("\n", new[] { _main.Snapshot.CpuName ?? "CPU —", _main.Snapshot.GpuName ?? "GPU —",
        _main.Snapshot.HubConnected ? $"iCUE LINK · {_main.Snapshot.Hubs.Count} hub(s) · {_main.Snapshot.Fans.Count} {HardwareRoutingText.Devices}" : SetupUiText.NoHub });
    public ObservableCollection<SetupDeviceRow> Devices { get; } = [];
    public ObservableCollection<SetupIntegrationRow> Integrations { get; } = [];
    public ObservableCollection<ImportSectionItem> ImportSections { get; } = [];
    public ObservableCollection<SetupProfileRow> Profiles { get; } = [];
    public ObservableCollection<SetupMappingRow> Mappings { get; } = [];
    public ObservableCollection<SetupCurveRow> Curves { get; } = [];
    public ObservableCollection<string> Summary { get; } = [];
    public IReadOnlyList<SetupGpuOption> SensorOptions { get; private set; } = [];
    public IReadOnlyList<SetupGpuOption> RgbOptions { get; private set; } = [];
    public SetupGpuOption SensorGpu { get => _sensorGpu; set { if (SetProperty(ref _sensorGpu, value)) MappingChanged(); } }
    public SetupGpuOption RgbGpu { get => _rgbGpu; set { if (SetProperty(ref _rgbGpu, value)) MappingChanged(); } }
    private bool GpuChanging => !_importOnly && SensorGpu.Id != _baseline.SensorGpuId;
    public bool MappingsConfirmed
    {
        get => _confirmed;
        set { _confirmed = value; if (_review != null) _review.Confirmed = value; Notify(); }
    }
    public string MappingIssue
    {
        get
        {
            if (_review == null) return string.Empty;
            try { _review.Validate(_main.Engine.Config, _main.Snapshot, _main.Engine.IsConnected, GpuChanging); return string.Empty; }
            catch (Exception ex) when (ex is InvalidOperationException) { return SetupUiText.Error(ex); }
        }
    }
    public ICommand NextCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand RestartCommand { get; }
    public ICommand SkipUnmatchedCommand { get; }
    public ICommand ClearFileCommand { get; }
    public event Action? ApplyRequested;
    public BackupSections Sections => ImportSections.Where(s => s.IsChecked && s.IsAvailable).Aggregate(BackupSections.None, (all, s) => all | s.Section);

    public void Restart()
    {
        _baseline = _main.Engine.Config.Clone(); _topology = ComputerTopology.Fingerprint(_main.Snapshot); _review = null; _confirmed = false;
        Devices.Clear(); Integrations.Clear(); Mappings.Clear(); Curves.Clear();
        foreach (var fan in _main.Snapshot.Fans.Where(f => f.CanControlSpeed && ComputerTopology.Online(f, _main.Snapshot))) Devices.Add(new(fan, _baseline));
        static IReadOnlyList<SetupGpuOption> Options(IEnumerable<GpuChoice> choices, string? saved)
        {
            var result = new List<SetupGpuOption> { new(null, HardwareRoutingText.Auto) };
            result.AddRange(choices.Select(g => new SetupGpuOption(g.Id, g.Name + " · " + g.Id[..Math.Min(6, g.Id.Length)], g.Selectable)));
            if (saved != null && result.All(o => o.Id != saved)) result.Add(new(saved, HardwareRoutingText.Missing, false));
            return result;
        }
        SensorOptions = Options(_main.Snapshot.SensorGpuChoices, _baseline.SensorGpuId); RgbOptions = Options(_main.Snapshot.RgbGpuChoices, _baseline.RgbGpuId);
        _sensorGpu = SensorOptions.First(o => o.Id == _baseline.SensorGpuId); _rgbGpu = RgbOptions.First(o => o.Id == _baseline.RgbGpuId);
        var s = _main.Snapshot; var rgb = _baseline.Rgb;
        Integrations.Add(new("iCUE LINK", s.HubConnected, rgb.SyncHub, (c, v) => c.Rgb.SyncHub = v));
        Integrations.Add(new(SetupUiText.Source(CurveSource.Gpu), s.GpuRgbAvailable, rgb.SyncGpu, (c, v) => c.Rgb.SyncGpu = v));
        Integrations.Add(new(OperationalText.Pick("Placa-mãe", "Motherboard"), s.MotherboardRgbAvailable, rgb.SyncMotherboard, (c, v) => c.Rgb.SyncMotherboard = v));
        Integrations.Add(new("RAM", s.RamRgbAvailable, rgb.SyncRam, (c, v) => c.Rgb.SyncRam = v));
        Integrations.Add(new("LCD", s.LcdConnected, rgb.SyncLcd, (c, v) => c.Rgb.SyncLcd = v));
        Integrations.Add(new("Logitech", _main.PeripheralCompatibility?.BackendAvailable ?? s.PeripheralsRgbAvailable, rgb.SyncPeripherals, (c, v) => c.Rgb.SyncPeripherals = v));
        ConfigureImport(); Step = _importOnly ? 2 : 0;
        OnPropertiesChanged(nameof(SensorOptions), nameof(RgbOptions), nameof(SensorGpu), nameof(RgbGpu), nameof(HardwareSummary));
    }
    private void ConfigureImport()
    {
        ImportSections.Clear(); Profiles.Clear(); _review = null; Mappings.Clear(); Curves.Clear();
        if (_backup != null)
        {
            void Section(BackupSections section, string title, bool available)
            {
                var row = new ImportSectionItem(section, title, "", available) { IsChecked = section == BackupSections.Profiles && available };
                row.PropertyChanged += (_, _) => { _review = null; Notify(); }; ImportSections.Add(row);
            }
            Section(BackupSections.Profiles, SetupUiText.ProfilesSection, _backup.Config.Profiles.Count > 0);
            Section(BackupSections.Control, SetupUiText.ControlSection, true);
            Section(BackupSections.Fans, SetupUiText.FansSection, _backup.Config.Fans.Count > 0);
            Section(BackupSections.Lighting, SetupUiText.LightingSection, true);
            Section(BackupSections.Lcd, SetupUiText.LcdSection, true);
            Section(BackupSections.Ui, SetupUiText.UiSection, _backup.Ui != null);
            var initial = new ProfileImportReview(_backup, _baseline, _main.Snapshot, BackupSections.Profiles);
            foreach (var choice in initial.Profiles) Profiles.Add(new(choice));
        }
        Notify();
    }
    public void SetBackup(ConfigBackup backup, string fileName)
    {
        _backup = backup; FileName = fileName; ConfigureImport(); Step = 2;
    }
    public async Task LoadBackupAsync(string path)
    {
        IsBusy = true; Error = ""; Status = SetupUiText.Loading;
        try { var backup = await BackupFileOperations.LoadAsync(path, _main.UiWorkToken); SetBackup(backup, Path.GetFileName(path)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = SetupUiText.Failed + SetupUiText.Error(ex); }
        finally { IsBusy = false; Status = ""; }
    }
    private ControlConfig LocalDraft()
    {
        var config = _baseline.Clone();
        if (_importOnly) return config;
        foreach (var row in Devices)
        {
            var settings = config.EditFan(row.Device.Key); string name = row.Name.Trim(), group = row.Group.Trim();
            if (name.Length > 80 || group.Length > 40) throw new InvalidOperationException(SetupUiText.NameLimit);
            settings.Name = name.Length == 0 || name == row.Device.DefaultName ? null : name;
            settings.Group = group.Length == 0 ? null : group;
        }
        config.SensorGpuId = SensorGpu.Id; config.RgbGpuId = RgbGpu.Id;
        foreach (var integration in Integrations) integration.Apply(config);
        return config;
    }
    public void Next()
    {
        if (!CanNext) return;
        Error = "";
        try
        {
            if (Step == 4) { ApplyRequested?.Invoke(); return; }
            if (Step == 2)
            {
                _confirmed = false;
                var local = LocalDraft();
                _review = _backup == null ? null : new ProfileImportReview(_backup, local, _main.Snapshot, Sections, Profiles.Select(p => p.Choice));
                _review?.ValidateProfileNames(_main.Engine.Config);
                Mappings.Clear(); Curves.Clear();
                if (_review != null)
                {
                    foreach (var row in _review.Devices) Mappings.Add(new(row, _review.Targets, local, MappingChanged));
                    foreach (var curve in _review.Curves) Curves.Add(new(curve, _main.Snapshot, GpuChanging, _review.GroupTargets, MappingChanged));
                }
                if (!HasMappings) { if (_review != null) _review.Confirmed = true; BuildSummary(); Step = 4; }
                else Step = 3;
            }
            else if (Step == 3) { BuildSummary(); Step = 4; }
            else Step++;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { Error = SetupUiText.Error(ex); }
    }
    private void Back() { if (CanBack) Step = Step == 4 && !HasMappings ? 2 : Step - 1; }
    private void MappingChanged() { _confirmed = false; if (_review != null) _review.Confirmed = false; Notify(); }
    private void BuildSummary()
    {
        if (_review != null) _review.Validate(_main.Engine.Config, _main.Snapshot, _main.Engine.IsConnected, GpuChanging);
        var desired = LocalDraft();
        desired = _review?.Build(desired, _main.Snapshot, _main.Engine.IsConnected, GpuChanging) ?? desired;
        Summary.Clear();
        if (!_importOnly)
        {
            Summary.Add(HardwareRoutingText.Sensors + ": " + SensorGpu.Label); Summary.Add(HardwareRoutingText.Rgb + ": " + RgbGpu.Label);
            foreach (var integration in Integrations.Where(i => i.Selected)) Summary.Add(SetupUiText.Integrations + ": " + integration.Name);
        }
        if (!_importOnly || Sections.HasFlag(BackupSections.Fans))
            foreach (var row in Devices)
            {
                var settings = desired.GetFan(row.Device.Key);
                Summary.Add((settings.Name ?? row.Device.DefaultName) + (settings.Group is { } group ? " · " + group : "") + " · " + row.Detail +
                    " · " + (settings.Linked ? SetupUiText.Linked : SetupUiText.Manual(settings.Percent)));
            }
        foreach (var profile in Profiles.Where(p => Sections.HasFlag(BackupSections.Profiles) && p.Include))
        {
            var saved = desired.Profiles.Single(p => p.Name == profile.Name.Trim());
            Summary.Add(profile.OriginalName + " → " + profile.Name + (profile.Replace ? " · " + SetupUiText.Replace : "") +
                " · " + SetupUiText.Policy(saved.Mode, saved.GlobalPercent, saved.Curve.Source));
        }
        if (Sections.HasFlag(BackupSections.Control)) Summary.Add(SetupUiText.ControlSection + ": " + SetupUiText.Policy(desired.Mode, desired.GlobalPercent, desired.Curve.Source));
        if (Sections.HasFlag(BackupSections.Lighting)) Summary.Add(SetupUiText.LightingSection + ": " + desired.Rgb.Hex + " · " + desired.Rgb.Brightness + "%");
        foreach (var map in Mappings) Summary.Add(map.Name + " → " + map.Selected.Label);
        foreach (var curve in Curves) Summary.Add(curve.Name + " · " + curve.Original + " → " + (curve.IsGroup ? curve.Group.Label + " · " : "") + curve.Selected.Label);
        foreach (var section in ImportSections.Where(s => s.IsAvailable && s.IsChecked)) Summary.Add(section.Title);
    }
    public async Task ApplyAsync()
    {
        if (!CanApply || !_main.TryBeginBackup()) return;
        IsBusy = true; Error = ""; Status = SetupUiText.Applying;
        try
        {
            ComputerSetupSubmission.Validate(_main.Engine, _baseline.Revision, _topology);
            var local = LocalDraft();
            var prepared = _review?.Build(local, _main.Snapshot, _main.Engine.IsConnected, GpuChanging) ?? local;
            _accepted = await ComputerSetupSubmission.ApplyAsync(_main, _baseline, prepared, _topology, _backup, Sections, _main.UiWorkToken, !_importOnly,
                () => _review?.Validate(_main.Engine.Config, _main.Snapshot, _main.Engine.IsConnected, GpuChanging));
            Step = 5; Status = SetupUiText.Accepted;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = SetupUiText.Failed + SetupUiText.Error(ex); }
        finally { IsBusy = false; _main.EndBackup(); }
    }
    public void OnSnapshot() => Notify();
    private void Notify()
    {
        OnPropertiesChanged(nameof(Stage), nameof(IsComputer), nameof(IsDevices), nameof(IsImport), nameof(IsMapping), nameof(IsReview), nameof(IsDone),
            nameof(CanBack), nameof(CanNext), nameof(CanApply), nameof(NextLabel), nameof(HasBackup), nameof(HasMappings), nameof(HasProfiles), nameof(StateNotice), nameof(Notice), nameof(MappingIssue), nameof(MappingsConfirmed), nameof(ShowCalibration));
        OnPropertiesChanged(nameof(CanInteract), nameof(ShowNext), nameof(CloseLabel), nameof(CompletionDetails));
        CommandManager.InvalidateRequerySuggested();
    }
}
