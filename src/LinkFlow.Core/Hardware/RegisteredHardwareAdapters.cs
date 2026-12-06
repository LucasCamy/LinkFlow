namespace LinkFlow.Core;

/// <summary>Resolution and lifetime belong to the caller's hardware lane. Presentation only reads cached references.</summary>
internal sealed class AdapterBinding<T>(HardwareAdapterRegistry registry, HardwareAdapterRole role) where T : class, IDisposable
{
    private T? _inner;
    private string? _key;
    private int _selected;
    private bool _retiring;
    private bool _disposed;
    public object Gate { get; } = new();
    public T? Cached => Volatile.Read(ref _inner);
    public T? Selected => Volatile.Read(ref _selected) == 1 ? Cached : null;
    public HardwareAdapterSelection Selection => registry.Selection(role);

    // Caller holds Gate; no registry lock is held while creating, disposing or invoking any native adapter.
    public T? Resolve()
    {
        if (_disposed) return null;
        if (_retiring) Retire();
        var resolution = registry.Resolve(role);
        if (resolution == null) { Volatile.Write(ref _selected, 0); return null; }
        string key = resolution.Registration.Id + "|" + resolution.Target?.NativeId;
        if (_inner != null && string.Equals(_key, key, StringComparison.OrdinalIgnoreCase))
        { Volatile.Write(ref _selected, 1); return _inner; }
        Volatile.Write(ref _selected, 0);
        Retire();
        try
        {
            object created = resolution.Registration.Create(resolution.Target);
            if (created is not T typed)
            {
                (created as IDisposable)?.Dispose();
                throw new InvalidOperationException("Adapter registration produced an incompatible provider.");
            }
            _key = key;
            Volatile.Write(ref _inner, typed);
            Volatile.Write(ref _selected, 1);
            return typed;
        }
        catch { registry.ConstructionFailed(role); throw; }
    }
    private void Retire()
    {
        if (_inner == null) return;
        _retiring = true;
        try { _inner.Dispose(); }
        catch { registry.ReleaseFailed(role); throw; }
        Volatile.Write(ref _inner, null);
        _key = null;
        _retiring = false;
    }
    public void ReleaseForReopen()
    {
        lock (Gate) { Volatile.Write(ref _selected, 0); Retire(); }
    }
    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            Volatile.Write(ref _selected, 0);
            Interlocked.Exchange(ref _inner, null)?.Dispose();
        }
    }
}

/// <summary>ISensorSource historically supports Dispose followed by Open during recovery; preserve that contract.</summary>
internal sealed class RegisteredSensorSource(HardwareAdapterRegistry registry) : ISensorSource, IGpuSelectionSource
{
    private readonly AdapterBinding<ISensorSource> _binding = new(registry, HardwareAdapterRole.Sensors);
    public bool IsOpen => _binding.Selected?.IsOpen == true;
    public IReadOnlyList<GpuChoice> GpuChoices => (_binding.Selected as IGpuSelectionSource)?.GpuChoices ?? [];
    public string? ActiveGpuId => (_binding.Selected as IGpuSelectionSource)?.ActiveGpuId;
    public bool SelectGpu(string? id) { lock (_binding.Gate) return (_binding.Selected as IGpuSelectionSource)?.SelectGpu(id) ?? id == null; }
    public void Open() { lock (_binding.Gate) _binding.Resolve()?.Open(); }
    public HardwareTelemetry Read() { lock (_binding.Gate) return _binding.Selected?.Read() ?? new(); }
    public void SetStorageEnabled(bool enabled) { lock (_binding.Gate) _binding.Selected?.SetStorageEnabled(enabled); }
    public List<DiskIoState>? ReadDisks() { lock (_binding.Gate) return _binding.Selected?.ReadDisks(); }
    public bool SetGpuFanSpeed(byte percent) { lock (_binding.Gate) return _binding.Selected?.SetGpuFanSpeed(percent) == true; }
    public bool SetGpuFanAuto() { lock (_binding.Gate) return _binding.Selected?.SetGpuFanAuto() == true; }
    public void Dispose() => _binding.ReleaseForReopen();
}

internal sealed class RegisteredLcdDisplay(HardwareAdapterRegistry registry) : ILcdDisplay
{
    private readonly AdapterBinding<ILcdDisplay> _binding = new(registry, HardwareAdapterRole.Lcd);
    public bool IsConnected => _binding.Selected?.IsConnected == true;
    public bool Connect() { lock (_binding.Gate) return _binding.Resolve()?.Connect() == true; }
    public void Disconnect() { lock (_binding.Gate) _binding.Cached?.Disconnect(); }
    public bool SendJpegFrame(byte[] bytes) { lock (_binding.Gate) return _binding.Selected?.SendJpegFrame(bytes) == true; }
    public void Dispose() => _binding.Dispose();
}

