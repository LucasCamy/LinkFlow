namespace LinkFlow.Core;

/// <summary>
/// Hardware simulado (10 fans RX + bomba Titan, sensores, LCD e RGB) para testar a interface
/// e o engine sem o equipamento real: <c>LinkFlow.App.exe --simulate</c>.
/// </summary>
public sealed class SimulatedHardwareFactory : IHardwareFactory, IHardwareAdapterSelectionProvider, IHardwareGpuPreferences
{
    private static readonly IReadOnlyList<HardwareAdapterSelection> Selections = Array.AsReadOnly(Enum.GetValues<HardwareAdapterRole>()
        .Select(role => new HardwareAdapterSelection { Role = role, AdapterId = "simulation." + role.ToString().ToLowerInvariant(),
            AdapterName = "Simulated hardware", State = HardwareAdapterSelectionState.Selected, Reason = "simulated-provider", CandidateCount = 1 }).ToArray());
    public IReadOnlyList<HardwareAdapterSelection> AdapterSelections => Selections;
    public void InvalidateDiscovery() { }
    public IReadOnlyList<GpuChoice> RgbGpuChoices => SimulatedSensors.Choices;
    public void SetRgbGpuPreference(string? id) { }
    public SimulatedHub Hub { get; } = new();
    public SimulatedSensors Sensors { get; } = new();
    public SimulatedLcd Lcd { get; } = new();
    public SimulatedRgb GpuRgb { get; } = new("ASUS Aura (simulado)");
    public SimulatedRgb MotherboardRgb { get; } = new("MSI Mystic Light (simulado)");
    public SimulatedRgb RamRgb { get; } = new("Corsair Vengeance DDR5 (simulado)");
    public SimulatedRgb PeripheralsRgb { get; } = new("Logitech G Lightspeed (simulado)");

    public bool IsSimulated => true;
    public IFanHub CreateHub() => Hub;
    public ISensorSource CreateSensors() => Sensors;
    public ILcdDisplay CreateLcd() => Lcd;
    public IRgbDevice CreateGpuRgb() => GpuRgb;
    public IRgbDevice CreateMotherboardRgb() => MotherboardRgb;
    public IRgbDevice CreateRamRgb() => RamRgb;
    public IRgbDevice CreatePeripheralsRgb() => PeripheralsRgb;
}

public sealed class SimulatedHub : IFanHub
{
    private readonly object _lock = new();
    private readonly Random _rnd = new(42);
    private readonly List<ConnectedSubDevice> _devices;
    private readonly Dictionary<int, double> _rpm = new();

    public bool Present { get; set; } = true;
    public bool FailReads { get; set; }
    public bool FailSpeedReads { get; set; }
    public bool FailTemperatureReads { get; set; }
    public HashSet<int> StoppedChannels { get; } = new();
    public HashSet<int> UnavailableRpmChannels { get; } = new();

    /// <summary>Ventoinha que para abaixo desta potência (calibração). Sem entrada: gira em qualquer potência.</summary>
    public Dictionary<int, byte> StallBelowPercent { get; } = new();

    /// <summary>Potência necessária para voltar a girar depois de parada (padrão: a mesma de <see cref="StallBelowPercent"/>).</summary>
    public Dictionary<int, byte> StartPercent { get; } = new();

    /// <summary>Fator do RPM (ex.: 0,6 = ventoinha gasta girando 40% abaixo do normal).</summary>
    public Dictionary<int, double> RpmScale { get; } = new();

    /// <summary>
    /// Rampa linear como a do firmware real (~45 RPM/s): a rotação anda no máximo isto por segundo até o alvo.
    /// Null: aproximação rápida (padrão dos testes).
    /// </summary>
    public double? RampRpmPerSecond { get; set; }

    private readonly Dictionary<int, long> _rpmAt = new();

    private readonly HashSet<int> _stalled = new();
    public int SetSpeedsCalls { get; private set; }
    public int SpeedFailuresRemaining { get; set; }
    public int SetRgbCalls { get; private set; }
    public int RgbFailuresRemaining { get; set; }
    public long LastRgbAttemptTimestamp { get; private set; }
    public long PreviousRgbAttemptTimestamp { get; private set; }
    public int ConnectCalls { get; private set; }
    public IReadOnlyDictionary<int, byte> LastSpeeds { get; private set; } = new Dictionary<int, byte>();
    public (byte R, byte G, byte B, byte Brightness)? LastRgb { get; private set; }
    public bool InSoftwareMode { get; private set; }
    public float CoolantTemp { get; set; } = 32.5f;
    public int CoolantSensorChannel { get; set; } = 11;

