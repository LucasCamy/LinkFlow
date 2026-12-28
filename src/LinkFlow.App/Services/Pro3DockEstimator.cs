using System.IO;
using LinkFlow.Core;

namespace LinkFlow.App.Services;

/// <summary>Uma curva por porta de receptor. Só usa leituras reais nas duas pontas de cada ciclo.</summary>
internal sealed class Pro3DockEstimator
{
    private const int MaxCycles = 12;
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(90);
    private readonly JsonFileStore<Dictionary<string, Profile>> _store;
    private readonly Dictionary<string, Profile> _profiles;
    private readonly Dictionary<string, Session> _sessions = new();

    internal Pro3DockEstimator(string? path = null)
    {
        _store = new(path ?? Path.Combine(AppPaths.UserDir, "pro3-charging.json"));
        _profiles = _store.Load();
        foreach (var (id, profile) in _profiles.ToArray())
        {
            if (profile == null) { _profiles.Remove(id); continue; }
            profile.Cycles = (profile.Cycles ?? []).Where(ValidCycle).TakeLast(MaxCycles).ToList();
            if (profile.Dock is { } entry && (entry.Level is < 0 or > 100 || entry.At == default))
                profile.Dock = null;
        }
    }

    internal sealed record Entry(int Level, DateTimeOffset At);
    internal sealed record Cycle(int From, int To, double Minutes);

    internal sealed class Profile
    {
        public Entry? Dock { get; set; }
        public List<Cycle> Cycles { get; set; } = [];
    }

    // Uma sessão interrompida pode continuar a exibir a estimativa salva, mas
    // não deve ensinar uma taxa calculada sobre um período sem observações.
    private sealed class Session
    {
        public DateTimeOffset LastSeen;
        public Entry? LastLive;
        public bool ObservedDock;
        public Entry? Pending;
        public DateTimeOffset RemovedAt;
        public DateTimeOffset LastSample;
        public readonly List<int> Samples = [];
    }

    internal PeripheralBattery Update(PeripheralBattery reading, DateTimeOffset now)
    {
        if (!reading.Estimated || reading.Percent is not (>= 0 and <= 100) || reading.LastSeen != null ||
            reading.State is not (BatteryState.ReceiverOnly or BatteryState.OnBattery or BatteryState.Charging))
            return reading;

        int level = reading.Percent.Value;
        string id = reading.DeviceId;
        if (!_profiles.TryGetValue(id, out var profile)) _profiles[id] = profile = new();
        if (!_sessions.TryGetValue(id, out var session) || now < session.LastSeen || now - session.LastSeen > MaxGap)
            _sessions[id] = session = new();
        session.LastSeen = now;

        if (reading.State == BatteryState.ReceiverOnly)
        {
            // Pro3Status só entrega um percentual em repouso com a assinatura da base.
            if (profile.Dock is not { } dock || dock.Level != level || dock.At > now)
            {
                session.ObservedDock = profile.Dock == null && session.LastLive is { } live &&
                    now - live.At <= MaxGap && Math.Abs(live.Level - level) <= 5;
                profile.Dock = dock = new(level, now);
                _store.Save(_profiles);
            }
            session.Pending = null;
            session.LastLive = null;
            return reading with
            {
                State = BatteryState.DockEstimate,
                Percent = Project(level, (now - dock.At).TotalMinutes, profile.Cycles),
                DockCycles = profile.Cycles.Count
            };
        }

        if (profile.Dock is { } previous)
        {
            session.Pending = session.ObservedDock ? previous : null;
            session.ObservedDock = false;
            session.RemovedAt = now;
            session.Samples.Clear();
            session.LastSample = default;
            profile.Dock = null;
            _store.Save(_profiles);
        }

        if (reading.State == BatteryState.Charging)
        {
            session.Pending = null;
            return reading;
        }

        // Ao retirar da base, a primeira leitura já vale para o painel. Para
        // aprender, aguardar a tensão estabilizar e usar a mediana de três níveis.
        session.LastLive = new(level, now);
        if (session.Pending is not { } start) return reading;
        var elapsed = (now - session.RemovedAt).TotalSeconds;
        if (elapsed > 150 || level == 100) session.Pending = null;
        else if (elapsed >= 45 && (now - session.LastSample).TotalSeconds >= 10)
        {
            session.LastSample = now;
            session.Samples.Add(level);
            if (session.Samples.Count == 3)
            {
                session.Pending = null;
                session.Samples.Sort();
                var cycle = new Cycle(start.Level, session.Samples[1], (session.RemovedAt - start.At).TotalMinutes);
                if (ValidCycle(cycle))
                {
                    profile.Cycles.Add(cycle);
                    if (profile.Cycles.Count > MaxCycles) profile.Cycles.RemoveAt(0);
                    _store.Save(_profiles);
                }
            }
        }
        return reading;
    }

    // Não se sabe quando uma bateria já cheia terminou de carregar. Excluir
    // também encaixes breves, oscilações de 1–2 pontos e taxas implausíveis.
    private static bool ValidCycle(Cycle? cycle) =>
        cycle is { From: >= 0 and < 100, To: > 0 and < 100, Minutes: >= 3 and <= 480 } &&
        cycle.To - cycle.From >= 3 && cycle.Minutes / NominalMinutes(cycle.From, cycle.To) is >= 0.3 and <= 3;

    // Referência inicial de 4 h do manual do Pro 3. A divisão em duas faixas
    // é uma aproximação para desacelerar perto do fim da carga.
    private static double NominalMinutes(int from, int to) =>
        (to - from) * 2 + (Math.Max(0, to - 80) - Math.Max(0, from - 80)) * 2;

    private static double MinutesPerPoint(List<Cycle> cycles, int from, int to)
    {
        // Suavizar a taxa com o equivalente a dez pontos da referência inicial.
        // Um ciclo longo tem mais peso, limitado a 20 pontos por faixa.
        double weight = 10, total = 10;
        foreach (var cycle in cycles)
        {
            int overlap = Math.Min(to, cycle.To) - Math.Max(from, cycle.From);
            if (overlap <= 0) continue;
            int points = Math.Min(20, overlap);
            total += points * cycle.Minutes / NominalMinutes(cycle.From, cycle.To);
            weight += points;
        }
        return NominalMinutes(from, to) / (to - from) * total / weight;
    }

    private static int Project(int level, double minutes, List<Cycle> cycles)
    {
        if (level >= 99) return level;
        if (level < 80)
        {
            double rate = MinutesPerPoint(cycles, 0, 80);
            double minutesTo80 = (80 - level) * rate;
            if (minutes < minutesTo80) return level + (int)(minutes / rate);
            minutes -= minutesTo80;
            level = 80;
        }
        // Não declarar carga completa sem a confirmação do controle.
        return Math.Min(99, level + (int)(minutes / MinutesPerPoint(cycles, 80, 100)));
    }
}
