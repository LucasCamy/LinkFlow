using LinkFlow.Core;

namespace LinkFlow.App.Services;

/// <summary>The existing SDK session, abstracted so bridge tests never load a native SDK.</summary>
internal interface IPeripheralRgbBackend : IDisposable
{
    bool IsAvailable { get; }
    EngineText? DiagnosticText { get; }
    string? Diagnostic { get; }
    HardwareAdapterSelection? AdapterSelection => null;
    void Initialize();
    bool SetColor(byte r, byte g, byte b, byte brightness);
    (byte R, byte G, byte B, byte Brightness)? Resend(
        Func<(byte R, byte G, byte B, byte Brightness)?> readColor, Action<int, int> onAttempt);
    void Disconnect();
}

internal sealed class LogitechPeripheralRgbBackend(CancellationToken lifetimeToken) : IPeripheralRgbBackend
{
    private readonly HardwareAdapterRegistry _registry = HardwareAdapterRegistry.CreateDefault(
        interactiveSession: System.Diagnostics.Process.GetCurrentProcess().SessionId != 0, peripheralLifetime: lifetimeToken);
    private IInteractiveRgbDevice? _device;
    private IInteractiveRgbDevice Device => _device ??= (IInteractiveRgbDevice)new RealHardwareFactory(_registry).CreatePeripheralsRgb();
    public HardwareAdapterSelection? AdapterSelection => _registry.AdapterSelections.First(s => s.Role == HardwareAdapterRole.PeripheralsRgb);
    public bool IsAvailable => _device?.IsAvailable == true;
    public EngineText? DiagnosticText => _device?.DiagnosticText;
    public string? Diagnostic => _device?.Diagnostic;
    public void Initialize() => Device.Initialize();
    public bool SetColor(byte r, byte g, byte b, byte brightness) => _device?.SetColor(r, g, b, brightness) == true;
    public (byte R, byte G, byte B, byte Brightness)? Resend(
        Func<(byte R, byte G, byte B, byte Brightness)?> readColor, Action<int, int> onAttempt) =>
        Device.Resend(readColor, onAttempt);
    public void Disconnect() => _device?.Disconnect();
    public void Dispose() => _device?.Dispose();
}
