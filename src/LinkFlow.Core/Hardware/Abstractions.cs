namespace LinkFlow.Core;

/// <summary>Hub de ventoinhas/bomba (ex.: Corsair iCUE LINK).</summary>
public interface IFanHub : IDisposable
{
    bool IsConnected { get; }
    string FirmwareVersion { get; }
    IReadOnlyList<ConnectedSubDevice> SubDevices { get; }

    bool Connect();
    void Disconnect(bool restoreHardwareMode = true);

    /// <summary>RPM por canal. Retorna null quando a leitura falha.</summary>
    IReadOnlyDictionary<int, int>? ReadSpeeds();

    /// <summary>Temperaturas por canal (°C). Retorna null quando a leitura falha.</summary>
    IReadOnlyDictionary<int, float>? ReadTemperatures();

    bool SetSpeedsPercent(IReadOnlyDictionary<int, byte> channelSpeeds);
    bool SetGlobalRgb(byte r, byte g, byte b, byte brightnessPercent);

    /// <summary>Uma cor por LED (R,G,B na ordem da corrente); usado pelos efeitos espalhados.</summary>
    bool SetRgbLeds(ReadOnlySpan<byte> colors, byte brightnessPercent);

    /// <summary>Relê a lista de dispositivos ligados ao hub. True se mudou (ventoinha conectada/removida).</summary>
    bool RefreshSubDevices();
}

/// <summary>Sensores do sistema (CPU, GPU, RAM) e controle da ventoinha da GPU.</summary>
public interface ISensorSource : IDisposable
{
    bool IsOpen { get; }

    /// <summary>Pode demorar alguns segundos (carrega driver). Nunca chamar na thread da UI.</summary>
    void Open();

    HardwareTelemetry Read();

    /// <summary>Liga a leitura dos discos só quando algo exibe (custa mais que os outros sensores).</summary>
    void SetStorageEnabled(bool enabled);
    List<DiskIoState>? ReadDisks();
    bool SetGpuFanSpeed(byte percent);
    bool SetGpuFanAuto();
}

/// <summary>Display LCD da bomba.</summary>
public interface ILcdDisplay : IDisposable
{
    bool IsConnected { get; }
    bool Connect();
    void Disconnect();
    bool SendJpegFrame(byte[] jpegBytes);
}

/// <summary>Dispositivo RGB simples de cor única (GPU, placa-mãe...).</summary>
public interface IRgbDevice : IDisposable
{
    string Name { get; }
    bool IsAvailable { get; }
    string? Diagnostic => null;

    /// <summary><see cref="Diagnostic"/> para a interface traduzir.</summary>
    EngineText? DiagnosticText => null;
    bool NeedsInitializationRetry => false;
    TimeSpan? MinAnimationInterval => null;

    /// <summary>Responde, mas num modo mais lento que o detectado (ex.: RAM que perdeu os quadros diretos): o efeito atrasa.</summary>
    bool IsDegraded => false;

    /// <summary>Detecção do dispositivo. Pode ser lenta (I2C/HID).</summary>
    void Initialize();

    bool SetColor(byte r, byte g, byte b, byte brightnessPercent);
    bool SetAnimationColor(byte r, byte g, byte b, byte brightnessPercent) => SetColor(r, g, b, brightnessPercent);
}

public interface IHardwareFactory
{
    bool IsSimulated { get; }
    IFanHub CreateHub();
    ISensorSource CreateSensors();
    ILcdDisplay CreateLcd();
    IRgbDevice CreateGpuRgb();
    IRgbDevice CreateMotherboardRgb();
    IRgbDevice CreateRamRgb();
    IRgbDevice CreatePeripheralsRgb();
}

public sealed class RealHardwareFactory : IHardwareFactory, IHardwareAdapterSelectionProvider, IHardwareGpuPreferences
{
    private readonly HardwareAdapterRegistry _registry;

    public RealHardwareFactory(bool usePeripheralBridge = false, Func<IRgbDevice>? gpuRgbFactory = null)
    {
        _registry = HardwareAdapterRegistry.CreateDefault(System.Diagnostics.Process.GetCurrentProcess().SessionId != 0, usePeripheralBridge, gpuRgbFactory);
    }

    public RealHardwareFactory(HardwareAdapterRegistry registry) => _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    public IReadOnlyList<HardwareAdapterSelection> AdapterSelections => _registry.AdapterSelections;
    public void InvalidateDiscovery() => _registry.InvalidateDiscovery();
    public void SetRgbGpuPreference(string? id) => _registry.SetRgbGpuPreference(id);
    public IReadOnlyList<GpuChoice> RgbGpuChoices => _registry.RgbGpuChoices;

    public bool IsSimulated => false;
    public IFanHub CreateHub() => _registry.CreateHub();
    public ISensorSource CreateSensors() => _registry.CreateSensors();
    public ILcdDisplay CreateLcd() => _registry.CreateLcd();
    public IRgbDevice CreateGpuRgb() => _registry.CreateRgb(HardwareAdapterRole.GpuRgb);
    public IRgbDevice CreateMotherboardRgb() => _registry.CreateRgb(HardwareAdapterRole.MotherboardRgb);
    public IRgbDevice CreateRamRgb() => _registry.CreateRgb(HardwareAdapterRole.MemoryRgb);
    /// <summary>
    /// A interface usa sua própria fila para o G HUB, que exige uma sessão interativa.
    /// </summary>
    public IRgbDevice CreatePeripheralsRgb() => _registry.CreateRgb(HardwareAdapterRole.PeripheralsRgb);
}

/// <summary>Dispositivo que não pode ser controlado neste processo.</summary>
public sealed class UnavailableRgbDevice : IRgbDevice
{
    public UnavailableRgbDevice(string name) => Name = name;
    public string Name { get; }
    public bool IsAvailable => false;
    public void Initialize() { }
    public bool SetColor(byte r, byte g, byte b, byte brightnessPercent) => false;
    public void Dispose() { }
}
