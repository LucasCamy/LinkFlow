using System.Globalization;
using LinkFlow.App.Resources;
using LinkFlow.Core;

namespace LinkFlow.App.Services;

internal enum DriverQueryState { Complete, Incomplete, Unavailable }
internal enum ManufacturerDriverState { SupportOnly, Assistant, PackageAvailable, Current, Unavailable }
internal enum DriverPackageKind { NvidiaGraphics, AmdChipset, Assistant }
internal enum DriverDeviceGroup { Video, Motherboard, Network, Audio, Storage, Peripherals, Other }
internal enum DriverVerificationState { Confirmed, RequiresRestart, Pending }

internal sealed record DriverVersionTarget(DriverPackageKind Kind, string? InstanceId, string Version);
internal sealed record DriverQuery<T>(T? Value, DriverQueryState State) where T : class;
internal sealed record DriverCenterScan(DriverQuery<ManufacturerDriverSearch> Manufacturers, DriverQuery<DriverSearchResult> Windows,
    DateTimeOffset CheckedAt)
{
    public bool Incomplete => Manufacturers.State != DriverQueryState.Complete || Windows.State != DriverQueryState.Complete;
}

/// <summary>Independent sources: an unavailable catalogue never erases the other source's results.</summary>
internal static class DriverCenter
{
    public static Task<DriverCenterScan> SearchAsync() => SearchAsync(
        () => ManufacturerDrivers.SearchAsync(), () => Task.Run(WindowsDrivers.SearchAvailable));

    internal static async Task<DriverCenterScan> SearchAsync(Func<Task<ManufacturerDriverSearch>> manufacturers,
        Func<Task<DriverSearchResult>> windows)
    {
        var official = QueryAsync(manufacturers, result => result.Incomplete);
        var update = QueryAsync(windows, result => result.Incomplete);
        await Task.WhenAll(official, update).ConfigureAwait(false);
        return new(await official.ConfigureAwait(false), await update.ConfigureAwait(false), DateTimeOffset.Now);
    }

    private static async Task<DriverQuery<T>> QueryAsync<T>(Func<Task<T>> query, Func<T, bool> incomplete) where T : class
    {
        try
        {
            var result = await query().ConfigureAwait(false);
            return new(result, incomplete(result) ? DriverQueryState.Incomplete : DriverQueryState.Complete);
        }
        catch (Exception error)
        {
            Log.Warn($"Consulta de drivers ({typeof(T).Name}): {error.Message}");
            return new(null, DriverQueryState.Unavailable);
        }
    }

    public static IReadOnlyList<InstalledDriverEntry> Filter(InstalledDriverInventory inventory, string filter, bool byProvider)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        string text = filter.Trim();
        bool Contains(string? value) => value != null && compare.IndexOf(value, text,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        var entries = inventory.Entries.Where(entry => text.Length == 0 || Contains(entry.Name) || Contains(entry.Details) ||
            Contains(entry.HardwareId) || Contains(entry.InstanceId) || Contains(entry.StatusText));
        return byProvider
            ? entries.OrderBy(entry => entry.ProviderGroup).ThenBy(entry => entry.Name).ToArray()
            : entries.OrderBy(entry => entry.Group).ThenBy(entry => entry.Name).ToArray();
    }

    public static DriverDeviceGroup GroupFor(string deviceClass) => deviceClass.ToUpperInvariant() switch
    {
        "DISPLAY" or "MONITOR" => DriverDeviceGroup.Video,
        "SYSTEM" or "PROCESSOR" => DriverDeviceGroup.Motherboard,
        "NET" or "BLUETOOTH" => DriverDeviceGroup.Network,
        "MEDIA" or "AUDIOENDPOINT" => DriverDeviceGroup.Audio,
        "SCSIADAPTER" or "HDC" or "DISKDRIVE" or "VOLUME" => DriverDeviceGroup.Storage,
        "USB" or "USBDEVICE" or "HIDCLASS" or "KEYBOARD" or "MOUSE" or "CAMERA" or "IMAGE" or "PRINTER" or "PRINTQUEUE" => DriverDeviceGroup.Peripherals,
        _ => DriverDeviceGroup.Other
    };

    public static string GroupTitle(DriverDeviceGroup group) => group switch
    {
        DriverDeviceGroup.Video => Strings.Drv_Video,
        DriverDeviceGroup.Motherboard => Strings.DrvC_MotherboardChipset,
        DriverDeviceGroup.Network => Strings.DrvC_NetworkBluetooth,
        DriverDeviceGroup.Audio => Strings.Hw_CatAudio,
        DriverDeviceGroup.Storage => Strings.Dash_Storage,
        DriverDeviceGroup.Peripherals => Strings.DrvC_UsbPeripherals,
        _ => Strings.DrvC_Other
    };

    /// <summary>Only the selected physical identity (or the chipset package) can confirm an expected version.</summary>
    public static DriverVerificationState Verify(ManufacturerDriverPackage package, DriverHardware hardware,
        string? chipsetVersion, int? exitCode)
    {
        if (package.Target is { } target)
        {
            string? actual = target.Kind switch
            {
                DriverPackageKind.NvidiaGraphics when !string.IsNullOrWhiteSpace(target.InstanceId) &&
                    !hardware.Devices.Any(device => string.Equals(device.InstanceId, target.InstanceId, StringComparison.OrdinalIgnoreCase) && device.ProblemCode is > 0) =>
                    ManufacturerDrivers.NvidiaInstalledRelease(hardware.Graphics.FirstOrDefault(gpu =>
                        string.Equals(gpu.InstanceId, target.InstanceId, StringComparison.OrdinalIgnoreCase))?.DriverVersion)?.ToString(),
                DriverPackageKind.AmdChipset => chipsetVersion,
                _ => null
            };
            if (Version.TryParse(actual, out var observed) && Version.TryParse(target.Version, out var expected) && observed == expected)
                return exitCode == 3010 ? DriverVerificationState.RequiresRestart : DriverVerificationState.Confirmed;
        }
        return exitCode == 3010 ? DriverVerificationState.RequiresRestart : DriverVerificationState.Pending;
    }
}

/// <summary>One driver operation at a time, including external installers awaiting user follow-up.</summary>
internal sealed class DriverOperationGate
{
    private int _held;
    public static DriverOperationGate Shared { get; } = new();
    public bool IsHeld => Volatile.Read(ref _held) != 0;
    public IDisposable? TryEnter() => Interlocked.CompareExchange(ref _held, 1, 0) == 0 ? new Lease(this) : null;
    private sealed class Lease(DriverOperationGate owner) : IDisposable
    {
        private DriverOperationGate? _owner = owner;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            if (current != null) Volatile.Write(ref current._held, 0);
        }
    }
}
