using LinkFlow.App.Services;

namespace LinkFlow.App.ViewModels;

public sealed partial class BatteryPanelViewModel
{
    private readonly BatteryAlertPolicy _alerts = new();
    private UiSettingsService? _settings;
    private Dictionary<string, BatteryAlertPreference> _preferences = new();
    private IReadOnlyList<PeripheralBattery> _latest = [];
    private bool _notificationsEnabled = true;
    private bool _editing;

    internal event Action<string, string>? LowBattery;
    public string AlertsText => T("Alertas de bateria", "Battery alerts");
    public bool EditingAlerts
    {
        get => _editing;
        set => SetProperty(ref _editing, value);
    }
    public string AlertHelp => !_notificationsEnabled
        ? T("O painel destaca a bateria baixa a partir de 10% por padrão. Os avisos do Windows estão desativados.",
            "The dashboard highlights low batteries at 10% by default. Windows notifications are off.")
        : T("O limite padrão é 10%. Escolha outro limite para cada dispositivo se quiser.",
            "The default threshold is 10%. You can change it for each device.");
    public bool NoDevices => AlertOptions.Count == 0;
    public string PairHelp => T("Conecte um dispositivo para configurar o primeiro alerta.",
        "Connect a device to set up your first alert.");
    public IReadOnlyList<AlertOption> AlertOptions { get; private set; } = [];

    internal void AttachSettings(UiSettingsService settings)
    {
        _settings = settings;
        settings.Changed += SettingsChanged;
        SettingsChanged();
    }

    private void SettingsChanged()
    {
        var current = _settings!.Current;
        if (_notificationsEnabled != current.AlertNotifications)
        {
            _notificationsEnabled = current.AlertNotifications;
            OnPropertyChanged(nameof(AlertHelp));
        }
        if (current.BatteryAlerts is { } saved && !ReferenceEquals(saved, _preferences))
        {
            SetPreferences(saved);
            UpdateItems();
        }
    }

    private void RememberDevices(IReadOnlyList<PeripheralBattery> readings)
    {
        Dictionary<string, BatteryAlertPreference>? next = null;
        foreach (var battery in readings)
        {
            if (!battery.Percent.HasValue) continue;
            if (_preferences.TryGetValue(battery.DeviceId, out var entry) && entry?.Name == battery.Name) continue;
            next ??= new(_preferences);
            next[battery.DeviceId] = new(battery.Name);
        }
        if (next == null) return;
        SetPreferences(next);
        // Substituir o dicionário inteiro evita alterar uma coleção em gravação.
        _settings?.Update(s => s.BatteryAlerts = next);
    }

    private string Label(string id, string name) =>
        _preferences.Any(pair => pair.Key != id && pair.Value?.Name == name)
            ? $"{name} · {id[..Math.Min(id.Length, 4)]}" : name;

    private void SetPreferences(Dictionary<string, BatteryAlertPreference> next)
    {
        _preferences = next;
        AlertOptions = next.Where(p => !string.IsNullOrWhiteSpace(p.Value?.Name))
            .Select(p => new AlertOption(Label(p.Key, p.Value.Name), p.Value.Limit,
                value => ChangeLimit(p.Key, value)))
            .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        OnPropertiesChanged(nameof(AlertOptions), nameof(NoDevices));
    }

    private void ChangeLimit(string id, int value)
    {
        if (!_preferences.TryGetValue(id, out var old) || old == null) return;
        _alerts.Reset(id);
        // Conservar o controle e o foco enquanto o usuário navega pelas opções.
        _preferences = new(_preferences) { [id] = old with { Threshold = value, Customized = true } };
        _settings?.Update(s => s.BatteryAlerts = _preferences);
        UpdateItems();
    }

    private int Limit(PeripheralBattery b) => _preferences.GetValueOrDefault(b.DeviceId)?.Limit ?? BatteryAlertPolicy.DefaultLimit;

    private void UpdateItems()
    {
        var models = _latest.ToLookup(b => b.Name);
        Items = _latest.Select(b =>
        {
            var matches = models[b.Name];
            string name = b.Name;
            if (matches.Count() > 1)
            {
                int number = matches.TakeWhile(other => other.DeviceId != b.DeviceId).Count() + 1;
                name = b.Percent.HasValue ? Label(b.DeviceId, b.Name) : $"{b.Name} · {number}";
            }
            return new Item(b, Limit(b), name);
        }).ToArray();
        OnPropertyChanged(nameof(Items));
    }

    private void CheckAlerts()
    {
        if (_demo || _settings == null || _stop.IsCancellationRequested) return;
        var low = new List<string>();
        foreach (var b in _latest)
        {
            if (!_alerts.ShouldNotify(b, Limit(b), _notificationsEnabled)) continue;
            low.Add($"{Label(b.DeviceId, b.Name)} {(b.Estimated ? "≈" : "")}{b.Percent}%");
        }
        if (low.Count == 0) return;
        // O Windows pode substituir um balão pelo seguinte. Agrupar leituras simultâneas.
        string message = string.Join(" · ", low);
        if (message.Length > 250) message = T($"{low.Count} dispositivos com bateria baixa. Confira o painel.",
            $"{low.Count} devices have low battery. Check the dashboard.");
        LowBattery?.Invoke(T("Bateria baixa", "Low battery"), message);
    }

    public sealed class AlertOption(string name, int limit, Action<int> save) : ObservableObject
    {
        private int _threshold = limit;
        public string Name => name;
        public string AccessibleName => T("Limite de bateria de ", "Battery threshold for ") + name;
        public IReadOnlyList<string> Choices => Options;
        private static readonly string[] Options =
            [T("Desativado", "Off"), .. Enumerable.Range(1, 100).Select(x => $"{x}%")];
        public int Threshold
        {
            get => _threshold;
            set
            {
                if (value is >= 0 and <= 100 && SetProperty(ref _threshold, value)) save(value);
            }
        }
    }
}
