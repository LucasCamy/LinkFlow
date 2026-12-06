using System.Windows;
using System.Windows.Controls;
using System.ComponentModel;
using System.Windows.Threading;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;
using LinkFlow.Core;
using LinkFlow.App.Resources;

namespace LinkFlow.App.Views;

public partial class HardwarePage : UserControl
{
    private IReadOnlyList<HardwareComponent>? _inventory;
    private IReadOnlyList<HardwareCard>? _cards;
    private string _inventoryNote = string.Empty;
    private string _linkState = string.Empty;
    private MainViewModel? _vm;
    private Task? _scan;
    private HardwareInventoryResult? _inventoryResult;
    private HardwareCompatibilityReport? _compatibility;
    private string? _compatibilitySignature;
    private bool _inventoryScanning;
    private bool _inventoryFailed;
    private DateTime? _inventoryReadAt;
    private readonly DispatcherTimer _compatibilityTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    private sealed record PartGroup(string Category, IReadOnlyList<HardwarePart> Parts)
    {
        /// <summary>Nome da categoria no idioma da interface (Category continua em português: é a chave interna).</summary>
        public string Label => LabelFor(Category);

        public static string LabelFor(string category) => category switch
        {
            "Processador" => Strings.Dash_Cpu,
            "Placa de vídeo" => Strings.Dash_Gpu,
            "Memória" => Strings.Dash_Memory,
            "Armazenamento" => Strings.Dash_Storage,
            "Rede" => Strings.Dash_Network,
            "Ventoinhas" => Strings.Nav_Fans,
            "Placa-mãe" => Strings.Hw_CatMotherboard,
            "Monitor" => Strings.Hw_CatMonitor,
            "Display LCD" => Strings.Hw_CatLcd,
            "Áudio" => Strings.Hw_CatAudio,
            "Periféricos" => Strings.Hw_CatPeripherals,
            "Bombas" => Strings.Hw_CatPumps,
            "Módulos LINK" => Strings.Hw_CatLinkModules,
            "Sensores" => Strings.Hw_CatSensors,
            _ => category   // Windows, BIOS, RGB, Hub, iCUE LINK
        };

        public string Icon => Category switch
        {
            "Ventoinhas" => "",
            "RGB" => "",
            "Display LCD" => "",
            _ => ""
        };
    }

