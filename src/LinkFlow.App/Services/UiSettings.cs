using LinkFlow.Core;

namespace LinkFlow.App.Services;

/// <summary>Preferências da interface, por usuário (%AppData%\LinkFlow\ui.json).</summary>
public sealed class UiSettings
{
    public bool CloseToTray { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool ShowTrayTemperature { get; set; } = true;
    public Dictionary<string, BatteryAlertPreference>? BatteryAlerts { get; set; }
    public bool AlertNotifications { get; set; } = true;
    public bool CheckForAppUpdates { get; set; } = true;
    public bool GlobalHotkeys { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public ComputerSetupStamp? ComputerSetup { get; set; }

    /// <summary>Transições entre telas e diálogos (também respeita "Efeitos de animação" do Windows).</summary>
    public bool Animations { get; set; } = true;

    /// <summary>
    /// Mostra as ferramentas avançadas do sistema: página Drivers e as abas Aplicativos (remoção)
    /// e Manutenção. null = ainda não decidido (ver <see cref="UiSettingsService"/>).
    /// </summary>
    public bool? AdvancedSystemTools { get; set; }

    /// <summary>Idioma da interface ("pt-BR", "en"); null = padrão (ver <see cref="UiLanguage"/>).</summary>
    public string? Language { get; set; }

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public int SelectedPage { get; set; }

    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public bool MiniVisible { get; set; }
    public bool MiniShowCpu { get; set; } = true;
    public bool MiniShowGpu { get; set; } = true;
    public bool MiniShowCoolant { get; set; } = true;
    public bool MiniShowFans { get; set; } = true;
    public bool MiniShowRam { get; set; } = false;
    public bool MiniShowPump { get; set; } = false;
    public double MiniOpacity { get; set; } = 0.95;

    /// <summary>Widget flutuante (null = migrar das opções antigas acima).</summary>
    public WidgetSettings? Widget { get; set; }
}

public sealed class UiSettingsService
{
    private readonly JsonFileStore<UiSettings> _store;
    private readonly Timer _saveTimer;
    private readonly object _lifetime = new();
    private Task<bool>? _stopTask;

    public UiSettingsService(string? filePath = null)
    {
        _store = new(filePath ?? AppPaths.UiSettingsFile);
        // Quem já usava o app (ui.json existente) mantém as ferramentas avançadas visíveis na
        // atualização; instalação nova começa sem elas
        bool upgrading = System.IO.File.Exists(_store.FilePath);
        Current = _store.Load();
        Current.AdvancedSystemTools ??= upgrading;
        _saveTimer = new Timer(_ => _store.Save(Current), null, Timeout.Infinite, Timeout.Infinite);
    }

    public UiSettings Current { get; }

    public event Action? Changed;

    public void Update(Action<UiSettings> change)
    {
        lock (_lifetime)
        {
            if (_stopTask != null) throw new ObjectDisposedException(nameof(UiSettingsService));
            change(Current);
            _saveTimer.Change(500, Timeout.Infinite);
        }
        Changed?.Invoke();
    }

    public void Flush()
    {
        lock (_lifetime)
        {
            if (_stopTask != null) return;
            _saveTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _store.Save(Current);
        }
    }

    /// <summary>Capture the final UI values on their owner thread, then stop callbacks and save off the dispatcher.</summary>
    internal Task<bool> StopAndFlushAsync()
    {
        lock (_lifetime)
        {
            if (_stopTask != null) return _stopTask;
            _saveTimer.Change(Timeout.Infinite, Timeout.Infinite);
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<UiSettings>(
                System.Text.Json.JsonSerializer.Serialize(Current, Json.Compact), Json.Compact)!;
            _stopTask = Task.Run(async () =>
            {
                await _saveTimer.DisposeAsync().ConfigureAwait(false);
                return _store.Save(snapshot);
            });
            return _stopTask;
        }
    }
}
