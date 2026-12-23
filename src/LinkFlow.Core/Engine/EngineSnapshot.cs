namespace LinkFlow.Core;

public enum AlertSeverity { Info, Warning, Critical }

public sealed class EngineAlert
{
    public string Key { get; set; } = string.Empty;
    public AlertSeverity Severity { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime Since { get; set; } = DateTime.Now;

    /// <summary>Título e mensagem para a interface traduzir (Title e Message são o português, como reserva).</summary>
    public EngineText? TitleText { get; set; }
    public EngineText? MessageText { get; set; }
}

public sealed class FanState
{
    public string? HubId { get; set; }
    public int? PhysicalChannel { get; set; }
    public string Key { get; set; } = string.Empty;
    public int Channel { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string DefaultName { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public bool IsPump { get; set; }
    public int Rpm { get; set; }
    public bool RpmAvailable { get; set; } = true;
    public ReadingValidity RpmValidity { get; set; } = ReadingValidity.Fresh;
    public DateTimeOffset? RpmLastSuccessUtc { get; set; }
    public byte? RequestedPercent { get; set; }
    public string ControlReason { get; set; } = string.Empty;
    public bool HasTachometer => IsPump || string.IsNullOrEmpty(Model) || LinkDeviceCatalog.HasTachometer(Model);
    public bool CanControlSpeed => HasTachometer;
    public byte AppliedPercent { get; set; }
    public float? Temperature { get; set; }

    public static string KeyFor(ConnectedSubDevice d) =>
        (d.HubId == null ? string.Empty : $"hub:{d.HubId}/") +
        (string.IsNullOrWhiteSpace(d.DeviceId) ? $"ch{d.PhysicalChannel ?? d.Channel}" : d.DeviceId);
}

/// <summary>Estado atual do hardware publicado periodicamente pelo engine (somente leitura).</summary>
public sealed class EngineSnapshot
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public bool IsSimulated { get; set; }
    /// <summary>Read-only adapter selection evidence. An empty list is normal with older or custom factories.</summary>
    public List<HardwareAdapterSelection> AdapterSelections { get; set; } = [];
    public List<HubRuntimeState> Hubs { get; set; } = [];
    public bool HubSettingsNeedReview { get; set; }
    public List<GpuChoice> SensorGpuChoices { get; set; } = [];
    public List<GpuChoice> RgbGpuChoices { get; set; } = [];
    public string? ActiveSensorGpuId { get; set; }
    public long ConfigRevision { get; set; }
    public ConfigurationPersistence Persistence { get; set; } = new();
    public List<CommandReceipt> Operations { get; set; } = [];
    public AutomationState Automation { get; set; } = new();
    public HistoryStorageStatus HistoryStorage { get; set; } = new();
    public InventoryStatus Inventory { get; set; } = new();
    public List<TelemetryHealth> TelemetryHealth { get; set; } = new();
    public CurveSource CurveRequestedSource { get; set; }
    public CurveSource? CurveEffectiveSource { get; set; }
    public bool CurveUsingFallback { get; set; }

    // Hub
    public bool HubConnected { get; set; }
    public string HubFirmware { get; set; } = string.Empty;
    public string HubStatus { get; set; } = "Procurando iCUE LINK Hub...";
    public EngineText? HubStatusText { get; set; }

    // Sensores
    public bool SensorsReady { get; set; }
    public bool CpuSensorAvailable { get; set; }
    public string? CpuName { get; set; }
    public string? GpuName { get; set; }
    public float? CpuTemp { get; set; }
    public float? CpuLoad { get; set; }
    public float? GpuTemp { get; set; }
    public float? GpuHotspot { get; set; }
    public float? GpuLoad { get; set; }
    public float? RamUsage { get; set; }
    public float? RamUsedGb { get; set; }
    public float? RamTotalGb { get; set; }
    public float? CoolantTemp { get; set; }
    public int? GpuFanRpm1 { get; set; }
    public int? GpuFanRpm2 { get; set; }
    public float? GpuFanPercent { get; set; }
    /// <summary>Cached provider capability, not proof of a successful write or physical fan response. Null for older providers.</summary>
    public bool? GpuFanControlAvailable { get; set; }
    public float? CpuPower { get; set; }
    public float? CpuClockMhz { get; set; }
    public int? CpuCores { get; set; }
    public float? GpuPower { get; set; }
    public float? GpuClockMhz { get; set; }
    public float? GpuMemClockMhz { get; set; }
    public float? GpuVramUsedGb { get; set; }
    public float? GpuVramTotalGb { get; set; }
    public float[]? CpuCoreLoads { get; set; }

    // Rede e discos
    public NetworkState? Network { get; set; }
    public List<VolumeState> Volumes { get; set; } = new();
    public List<DiskIoState>? Disks { get; set; }
    /// <summary>Whether optional storage sensing is currently requested (including its existing grace period).</summary>
    public bool? StorageMonitoringActive { get; set; }

    // Controle
    public byte EffectiveGlobalPercent { get; set; }

    /// <summary>Potência atual de cada grupo com curva própria.</summary>
    public Dictionary<string, int> GroupOutputs { get; set; } = new();
    public float? CurveInputTemp { get; set; }
    public bool FailSafeActive { get; set; }

    /// <summary>O que acionou o modo de segurança (ex.: "CPU a 98 °C (limite 95 °C)."). Null fora dele.</summary>
    public string? FailSafeReason { get; set; }
    public EngineText? FailSafeReasonText { get; set; }

    /// <summary>Leituras já voltaram ao normal; aguardando estabilizar para retomar o perfil.</summary>
    public bool FailSafeRecovering { get; set; }

    /// <summary>Temperatura simulada do "Testar curva" em andamento (null = curvas seguindo os sensores).</summary>
    public float? CurveTestTemp { get; set; }

    /// <summary>Calibração das ventoinhas: em andamento ou o resultado da última (null = não rodou desde que o engine iniciou).</summary>
    public CalibrationStatus? Calibration { get; set; }
    public List<FanState> Fans { get; set; } = new();

    // Periféricos
    public bool LcdConnected { get; set; }
    /// <summary>Quadros enviados com sucesso por segundo e duração média da escrita USB, sem confirmação visual.</summary>
    public double? LcdSendFps { get; set; }
    public double? LcdWriteMs { get; set; }

    /// <summary>O que o LCD está exibindo (ex.: "Métricas", "GIF 3/5 • 12 fps").</summary>
    public string? LcdStatus { get; set; }
    public EngineText? LcdStatusText { get; set; }
    /// <summary>Cached RGB-backend evidence; availability and SDK acceptance do not verify physical connection or emitted light.</summary>
    public RgbControlStatus? GpuRgbControl { get; set; }
    public bool GpuRgbAvailable { get; set; }
    public bool GpuRgbRetrying { get; set; }
    public string GpuRgbName { get; set; } = string.Empty;
    public bool? GpuRgbApplied { get; set; }
    public string? GpuRgbDiagnostic { get; set; }
    public EngineText? GpuRgbDiagnosticText { get; set; }
    public bool MotherboardRgbAvailable { get; set; }
    public string MotherboardRgbName { get; set; } = string.Empty;
    public bool RamRgbAvailable { get; set; }
    public string RamRgbName { get; set; } = string.Empty;
    public bool PeripheralsRgbAvailable { get; set; }
    public string PeripheralsRgbName { get; set; } = string.Empty;
    public bool? PeripheralsRgbApplied { get; set; }
    public string? PeripheralsRgbDiagnostic { get; set; }
    public EngineText? PeripheralsRgbDiagnosticText { get; set; }
    public bool RgbDevicesReady { get; set; }
    public string RgbStatus { get; set; } = string.Empty;
    public EngineText? RgbStatusText { get; set; }

    public List<EngineAlert> Alerts { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public int? AverageFanRpm
    {
        get
        {
            var list = Fans.Where(f => !f.IsPump && f.HasTachometer && f.RpmAvailable).ToList();
            return list.Count > 0 ? (int)list.Average(f => f.Rpm) : null;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public int? PumpRpm => Fans.FirstOrDefault(f => f.IsPump && f.RpmAvailable)?.Rpm;
}
