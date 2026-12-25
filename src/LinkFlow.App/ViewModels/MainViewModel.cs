using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using LinkFlow.Core;
using LinkFlow.App.Resources;
using LinkFlow.App.Services;

namespace LinkFlow.App.ViewModels;

/// <summary>
/// Estado da interface. Não acessa hardware: lê snapshots do engine (coalescidos na thread da UI)
/// e envia alterações de configuração que o engine aplica em segundo plano ("último valor vence").
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly Dispatcher _dispatcher;
    private EngineSnapshot? _pendingSnapshot;
    private int _snapshotQueued;
    private int _disposed;
    private bool _loadingConfig;

    // Configuração espelhada
    private byte _globalSpeedPercent;
    private FanControlMode _mode;
    private string _activePreset = string.Empty;
    private bool _isGpuFanAuto;
    private byte _gpuFanPercent;
    private byte _rgbR, _rgbG, _rgbB, _rgbBrightness;
    private bool _syncHub, _syncLcd, _lcdUseLedGamma, _syncGpu, _syncMotherboard, _syncRam, _syncPeripherals;
    private bool _isLcdAutoStream;

    public MainViewModel(IEngineClient engine, Dispatcher? dispatcher = null, string? alertHistoryPath = null)
    {
        _engine = engine;
        _dispatcher = dispatcher ?? Application.Current.Dispatcher;
        AlertCenter = new AlertsViewModel(alertHistoryPath);

        LoadConfig(engine.Config);
        SyncLcdLanguage();

        _engine.SnapshotUpdated += OnSnapshot;
        _engine.ConfigChanged += OnConfigChanged;
        _engine.AlertRaised += OnEngineAlert;
        _engine.ConnectionChanged += OnEngineConnectionChanged;

        InitializeCommands();
        UpdateSensorDemand();
        if (engine.Snapshot is { } s) ApplySnapshot(s);
        else AlertCenter.Update(Snapshot, IsEngineDisconnected);
    }

    public IEngineClient Engine => _engine;
    public BatteryPanelViewModel Batteries { get; } = new();
    public AlertsViewModel AlertCenter { get; }

    /// <summary>Faixa do modo de segurança no topo da janela.</summary>
    public FailSafeBannerViewModel FailSafeBanner { get; } = new();
    public event Action<EngineAlert>? AlertRaised;
    public event Action? SnapshotApplied;

    public ObservableCollection<FanViewModel> Fans { get; } = new();
    public EngineSnapshot Snapshot { get; private set; } = new();

    // ------------------------------------------------------------------ Snapshot (engine → UI)

    private void OnSnapshot(EngineSnapshot s)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // Coalescência: se a UI estiver ocupada, só o snapshot mais recente é aplicado
        _pendingSnapshot = s;
        if (Interlocked.Exchange(ref _snapshotQueued, 1) == 1) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _snapshotQueued, 0);
            var latest = Interlocked.Exchange(ref _pendingSnapshot, null);
            if (Volatile.Read(ref _disposed) == 0 && latest != null) ApplySnapshot(latest);
        });
    }

    private void OnConfigChanged(ControlConfig config)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _dispatcher.BeginInvoke(() => { if (Volatile.Read(ref _disposed) == 0) LoadConfig(config); });
    }

    private bool _isViewActive = true;

    /// <summary>
    /// False quando nenhuma janela está visível (app na bandeja): os snapshots continuam chegando
    /// (bandeja/alertas), mas a árvore visual não é atualizada, economizando CPU.
    /// </summary>
    public bool IsViewActive
    {
        get => _isViewActive;
        set
        {
            if (_isViewActive == value) return;
            _isViewActive = value;
            if (!value) CurveTest?.Stop();   // janela escondida: ninguém está ouvindo o teste
            if (value) ApplySnapshot(Snapshot);
            UpdateSensorDemand();
        }
    }

    private void ApplySnapshot(EngineSnapshot s)
    {
        bool wasFailSafeActive = Snapshot.FailSafeActive;
        Snapshot = s;
        RefreshOperations(s);
        AlertCenter.Update(s, IsEngineDisconnected);
        FailSafeBanner.Update(s);
        if (!_isViewActive)
        {
            SnapshotApplied?.Invoke();
            return;
        }

        SyncFans(s.Fans);

        OnPropertiesChanged(
            nameof(Snapshot),
            nameof(CanControl), nameof(CanImportBackup),
            nameof(IsConnected), nameof(ConnectionStatus), nameof(HubStatusColor),
            nameof(CpuName), nameof(GpuName),
            nameof(CpuTempFormatted), nameof(CpuLoadFormatted), nameof(CpuPowerDetail),
            nameof(GpuTempFormatted), nameof(GpuLoadFormatted), nameof(GpuHotspotFormatted), nameof(GpuVramDetail),
            nameof(RamUsageFormatted), nameof(RamDetail),
            nameof(CoolantTempFormatted), nameof(HasLiquidCooling),
            nameof(AverageFanRpm), nameof(AverageFanRpmFormatted), nameof(PumpRpm), nameof(PumpRpmFormatted),
            nameof(GpuFanRpmFormatted),
            nameof(EffectiveGlobalPercent), nameof(GlobalSpeedFormatted), nameof(CurveStatus), nameof(IsFailSafeActive),
            nameof(IsLcdConnected), nameof(LcdStatus),
            nameof(MotherboardRgbStatus), nameof(RamRgbStatus), nameof(RgbSyncStatus),
            nameof(EngineModeLabel));
        NotifyLightingStatus();

        if (_mode == FanControlMode.Curve || s.FailSafeActive || wasFailSafeActive || s.GroupOutputs.Count > 0)
        {
            foreach (var f in Fans) f.RefreshLinkedValue();
        }

        OnSnapshotAppliedPartial(s);
        SnapshotApplied?.Invoke();
    }

    internal void ReportWindowsAlert(LinkFlow.App.Services.HealthNotice notice) =>
        OnEngineAlert(new EngineAlert
        {
            Key = "windows-" + notice.Key, Title = LinkFlow.App.Resources.Strings.Health_Title,
            Message = notice.Text, Severity = AlertSeverity.Warning
        });

    private void OnEngineAlert(EngineAlert alert) => _dispatcher.BeginInvoke(() =>
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        AlertCenter.Record(alert);
        AlertRaised?.Invoke(alert);
    });

    private void OnEngineConnectionChanged(bool connected) => _dispatcher.BeginInvoke(() =>
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        OnPropertiesChanged(nameof(EngineModeLabel), nameof(IsEngineDisconnected), nameof(CanControl), nameof(CanImportBackup));
        AlertCenter.Update(Snapshot, IsEngineDisconnected);
        NotifyLightingStatus();
        if (!connected) return;
        LoadConfig(_engine.Config);
        SyncLcdLanguage();
    });

    /// <summary>
    /// O LCD é desenhado pelo serviço, que não sabe o idioma do usuário: grava o da interface na configuração. Só na
    /// partida e ao (re)conectar, para duas interfaces em idiomas diferentes não ficarem trocando o valor sem parar.
    /// </summary>
    private void SyncLcdLanguage()
    {
        string language = UiLanguage.Culture.Name;
        if (_engine.Config.Lcd.Language != language) _engine.UpdateConfig(c => c.Lcd.Language = language);
    }

    private void SyncFans(List<FanState> states)
    {
        var cfg = _engine.Config;
        var byKey = Fans.ToDictionary(f => f.Key);
        bool structureChanged = states.Count != Fans.Count || states.Any(s => !byKey.ContainsKey(s.Key));

        if (structureChanged)
        {
            Fans.Clear();
            foreach (var st in states.OrderBy(s => s.IsPump).ThenBy(s => s.Channel))
            {
                var vm = byKey.TryGetValue(st.Key, out var existing) ? existing : new FanViewModel(this, st);
                vm.LoadOverride(cfg.GetFan(st.Key));
                vm.UpdateFrom(st);
                Fans.Add(vm);
            }
            OnFansStructureChanged();
            return;
        }

        foreach (var st in states) byKey[st.Key].UpdateFrom(st);
    }

    partial void OnFansStructureChangedPartial();
    partial void OnSnapshotAppliedPartial(EngineSnapshot s);
    private void OnFansStructureChanged() => OnFansStructureChangedPartial();

    // ------------------------------------------------------------------ Telemetria exibida

    public bool IsConnected => Snapshot.HubConnected;
    public string ConnectionStatus => EngineTextUi.Localize(Snapshot.HubStatusText, Snapshot.HubStatus);
    public string HubStatusColor => Snapshot.HubConnected ? "#10B981" : "#F59E0B";
    public string EngineModeLabel => _engine.IsRemote
        ? (_engine.IsConnected ? _engine.CanWrite ? Strings.Main_EngineService : ReliabilityUiText.ReadOnlyEngine : Strings.Main_EngineServiceDisconnected)
        : _engine.IsSimulated ? Strings.Main_EngineSimulation : Strings.Main_EngineLocal;

    public bool IsEngineDisconnected => _engine.IsRemote && !_engine.IsConnected;
    public bool CanControl => _engine.CanWrite;

    public string CpuName => Snapshot.CpuName ?? Strings.Dash_Cpu;
    public string GpuName => Snapshot.GpuName ?? Strings.Dash_Gpu;

    public string CpuTempFormatted => Fmt.Temp(Snapshot.CpuSensorAvailable ? Snapshot.CpuTemp : null);
    public string CpuLoadFormatted => Fmt.Pct(Snapshot.CpuLoad);
    public string? CpuPowerDetail => Snapshot.CpuPower is { } power ? string.Format(Strings.Dash_CpuPackage, power) : null;
    public string GpuTempFormatted => Fmt.Temp(Snapshot.GpuTemp);
    public string GpuLoadFormatted => Fmt.Pct(Snapshot.GpuLoad);
    public string GpuHotspotFormatted => Fmt.Temp(Snapshot.GpuHotspot);
    public string? GpuVramDetail
    {
        get
        {
            if (Snapshot.GpuVramTotalGb is not { } total || total <= 0) return null;
            return Snapshot.GpuVramUsedGb is { } used
                ? string.Format(Strings.Dash_VramUsed, used, total)
                : string.Format(Strings.Dash_VramTotal, total);
        }
    }

    public string RamUsageFormatted => Fmt.Pct(Snapshot.RamUsage);
    public string RamDetail => Snapshot.RamUsedGb is { } u && Snapshot.RamTotalGb is { } t
        ? string.Format(Strings.Dash_RamDetail, u, t)
        : Fmt.Missing;

    public string CoolantTempFormatted => Fmt.Temp(Snapshot.CoolantTemp);
    public bool HasLiquidCooling => Snapshot.CoolantTemp.HasValue || Snapshot.PumpRpm.HasValue;

    public int? AverageFanRpm => Snapshot.AverageFanRpm;
    public string AverageFanRpmFormatted => Fmt.Rpm(Snapshot.AverageFanRpm);
    public int? PumpRpm => Snapshot.PumpRpm;
    public string PumpRpmFormatted => Fmt.Rpm(Snapshot.PumpRpm);

    public string GpuFanRpmFormatted => Snapshot.GpuFanRpm1 is null && Snapshot.GpuFanRpm2 is null
        ? Strings.Dash_GpuFanRpmMissing
        : string.Format(Strings.Dash_GpuFanRpm, Snapshot.GpuFanRpm1 ?? 0, Snapshot.GpuFanRpm2 ?? 0);

    public bool IsFailSafeActive => Snapshot.FailSafeActive;

    public bool IsLcdConnected => Snapshot.LcdConnected;
    public string LcdStatus => Snapshot.LcdConnected
        ? Strings.Fan_Display480x480Conectado + (Snapshot.LcdSendFps is double fps && Snapshot.LcdWriteMs is double ms
            ? Environment.NewLine + string.Format(Strings.Lcd_TransferRate, fps, ms) : "")
        : Strings.Fan_DisplayLCDNaoEncontrado;

    public string MotherboardRgbStatus => !Snapshot.RgbDevicesReady ? Strings.Fan_Detectando :
        Snapshot.MotherboardRgbAvailable ? string.Format(Strings.Fan_Conectado, Snapshot.MotherboardRgbName) : Strings.Fan_NaoDetectado;
    public string RamRgbStatus => !Snapshot.RgbDevicesReady ? Strings.Fan_Detectando :
        Snapshot.RamRgbAvailable ? string.Format(Strings.Fan_Conectado, Snapshot.RamRgbName) : Strings.Fan_NaoDetectado;
    public string RgbSyncStatus => EngineTextUi.Localize(Snapshot.RgbStatusText, Snapshot.RgbStatus);

    // ------------------------------------------------------------------ Controle de ventoinhas (UI → engine)

    public byte GlobalSpeedPercent
    {
        get => _globalSpeedPercent;
        set
        {
            if (_globalSpeedPercent == value) return;
            _globalSpeedPercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GlobalSpeedFormatted));
            if (_loadingConfig) return;

            // Mexer no slider global sai da curva automática (antes os dois "brigavam")
            bool leftCurve = _mode == FanControlMode.Curve;
            if (leftCurve) SetModeLocal(FanControlMode.Fixed);
            SetActivePresetLocal("Personalizado");
            _engine.UpdateConfig(c =>
            {
                c.GlobalPercent = value;
                c.Mode = FanControlMode.Fixed;
                c.ActivePreset = "Personalizado";
            });
            foreach (var f in Fans) f.RefreshLinkedValue();
        }
    }

    public byte EffectiveGlobalPercent => _mode == FanControlMode.Curve || Snapshot.FailSafeActive
        ? Snapshot.EffectiveGlobalPercent
        : _globalSpeedPercent;

    public string GlobalSpeedFormatted => $"{EffectiveGlobalPercent}%";

    public FanControlMode Mode => _mode;
    public bool IsCurveMode => _mode == FanControlMode.Curve;
    public bool IsFixedMode => _mode == FanControlMode.Fixed;

    public string CurveStatus => IsFailSafeActive ? Strings.Main_CurveFailSafe :
        _mode == FanControlMode.Curve
            ? string.Format(Strings.Main_CurveActive,
                Snapshot.CurveInputTemp is { } t ? $"{t:0.0}°C" : Strings.Main_CurveWaitingSensor, Snapshot.EffectiveGlobalPercent)
            : Strings.Main_FixedPower;

    public string ActivePreset => _activePreset;

    /// <summary>Nome amigável do perfil ativo (ex.: "Curva inteligente" em vez da chave "Automático").</summary>
    public string ActivePresetLabel => PresetNames.Label(_activePreset);

    /// <summary>Velocidade que uma ventoinha vinculada recebe (exibição imediata, sem esperar o engine).</summary>
    public byte LinkedTargetFor(FanViewModel fan)
    {
        // Grupo com curva própria: mostra a potência do grupo
        byte g = fan.Group != null && !Snapshot.FailSafeActive && Snapshot.GroupOutputs.TryGetValue(fan.Group, out var go) ? (byte)go : EffectiveGlobalPercent;
        return fan.IsPump ? Math.Max((byte)FanLimits.PumpMinPercent, g) : g;
    }

    public void ApplyPreset(string key)
    {
        var label = PresetNames.Label(key);
        WithUndo(string.Format(Strings.Fan_PerfilAplicado, label), () => _engine.UpdateConfig(c => FanPresets.Apply(c, key)));
        RefreshPresetChips();
    }

    public void ApplyProfileByName(string name)
    {
        WithUndo(string.Format(Strings.Fan_PerfilAplicado, name),
            () => _engine.UpdateConfig(c => c.Profiles.FirstOrDefault(p => p.Name == name)?.ApplyTo(c)));
        RefreshPresetChips();
    }

    internal void OnFanOverrideChanged(FanViewModel fan)
    {
        if (_loadingConfig) return;
        bool linked = fan.IsLinked;
        byte pct = fan.ManualPercent;
        _engine.UpdateConfig(c =>
        {
            var o = c.EditFan(fan.Key);
            o.Linked = linked;
            o.Percent = pct;
        });
    }

    internal void OnFanRenamed(FanViewModel fan, string? name)
    {
        if (_loadingConfig) return;
        _engine.UpdateConfig(c => c.EditFan(fan.Key).Name = name);
    }

    internal void OnSelectionChanged() => OnSelectionChangedPartial();
    partial void OnSelectionChangedPartial();

    public bool IsGpuFanAuto
    {
        get => _isGpuFanAuto;
        set
        {
            if (!SetProperty(ref _isGpuFanAuto, value)) return;
            OnPropertiesChanged(nameof(GpuFanModeText), nameof(IsGpuFanManual));
            if (!_loadingConfig) _engine.UpdateConfig(c => c.GpuFanAuto = value);
        }
    }

    public bool IsGpuFanManual => !_isGpuFanAuto;
    public string GpuFanModeText => _isGpuFanAuto ? Strings.Dash_GpuFanAuto : Strings.Dash_GpuFanManual;

    public byte GpuFanPercent
    {
        get => _gpuFanPercent;
        set
        {
            if (!SetProperty(ref _gpuFanPercent, value)) return;
            OnPropertyChanged(nameof(GpuFanPercentFormatted));
            if (!_loadingConfig) _engine.UpdateConfig(c => c.GpuFanPercent = value);
        }
    }

    public string GpuFanPercentFormatted => $"{_gpuFanPercent}%";

    // ------------------------------------------------------------------ RGB

    public byte RgbR { get => _rgbR; set => SetRgb(ref _rgbR, value); }
    public byte RgbG { get => _rgbG; set => SetRgb(ref _rgbG, value); }
    public byte RgbB { get => _rgbB; set => SetRgb(ref _rgbB, value); }

    public byte RgbBrightness
    {
        get => _rgbBrightness;
        set
        {
            if (!SetProperty(ref _rgbBrightness, value)) return;
            OnPropertyChanged(nameof(RgbBrightnessFormatted));
            PushRgb();
        }
    }

    public string RgbBrightnessFormatted => $"{_rgbBrightness}%";
    public string CurrentRgbHex => $"#{_rgbR:X2}{_rgbG:X2}{_rgbB:X2}";

    private void SetRgb(ref byte field, byte value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        OnPropertyChanged(name);
        OnRgbColorChanged();
        PushRgb();
    }

    private void OnRgbColorChanged()
    {
        OnPropertyChanged(nameof(CurrentRgbHex));
        OnRgbColorChangedPartial();
    }

    partial void OnRgbColorChangedPartial();

    private void PushRgb()
    {
        if (_loadingConfig) return;
        byte r = _rgbR, g = _rgbG, b = _rgbB, br = _rgbBrightness;
        _engine.UpdateConfig(c =>
        {
            c.Rgb.R = r;
            c.Rgb.G = g;
            c.Rgb.B = b;
            c.Rgb.Brightness = br;
        });
    }

    public void SetColorPreset(byte r, byte g, byte b)
    {
        _loadingConfig = true;
        try
        {
            RgbR = r;
            RgbG = g;
            RgbB = b;
        }
        finally
        {
            _loadingConfig = false;
        }
        PushRgb();
    }

    public bool SyncHub { get => _syncHub; set => SetSync(ref _syncHub, value, (c, v) => c.Rgb.SyncHub = v); }
    public bool SyncLcd { get => _syncLcd; set => SetSync(ref _syncLcd, value, (c, v) => c.Rgb.SyncLcd = v); }
    public bool LcdUseLedGamma { get => _lcdUseLedGamma; set => SetSync(ref _lcdUseLedGamma, value, (c, v) => c.Rgb.LcdUseLedGamma = v); }
    public bool SyncGpu { get => _syncGpu; set => SetSync(ref _syncGpu, value, (c, v) => c.Rgb.SyncGpu = v); }
    public bool SyncMotherboard { get => _syncMotherboard; set => SetSync(ref _syncMotherboard, value, (c, v) => c.Rgb.SyncMotherboard = v); }
    public bool SyncRam { get => _syncRam; set => SetSync(ref _syncRam, value, (c, v) => c.Rgb.SyncRam = v); }
    public bool SyncPeripherals { get => _syncPeripherals; set => SetSync(ref _syncPeripherals, value, (c, v) => c.Rgb.SyncPeripherals = v); }

    private void SetSync(ref bool field, bool value, Action<ControlConfig, bool> apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        OnPropertyChanged(name);
        if (name is nameof(SyncGpu) or nameof(SyncPeripherals))
        {
            NotifyLightingStatus();
            OnPropertiesChanged(nameof(GpuLightingConflict), nameof(PeripheralsLightingConflict));
        }
        if (!_loadingConfig) _engine.UpdateConfig(c => apply(c, value));
    }

    // ------------------------------------------------------------------ LCD

    public bool IsLcdAutoStream
    {
        get => _isLcdAutoStream;
        set
        {
            if (!SetProperty(ref _isLcdAutoStream, value)) return;
            if (!_loadingConfig) _engine.UpdateConfig(c => c.Lcd.AutoStream = value);
        }
    }

    public void TransmitLcdImmediately() => _engine.RequestLcdFrame();

    // ------------------------------------------------------------------ Configuração (engine → UI)

    private void SetModeLocal(FanControlMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        OnPropertiesChanged(nameof(Mode), nameof(IsCurveMode), nameof(IsFixedMode), nameof(CurveStatus), nameof(ShowCurveCard),
            nameof(EffectiveGlobalPercent), nameof(GlobalSpeedFormatted));
    }

    private void SetActivePresetLocal(string preset)
    {
        if (_activePreset == preset) return;
        _activePreset = preset;
        OnPropertiesChanged(nameof(ActivePreset), nameof(ActivePresetLabel));
        OnActivePresetChangedPartial();
    }

    partial void OnActivePresetChangedPartial();

    public void LoadConfig(ControlConfig c)
    {
        _loadingConfig = true;
        try
        {
            GlobalSpeedPercent = c.GlobalPercent;
            SetModeLocal(c.Mode);
            SetActivePresetLocal(c.ActivePreset);
            IsGpuFanAuto = c.GpuFanAuto;
            GpuFanPercent = c.GpuFanPercent;
            RgbR = c.Rgb.R;
            RgbG = c.Rgb.G;
            RgbB = c.Rgb.B;
            RgbBrightness = c.Rgb.Brightness;
            SyncHub = c.Rgb.SyncHub;
            SyncLcd = c.Rgb.SyncLcd;
            LcdUseLedGamma = c.Rgb.LcdUseLedGamma;
            SyncGpu = c.Rgb.SyncGpu;
            SyncMotherboard = c.Rgb.SyncMotherboard;
            SyncRam = c.Rgb.SyncRam;
            SyncPeripherals = c.Rgb.SyncPeripherals;
            IsLcdAutoStream = c.Lcd.AutoStream;
            foreach (var f in Fans) f.LoadOverride(c.GetFan(f.Key));
            LoadConfigPartial(c);
        }
        finally
        {
            _loadingConfig = false;
        }
        foreach (var f in Fans) f.RefreshLinkedValue();
    }

    partial void LoadConfigPartial(ControlConfig c);
    partial void InitializeCommandsPartial();
    private void InitializeCommands() => InitializeCommandsPartial();

    protected bool IsLoadingConfig => _loadingConfig;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Batteries.Dispose();
        DisposeUiWork();
        DisposeOperations();
        DisposeFleet();
        _engine.SnapshotUpdated -= OnSnapshot;
        _engine.ConfigChanged -= OnConfigChanged;
        _engine.AlertRaised -= OnEngineAlert;
        _engine.ConnectionChanged -= OnEngineConnectionChanged;
        Interlocked.Exchange(ref _pendingSnapshot, null);
        GC.SuppressFinalize(this);
    }
}
