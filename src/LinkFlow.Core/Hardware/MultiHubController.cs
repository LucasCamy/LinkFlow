using System.Diagnostics;

namespace LinkFlow.Core;

internal sealed class MultiHubController(HardwareAdapterRegistry registry) : IFanHub, IMultiHubSource, IHubRgbStream, IHubTelemetryDiagnostics
{
    private sealed record Frame(bool Connected, string Firmware, ConnectedSubDevice[] Devices,
        IReadOnlyDictionary<int, int>? Rpm, IReadOnlyDictionary<int, float>? Temperatures,
        HubAcquisition Acquisition, IReadOnlyDictionary<int, byte>? AcceptedSpeeds, long RgbAccepted, string? Error, bool Protection,
        long RgbRejected = -1, long ProgramAccepted = -1, long ProgramRejected = -1);
    private sealed record Demand(Dictionary<int, byte> Speeds, byte[]? Colors, (byte R, byte G, byte B, byte Brightness) Rgb, long RgbVersion, long Program = -1);
    private static readonly Frame Empty = new(false, "", [], null, null, new(0, null, 0, null), null, -1, null, true);
    private sealed class Worker(string id, int slot, HardwareAdapterRegistry.Resolution resolution, Func<long> heartbeat)
    {
        public string Id { get; } = id;
        public int Slot { get; } = slot;
        public readonly AutoResetEvent Wake = new(false);
        private readonly CancellationTokenSource _stop = new();
        private Frame _frame = Empty;
        private Demand _demand = new([], null, (0, 0, 0, 0), 0);
        public Frame Snapshot => Volatile.Read(ref _frame);
        public Demand Requested => Volatile.Read(ref _demand);
        public volatile bool Present = true, Enabled = true, Restore = true;
        private int _reset;
        public Task? Task { get; private set; }
        public volatile bool Attempted;
        public void Start() => Task = System.Threading.Tasks.Task.Factory.StartNew(Run, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        public void Request(Demand demand) { Volatile.Write(ref _demand, demand); Wake.Set(); }
        public void Reset(bool restore) { Restore = restore; Interlocked.Increment(ref _reset); Volatile.Write(ref _frame, Snapshot with { Connected = false, Rpm = null, Temperatures = null }); Wake.Set(); }
        public void Stop() { _stop.Cancel(); Wake.Set(); }
        public void Release() { Wake.Dispose(); _stop.Dispose(); }
        private void Run()
        {
            IFanHub? device = null;
            long nextRead = 0, nextConnect = 0, nextDevices = 0, nextSpeed = 0, nextSpeedAttempt = 0, nextRgbAttempt = 0;
            int failures = 0;
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    long now = Stopwatch.GetTimestamp();
                    try
                    {
                        if (Interlocked.Exchange(ref _reset, 0) != 0 || (!Present || !Enabled) && Snapshot.Connected)
                        {
                            device?.Disconnect(Restore);
                            Volatile.Write(ref _frame, Snapshot with { Connected = false, Rpm = null, Temperatures = null, AcceptedSpeeds = null });
                            nextConnect = 0;
                        }
                        if (!Present || !Enabled) { Wake.WaitOne(200); continue; }
                        device ??= resolution.Registration.Create(resolution.Target) as IFanHub ?? throw new InvalidOperationException("Invalid hub factory.");
                        if (!device.IsConnected && now >= nextConnect)
                        {
                            nextConnect = now + Stopwatch.Frequency;
                            if (device.Connect())
                            {
                                Volatile.Write(ref _frame, Snapshot with { Connected = true, Firmware = device.FirmwareVersion,
                                    Devices = CopyDevices(device.SubDevices), Error = null, AcceptedSpeeds = null, RgbAccepted = -1, RgbRejected = -1,
                                    ProgramAccepted = -1, ProgramRejected = -1 });
                                failures = 0; nextRead = 0; nextDevices = 0; nextSpeedAttempt = 0; nextRgbAttempt = 0;
                            }
                            Attempted = true;
                        }
                        if (device.IsConnected)
                        {
                            if (now >= nextRead)
                            {
                                nextRead = now + Stopwatch.Frequency;
                                var rpm = device.ReadSpeeds(); var temperatures = device.ReadTemperatures();
                                long at = Stopwatch.GetTimestamp(); var utc = DateTimeOffset.UtcNow;
                                var previous = Snapshot;
                                Volatile.Write(ref _frame, previous with { Connected = true, Rpm = rpm == null ? null : new Dictionary<int, int>(rpm),
                                    Temperatures = temperatures == null ? null : new Dictionary<int, float>(temperatures),
                                    Acquisition = new(rpm == null ? previous.Acquisition.RpmTick : at, rpm == null ? previous.Acquisition.RpmUtc : utc,
                                        temperatures == null ? previous.Acquisition.TemperatureTick : at, temperatures == null ? previous.Acquisition.TemperatureUtc : utc) });
                                bool missingPump = Snapshot.Devices.Any(d => d.IsPump && (rpm == null || !rpm.ContainsKey(d.Channel)));
                                failures = rpm == null || temperatures == null || missingPump ? failures + 1 : 0;
                                if (failures >= 3) { device.Disconnect(false); Volatile.Write(ref _frame, Snapshot with { Connected = false, Rpm = null, Temperatures = null, Error = "telemetry-failed" }); continue; }
                            }
                            if (now >= nextDevices)
                            {
                                nextDevices = now + 3 * Stopwatch.Frequency;
                                device.RefreshSubDevices();
                                Volatile.Write(ref _frame, Snapshot with { Devices = CopyDevices(device.SubDevices) });
                            }
                            var demand = Requested;
                            bool protect = demand.Speeds.Count == 0 || Stopwatch.GetElapsedTime(heartbeat()) > TimeSpan.FromSeconds(5);
                            var speeds = Snapshot.Devices.Where(d => LinkDeviceCatalog.HasTachometer(d.Model.ToString()))
                                .ToDictionary(d => d.Channel, d => (byte)(protect ? 100 : Math.Max(d.IsPump ? FanLimits.PumpMinPercent : FanLimits.MinPercent, demand.Speeds.GetValueOrDefault(d.Channel, (byte)100))));
                            var accepted = Snapshot.AcceptedSpeeds;
                            if ((accepted == null || !Same(accepted, speeds) || Snapshot.Protection != protect || now >= nextSpeed) &&
                                (now >= nextSpeedAttempt || protect && !Snapshot.Protection))
                            {
                                nextSpeed = now + 30 * Stopwatch.Frequency;
                                bool ok = device.SetSpeedsPercent(speeds);
                                nextSpeedAttempt = ok ? 0 : Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                                Volatile.Write(ref _frame, Snapshot with { AcceptedSpeeds = ok ? speeds : null, Protection = protect, Error = ok ? null : "speed-rejected" });
                            }
                            if (demand.RgbVersion > 0 && Snapshot.RgbAccepted != demand.RgbVersion && now >= nextRgbAttempt)
                            {
                                var c = demand.Rgb;
                                bool ok = demand.Colors == null ? device.SetGlobalRgb(c.R, c.G, c.B, c.Brightness) : device.SetRgbLeds(demand.Colors, c.Brightness);
                                nextRgbAttempt = ok ? 0 : Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                                Volatile.Write(ref _frame, Snapshot with { RgbAccepted = ok ? demand.RgbVersion : Snapshot.RgbAccepted,
                                    RgbRejected = ok ? -1 : demand.RgbVersion, ProgramAccepted = ok ? demand.Program : -1,
                                    ProgramRejected = ok ? -1 : demand.Program });
                            }
                        }
                        else if (Snapshot.Connected)
                            Volatile.Write(ref _frame, Snapshot with { Connected = false, Rpm = null, Temperatures = null, AcceptedSpeeds = null });
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Attempted = true;
                        Volatile.Write(ref _frame, Snapshot with { Connected = false, Rpm = null, Temperatures = null, AcceptedSpeeds = null, Error = ex.GetType().Name });
                        try { device?.Disconnect(false); } catch { }
                        nextConnect = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                    }
                    Wake.WaitOne(100);
                }
            }
            finally
            {
                try { device?.Disconnect(Restore); device?.Dispose(); }
                finally { Volatile.Write(ref _frame, Snapshot with { Connected = false, Rpm = null, Temperatures = null }); }
            }
        }
        private static ConnectedSubDevice[] CopyDevices(IReadOnlyList<ConnectedSubDevice> devices) => devices.Select(d => new ConnectedSubDevice
            { Channel = d.Channel, DeviceId = d.DeviceId, Model = d.Model, Variant = d.Variant, Name = d.Name, IsPump = d.IsPump }).ToArray();
    }

    private readonly object _gate = new();
    private Worker[] _workers = [];
    private long _heartbeat = Stopwatch.GetTimestamp(), _nextDiscovery, _rgbVersion, _rgbProgram = -1;
    private string _signature = "";
    private bool _disposed, _released;
    public bool DiscoveryComplete { get; private set; }
    public bool RgbPending => Volatile.Read(ref _workers).Any(w => w.Snapshot.Connected && w.Requested.RgbVersion > 0 &&
        (w.Requested.Program >= 0
            ? w.Snapshot.ProgramAccepted != w.Requested.Program && w.Snapshot.ProgramRejected != w.Requested.Program
            : w.Snapshot.RgbAccepted != w.Requested.RgbVersion && w.Snapshot.RgbRejected != w.Requested.RgbVersion));
    public void SelectRgbProgram(long version) => Interlocked.Exchange(ref _rgbProgram, version);
    public bool IsConnected => Volatile.Read(ref _workers).Any(w => w.Snapshot.Connected);
    public string FirmwareVersion => string.Join(" · ", Volatile.Read(ref _workers).Where(w => w.Snapshot.Connected).Select(w => w.Snapshot.Firmware));
    public IReadOnlyList<HubRuntimeState> Hubs => Volatile.Read(ref _workers).Select(w =>
    {
        var f = w.Snapshot;
        return new HubRuntimeState { Id = w.Id, Name = "LINK " + w.Id[..6], Connected = f.Connected, Firmware = f.Firmware,
            DeviceCount = f.Devices.Length, LastRpmUtc = f.Acquisition.RpmUtc, LastTemperatureUtc = f.Acquisition.TemperatureUtc,
            Error = f.Connected && f.Acquisition.RpmTick > 0 && Stopwatch.GetElapsedTime(f.Acquisition.RpmTick) > TimeSpan.FromSeconds(5) ? "worker-stalled" : f.Error,
            SpeedAccepted = f.AcceptedSpeeds == null ? null : Same(f.AcceptedSpeeds, w.Requested.Speeds) && !f.Protection, ProtectionActive = f.Protection };
    }).ToArray();
    public IReadOnlyList<ConnectedSubDevice> SubDevices => Volatile.Read(ref _workers).SelectMany(w => w.Snapshot.Devices.Select(d =>
        new ConnectedSubDevice { HubId = w.Id, PhysicalChannel = d.Channel, Channel = w.Slot * 256 + d.Channel, DeviceId = d.DeviceId,
            Model = d.Model, Variant = d.Variant, IsPump = d.IsPump, Name = d.Name + " · LINK " + w.Id[..6] })).ToArray();
    public HubAcquisition? AcquisitionFor(int channel) => Volatile.Read(ref _workers).FirstOrDefault(w => w.Slot == channel / 256)?.Snapshot.Acquisition;
    public byte? AcceptedPercentFor(int channel)
    {
        var frame = Volatile.Read(ref _workers).FirstOrDefault(w => w.Slot == channel / 256)?.Snapshot;
        return frame is { Connected: true, AcceptedSpeeds: not null } && frame.AcceptedSpeeds.TryGetValue(channel % 256, out byte speed) ? speed : null;
    }
    public bool Connect()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Discover();
        foreach (var w in Volatile.Read(ref _workers)) { w.Enabled = true; w.Wake.Set(); }
        var until = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (!IsConnected && Volatile.Read(ref _workers).Any(w => !w.Attempted) && Stopwatch.GetTimestamp() < until) Thread.Sleep(5);
        return IsConnected;
    }
    private void Discover()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var found = registry.ResolveHubs();
            if (found == null) { DiscoveryComplete = false; return; }
            var previous = _workers.ToList();
            foreach (var worker in previous) worker.Present = found.Any(r => HardwareAdapterRegistry.PublicTargetId(r.Target!.NativeId) == worker.Id);
            foreach (var entry in found)
            {
                string id = HardwareAdapterRegistry.PublicTargetId(entry.Target!.NativeId);
                if (previous.Any(w => w.Id == id)) continue;
                if (previous.Count >= 8) break;
                var worker = new Worker(id, previous.Count, entry, () => Interlocked.Read(ref _heartbeat));
                previous.Add(worker); worker.Start();
            }
            Volatile.Write(ref _workers, previous.ToArray());
            DiscoveryComplete = found.Count == previous.Count(w => w.Present) && previous.All(w => !w.Present || w.Attempted && w.Snapshot.Connected);
        }
    }
    public void Disconnect(bool restoreHardwareMode = true)
    {
        if (_disposed) return;
        foreach (var w in Volatile.Read(ref _workers)) { w.Enabled = false; w.Reset(restoreHardwareMode); }
    }
    public IReadOnlyDictionary<int, int>? ReadSpeeds()
    {
        Interlocked.Exchange(ref _heartbeat, Stopwatch.GetTimestamp());
        if (Stopwatch.GetTimestamp() >= _nextDiscovery) { _nextDiscovery = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency; Discover(); }
        var data = new Dictionary<int, int>();
        foreach (var w in Volatile.Read(ref _workers))
        {
            var frame = w.Snapshot;
            if (!frame.Connected || frame.Rpm == null || Stopwatch.GetElapsedTime(frame.Acquisition.RpmTick) > TimeSpan.FromSeconds(3)) continue;
            foreach (var (channel, rpm) in frame.Rpm) data[w.Slot * 256 + channel] = rpm;
        }
        return data.Count == 0 ? null : data;
    }
    public IReadOnlyDictionary<int, float>? ReadTemperatures()
    {
        var data = new Dictionary<int, float>();
        foreach (var w in Volatile.Read(ref _workers))
        {
            var frame = w.Snapshot;
            if (!frame.Connected || frame.Temperatures == null || Stopwatch.GetElapsedTime(frame.Acquisition.TemperatureTick) > TimeSpan.FromSeconds(3)) continue;
            foreach (var (channel, value) in frame.Temperatures) data[w.Slot * 256 + channel] = value;
        }
        return data.Count == 0 ? null : data;
    }
    public bool SetSpeedsPercent(IReadOnlyDictionary<int, byte> channelSpeeds)
    {
        var workers = Volatile.Read(ref _workers);
        bool all = channelSpeeds.Count > 0 && channelSpeeds.Keys.All(channel => channel >= 0 && workers.Any(w => w.Slot == channel / 256 && w.Snapshot.Devices.Any(d => d.Channel == channel % 256)));
        foreach (var w in workers)
        {
            var desired = channelSpeeds.Where(p => p.Key / 256 == w.Slot).ToDictionary(p => p.Key % 256, p => p.Value);
            if (desired.Count == 0) continue;
            var current = w.Requested;
            var merged = new Dictionary<int, byte>(current.Speeds.Where(p => w.Snapshot.Devices.Any(d => d.Channel == p.Key)));
            foreach (var (channel, percent) in desired) merged[channel] = percent;
            if (!Same(current.Speeds, merged)) w.Request(current with { Speeds = merged });
            if (!w.Snapshot.Connected || w.Snapshot.AcceptedSpeeds is not { } accepted ||
                desired.Any(p => !accepted.TryGetValue(p.Key, out byte speed) || speed != p.Value) || w.Snapshot.Protection) all = false;
        }
        return all;
    }
    public bool SetGlobalRgb(byte r, byte g, byte b, byte brightnessPercent) => QueueRgb(null, (r, g, b, brightnessPercent));
    public bool SetRgbLeds(ReadOnlySpan<byte> colors, byte brightnessPercent) => QueueRgb(colors.ToArray(), (0, 0, 0, brightnessPercent));
    private bool QueueRgb(byte[]? colors, (byte R, byte G, byte B, byte Brightness) rgb)
    {
        if (colors != null && colors.Length != SubDevices.Count * CorsairLinkHub.LedsPerDevice * 3) return false;
        bool all = true; int offset = 0;
        foreach (var w in Volatile.Read(ref _workers))
        {
            int length = w.Snapshot.Devices.Length * CorsairLinkHub.LedsPerDevice * 3;
            var part = colors == null ? null : colors.Skip(offset).Take(length).ToArray(); offset += length;
            var d = w.Requested;
            long program = Interlocked.Read(ref _rgbProgram);
            bool same = d.RgbVersion > 0 && d.Program == program && d.Rgb == rgb && ((d.Colors == null && part == null) || d.Colors != null && part != null && d.Colors.AsSpan().SequenceEqual(part));
            if (!same) { d = d with { Colors = part, Rgb = rgb, RgbVersion = Interlocked.Increment(ref _rgbVersion), Program = program }; w.Request(d); }
            var frame = w.Snapshot;
            if (!frame.Connected || (program >= 0 ? frame.ProgramAccepted != program : frame.RgbAccepted != d.RgbVersion)) all = false;
        }
        return all && Volatile.Read(ref _workers).Length > 0;
    }
    public bool RefreshSubDevices()
    {
        Discover();
        string signature = string.Join("|", Volatile.Read(ref _workers).Select(w => w.Id + ":" + w.Snapshot.Connected + ":" + string.Join(",", w.Snapshot.Devices.Select(d => d.Channel + ":" + d.DeviceId))));
        if (signature == _signature) return false;
        _signature = signature; return true;
    }
    public HubTelemetryDiagnostics GetTelemetryDiagnostics() => new() { Supported = false, Provider = "multi-hub", Reason = "per-controller-runtime-published-in-snapshot" };
    public void Dispose()
    {
        lock (_gate)
        {
            if (_released) return;
            if (!_disposed) { _disposed = true; foreach (var w in _workers) w.Stop(); }
            // A timed-out cleanup retains ownership. A later call must wait again, not report success.
            if (!Task.WaitAll(_workers.Select(w => w.Task!).ToArray(), TimeSpan.FromSeconds(5)))
                throw new InvalidOperationException("Hub owners have not stopped.");
            foreach (var w in _workers) w.Release();
            _released = true;
        }
    }
    private static bool Same(IReadOnlyDictionary<int, byte> a, IReadOnlyDictionary<int, byte> b) => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out byte value) && value == p.Value);
}