internal sealed class RegisteredRgbDevice(HardwareAdapterRegistry registry, HardwareAdapterRole role)
    : IInteractiveRgbDevice, IRgbControlStatusProvider
{
    private readonly AdapterBinding<IRgbDevice> _binding = new(registry, role);
    private RgbControlStatus _legacy = new();
    public string Name => _binding.Selected?.Name ?? _binding.Selection.AdapterName ?? role.ToString();
    public bool IsAvailable => _binding.Selected?.IsAvailable == true;
    public EngineText? DiagnosticText => _binding.Selection.Reason == "ghub-sdk-missing"
        ? EngineText.Of(EngineTexts.GHubSdkMissing) : _binding.Selected?.DiagnosticText;
    public string? Diagnostic => DiagnosticText?.ToPortuguese() ?? _binding.Selected?.Diagnostic;
    public bool NeedsInitializationRetry => _binding.Selected?.NeedsInitializationRetry ??
        _binding.Selection.State is HardwareAdapterSelectionState.Pending or HardwareAdapterSelectionState.DiscoveryUnavailable or HardwareAdapterSelectionState.MissingDependency;
    public TimeSpan? MinAnimationInterval => _binding.Selected?.MinAnimationInterval;
    public bool IsDegraded => _binding.Selected?.IsDegraded == true;
    // GPU recovery/history must remain a cached, lock-free read even while discovery or a native Initialize is blocked.
    public RgbControlStatus ControlStatus
    {
        get
        {
            var cached = (_binding.Cached as IRgbControlStatusProvider)?.ControlStatus;
            if (_binding.Selected != null) return cached ?? Volatile.Read(ref _legacy) with
                { Source = _binding.Selection.AdapterId ?? "adapter-registry", ControllerName = Name, ControlAvailable = IsAvailable,
                    InitializationRetryNeeded = NeedsInitializationRetry };
            return (cached ?? Volatile.Read(ref _legacy)) with { Source = cached?.Source ?? "adapter-registry/" + role, ControlAvailable = false,
                InitializationRetryNeeded = NeedsInitializationRetry, DiagnosticText = null };
        }
    }
    public void Initialize()
    {
        lock (_binding.Gate)
        {
            var device = _binding.Resolve();
            if (role == HardwareAdapterRole.GpuRgb && registry.SelectedRgbBus != null && device is not IGpuRgbTarget)
                throw new InvalidOperationException("The selected RGB provider cannot address a specific GPU.");
            if (role == HardwareAdapterRole.GpuRgb && device is IGpuRgbTarget target) target.SelectBus(registry.SelectedRgbBus);
            device?.Initialize();
            if (device != null && device is not IRgbControlStatusProvider)
                Volatile.Write(ref _legacy, _legacy with { InitializationAttempts = Next(_legacy.InitializationAttempts), LastOutputAccepted = null });
        }
    }
    public bool SetColor(byte r, byte g, byte b, byte brightness)
    { lock (_binding.Gate) return Send(device => device.SetColor(r, g, b, brightness)); }
    public bool SetAnimationColor(byte r, byte g, byte b, byte brightness)
    { lock (_binding.Gate) return Send(device => device.SetAnimationColor(r, g, b, brightness)); }
    private bool Send(Func<IRgbDevice, bool> send)
    {
        var device = _binding.Selected;
        if (device == null) return false;
        bool accepted = false;
        try { return accepted = send(device); }
        finally
        {
            if (device is not IRgbControlStatusProvider)
            {
                var now = DateTimeOffset.UtcNow;
                Volatile.Write(ref _legacy, _legacy with { LastOutputAccepted = accepted, LastOutputAttemptUtc = now,
                    LastOutputAcceptedUtc = accepted ? now : _legacy.LastOutputAcceptedUtc,
                    TotalOutputFailures = accepted ? _legacy.TotalOutputFailures : Next(_legacy.TotalOutputFailures),
                    ConsecutiveOutputFailures = accepted ? 0 : Next(_legacy.ConsecutiveOutputFailures) });
            }
        }
    }
    private static long Next(long value) => value == long.MaxValue ? value : value + 1;
    public (byte R, byte G, byte B, byte Brightness)? Resend(Func<(byte R, byte G, byte B, byte Brightness)?> readColor, Action<int, int> onAttempt)
    { lock (_binding.Gate) return (_binding.Resolve() as IInteractiveRgbDevice)?.Resend(readColor, onAttempt); }
    public void Disconnect() { lock (_binding.Gate) (_binding.Cached as IInteractiveRgbDevice)?.Disconnect(); }
    public void Dispose() => _binding.Dispose();
}
