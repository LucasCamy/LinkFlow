using LibreHardwareMonitor.Hardware;

namespace LinkFlow.Core;

/// <summary>
/// Leitura de sensores via LibreHardwareMonitor. <see cref="Open"/> é lento (carrega driver),
/// por isso é chamado pelo engine numa thread de fundo e nunca no construtor.
/// </summary>
public sealed class HardwareMonitor : ISensorSource, IGpuSelectionSource
{
    private readonly object _lock = new();
    private Computer? _computer;
    private IHardware? _cpu;
    private IHardware? _discreteGpu;
    private IHardware? _monitoredGpu;
    private IHardware? _ram;
    private readonly Func<ISensor, bool> _supportsTemperatureWitness;
    private IHardware[] _gpus = [];
    private string? _requestedGpu;
    private bool _selectionSet;
    private bool _selectionFailed;
    public IReadOnlyList<GpuChoice> GpuChoices { get; private set; } = [];
    public string? ActiveGpuId => _selectionFailed || _monitoredGpu == null ? null : GpuIdentity.For(_monitoredGpu);

    public HardwareMonitor() => _supportsTemperatureWitness = TemperatureAssignmentWitness.SupportsKnownSensor;

    // In-memory provider seam. Tests never create/open a Computer or call a hardware SDK.
    internal HardwareMonitor(IHardware? cpu, IHardware? gpu, Func<ISensor, bool>? supportsTemperatureWitness = null, IHardware[]? gpus = null)
    {
        _cpu = cpu;
        _discreteGpu = _monitoredGpu = gpu;
        _gpus = gpus ?? (gpu == null ? [] : [gpu]);
        PublishGpuChoices();
        _supportsTemperatureWitness = supportsTemperatureWitness ?? TemperatureAssignmentWitness.SupportsKnownSensor;
        IsOpen = true;
    }

    public bool IsOpen { get; private set; }

