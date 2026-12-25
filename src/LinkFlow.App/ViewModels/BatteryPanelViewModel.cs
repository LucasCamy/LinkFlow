using System.Windows.Input;
using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.ViewModels;

public sealed partial class BatteryPanelViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _refresh = new(0, 1);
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
            if (!_demo && !_busy && _refresh.CurrentCount == 0) _refresh.Release();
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
                new("Logitech PRO X Wireless", 16, BatteryState.Charging, true, 3766),
                new("DualSense", 25, BatteryState.OnBattery, true),
                new("DualSense Edge", 35, BatteryState.OnBattery, true),
                new("8BitDo SN30 Pro", 10, BatteryState.OnBattery)
            ], T("Simulação", "Simulation"));
            return;
        }
        _ = MonitorAsync(_stop.Token);
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        var reader = new PeripheralBatteryReader();
        try
        {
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
                        : T("Atualizado às ", "Updated at ") + DateTime.Now.ToString("T", UiLanguage.Culture);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn($"Baterias HID: {ex.GetType().Name}");
                    readings = [];
                    status = T("Leitura indisponível", "Reading unavailable");
                }
                if (token.IsCancellationRequested) return;
                Show(readings, status);
                _busy = false;
                CommandManager.InvalidateRequerySuggested();
                await _refresh.WaitAsync(TimeSpan.FromSeconds(30), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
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
        internal Item(PeripheralBattery battery, int limit = 20, string? label = null)
        {
            _battery = battery;
            _limit = limit;
            Name = label ?? battery.Name;
        }
        public string Name { get; }
        public bool HasLevel => _battery.Percent.HasValue;
        public int Level => _battery.Percent ?? 0;
        public bool IsStale => _battery.LastSeen.HasValue;
        public bool IsLow => BatteryAlertPolicy.IsLow(_battery, _limit);
        public bool IsCharging => _battery.State == BatteryState.Charging;
        public string Value => HasLevel ? $"{(_battery.Estimated ? "≈" : "")}{Level}%" : Fmt.Missing;
        public string Detail
        {
            get
            {
                if (_battery.LastSeen is { } last)
                    return T("Última leitura às ", "Last seen at ") + last.ToString("T", UiLanguage.Culture);
                string mode = _battery.State switch
                {
                    BatteryState.Charging => T("Carregando", "Charging"),
                    BatteryState.Full => T("Carga completa", "Fully charged"),
                    BatteryState.OnBattery when IsLow => T("Bateria baixa", "Low battery"),
                    BatteryState.OnBattery => T("Em uso", "On battery"),
                    _ => HasLevel ? T("Conectado", "Connected") : T("Leitura indisponível", "Reading unavailable")
                };
                if (_battery.Estimated) mode += T(" · Estimativa", " · Estimated");
                if (_battery.Millivolts is int mv) mode += $" · {mv} mV";
                return mode;
            }
        }
    }
}
