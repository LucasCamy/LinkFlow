using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Net.NetworkInformation;
using LinkFlow.App.Resources;

namespace LinkFlow.App.Services;

internal sealed record HandleReading(int Id, string Name, int Count)
{
    public string Label => $"{Name}  ·  {Id}";
    public override string ToString() => Label;
}

internal sealed record HealthSample(DateTimeOffset Time, double? Cpu, double? Ram, int? Tcp, int? Udp,
    HandleReading? Process);

internal sealed record HealthNotice(string Key, string Text);

/// <summary>One visible monitoring session. Only uninterrupted samples of the same process are comparable.</summary>
internal sealed class WindowsHealthHistory
{
    private readonly List<HealthSample> _samples = [];
    private readonly HashSet<string> _active = [];
    public IReadOnlyList<HealthSample> Samples => _samples;
    public int? Delta => _samples.Count > 0 ? _samples[^1].Process?.Count - _samples[0].Process?.Count : null;

    public IReadOnlyList<HealthNotice> Append(HealthSample sample)
    {
        if (_samples.Count > 0)
        {
            var last = _samples[^1];
            var gap = (sample.Time - last.Time).TotalSeconds;
            if (gap is <= 0 or > 20 || sample.Process?.Id != last.Process?.Id || sample.Process?.Name != last.Process?.Name)
            {
                _samples.Clear();
                _active.Clear();
            }
        }
        _samples.Add(sample);
        _samples.RemoveAll(x => sample.Time - x.Time > TimeSpan.FromMinutes(10));
        var notices = new List<HealthNotice>();
        void Check(string key, bool high, bool recovered, string message)
        {
            if (recovered) _active.Remove(key);
            if (high && _active.Add(key)) notices.Add(new(key, message));
        }

        // Require a full minute, not a single spike (including a busy game).
        var minute = Window(60);
        Check("cpu", minute.Count >= 7 && minute.All(x => x.Cpu >= 95), sample.Cpu < 85, Strings.Health_CpuHigh);
        Check("ram", minute.Count >= 7 && minute.All(x => x.Ram >= 90), sample.Ram < 80, Strings.Health_RamHigh);

        var window = Window(120);
        if (sample.Process is { } process && window.Count >= 13)
        {
            int gain = process.Count - window[0].Process!.Count;
            // A one-off allocation that stabilizes is not sustained growth.
            int rises = window.Zip(window.Skip(1), (a, b) => b.Process!.Count > a.Process!.Count).Count(x => x);
            Check("handles", gain >= 100 && rises * 3 >= 2 * (window.Count - 1), gain < 30,
                string.Format(Strings.Health_Growing, process.Name, gain));
        }
        return notices;
    }

    public string ToCsv()
    {
        var csv = new System.Text.StringBuilder("time_iso8601,cpu_pct,ram_pct,tcp_established,udp_local_ports,pid,handles\r\n");
        foreach (var s in _samples)
            csv.Append(FormattableString.Invariant($"{s.Time:O},{s.Cpu:F2},{s.Ram:F2},{s.Tcp},{s.Udp},{s.Process?.Id},{s.Process?.Count}\r\n"));
        return csv.ToString();
    }

    private List<HealthSample> Window(int seconds)
    {
        var start = _samples[^1].Time.AddSeconds(-seconds);
        int index = _samples.FindLastIndex(x => x.Time <= start);
        return index < 0 ? [] : _samples.GetRange(index, _samples.Count - index);
    }
}

internal sealed record HealthEvents(int Tcp, int Udp, int Bluetooth, int Services, int Power,
    long LastNetworkId, long LastBluetoothId, bool Truncated = false)
{
    public static HealthEvents Read()
    {
        const string filter = "*[System[TimeCreated[timediff(@SystemTime) <= 604800000] and (" +
            "(Provider[@Name='Tcpip'] and (EventID=4231 or EventID=4266)) or " +
            "(Provider[@Name='HidBth'] and EventID=2) or " +
            "(Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)) or " +
            "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41))]]";
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, filter) { ReverseDirection = true });
        int tcp = 0, udp = 0, bt = 0, services = 0, power = 0;
        long netId = 0, btId = 0;
        for (int i = 0; ; i++)
        {
            using var item = reader.ReadEvent();
            if (item == null || i == 500) return new(tcp, udp, bt, services, power, netId, btId, item != null);
            switch (item.Id)
            {
                case 4231: tcp++; netId = Math.Max(netId, item.RecordId ?? 0); break;
                case 4266: udp++; netId = Math.Max(netId, item.RecordId ?? 0); break;
                case 2: bt++; btId = Math.Max(btId, item.RecordId ?? 0); break;
                case 41: power++; break;
                default: services++; break;
            }
        }

    }

    public IEnumerable<string> Tips()
    {
        if (Tcp + Udp > 0) yield return Strings.Health_NetworkTip;
        if (Bluetooth > 0) yield return Strings.Health_BluetoothTip;
        if (Services > 0) yield return Strings.Health_ServiceTip;
        if (Power > 0) yield return Strings.Health_PowerTip;
    }

    public IEnumerable<HealthNotice> Since(HealthEvents? prior)
    {
        if (prior is null) yield break;
        if (LastNetworkId > prior.LastNetworkId) yield return new("network", Strings.Health_NetEvent);
        if (LastBluetoothId > prior.LastBluetoothId) yield return new("bluetooth", Strings.Health_BtEvent);
    }
}

internal static class WindowsHealthReader
{
    public static (int? Tcp, int? Udp, HandleReading[] Processes) Read()
    {
        int? tcp = null, udp = null;
        try
        {
            var network = IPGlobalProperties.GetIPGlobalProperties();
            tcp = network.GetActiveTcpConnections().Count(x => x.State == TcpState.Established);
            udp = network.GetActiveUdpListeners().Select(x => x.Port).Distinct().Count();
        }
        catch (NetworkInformationException) { }
        var rows = new List<HandleReading>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id > 4 && p.HandleCount > 0) rows.Add(new(p.Id, p.ProcessName, p.HandleCount));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return (tcp, udp, rows.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id).ToArray());
    }
}
