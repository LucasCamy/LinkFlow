using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using HidSharp;
using Microsoft.Win32;

namespace LinkFlow.Core;

/// <summary>Read-only metadata. Call only from hardware lanes; never opens an HID stream or loads a native SDK.</summary>
public sealed class WindowsHardwareDiscovery : IHardwareDiscovery
{
    private readonly HardwareUsbIdentifier[] _usbIdentifiers;
    public WindowsHardwareDiscovery(IEnumerable<HardwareUsbIdentifier>? usbIdentifiers = null) => _usbIdentifiers =
        (usbIdentifiers ?? BuiltInHardwareAdapters.Create().SelectMany(r => r.UsbIdentifiers)).Distinct().ToArray();
    public HardwareDiscoverySnapshot Read(HardwareDiscoveryDomain domain)
    {
        try
        {
            return domain switch
            {
                HardwareDiscoveryDomain.None => new() { Domain = domain },
                HardwareDiscoveryDomain.Hid => ReadHid(),
                HardwareDiscoveryDomain.Graphics => new()
                {
                    Domain = domain,
                    Targets = Query("SELECT Name,PNPDeviceID FROM Win32_VideoController", item => GraphicsTarget(Text(item, "PNPDeviceID"), Text(item, "Name")))
                        .OfType<HardwareAdapterTarget>().ToArray()
                },
                HardwareDiscoveryDomain.Memory => new()
                {
                    Domain = domain,
                    Processors = Query("SELECT Manufacturer,SocketDesignation FROM Win32_Processor", item =>
                        new HardwareProcessorIdentity(Text(item, "Manufacturer"), Text(item, "SocketDesignation"))),
                    Memory = Query("SELECT Manufacturer,PartNumber,SMBIOSMemoryType FROM Win32_PhysicalMemory", item =>
                        new HardwareMemoryIdentity(Text(item, "Manufacturer"), Text(item, "PartNumber"),
                            int.TryParse(Text(item, "SMBIOSMemoryType"), out int type) ? type : 0)),
                    DependencyAvailable = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll"))
                },
                HardwareDiscoveryDomain.Logitech => new() { Domain = domain, DependencyAvailable = LogitechPeripheralsRgb.HasInstalledSdk },
                _ => new() { Domain = domain, Succeeded = false }
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug($"Descoberta de adaptadores ({domain}): {ex.GetType().Name}.");
            return new() { Domain = domain, Succeeded = false };
        }
    }

    private HardwareDiscoverySnapshot ReadHid()
    {
        var targets = new List<HardwareAdapterTarget>();
        bool complete = true;
        int examined = 0;
        foreach (var device in DeviceList.Local.GetHidDevices().Take(513))
        {
            if (++examined > 512) { complete = false; break; }
            var ids = _usbIdentifiers.Where(id => id.VendorId == device.VendorID && id.ProductId == device.ProductID).ToArray();
            if (ids.Length == 0) continue;
            try { targets.Add(new(device.DevicePath, device.VendorID, device.ProductID,
                ids.Any(id => id.MinimumOutputReportLength > 0) ? device.GetMaxOutputReportLength() : 0)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { complete = false; }
        }
        return new() { Domain = HardwareDiscoveryDomain.Hid, Targets = targets.ToArray(), Succeeded = complete };
    }

    private static string Text(ManagementBaseObject item, string field) => Convert.ToString(item[field], CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
    private static T[] Query<T>(string query, Func<ManagementBaseObject, T> convert)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"), new ObjectQuery(query),
            new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(2) });
        using var results = searcher.Get();
        var values = new List<T>();
        foreach (ManagementBaseObject item in results)
        {
            using (item) values.Add(convert(item));
            if (values.Count >= 128) break;
        }
        return values.ToArray();
    }

    internal static HardwareAdapterTarget? ParsePci(string id)
    {
        static int? Hex(string value) => int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? v : null;
        var match = Regex.Match(id, @"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})(?:&SUBSYS_([0-9A-F]{8}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        string subsystem = match.Groups[3].Value;
        return new(id, Hex(match.Groups[1].Value)!.Value, Hex(match.Groups[2].Value)!.Value,
            SubVendorId: subsystem.Length == 8 ? Hex(subsystem[4..]) : null);
    }

    private static HardwareAdapterTarget? GraphicsTarget(string id, string name)
    {
        var target = ParsePci(id);
        if (target == null) return null;
        int? bus = null;
        try
        {
            string? location = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\" + id, "LocationInformation", null) as string;
            var match = Regex.Match(location ?? "", @";\((\d+),\d+,\d+\)$", RegexOptions.CultureInvariant);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int value) && value <= 65535) bus = value;
        }
        catch { }
        return target with { Name = name, BusNumber = bus };
    }
}