    public SimulatedHub()
    {
        _devices = new List<ConnectedSubDevice>();
        foreach (var s in (Environment.GetEnvironmentVariable("LINKFLOW_SIM_STOPPED") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(s, out var stopped)) StoppedChannels.Add(stopped);
        // LINKFLOW_SIM_STALL=3:30:40 (canal:para abaixo de:volta a girar em) e LINKFLOW_SIM_WORN=5:0.6 (canal:fator do RPM)
        foreach (var s in (Environment.GetEnvironmentVariable("LINKFLOW_SIM_STALL") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = s.Split(':');
            if (parts.Length < 2 || !int.TryParse(parts[0], out var ch) || !byte.TryParse(parts[1], out var below)) continue;
            StallBelowPercent[ch] = below;
            if (parts.Length > 2 && byte.TryParse(parts[2], out var start)) StartPercent[ch] = start;
        }
        foreach (var s in (Environment.GetEnvironmentVariable("LINKFLOW_SIM_WORN") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = s.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out var ch) &&
                double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale))
                RpmScale[ch] = scale;
        }
        for (int ch = 1; ch <= 10; ch++)
        {
            _devices.Add(new ConnectedSubDevice
            {
                Channel = ch, DeviceId = $"SIM-RX-{ch:D2}", Model = LinkDeviceModel.FanRxRgbSeries, Name = $"RX Fan #{ch}"
            });
        }
        _devices.Add(new ConnectedSubDevice
        {
            Channel = 11, DeviceId = "SIM-TITAN", Model = LinkDeviceModel.LiquidCoolerTitanSeries, Name = "Titan AIO Pump", IsPump = true
        });
    }

    public bool IsConnected { get; private set; }
    public string FirmwareVersion => "2.6.201 (sim)";
    public IReadOnlyList<ConnectedSubDevice> SubDevices => IsConnected ? _devices : Array.Empty<ConnectedSubDevice>();

    public bool Connect()
    {
        lock (_lock)
        {
            ConnectCalls++;
            IsConnected = Present;
            InSoftwareMode = Present;
            return Present;
        }
    }

    public void Disconnect(bool restoreHardwareMode = true)
    {
        lock (_lock)
        {
            if (restoreHardwareMode) InSoftwareMode = false;
            IsConnected = false;
        }
    }

    /// <summary>
    /// Teste: o PC suspendeu e voltou. Como no hub real, ele perde a energia e volta ao modo hardware, sem as
    /// velocidades e a cor enviadas; o handle continua "aberto" do ponto de vista do engine.
    /// </summary>
    public void SimulateSuspend()
    {
        lock (_lock)
        {
            InSoftwareMode = false;
            LastSpeeds = new Dictionary<int, byte>();
            LastRgb = null;
        }
    }

    /// <summary>Teste: enquanto fechado, a leitura de RPM trava (simula um driver USB que não responde).</summary>
    public ManualResetEventSlim ReadGate { get; } = new(initialState: true);

