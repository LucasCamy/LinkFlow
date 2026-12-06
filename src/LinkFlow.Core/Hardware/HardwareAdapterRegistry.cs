using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LinkFlow.Core;

/// <summary>Registration, read-only discovery cache and bounded published decisions. No hardware I/O in construction or getters.</summary>
public sealed class HardwareAdapterRegistry : IHardwareAdapterSelectionProvider, IHardwareGpuPreferences
{
    private sealed class DiscoveryCache
    {
        public readonly object Gate = new();
        public HardwareDiscoverySnapshot? Snapshot;
        public long CapturedAt;
        public long Generation = -1;
    }
    private readonly HardwareAdapterRegistration[] _registrations;
    private readonly IHardwareDiscovery _discovery;
    private readonly Dictionary<HardwareDiscoveryDomain, DiscoveryCache> _caches;
    private readonly object _publicationGate = new();
    private readonly Dictionary<HardwareAdapterRole, string> _preferredTargets = new();
    private HardwareAdapterSelection[] _published;
    private readonly TimeSpan _cacheLifetime;
    private readonly Func<long> _clock;
    private readonly bool _interactive;
    private readonly bool _peripheralBridge;
    private long _generation;
    private string? _rgbPreference;
    private GpuChoice[] _rgbChoices = [];
    public int? SelectedRgbBus { get; private set; }
    public IReadOnlyList<GpuChoice> RgbGpuChoices => Array.AsReadOnly(Volatile.Read(ref _rgbChoices));
    public void SetRgbGpuPreference(string? id) { if (id == _rgbPreference) return; _rgbPreference = id; }

    public HardwareAdapterRegistry(IEnumerable<HardwareAdapterRegistration> registrations, IHardwareDiscovery discovery,
        bool interactiveSession = true, bool usePeripheralBridge = false, TimeSpan? cacheLifetime = null)
        : this(registrations, discovery, interactiveSession, usePeripheralBridge, cacheLifetime, Stopwatch.GetTimestamp) { }