    public HardwarePage()
    {
        InitializeComponent();
        var families = LinkDeviceCatalog.Families.ToArray();
        SupportedParts.ItemsSource = new PartGroup[]
        {
            new("Ventoinhas", [new("Ventoinhas", "Corsair iCUE LINK System Hub",
                string.Join(", ", families.Where(f => f.Role == LinkDeviceRole.Fan).Select(f => f.Name)) + Strings.Hw_RPMCurvasVelocidade)]),
            new("Bombas", [new("Bombas", "Corsair iCUE LINK System Hub",
                string.Join(", ", families.Where(f => f.Role == LinkDeviceRole.Pump).Select(f => f.Name)) + Strings.Hw_RPMControleVelocidade)]),
            new("Módulos LINK", [new("Módulos LINK", Strings.Hw_IdentificacaoPeloHub,
                string.Join(", ", families.Where(f => f.Role == LinkDeviceRole.Module).Select(f => f.Name)))]),
            new("RGB", [new("RGB", Strings.Hw_ICUELINKASUSAura, Strings.Hw_DisponibilidadeDependeControladorMemoria)]),
            new("Sensores", [new("Sensores", Strings.Hw_CPUsGPUsDiscosCompativeis, Strings.Hw_MetricasDisponiveisVariamModelo)]),
            new("Display LCD", [new("Display LCD", "Corsair iCUE LINK LCD", Strings.Hw_MetricasFotosGIFs)])
        };

        // O inventário é lido na primeira vez que a tela aparece (em segundo plano; não trava a interface)
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                _compatibilityTimer.Start();
                if (_cards == null && _scan == null) _scan = ScanAsync();
                ShowCompatibility();
            }
            else _compatibilityTimer.Stop();
        };
        _compatibilityTimer.Tick += (_, _) => ShowCompatibility();
        Unloaded += (_, _) => _compatibilityTimer.Stop();
        Loaded += (_, _) => { if (IsVisible) _compatibilityTimer.Start(); };

        // O cartão do iCUE LINK acompanha o hub (conectar, trocar dispositivos) sem precisar detectar de novo
        DataContextChanged += (_, _) =>
        {
            if (_vm != null)
            {
                _vm.SnapshotApplied -= OnSnapshotApplied;
                _vm.PropertyChanged -= OnViewModelChanged;
            }
            _vm = DataContext as MainViewModel;
            if (_vm != null)
            {
                _vm.SnapshotApplied += OnSnapshotApplied;
                _vm.PropertyChanged += OnViewModelChanged;
                if (IsVisible && _cards == null && _scan == null) _scan = ScanAsync();
            }
            ShowCompatibility();
        };
    }

    private void OnSnapshotApplied()
    {
        ShowCompatibility();
        if (_inventory == null || _vm == null || !IsVisible || LinkState(_vm.Snapshot) == _linkState) return;
        ShowInventory(_inventory, _inventoryNote);
    }

    private static string LinkState(EngineSnapshot s) =>
        s.HubConnected ? $"{s.HubFirmware}|{s.LcdConnected}|{string.Join(",", s.Fans.Select(f => f.Key))}" : string.Empty;

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is { IsCompleted: false }) return;
        _scan = ScanAsync();
        await _scan;
    }

    private async Task ScanAsync()
    {
        if (DataContext is not MainViewModel vm) return;
        ScanButton.IsEnabled = false;
        CompatibilityScanButton.IsEnabled = false;
        _inventoryScanning = true;
        _inventoryFailed = false;
        ShowCompatibility();
        InventoryFilter.IsEnabled = false;
        InventoryStatus.Text = Strings.Hw_LendoPecasDestePC;
        try
        {
            var snapshot = vm.Snapshot;
            HardwareInventoryResult inventory;
            string note;
            if (App.Current.Options.Simulate)
            {
                inventory = HardwareInventory.Simulated(snapshot, DateTime.Now);
                note = Strings.Hw_InventarioSimulado;
            }
            else
            {
                string? gpuName = snapshot.GpuName;
                float? vram = snapshot.GpuVramTotalGb;
                inventory = await Task.Run(() => HardwareInventory.Read(gpuName, vram));
                note = inventory.Unavailable.Count == 0 ? string.Empty : string.Format(UiLanguage.Culture, Strings.Hw_ReadUnavailable,
                    string.Join(", ", inventory.Unavailable.Select(HardwareVisuals.Title)));
            }

            _inventoryResult = inventory;
            _inventoryReadAt = DateTime.Now;
            ShowInventory(inventory.Components, note);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao detectar peças", ex);
            _inventory = null;
            _cards = null;
            _inventoryResult = new([], Enum.GetValues<HardwareKind>());
            _inventoryFailed = true;
            DetectedParts.ItemsSource = null;
            InventoryFilter.Visibility = Visibility.Collapsed;
            InventoryStatus.Text = Strings.Hw_NaoFoiPossivelLer;
        }
        finally
        {
            ScanButton.IsEnabled = true;
            CompatibilityScanButton.IsEnabled = true;
            InventoryFilter.IsEnabled = true;
            _inventoryScanning = false;
            ShowCompatibility();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsEngineDisconnected) or nameof(MainViewModel.IsRescanning))
            ShowCompatibility();
    }

    private void ShowCompatibility()
    {
        if (_vm == null || !IsVisible) return;
        ShowSetupStatus();
        ShowControllers();
        var report = HardwareCompatibility.Build(_vm.Snapshot, _inventoryResult, _vm.Engine.IsConnected, _vm.PeripheralCompatibility);
        var notices = new List<string>();
        if (_vm.Snapshot.IsSimulated) notices.Add(CompatibilityUiText.Simulation);
        if (!report.EngineCurrent) notices.Add(CompatibilityUiText.Disconnected);
        else if (!_vm.CanControl) notices.Add(CompatibilityUiText.ReadOnly);
        CompatibilityNotice.Text = string.Join("\n", notices);
        CompatibilityNotice.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ControllerScanButton.IsEnabled = report.EngineCurrent && _vm.CanControl && !_vm.IsRescanning;
        CompatibilityInventoryStatus.Text = _inventoryScanning ? CompatibilityUiText.WaitingInventory
            : _inventoryFailed ? CompatibilityUiText.InventoryFailed
            : _inventoryResult == null ? CompatibilityUiText.WaitingInventory
            : _inventoryResult.Unavailable.Count > 0 ? CompatibilityUiText.InventoryPartial
            : CompatibilityUiText.InventoryComplete + (_inventoryReadAt is { } at ? " · " + at.ToString("g", UiLanguage.Culture) : string.Empty);
        string signature = report.Signature;
        _compatibility = report;
        if (signature == _compatibilitySignature) return;
        _compatibilitySignature = signature;
        IdentifiedCount.Text = report.DetectedCount.ToString(UiLanguage.Culture);
        MonitoringCount.Text = report.MonitoringCount.ToString(UiLanguage.Culture);
        ControlCount.Text = report.ControlCount.ToString(UiLanguage.Culture);
        ApplyCompatibilityFilter();
    }

    private void CompatibilityFilter_Changed(object sender, RoutedEventArgs e) => ApplyCompatibilityFilter();

    private void ApplyCompatibilityFilter()
    {
        if (_compatibility == null) return;
        var filter = CompatibilityFilter.SelectedIndex switch
        {
            1 => HardwareCompatibilityFilter.Control,
            2 => HardwareCompatibilityFilter.Attention,
            _ => HardwareCompatibilityFilter.All
        };
        var rows = _compatibility.Devices.Where(d => d.Matches(CompatibilitySearch.Text, filter)).ToArray();
        CompatibleDevices.ItemsSource = rows;
        CompatibilityEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ControllersScan_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { CanControl: true } && _compatibility?.EngineCurrent == true) _vm.RescanDevices();
    }

    /// <summary>Visual checks use the same background inventory path as normal navigation.</summary>
    public async Task ShowCompatibilityAsync()
    {
        HardwareTabs.SelectedIndex = 1;
        _scan ??= ScanAsync();
        await _scan;
        ShowCompatibility();
    }

    /// <summary>Hub e dispositivos do iCUE LINK, a partir do estado do engine.</summary>
    private static HardwareComponent? IcueLink(MainViewModel vm, EngineSnapshot snapshot)
    {
        if (!snapshot.HubConnected) return null;
        var devices = snapshot.Fans.Select(f => new SpecRow(vm.Fans.FirstOrDefault(fan => fan.Key == f.Key)?.Name ?? f.DefaultName,
            string.Join(" · ", new[] { (f.HubId is { } hub ? "LINK " + hub[..Math.Min(6, hub.Length)] + " · " : string.Empty) + string.Format(UiLanguage.Culture, Strings.Hw_Canal, f.PhysicalChannel ?? f.Channel),
                    LinkDeviceCatalog.Families.FirstOrDefault(family => family.Model.ToString() == f.Model)?.Name }
                .Where(s => !string.IsNullOrWhiteSpace(s))))).ToArray();
        var hub = new List<SpecRow>();
        if (!string.IsNullOrWhiteSpace(snapshot.HubFirmware)) hub.Add(new("Firmware", snapshot.HubFirmware));
        hub.Add(new(Strings.Hwi_Devices, devices.Length.ToString(UiLanguage.Culture)));
        hub.Add(new(Strings.Hw_CatLcd, snapshot.LcdConnected ? Strings.Hw_Conectado : Strings.Hwi_StateDisconnected));
        var sections = new List<SpecSection> { new("Corsair iCUE LINK System Hub", hub) };
        if (devices.Length > 0) sections.Add(new(Strings.Hwi_Devices, devices));
        return new HardwareComponent(HardwareKind.IcueLink, "Corsair iCUE LINK System Hub", hub, sections);
    }

    private void ShowInventory(IReadOnlyList<HardwareComponent> inventory, string note)
    {
        _inventory = inventory;
        _inventoryNote = note;
        var components = inventory.ToList();
        if (_vm != null)
        {
            _linkState = LinkState(_vm.Snapshot);
            if (IcueLink(_vm, _vm.Snapshot) is { } link) components.Insert(Math.Min(components.Count, 9), link);
        }
        _cards = components.Select(c => new HardwareCard(c)).ToArray();
        InventoryFilter.Visibility = _cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ScanButton.Content = Strings.Hw_DetectarNovamente;
        ApplyFilter();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_cards == null) return;
        string filter = InventoryFilter.Text.Trim();
        var results = filter.Length == 0 ? _cards : _cards.Where(card => card.Matches(filter)).ToArray();
        DetectedParts.ItemsSource = results;
        InventoryStatus.Text = (filter.Length == 0 ? string.Format(UiLanguage.Culture, Strings.Hw_ItensInventario, results.Count) :
            string.Format(UiLanguage.Culture, Strings.Hw_Itens, results.Count, _cards.Count)) + _inventoryNote;
    }

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HardwareCard card } && DataContext is MainViewModel vm)
            vm.OpenHardwareDetail(card.Component);
    }

    /// <summary>Teste visual (--hw-detail): espera o inventário e abre a ficha de um componente.</summary>
    public async Task OpenDetailAsync(HardwareKind kind)
    {
        _scan ??= ScanAsync();
        await _scan;
        if (_cards?.FirstOrDefault(c => c.Component.Kind == kind) is { } card && DataContext is MainViewModel vm)
            vm.OpenHardwareDetail(card.Component);
    }
}