    public IReadOnlyDictionary<int, int>? ReadSpeeds()
    {
        ReadGate.Wait();
        lock (_lock)
        {
            if (!IsConnected || FailReads || FailSpeedReads) return null;
            var result = new Dictionary<int, int>();
            foreach (var d in _devices)
            {
                // Telas LCD, blocos de água e afins não têm tacômetro: o hub não informa rotação
                if (!LinkDeviceCatalog.HasTachometer(d.Model.ToString())) continue;
                byte pct = LastSpeeds.TryGetValue(d.Channel, out var p) ? p : (byte)50;
                if (!d.IsPump && StallBelowPercent.TryGetValue(d.Channel, out var stallBelow))
                {
                    // Para abaixo do limite e, parada, só volta a girar com mais força (inércia do rotor)
                    if (!_stalled.Contains(d.Channel) && pct < stallBelow) _stalled.Add(d.Channel);
                    else if (_stalled.Contains(d.Channel) && pct >= StartPercent.GetValueOrDefault(d.Channel, stallBelow)) _stalled.Remove(d.Channel);
                }
                double target = StoppedChannels.Contains(d.Channel) || _stalled.Contains(d.Channel) ? 0
                    : (d.IsPump ? 1200 + pct * 18 : 250 + pct * 19) * RpmScale.GetValueOrDefault(d.Channel, 1.0);
                _rpm.TryGetValue(d.Channel, out var cur);
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (RampRpmPerSecond is { } ramp && _rpmAt.TryGetValue(d.Channel, out var at))
                {
                    double step = ramp * System.Diagnostics.Stopwatch.GetElapsedTime(at, now).TotalSeconds;
                    cur += Math.Clamp(target - cur, -step, step);
                }
                else cur += (target - cur) * 0.6;
                _rpm[d.Channel] = cur;
                _rpmAt[d.Channel] = now;
                int rpm = target == 0 ? 0 : (int)(cur + _rnd.Next(-12, 12));
                if (!UnavailableRpmChannels.Contains(d.Channel)) result[d.Channel] = Math.Max(0, rpm);
            }
            return result;
        }
    }

    public IReadOnlyDictionary<int, float>? ReadTemperatures()
    {
        lock (_lock)
        {
            if (!IsConnected || FailReads || FailTemperatureReads) return null;
            return new Dictionary<int, float> { [CoolantSensorChannel] = CoolantTemp + (float)(_rnd.NextDouble() * 0.2) };
        }
    }

    public bool SetSpeedsPercent(IReadOnlyDictionary<int, byte> channelSpeeds)
    {
        lock (_lock)
        {
            if (!IsConnected) return false;
            SetSpeedsCalls++;
            if (SpeedFailuresRemaining > 0) { SpeedFailuresRemaining--; return false; }
            var merged = new Dictionary<int, byte>(LastSpeeds);
            foreach (var kv in channelSpeeds) merged[kv.Key] = kv.Value;
            LastSpeeds = merged;
            return true;
        }
    }

    /// <summary>Teste: simula conectar uma ventoinha nova na corrente do hub.</summary>
    public void PlugFan(int channel) =>
        PlugDevice(new ConnectedSubDevice { Channel = channel, DeviceId = $"SIMNEW{channel:D2}", Model = LinkDeviceModel.FanRxSeries, Name = $"RX Fan #{channel}" });

    /// <summary>Teste: simula conectar qualquer dispositivo na corrente do hub (ex.: a tela LCD da bomba).</summary>
    public void PlugDevice(ConnectedSubDevice device)
    {
        lock (_lock) _devices.Add(device);
        _pendingChange = true;
    }

    /// <summary>Teste: simula remover um dispositivo da corrente sem desconectar o hub USB.</summary>
    public void UnplugDevice(int channel)
    {
        lock (_lock) _devices.RemoveAll(device => device.Channel == channel);
        _pendingChange = true;
    }

    private bool _pendingChange;
    public int RefreshCalls { get; private set; }

    public bool RefreshSubDevices()
    {
        RefreshCalls++;
        bool changed = _pendingChange;
        _pendingChange = false;
        return IsConnected && changed;
    }

    public bool SetGlobalRgb(byte r, byte g, byte b, byte brightnessPercent)
    {
        lock (_lock)
        {
            if (!IsConnected) return false;
            SetRgbCalls++;
            PreviousRgbAttemptTimestamp = LastRgbAttemptTimestamp;
            LastRgbAttemptTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            if (RgbFailuresRemaining > 0) { RgbFailuresRemaining--; return false; }
            LastRgb = (r, g, b, brightnessPercent);
            Thread.Sleep(5);
            return true;
        }
    }

    public int SetLedsCalls { get; private set; }
    public byte[]? LastLeds { get; private set; }

    public bool SetRgbLeds(ReadOnlySpan<byte> colors, byte brightnessPercent)
    {
        lock (_lock)
        {
            if (!IsConnected) return false;
            SetLedsCalls++;
            LastLeds = colors.ToArray();
            LastRgb = (colors.Length >= 3 ? colors[0] : (byte)0, colors.Length >= 3 ? colors[1] : (byte)0, colors.Length >= 3 ? colors[2] : (byte)0, brightnessPercent);
            return true;
        }
    }