    internal HardwareAdapterRegistry(IEnumerable<HardwareAdapterRegistration> registrations, IHardwareDiscovery discovery,
        bool interactiveSession, bool usePeripheralBridge, TimeSpan? cacheLifetime, Func<long> clock)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _registrations = registrations.Take(33).OrderByDescending(r => r.Priority).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
        if (_registrations.Length > 32 || _registrations.Any(r => string.IsNullOrWhiteSpace(r.Id) || r.Id.Length > 80 || string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 120 ||
            r.Match == null || r.Create == null || !Enum.IsDefined(r.Role) || !Enum.IsDefined(r.Domain)) ||
            _registrations.Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _registrations.Length)
            throw new ArgumentException("Invalid or duplicate adapter registration.", nameof(registrations));
        _interactive = interactiveSession;
        _peripheralBridge = usePeripheralBridge;
        _clock = clock;
        _cacheLifetime = cacheLifetime ?? TimeSpan.FromSeconds(15);
        if (_cacheLifetime < TimeSpan.Zero || _cacheLifetime > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(cacheLifetime));
        _caches = Enum.GetValues<HardwareDiscoveryDomain>().ToDictionary(d => d, _ => new DiscoveryCache());
        _published = Enum.GetValues<HardwareAdapterRole>().Select(role => new HardwareAdapterSelection { Role = role }).ToArray();
    }

    public IReadOnlyList<HardwareAdapterSelection> AdapterSelections => Array.AsReadOnly(Volatile.Read(ref _published));
    public IReadOnlyList<HardwareAdapterRegistration> Registrations => Array.AsReadOnly(_registrations);
    internal HardwareAdapterSelection Selection(HardwareAdapterRole role) => Volatile.Read(ref _published).First(s => s.Role == role);
    internal void ConstructionFailed(HardwareAdapterRole role) => Publish(Selection(role) with
        { State = HardwareAdapterSelectionState.DiscoveryUnavailable, Reason = "adapter-construction-failed" });
    internal void ReleaseFailed(HardwareAdapterRole role) => Publish(Selection(role) with
        { State = HardwareAdapterSelectionState.DiscoveryUnavailable, Reason = "adapter-release-failed" });
    public void InvalidateDiscovery() => Interlocked.Increment(ref _generation);

    internal sealed record Resolution(HardwareAdapterRegistration Registration, HardwareAdapterTarget? Target);
    internal IReadOnlyList<Resolution>? ResolveHubs()
    {
        foreach (var registration in _registrations.Where(r => r.Role == HardwareAdapterRole.FanHub))
        {
            var facts = GetDiscovery(registration.Domain);
            HardwareAdapterMatch match;
            try { match = registration.Match(facts); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { match = new(HardwareAdapterSelectionState.DiscoveryUnavailable, "matching-failed"); }
            if (match.State != HardwareAdapterSelectionState.Selected)
            {
                Publish(new() { Role = HardwareAdapterRole.FanHub, AdapterId = registration.Id, AdapterName = registration.Name,
                    State = match.State, Reason = Bound(match.Reason), ObservedAtUtc = facts.ObservedAtUtc });
                if (match.State == HardwareAdapterSelectionState.DiscoveryUnavailable) return null;
                continue;
            }
            var targets = (match.Targets ?? []).DistinctBy(t => t.NativeId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t.NativeId, StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
            Publish(new() { Role = HardwareAdapterRole.FanHub, AdapterId = registration.Id, AdapterName = registration.Name,
                State = HardwareAdapterSelectionState.Selected, Reason = "all-matching-hubs-selected", CandidateCount = targets.Length,
                Capabilities = registration.Capabilities, ObservedAtUtc = facts.ObservedAtUtc });
            return targets.Select(t => new Resolution(registration, t)).ToArray();
        }
        return [];
    }

    internal Resolution? Resolve(HardwareAdapterRole role)
    {
        if (role == HardwareAdapterRole.PeripheralsRgb && (!_interactive || _peripheralBridge))
        {
            Publish(new() { Role = role, State = HardwareAdapterSelectionState.SessionRequired, Reason = "interactive-session-required" });
            return null;
        }
        HardwareAdapterSelection? failure = null;
        foreach (var registration in _registrations.Where(r => r.Role == role))
        {
            var facts = GetDiscovery(registration.Domain);
            HardwareAdapterMatch match;
            try { match = registration.Match(facts); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { match = new(HardwareAdapterSelectionState.DiscoveryUnavailable, "matching-failed"); }
            if (role == HardwareAdapterRole.GpuRgb && registration.Domain == HardwareDiscoveryDomain.Graphics)
            {
                var eligible = facts.Targets.Where(t => t.VendorId == 0x10DE && t.SubVendorId == 0x1043).ToArray();
                Volatile.Write(ref _rgbChoices, eligible.Select(t => new GpuChoice(PublicTargetId(t.NativeId), t.Name ?? "ASUS/NVIDIA Aura",
                    t.BusNumber != null && eligible.Count(other => other.BusNumber == t.BusNumber) == 1)).ToArray());
                SelectedRgbBus = null;
                if (_rgbPreference is { } gpuPreference)
                {
                    var gpuTarget = eligible.SingleOrDefault(t => PublicTargetId(t.NativeId) == gpuPreference && t.BusNumber != null && eligible.Count(other => other.BusNumber == t.BusNumber) == 1);
                    match = !facts.Succeeded ? new(HardwareAdapterSelectionState.DiscoveryUnavailable, "discovery-unavailable")
                        : gpuTarget == null ? new(HardwareAdapterSelectionState.NoMatch, "manual-gpu-unavailable")
                        : new(HardwareAdapterSelectionState.Selected, "manual-gpu-selected", [gpuTarget]);
                    SelectedRgbBus = gpuTarget?.BusNumber;
                }
            }
            var decision = new HardwareAdapterSelection
            {
                Role = role, AdapterId = registration.Id, AdapterName = registration.Name, State = match.State,
                Reason = Bound(match.Reason), ObservedAtUtc = facts.ObservedAtUtc, Capabilities = registration.Capabilities
            };
            if (match.State != HardwareAdapterSelectionState.Selected)
            {
                // Preserve the most useful reason, rather than replacing an unknown discovery with a later no-match.
                if (failure == null || failure.State == HardwareAdapterSelectionState.NoMatch) failure = decision;
                continue;
            }
            var targets = (match.Targets ?? []).Where(t => !string.IsNullOrWhiteSpace(t.NativeId)).Take(512)
                .DistinctBy(t => t.NativeId, StringComparer.OrdinalIgnoreCase).OrderBy(t => t.NativeId, StringComparer.OrdinalIgnoreCase).ToArray();
            string? preferred;
            lock (_publicationGate) _preferredTargets.TryGetValue(role, out preferred);
            var target = targets.FirstOrDefault(t => t.NativeId.Equals(preferred, StringComparison.OrdinalIgnoreCase)) ?? targets.FirstOrDefault();
            if (target != null) lock (_publicationGate) _preferredTargets[role] = target.NativeId;
            int count = Math.Clamp(Math.Max(match.CandidateCount, Math.Max(1, targets.Length)), 1, 512);
            Publish(decision with { TargetId = target == null ? null : PublicTargetId(target.NativeId), CandidateCount = count,
                Reason = count > 1 ? target == null ? "multiple-candidates-one-integration" : "multiple-candidates-one-selected" : decision.Reason });
            return new(registration, target);
        }
        Publish(failure ?? new() { Role = role, State = HardwareAdapterSelectionState.NoMatch, Reason = "no-registered-adapter" });
        return null;
    }

    private HardwareDiscoverySnapshot GetDiscovery(HardwareDiscoveryDomain domain)
    {
        if (domain == HardwareDiscoveryDomain.None) return new() { Domain = domain };
        var cache = _caches[domain];
        lock (cache.Gate)
        {
            long generation = Interlocked.Read(ref _generation), now = _clock();
            if (cache.Snapshot != null && cache.Generation == generation && Stopwatch.GetElapsedTime(cache.CapturedAt, now) < _cacheLifetime)
                return cache.Snapshot;
            HardwareDiscoverySnapshot snapshot;
            try { snapshot = _discovery.Read(domain); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { snapshot = new() { Domain = domain, Succeeded = false }; }
            if (snapshot.Domain != domain) snapshot = new() { Domain = domain, Succeeded = false };
            snapshot = snapshot with
            {
                Targets = Array.AsReadOnly(snapshot.Targets.Take(512).ToArray()),
                Processors = Array.AsReadOnly(snapshot.Processors.Take(128).ToArray()),
                Memory = Array.AsReadOnly(snapshot.Memory.Take(128).ToArray())
            };
            cache.Snapshot = snapshot;
            cache.CapturedAt = _clock();
            cache.Generation = generation;
            return snapshot;
        }
    }

    private void Publish(HardwareAdapterSelection selection)
    {
        lock (_publicationGate)
        {
            var next = Volatile.Read(ref _published).Select(s => s.Role == selection.Role ? selection : s).ToArray();
            Volatile.Write(ref _published, next);
        }
    }
    private static string Bound(string? value) => value == null ? "unknown" : value[..Math.Min(value.Length, 120)];
    internal static string PublicTargetId(string nativeId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nativeId.ToUpperInvariant())))[..24];

    public static HardwareAdapterRegistry CreateDefault(bool interactiveSession, bool usePeripheralBridge = false,
        Func<IRgbDevice>? gpuRgbFactory = null, CancellationToken peripheralLifetime = default)
    {
        var registrations = BuiltInHardwareAdapters.Create(gpuRgbFactory, peripheralLifetime);
        return new(registrations, new WindowsHardwareDiscovery(registrations.SelectMany(r => r.UsbIdentifiers)), interactiveSession, usePeripheralBridge);
    }

    internal MultiHubController CreateHub() => new(this);
    internal RegisteredLcdDisplay CreateLcd() => new(this);
    internal RegisteredRgbDevice CreateRgb(HardwareAdapterRole role) => new(this, role);
    internal ISensorSource CreateSensors() => new RegisteredSensorSource(this);
}

internal static class BuiltInHardwareAdapters
{
    internal static IReadOnlyList<HardwareAdapterRegistration> Create(Func<IRgbDevice>? gpuRgbFactory = null, CancellationToken peripheralLifetime = default) =>
    [
        new("sensors.librehardwaremonitor", "LibreHardwareMonitor", HardwareAdapterRole.Sensors, HardwareDiscoveryDomain.None, 100,
            _ => new(HardwareAdapterSelectionState.Selected, "generic-sensor-provider"), _ => new HardwareMonitor()),
        new("corsair.link.hub", "Corsair iCUE LINK System Hub", HardwareAdapterRole.FanHub, HardwareDiscoveryDomain.Hid, 100,
            s => Hid(s, t => t.VendorId == CorsairLinkHub.VendorId && t.ProductId == CorsairLinkHub.ProductId && t.OutputReportLength >= 512),
            t => new CorsairLinkHub(t!.NativeId)) { UsbIdentifiers = [new(CorsairLinkHub.VendorId, CorsairLinkHub.ProductId, 512)] },
        new("corsair.link.lcd", "Corsair iCUE LINK LCD", HardwareAdapterRole.Lcd, HardwareDiscoveryDomain.Hid, 100,
            s => Hid(s, t => t.VendorId == CorsairLinkLcd.VendorId && t.ProductId == CorsairLinkLcd.ProductId && t.OutputReportLength > 0),
            t => new CorsairLinkLcd(t!.NativeId)) { UsbIdentifiers = [new(CorsairLinkLcd.VendorId, CorsairLinkLcd.ProductId, 1)] },
        new("msi.mysticlight.hid", "MSI Mystic Light HID", HardwareAdapterRole.MotherboardRgb, HardwareDiscoveryDomain.Hid, 100,
            s => Hid(s, t => t.VendorId is 0x0DB0 or 0x1462 && t.ProductId == 0x0076), t => new MsiMotherboardRgb(t!.NativeId))
                { UsbIdentifiers = [new(0x0DB0, 0x0076), new(0x1462, 0x0076)] },
        new("asus.nvidia.aura", "ASUS/NVIDIA Aura", HardwareAdapterRole.GpuRgb, HardwareDiscoveryDomain.Graphics, 100,
            s => !s.Succeeded ? Unknown() : s.Targets.Any(t => t.VendorId == 0x10DE && t.SubVendorId == 0x1043)
                ? new(HardwareAdapterSelectionState.Selected, "pci-vendor-and-subvendor-match", CandidateCount: s.Targets.Count(t => t.VendorId == 0x10DE && t.SubVendorId == 0x1043)) : NoMatch(),
            _ => gpuRgbFactory?.Invoke() ?? new AsusGpuRgb()),
        new("corsair.ddr5.am5", "Corsair DDR5 · AMD AM5", HardwareAdapterRole.MemoryRgb, HardwareDiscoveryDomain.Memory, 100,
            Memory, _ => new CorsairDramRgb()),
        new("logitech.ghub.sdk", "Logitech G HUB LIGHTSYNC", HardwareAdapterRole.PeripheralsRgb, HardwareDiscoveryDomain.Logitech, 100,
            s => !s.Succeeded ? Unknown() : !s.DependencyAvailable ? new(HardwareAdapterSelectionState.MissingDependency, "ghub-sdk-missing")
                : new(HardwareAdapterSelectionState.Selected, "interactive-sdk-installed"), _ => new LogitechPeripheralsRgb(peripheralLifetime))
    ];

    private static HardwareAdapterMatch Hid(HardwareDiscoverySnapshot snapshot, Func<HardwareAdapterTarget, bool> accepts)
    {
        var targets = snapshot.Targets.Where(accepts).ToArray();
        return targets.Length > 0 ? new(HardwareAdapterSelectionState.Selected, "usb-identifiers-and-report-match", targets)
            : snapshot.Succeeded ? NoMatch() : Unknown();
    }
    private static HardwareAdapterMatch Memory(HardwareDiscoverySnapshot s)
    {
        if (!s.Succeeded) return Unknown();
        if (s.Processors.Count == 0 || s.Memory.Count == 0) return Unknown();
        bool am5 = s.Processors.Any(p => p.Manufacturer.Equals("AuthenticAMD", StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(p.Socket, @"\bAM5\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        if (!am5) return s.Processors.Any(p => string.IsNullOrWhiteSpace(p.Socket)) ? Unknown() : NoMatch();
        if (!s.Memory.Any(m => m.MemoryType == 34 && (m.Manufacturer.Contains("Corsair", StringComparison.OrdinalIgnoreCase) || m.PartNumber.StartsWith("CMH", StringComparison.OrdinalIgnoreCase))))
            return s.Memory.Any(m => m.MemoryType == 0) ? Unknown() : NoMatch();
        return s.DependencyAvailable ? new(HardwareAdapterSelectionState.Selected, "amd-am5-corsair-ddr5-candidate")
            : new(HardwareAdapterSelectionState.MissingDependency, "pawnio-missing");
    }
    private static HardwareAdapterMatch NoMatch() => new(HardwareAdapterSelectionState.NoMatch, "hardware-identifiers-not-matched");
    private static HardwareAdapterMatch Unknown() => new(HardwareAdapterSelectionState.DiscoveryUnavailable, "discovery-unavailable");
}
