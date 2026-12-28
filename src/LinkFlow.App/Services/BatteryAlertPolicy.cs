namespace LinkFlow.App.Services;

// Zero desativa o aviso apenas para este dispositivo.
public sealed record BatteryAlertPreference(string Name, int Threshold = BatteryAlertPolicy.DefaultLimit, bool Customized = false)
{
    // Até a 3.6, o padrão de 20% também era salvo para dispositivos nunca editados.
    public int Threshold { get; init; } = !Customized && Threshold == 20 ? BatteryAlertPolicy.DefaultLimit : Threshold;
    internal int Limit => Threshold is >= 0 and <= 100 ? Threshold : BatteryAlertPolicy.DefaultLimit;
}

internal sealed class BatteryAlertPolicy
{
    internal const int DefaultLimit = 10;
    private readonly Dictionary<string, int> _notified = new();

    internal static bool IsLow(PeripheralBattery device, int limit) =>
        limit is > 0 and <= 100 && device is { LastSeen: null, State: BatteryState.OnBattery, Percent: >= 0 and <= 100 }
        && device.Percent <= limit;

    internal bool ShouldNotify(PeripheralBattery device, int limit, bool enabled)
    {
        string id = device.DeviceId;
        if (_notified.TryGetValue(id, out int previous) && previous != limit)
            _notified.Remove(id);

        if (device.LastSeen != null || device.State is BatteryState.Unknown or BatteryState.ReceiverOnly or BatteryState.DockEstimate) return false;
        // Uma estimativa pode oscilar perto do limite. Não rearmar só por perder
        // contato, conectar o cabo ou subir um ponto percentual.
        if (device.State == BatteryState.Full ||
            device.Percent is >= 0 and <= 100 && device.Percent > limit && device.Percent >= Math.Min(100, limit + 5))
            _notified.Remove(id);

        return enabled && IsLow(device, limit) && _notified.TryAdd(id, limit);
    }

    internal void Reset(string id) => _notified.Remove(id);
}