    public void Dispose() => Disconnect();
}

public sealed class SimulatedSensors : ISensorSource, IGpuSelectionSource
{
    internal static readonly IReadOnlyList<GpuChoice> Choices = [new("111111111111111111111111", "NVIDIA GeForce RTX 4080 (simulado)")];
    public IReadOnlyList<GpuChoice> GpuChoices => Choices;
    public string? ActiveGpuId { get; private set; } = Choices[0].Id;
    public bool SelectGpu(string? id) { ActiveGpuId = id == null || id == Choices[0].Id ? Choices[0].Id : null; return ActiveGpuId != null; }
    private readonly DateTime _start = DateTime.Now;
    public bool IsOpen { get; private set; }
    public float? ForcedCpuTemp { get; set; }
    public float? ForcedGpuTemp { get; set; }
    public bool CpuAvailable { get; set; } = true;
    public byte? GpuFanManual { get; private set; }
    public bool? GpuFanControlAvailable { get; set; } = true;
    public TimeSpan OpenDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Teste: o LibreHardwareMonitor parou de entregar temperaturas (ex.: após suspender).</summary>
    public bool TemperaturesLost { get; set; }
    public bool ThrowOnRead { get; set; }
    public ManualResetEventSlim OpenGate { get; } = new(initialState: true);
    public ManualResetEventSlim ReadGate { get; } = new(initialState: true);
    public ManualResetEventSlim DiskReadGate { get; } = new(initialState: true);
    private int _readWaiters;
    public bool IsReadWaiting => Volatile.Read(ref _readWaiters) != 0;

    public int OpenCalls { get; private set; }

    /// <summary>Teste: reabrir os sensores faz as temperaturas voltarem (como no LibreHardwareMonitor real).</summary>
    public bool ReopenRestoresTemperatures { get; set; }

    public void Open()
    {
        OpenGate.Wait();
        Thread.Sleep(OpenDelay);
        if (OpenCalls++ > 0 && ReopenRestoresTemperatures) TemperaturesLost = false;
        IsOpen = true;
    }

    public HardwareTelemetry Read()
    {
        Interlocked.Increment(ref _readWaiters);
        try { ReadGate.Wait(); }
        finally { Interlocked.Decrement(ref _readWaiters); }
        if (ThrowOnRead) throw new IOException("Falha simulada na aquisição dos sensores.");
        if (TemperaturesLost) return new HardwareTelemetry { CpuName = "AMD Ryzen 9 7900X3D (simulado)", CpuSensorAvailable = false };
        double s = (DateTime.Now - _start).TotalSeconds;
        float load = (float)(25 + 20 * Math.Sin(s / 9));
        if (ActiveGpuId == null) return new HardwareTelemetry { CpuName = "AMD Ryzen 9 7900X3D (simulado)", CpuSensorAvailable = CpuAvailable,
            CpuTemperature = CpuAvailable ? ForcedCpuTemp ?? 52 : null, CpuLoad = load, GpuChoices = Choices.ToList(), RamUsagePercent = 41.3f };
        return new HardwareTelemetry
        {
            GpuChoices = Choices.ToList(), ActiveGpuId = ActiveGpuId,
            CpuName = "AMD Ryzen 9 7900X3D (simulado)",
            GpuName = "NVIDIA GeForce RTX 4080 (simulado)",
            CpuSensorAvailable = CpuAvailable,
            CpuTemperature = CpuAvailable ? ForcedCpuTemp ?? (float)(52 + 12 * Math.Sin(s / 15)) : null,
            CpuLoad = load,
            GpuTemperature = ForcedGpuTemp ?? (float)(46 + 8 * Math.Sin(s / 21)),
            GpuHotspotTemperature = (float)(56 + 8 * Math.Sin(s / 21)),
            GpuLoad = (float)(15 + 10 * Math.Sin(s / 7)),
            RamUsagePercent = 41.3f,
            RamUsedGb = 26.4f,
            RamTotalGb = 63.9f,
            GpuFanRpm1 = GpuFanManual is { } p ? 600 + p * 22 : 1180,
            GpuFanRpm2 = GpuFanManual is { } p2 ? 610 + p2 * 22 : 1192,
            GpuFanPercent = GpuFanManual,
            GpuFanControlAvailable = GpuFanControlAvailable,
            CpuPower = 45 + load * 1.2f,
            CpuClockMhz = 4200 + load * 8,
            CpuCores = 12,
            GpuPower = 60 + load * 2.5f,
            GpuClockMhz = 2205 + load * 3,
            GpuMemClockMhz = 11201,
            GpuVramUsedGb = 3.4f + load / 50f,
            GpuVramTotalGb = 16f,
            CpuCoreLoads = Enumerable.Range(0, 12).Select(i => (float)Math.Clamp(load + 25 * Math.Sin(s / 4 + i), 1, 100)).ToArray()
        };
    }

