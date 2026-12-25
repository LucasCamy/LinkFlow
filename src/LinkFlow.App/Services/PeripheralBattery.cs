namespace LinkFlow.App.Services;

internal enum BatteryState { OnBattery, Charging, Full, Unknown }
internal record PeripheralBattery(string Name, int? Percent, BatteryState State, bool Estimated = false, int? Millivolts = null, DateTimeOffset? LastSeen = null)
{
    internal string DeviceId { get; init; } = Name;

    internal static PeripheralBattery? Unified(string name, ReadOnlySpan<byte> data)
    {
        if (data.Length < 3 || data[0] > 100) return null;
        var state = data[2] switch
        {
            0 => BatteryState.OnBattery,
            1 or 2 => BatteryState.Charging,
            3 => BatteryState.Full,
            _ => BatteryState.Unknown
        };
        return new(name, data[0], state);
    }

    internal static string? ControllerName(int vendor, int product) => (vendor, product) switch
    {
        (0x054C, 0x0CE6) => "DualSense",
        (0x054C, 0x0DF2) => "DualSense Edge",
        (0x2DC8, 0x6101) => "8BitDo SN30 Pro",
        _ => null
    };

    internal static PeripheralBattery? Controller(int vendor, int product, ReadOnlySpan<byte> report)
    {
        if (ControllerName(vendor, product) is not { } name || report.IsEmpty) return null;
        if (vendor == 0x2DC8)
        {
            // SN30 Pro em D-input. O relatório 6 traz o percentual HID padrão.
            if (report.Length != 32 || report[0] is not (4 or 6)) return null;
            int value = report[0] == 4 ? report[14] : report[1];
            int level = value & 127;
            if (level > 100 || (report[0] == 6 && value > 100)) return null;
            return new(name, level, level == 100 ? BatteryState.Full :
                report[0] == 6 ? BatteryState.Unknown :
                value >= 128 ? BatteryState.Charging : BatteryState.OnBattery);
        }

        // O relatório Bluetooth completo tem um byte extra antes dos dados comuns ao USB.
        int status = (report[0], report.Length) switch
        {
            (0x31, 78) => report[54],
            (0x01, 64) => report[53],
            _ => -1
        };
        if (status < 0) return null;
        int steps = status & 15;
        int mode = status >> 4;
        if (mode == 2) return new(name, 100, BatteryState.Full);
        if (steps > 10 || mode > 1) return null;
        return new(name, Math.Min(100, steps * 10 + 5),
            mode == 1 ? BatteryState.Charging : BatteryState.OnBattery, Estimated: true);
    }
}
