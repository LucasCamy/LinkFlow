namespace LinkFlow.App.Services;

/// <summary>Estima a autonomia com intervalos completos entre quedas de nível na mesma sessão.</summary>
internal sealed class BatteryRuntimeEstimator
{
    private sealed class Session(int level, long tick)
    {
        public int Level = level;
        public long LastSeen = tick;
        public int StartLevel;
        public long StartTick;
        public long? EmptyAt;
    }

    private readonly Dictionary<string, Session> _sessions = new();

    internal void Update(List<PeripheralBattery> devices, long tick)
    {
        var active = new HashSet<string>();
        for (int i = 0; i < devices.Count; i++)
        {
            var b = devices[i];
            if (b is not { Runtime: null, State: BatteryState.OnBattery, LastSeen: null, Percent: > 0 and <= 100 })
                continue;

            active.Add(b.DeviceId);
            int level = b.Percent.Value;
            if (!_sessions.TryGetValue(b.DeviceId, out var s) || tick < s.LastSeen ||
                tick - s.LastSeen > 120_000 || level > s.Level)
            {
                _sessions[b.DeviceId] = new(level, tick);
                continue;
            }

            s.LastSeen = tick;
            if (level < s.Level)
            {
                s.Level = level;
                // A primeira faixa pode estar quase no fim quando o app abre.
                if (s.StartLevel == 0)
                {
                    s.StartLevel = level;
                    s.StartTick = tick;
                }
                int drop = s.StartLevel - level;
                long elapsed = tick - s.StartTick;
                if (drop >= 2 && elapsed >= 600_000)
                    s.EmptyAt = tick + elapsed * level / drop;
            }

            if (s.EmptyAt is long end && end > tick)
                devices[i] = b with { Runtime = TimeSpan.FromMilliseconds(end - tick) };
        }

        foreach (var id in _sessions.Keys.Where(id => !active.Contains(id)).ToArray())
            _sessions.Remove(id);
    }
}
