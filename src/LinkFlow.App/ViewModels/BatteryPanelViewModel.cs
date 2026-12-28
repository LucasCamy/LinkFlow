using System.Windows.Input;
using HidSharp;
using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.ViewModels;

public sealed partial class BatteryPanelViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly BatteryRefreshQueue _refresh = new();
    private bool _visible;
    private long? _lastRead;
    private bool _busy;
    private bool _demo;
    private static string T(string pt, string en) => UiLanguage.Culture.TwoLetterISOLanguageName == "pt" ? pt : en;
    public string Title => T("Baterias", "Batteries");
    public string RefreshText => T("Atualizar", "Refresh");
    public string Status { get; private set; } = T("Buscando dispositivos…", "Looking for devices…");
    public IReadOnlyList<Item> Items { get; private set; } = [];
    public RelayCommand Refresh { get; }

    public BatteryPanelViewModel()
    {
        Refresh = new RelayCommand(() =>
        {
            if (!_demo && !_busy && !_stop.IsCancellationRequested) _refresh.Request();
        }, () => !_demo && !_busy && !_stop.IsCancellationRequested);
    }

    internal void Start(bool demo, UiSettingsService settings)
    {
        _demo = demo;
        if (!demo) AttachSettings(settings);
        if (demo)
        {
            Show([
                new("Logitech G915 X LIGHTSPEED TKL", 86, BatteryState.OnBattery),
                new("Logitech G502 X LIGHTSPEED", 76, BatteryState.OnBattery),
                new("Logitech PRO X Wireless", 16, BatteryState.OnBattery, true, 3650) { Runtime = ProXBattery.Runtime(16) },
                new("DualSense", 25, BatteryState.OnBattery, true),
                new("DualSense Edge", 35, BatteryState.OnBattery, true),
                new("8BitDo SN30 Pro", 10, BatteryState.OnBattery),
                new("8BitDo Pro 3", 78, BatteryState.DockEstimate, true)
            ], T("Simulação", "Simulation"));
            return;
        }
        _ = MonitorAsync(_stop.Token);
    }

    internal void SetVisible(bool visible)
    {
        _visible = visible;
        if (visible && !_demo && !_busy && _lastRead is long last && Environment.TickCount64 - last >= 2000)
            _refresh.Request();
    }

    internal void DevicesChanged()
    {
        if (!_demo && !_stop.IsCancellationRequested) _refresh.Request(devicesChanged: true);
    }

    private void OnDevicesChanged(object? sender, DeviceListChangedEventArgs e) => DevicesChanged();

    private DeviceList? WatchDevices()
    {
        try
        {
            var devices = DeviceList.Local;
            devices.Changed += OnDevicesChanged;
            return devices;
        }
        catch (Exception ex)
        {
            Log.Warn($"Baterias: monitor HID indisponível ({ex.GetType().Name}). Usando consultas periódicas.");
            return null;
        }
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        var reader = new PeripheralBatteryReader();
        DeviceList? devices = null;
        try
        {
            devices = await Task.Run(WatchDevices, token);
            while (!token.IsCancellationRequested)
            {
                _busy = true;
                CommandManager.InvalidateRequerySuggested();
                IReadOnlyList<PeripheralBattery> readings;
                string status;
                try
                {
                    readings = await Task.Run(() => reader.Read(token), token);
                    status = readings.Count == 0 ? T("Nenhum dispositivo compatível detectado", "No supported devices detected")
                        : string.Empty;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn($"Baterias HID: {ex.GetType().Name}");
                    readings = [];
                    status = T("Leitura indisponível", "Reading unavailable");
                }
                if (token.IsCancellationRequested) return;
                _lastRead = Environment.TickCount64;
                Show(readings, status);
                _busy = false;
                CommandManager.InvalidateRequerySuggested();
                await _refresh.WaitAsync(_visible, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (devices != null) devices.Changed -= OnDevicesChanged;
        }
    }

    internal void Show(IReadOnlyList<PeripheralBattery> readings, string status)
    {
        _latest = readings;
        RememberDevices(readings);
        UpdateItems();
        CheckAlerts();
        Status = status;
        OnPropertyChanged(nameof(Status));
    }

    public void Dispose()
    {
        if (_settings != null) _settings.Changed -= SettingsChanged;
        _stop.Cancel();
    }

    public sealed class Item
    {
        private readonly PeripheralBattery _battery;
        private readonly int _limit;
        internal Item(PeripheralBattery battery, int limit = BatteryAlertPolicy.DefaultLimit, string? label = null)
        {
            _battery = battery;
            _limit = limit;
            Name = label ?? battery.Name;
        }
        public string Name { get; }
        public bool HasLevel => _battery.Percent.HasValue;
        public int Level => _battery.Percent ?? 0;
        public bool IsStale => _battery.LastSeen.HasValue || (_battery.State == BatteryState.ReceiverOnly && HasLevel);
        public bool IsLow => BatteryAlertPolicy.IsLow(_battery, _limit);
        public bool IsCharging => _battery.State is BatteryState.Charging or BatteryState.DockEstimate;
        public string? DockHint => _battery.State != BatteryState.DockEstimate ? null :
            _battery.DockCycles == 0
                ? T("Estimativa inicial pelo tempo observado na base. O controle atualiza o nível ao sair.",
                    "Initial estimate based on observed time in the dock. The controller updates its level when removed.")
                : T("Estimativa pelo tempo na base e pelo histórico deste controle. O nível é corrigido ao sair.",
                    "Estimate based on time in the dock and this controller’s history. The level updates when removed.");
        public string Value => HasLevel ? $"{(_battery.Estimated ? "≈" : "")}{Level}%" : Fmt.Missing;
        private static string Duration(TimeSpan runtime)
        {
            if (runtime.TotalMinutes < 5) return "<5 min";
            int minutes = (int)Math.Round(runtime.TotalMinutes / 5) * 5;
            if (minutes < 60) return $"≈{minutes} min";
            return minutes % 60 == 0 ? $"≈{minutes / 60} h" : $"≈{minutes / 60} h {minutes % 60} min";
        }

        public string Detail
        {
            get
            {
                if (_battery.State == BatteryState.ReceiverOnly && HasLevel)
                    return T("Última leitura ao entrar na base", "Last reading when docked");
                if (IsStale) return T("Sem sinal · Última leitura", "No signal · Last reading");
                string mode = _battery.State switch
                {
                    BatteryState.ReceiverOnly => T("Apenas o receptor detectado", "Only the receiver detected"),
                    BatteryState.DockEstimate when Level >= 99 => T("Na base · Carga estimada", "Docked · Estimated charge"),
                    BatteryState.DockEstimate => T("Carregando na base · Estimativa", "Charging in dock · Estimated"),
                    BatteryState.Charging => T("Carregando", "Charging"),
                    BatteryState.Full => T("Carga completa", "Fully charged"),
                    BatteryState.OnBattery when IsLow => T("Bateria baixa", "Low battery"),
                    BatteryState.OnBattery => T("Em uso", "On battery"),
                    _ when HasLevel => T("Conectado", "Connected"),
                    BatteryState.Connected => T("Conectado · Carga indisponível", "Connected · Charge unavailable"),
                    _ => T("Leitura indisponível", "Reading unavailable")
                };
                if (Level is > 0 and <= 100 && _battery.Runtime is { } runtime && runtime > TimeSpan.Zero)
                {
                    string duration = Duration(runtime);
                    mode += T($" · Autonomia {duration}", $" · {duration} of use left");
                }
                return mode;
            }
        }
    }
}
