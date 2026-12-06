namespace LinkFlow.Core;

public enum LinkDeviceModel : byte
{
    FanQxSeries = 0x01,
    FanLxSeries = 0x02,
    FanRxMaxRgbSeries = 0x03,
    FanRxMaxSeries = 0x04,
    /// <summary>Tela LCD da bomba (iCUE LINK COOLER PUMP LCD): sem tacômetro.</summary>
    PumpLcd = 0x06,
    LiquidCoolerHSeries = 0x07,
    WaterBlockXc7Series = 0x09,
    WaterBlockXg3Series = 0x0a,
    PsuHxiShiftSeries = 0x0b,
    PumpXd5Series = 0x0c,
    /// <summary>Tela LCD da XD5 Elite: sem tacômetro.</summary>
    Xd5EliteLcd = 0x0e,
    FanRxRgbSeries = 0x0f,
    CapSwapModuleVrmFan = 0x10,
    LiquidCoolerTitanSeries = 0x11,
    FanRxSeries = 0x13,
    PumpXd6Series = 0x19,
    CommanderDuoSeries = 0x1b,
    Unknown = 0xFF
}

public class ConnectedSubDevice
{
    public string? HubId { get; set; }
    public int? PhysicalChannel { get; set; }
    public int Channel { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public LinkDeviceModel Model { get; set; }
    public byte Variant { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsPump { get; set; }
    public int CurrentRpm { get; set; }
    public float? CurrentTemperature { get; set; }
    public byte TargetPowerPercent { get; set; } = 50;
}

public class HardwareTelemetry
{
    public List<GpuChoice> GpuChoices { get; set; } = [];
    public string? ActiveGpuId { get; set; }
    public string? CpuName { get; set; }
    public string? GpuName { get; set; }

    /// <summary>False quando o sensor de temperatura da CPU não está acessível (ex.: sem privilégio de administrador).</summary>
    public bool CpuSensorAvailable { get; set; }

    public float? CpuTemperature { get; set; }
    /// <summary>Why this provider read could not prove a new CPU temperature assignment.</summary>
    public string? CpuTemperatureUnavailableReason { get; set; }
    public float? CpuLoad { get; set; }
    public float? GpuTemperature { get; set; }
    /// <summary>Why this provider read could not prove a new GPU temperature assignment.</summary>
    public string? GpuTemperatureUnavailableReason { get; set; }
    public float? GpuHotspotTemperature { get; set; }
    public float? GpuLoad { get; set; }
    public float? RamUsagePercent { get; set; }
    public float? RamUsedGb { get; set; }
    public float? RamTotalGb { get; set; }
    public int? GpuFanRpm1 { get; set; }
    public int? GpuFanRpm2 { get; set; }
    public float? GpuFanPercent { get; set; }
    /// <summary>Provider exposes a writable GPU fan control; null means no capability evidence. Never inferred from RPM.</summary>
    public bool? GpuFanControlAvailable { get; set; }

    // Detalhes (painel de detalhes do dashboard)
    public float? CpuPower { get; set; }
    public float? CpuClockMhz { get; set; }
    public int? CpuCores { get; set; }
    public float? GpuPower { get; set; }
    public float? GpuClockMhz { get; set; }
    public float? GpuMemClockMhz { get; set; }
    public float? GpuVramUsedGb { get; set; }
    public float? GpuVramTotalGb { get; set; }
    public float[]? CpuCoreLoads { get; set; }
}