    public void Open()
    {
        lock (_lock)
        {
            if (IsOpen) return;

            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = false,
                IsControllerEnabled = false,
                IsNetworkEnabled = false,
                IsStorageEnabled = false
            };

            try
            {
                _computer.Open();
            }
            catch (Exception ex)
            {
                Log.Warn($"LibreHardwareMonitor não abriu: {ex.Message}");
            }

            _cpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            _discreteGpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
                           ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd && !IsIntegrated(h))
                           ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel);
            _monitoredGpu = _discreteGpu ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd);
            _gpus = _computer.Hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel).ToArray();
            PublishGpuChoices();
            _selectionSet = false;
            _ram = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Memory && h.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                   ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Memory && !h.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase));

            IsOpen = true;
            Log.Info($"Sensores: CPU={_cpu?.Name ?? "-"} GPU={_monitoredGpu?.Name ?? "-"} RAM={_ram?.Name ?? "-"}");
        }
    }

    private static bool IsIntegrated(IHardware h) =>
        h.Name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) ||
        h.Name.Equals("AMD Radeon Graphics", StringComparison.OrdinalIgnoreCase);

    private void PublishGpuChoices() => GpuChoices = _gpus.Select(h => new GpuChoice(GpuIdentity.For(h) ?? string.Empty, h.Name, GpuIdentity.For(h) != null))
        .Where(c => c.Selectable).GroupBy(c => c.Id).Where(g => g.Count() == 1).Select(g => g.First()).ToArray();

    public HardwareTelemetry Read()
    {
        var t = new HardwareTelemetry();
        lock (_lock)
        {
            if (!IsOpen) return t;
            t.GpuChoices = GpuChoices.ToList();
            t.ActiveGpuId = ActiveGpuId;

            // Managed provider metadata only: discovering this capability must never test a fan write.
            t.GpuFanControlAvailable = !_selectionFailed && _discreteGpu?.Sensors.Any(s => s.SensorType == SensorType.Control && s.Control != null) == true;

            if (_cpu != null)
            {
                t.CpuName = _cpu.Name;
                try
                {
                    var witness = TemperatureAssignmentWitness.Arm(FindCpuTemperature(_cpu), _supportsTemperatureWitness);
                    _cpu.Update();
                    var temperature = witness.Complete(FindCpuTemperature(_cpu));
                    t.CpuTemperatureUnavailableReason = temperature.Reason;
                    if (temperature.Value is > 0 and < 150)
                    {
                        t.CpuTemperature = temperature.Value;
                        t.CpuSensorAvailable = true;
                    }

                    var load = Find(_cpu, SensorType.Load, "Total");
                    if (load?.Value != null) t.CpuLoad = load.Value;

                    var cores = _cpu.Sensors.Where(s => s.SensorType == SensorType.Load && s.Name.StartsWith("CPU Core #", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(s => s.Index).Select(s => s.Value ?? 0f).ToArray();
                    if (cores.Length > 0) t.CpuCoreLoads = cores;

                    var power = Find(_cpu, SensorType.Power, "Package");
                    if (power?.Value is > 0) t.CpuPower = power.Value;
                    var clocks = _cpu.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core", StringComparison.OrdinalIgnoreCase) && s.Value > 0).ToList();
                    if (clocks.Count > 0)
                    {
                        t.CpuClockMhz = clocks.Average(s => s.Value!.Value);
                        t.CpuCores = clocks.Count;
                    }
                }
                catch (Exception ex)
                {
                    t.CpuTemperatureUnavailableReason = "provider-read-failed";
                    Log.Debug($"CPU update: {ex.Message}");
                }
            }

            if (!_selectionFailed && _monitoredGpu is { } gpu)
            {
                t.GpuName = gpu.Name;
                try
                {
                    var witness = TemperatureAssignmentWitness.Arm(Find(gpu, SensorType.Temperature, "Core"), _supportsTemperatureWitness);
                    gpu.Update();
                    var temp = Find(gpu, SensorType.Temperature, "Core");
                    var hot = Find(gpu, SensorType.Temperature, "Hot Spot");
                    var load = Find(gpu, SensorType.Load, "Core");
                    var fans = gpu.Sensors.Where(s => s.SensorType == SensorType.Fan).OrderBy(s => s.Index).ToList();
                    var ctrl = gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Control);

                    var temperature = witness.Complete(temp);
                    t.GpuTemperature = temperature.Value;
                    t.GpuTemperatureUnavailableReason = temperature.Reason;
                    if (hot?.Value is > 0) t.GpuHotspotTemperature = hot.Value;
                    if (load?.Value != null) t.GpuLoad = load.Value;
                    if (fans.Count > 0 && fans[0].Value != null) t.GpuFanRpm1 = (int)fans[0].Value!.Value;
                    if (fans.Count > 1 && fans[1].Value != null) t.GpuFanRpm2 = (int)fans[1].Value!.Value;
                    if (ctrl?.Value != null) t.GpuFanPercent = ctrl.Value;

                    var power = Find(gpu, SensorType.Power, "Package") ?? Find(gpu, SensorType.Power, "GPU");
                    if (power?.Value is > 0) t.GpuPower = power.Value;
                    var coreClock = Find(gpu, SensorType.Clock, "Core");
                    if (coreClock?.Value is > 0) t.GpuClockMhz = coreClock.Value;
                    var memClock = Find(gpu, SensorType.Clock, "Memory");
                    if (memClock?.Value is > 0) t.GpuMemClockMhz = memClock.Value;
                    var memUsed = Find(gpu, SensorType.SmallData, "Memory Used");
                    var memTotal = Find(gpu, SensorType.SmallData, "Memory Total");
                    if (memUsed?.Value is > 0) t.GpuVramUsedGb = memUsed.Value / 1024f;
                    if (memTotal?.Value is > 0) t.GpuVramTotalGb = memTotal.Value / 1024f;
                }
                catch (Exception ex)
                {
                    t.GpuTemperatureUnavailableReason = "provider-read-failed";
                    Log.Debug($"GPU update: {ex.Message}");
                }
            }

            if (_ram != null)
            {
                try
                {
                    _ram.Update();
                    var load = Find(_ram, SensorType.Load, "Memory");
                    var used = Find(_ram, SensorType.Data, "Used");
                    var avail = Find(_ram, SensorType.Data, "Available");
                    if (load?.Value != null) t.RamUsagePercent = load.Value;
                    if (used?.Value != null) t.RamUsedGb = used.Value;
                    if (used?.Value != null && avail?.Value != null) t.RamTotalGb = used.Value + avail.Value;
                }
                catch (Exception ex) { Log.Debug($"RAM update: {ex.Message}"); }
            }
        }

        return t;
    }

    public bool SelectGpu(string? id)
    {
        lock (_lock)
        {
            if (_selectionSet && !_selectionFailed && id == _requestedGpu) return id == null || ActiveGpuId == id;
            IHardware? target = id == null ? _gpus.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
                ?? _gpus.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd && !IsIntegrated(h))
                ?? _gpus.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel) ?? _gpus.FirstOrDefault()
                : _gpus.Where(h => GpuIdentity.For(h) == id).Take(2).ToArray() is { Length: 1 } found ? found[0] : null;
            if (_monitoredGpu != target && _discreteGpu != null && _discreteGpu.Sensors.Any(s => s.Control != null) && !SetGpuFanAuto())
            { _selectionFailed = true; return false; }
            _selectionFailed = false;
            _requestedGpu = id; _selectionSet = true;
            _monitoredGpu = target; _discreteGpu = target;
            return id == null || target != null;
        }
    }

    private bool _storageEnabled;
    private int _storageTick;
    private List<DiskIoState>? _lastDisks;

    /// <summary>Liga/desliga a leitura dos discos (só quando algo na tela usa).</summary>
    public void SetStorageEnabled(bool enabled)
    {
        lock (_lock)
        {
            if (_computer == null || _storageEnabled == enabled) return;
            try
            {
                _computer.IsStorageEnabled = enabled;
                _storageEnabled = enabled;
                _lastDisks = null;
                Log.Info(enabled ? "Leitura de discos ativada (há algo exibindo)." : "Leitura de discos desativada (ninguém exibindo).");
            }
            catch (Exception ex) { Log.Warn($"Discos indisponíveis: {ex.Message}"); }
        }
    }

    /// <summary>Discos: atualizados a cada 2 leituras (~2 s) para não pesar.</summary>
    public List<DiskIoState>? ReadDisks()
    {
        lock (_lock)
        {
            if (_computer == null || !_storageEnabled) return null;
            if (_lastDisks != null && ++_storageTick % 2 != 0) return _lastDisks;
            var list = new List<DiskIoState>();
            int index = 0;
            foreach (var hw in _computer.Hardware.Where(h => h.HardwareType == HardwareType.Storage))
            {
                try
                {
                    hw.Update();
                    list.Add(new DiskIoState
                    {
                        Index = index++,
                        Name = hw.Name,
                        SampledAtUtc = DateTimeOffset.UtcNow,
                        SampledAtTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
                        Temperature = Find(hw, SensorType.Temperature, "Temperature")?.Value,
                        ActivityPercent = Find(hw, SensorType.Load, "Total Activity")?.Value,
                        ReadBytesPerSec = Find(hw, SensorType.Throughput, "Read")?.Value,
                        WriteBytesPerSec = Find(hw, SensorType.Throughput, "Write")?.Value
                    });
                }
                catch (Exception ex) { Log.Debug($"Disco {hw.Name}: {ex.Message}"); }
            }
            return _lastDisks = list;
        }
    }

    private static ISensor? Find(IHardware hw, SensorType type, string nameContains) =>
        hw.Sensors.FirstOrDefault(s => s.SensorType == type && s.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase));

    private static ISensor? FindCpuTemperature(IHardware cpu) =>
        Find(cpu, SensorType.Temperature, "Tctl") ?? Find(cpu, SensorType.Temperature, "Package") ??
        Find(cpu, SensorType.Temperature, "Core");

    public bool SetGpuFanSpeed(byte percent)
    {
        lock (_lock)
        {
            if (_discreteGpu == null) return false;
            try
            {
                float target = Math.Clamp(percent, (byte)30, (byte)100);
                var controls = _discreteGpu.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null).ToArray();
                if (controls.Length == 0) return false;
                foreach (var s in controls)
                {
                    s.Control?.SetSoftware(target);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn($"Falha ao definir fan da GPU: {ex.Message}");
                return false;
            }
        }
    }

    public bool SetGpuFanAuto()
    {
        lock (_lock)
        {
            if (_discreteGpu == null) return false;
            try
            {
                var controls = _discreteGpu.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null).ToArray();
                if (controls.Length == 0) return false;
                foreach (var s in controls)
                {
                    s.Control?.SetDefault();
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn($"Falha ao restaurar fan da GPU: {ex.Message}");
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _computer?.Close(); } catch { }
            _computer = null;
            IsOpen = false;
        }
    }
}