    public bool SetGpuFanSpeed(byte percent) { GpuFanManual = percent; return true; }
    public bool SetGpuFanAuto() { GpuFanManual = null; return true; }

    public bool StorageEnabled { get; private set; }
    public void SetStorageEnabled(bool enabled) => StorageEnabled = enabled;

    public List<DiskIoState>? ReadDisks()
    {
        DiskReadGate.Wait();
        if (!StorageEnabled) return null;
        double s = (DateTime.Now - _start).TotalSeconds;
        return new()
        {
            new DiskIoState { Index = 0, Name = "Samsung SSD 990 PRO 2TB (simulado)", SampledAtUtc = DateTimeOffset.UtcNow, SampledAtTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(), Temperature = 41, ActivityPercent = (float)(8 + 6 * Math.Sin(s / 3)), ReadBytesPerSec = 52e6f, WriteBytesPerSec = 8e6f },
            new DiskIoState { Index = 1, Name = "WD Black SN850X 4TB (simulado)", SampledAtUtc = DateTimeOffset.UtcNow, SampledAtTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(), Temperature = 38, ActivityPercent = 1, ReadBytesPerSec = 1e6f, WriteBytesPerSec = 0 }
        };
    }
    public void Dispose() => IsOpen = false;
}

public sealed class SimulatedLcd : ILcdDisplay
{
    public bool IsConnected { get; private set; }
    public int Frames { get; private set; }
    public byte[]? LastFrame { get; private set; }
    public bool Connect() => IsConnected = true;
    public void Disconnect() => IsConnected = false;
    public bool SendJpegFrame(byte[] jpegBytes) { Frames++; LastFrame = jpegBytes; return IsConnected; }
    public void Dispose() => Disconnect();
}

public sealed class SimulatedRgb : IRgbDevice
{
    public SimulatedRgb(string name) => Name = name;
    public string Name { get; }
    public bool IsAvailable { get; private set; }
    public bool FailInitialization { get; set; }
    public bool FailColorWrites { get; set; }

    /// <summary>Recusa os próximos N envios e depois volta a aceitar (barramento I²C ocupado por instantes).</summary>
    public int FailNextColorWrites { get; set; }
    public bool NeedsInitializationRetry { get; private set; }

    /// <summary>Teste: responde num modo lento (como a RAM sem quadros diretos) até ser reinicializado.</summary>
    public bool Degraded { get; set; }
    public bool IsDegraded => IsAvailable && Degraded;
    public int InitializationCalls { get; private set; }
    public int Calls { get; private set; }
    public (byte R, byte G, byte B, byte Brightness)? Last { get; private set; }

    /// <summary>Teste: cores aceitas, na ordem (para conferir o realinhamento suave dos efeitos).</summary>
    public List<(byte R, byte G, byte B, byte Brightness)> History { get; } = new();
    public void Initialize()
    {
        InitializationCalls++;
        IsAvailable = !FailInitialization;
        NeedsInitializationRetry = !IsAvailable;
        Degraded = false;
    }
    public bool SetColor(byte r, byte g, byte b, byte brightnessPercent)
    {
        bool accepted = !FailColorWrites && FailNextColorWrites == 0;
        if (FailNextColorWrites > 0) FailNextColorWrites--;
        Calls++;
        if (accepted)
        {
            Last = (r, g, b, brightnessPercent);
            lock (History)
            {
                History.Add(Last.Value);
                if (History.Count > 2000) History.RemoveRange(0, 1000);
            }
        }
        return accepted;
    }
    public void Dispose() { }
}
