using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using LinkFlow.Core;
using Microsoft.Win32;
using LinkFlow.App.Resources;

namespace LinkFlow.App.Services;

internal sealed record HardwarePart(string Category, string Name, string Details);

/// <summary>Inventário lido: um componente por cartão e as categorias que o Windows não deixou ler.</summary>
internal sealed record HardwareInventoryResult(IReadOnlyList<HardwareComponent> Components, IReadOnlyList<HardwareKind> Unavailable)
{
    /// <summary>Lista plana (categoria em português, nome, resumo) para o pacote de diagnóstico.</summary>
    public IReadOnlyList<HardwarePart> Parts => Components.Select(c => new HardwarePart(HardwareInventory.CategoryOf(c.Kind), c.Name,
        string.Join(" · ", c.Summary.Select(row => $"{row.Label}: {row.Value}")))).ToArray();
}

internal sealed record GraphicsAdapter(string Name, string? DriverVersion, string? PciVendor, string? InstanceId = null);

internal sealed record InstalledDeviceDriver(string Name, string DeviceClass, string Provider, string Version,
    string? InfName, DateOnly? DriverDate, string? HardwareId, string? InstanceId = null, int? ProblemCode = null,
    string? DeviceManufacturer = null);

internal sealed record PresentDriverDevice(string InstanceId, string Name, string DeviceClass, string? Manufacturer,
    string? HardwareId, int? ProblemCode);

internal sealed record DriverHardware(IReadOnlyList<GraphicsAdapter> Graphics, string? BoardManufacturer,
    string? BoardModel, string? RyzenProcessor, bool HasIntel, IReadOnlyList<InstalledDeviceDriver> Devices, bool Incomplete,
    string? ComputerManufacturer = null, string? ComputerModel = null);

internal static partial class HardwareInventory
{
    internal const string StorageScope = @"root\Microsoft\Windows\Storage";
    private const string GraphicsQuery = "SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController";

    public static DriverHardware ReadDriverHardware()
    {
        bool incomplete = false;

        T[] Read<T>(string query, Func<ManagementBaseObject, T> describe)
        {
            try { return Query(query, describe).ToArray(); }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            {
                incomplete = true;
                Log.Warn($"Inventário para drivers: {ex.Message}");
                return [];
            }
        }

        var graphics = Read(GraphicsQuery, item => new GraphicsAdapter(Text(item, "Name") ?? Strings.Dash_Gpu,
            Text(item, "DriverVersion"), PciVendor(item), Text(item, "PNPDeviceID")))
            .Where(adapter => adapter.PciVendor != null).Distinct().ToArray();
        var board = Read("SELECT Manufacturer, Product FROM Win32_BaseBoard",
            item => (Manufacturer: Text(item, "Manufacturer"), Model: Text(item, "Product"))).FirstOrDefault();
        var computer = Read("SELECT Manufacturer, Model FROM Win32_ComputerSystem",
            item => (Manufacturer: Text(item, "Manufacturer"), Model: Text(item, "Model"))).FirstOrDefault();
        var processors = Read("SELECT Manufacturer, Name FROM Win32_Processor",
            item => (Manufacturer: Text(item, "Manufacturer"), Name: Text(item, "Name")));

        string? ryzen = processors.Select(cpu => cpu.Name).FirstOrDefault(name => name?.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) == true);
        var present = Read("SELECT DeviceID, Name, PNPClass, Manufacturer, HardwareID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present = TRUE",
            item => new PresentDriverDevice(Text(item, "DeviceID") ?? string.Empty, Text(item, "Name") ?? Strings.DrvC_UnknownDevice,
                Text(item, "PNPClass") ?? string.Empty, Text(item, "Manufacturer"), CatalogHardwareId(item["HardwareID"] as string[]),
                item["ConfigManagerErrorCode"] is { } code ? Convert.ToInt32(code, CultureInfo.InvariantCulture) : null))
            .Where(device => IsPhysicalDriverDevice(device.InstanceId) && !device.DeviceClass.Equals("Firmware", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(device => device.InstanceId, StringComparer.OrdinalIgnoreCase).ToArray();
        var signed = present.Length == 0 ? [] : Read(
            "SELECT DeviceID, DeviceName, DeviceClass, DriverProviderName, DriverVersion, InfName, DriverDate FROM Win32_PnPSignedDriver",
            item => new InstalledDeviceDriver(Text(item, "DeviceName") ?? string.Empty, Text(item, "DeviceClass") ?? string.Empty,
                Text(item, "DriverProviderName") ?? string.Empty, Text(item, "DriverVersion") ?? string.Empty,
                Text(item, "InfName"), WmiDate(item, "DriverDate"), null, Text(item, "DeviceID")));
        var devices = MergeDriverInventory(present, signed);
        bool intel = graphics.Any(gpu => gpu.PciVendor == "8086") || devices.Any(device =>
            device.DeviceClass.ToUpperInvariant() is "NET" or "BLUETOOTH" &&
            (device.InstanceId?.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) == true ||
             device.InstanceId?.Contains("VID_8087", StringComparison.OrdinalIgnoreCase) == true ||
             device.Provider.StartsWith("Intel", StringComparison.OrdinalIgnoreCase)));

        return new DriverHardware(graphics, board.Manufacturer, board.Model, ryzen, intel, devices, incomplete,
            computer.Manufacturer, computer.Model);
    }

    internal static InstalledDeviceDriver[] MergeDriverInventory(IReadOnlyList<PresentDriverDevice> present, IReadOnlyList<InstalledDeviceDriver> signed)
    {
        var byId = signed.Where(driver => !string.IsNullOrWhiteSpace(driver.InstanceId))
            .DistinctBy(driver => driver.InstanceId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(driver => driver.InstanceId!, StringComparer.OrdinalIgnoreCase);
        return present.DistinctBy(device => device.InstanceId, StringComparer.OrdinalIgnoreCase).Select(device =>
        {
            var driver = byId.GetValueOrDefault(device.InstanceId);
            return new InstalledDeviceDriver(driver?.Name is { Length: > 0 } name ? name : device.Name,
                driver?.DeviceClass is { Length: > 0 } category ? category : device.DeviceClass,
                device.ProblemCode == 28 ? string.Empty : driver?.Provider ?? string.Empty,
                device.ProblemCode == 28 ? string.Empty : driver?.Version ?? string.Empty,
                device.ProblemCode == 28 ? null : driver?.InfName, device.ProblemCode == 28 ? null : driver?.DriverDate,
                device.HardwareId, device.InstanceId, device.ProblemCode, device.Manufacturer);
        }).OrderBy(device => device.DeviceClass).ThenBy(device => device.Name).ToArray();
    }

    internal static bool IsPhysicalDriverDevice(string id) =>
        id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"INTELAUDIO\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"SCSI\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"BTHENUM\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"BTHLEDEVICE\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"DISPLAY\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"PRINTENUM\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"STORAGE\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"IDE\", StringComparison.OrdinalIgnoreCase);

    private static string? CatalogHardwareId(string[]? ids)
    {
        if (ids == null) return null;
        var physicalIds = ids.Where(id => id is { Length: > 0 and <= 256 } && IsPhysicalDriverDevice(id) && !id.Any(char.IsControl)).ToArray();
        return physicalIds.FirstOrDefault(id => id.Contains("&SUBSYS_", StringComparison.OrdinalIgnoreCase) &&
                                                !id.Contains("&REV_", StringComparison.OrdinalIgnoreCase)) ?? physicalIds.FirstOrDefault();
    }

    internal static string? StorageBus(ushort? bus) => bus switch
    {
        (ushort)1 => "SCSI",
        (ushort)3 => "ATA",
        (ushort)7 => "USB",
        (ushort)8 => "RAID",
        (ushort)10 => "SAS",
        (ushort)11 => "SATA",
        (ushort)16 => "Storage Spaces",
        (ushort)17 => "NVMe",
        (ushort)19 => "UFS",
        _ => null
    };

    private static DateOnly? WmiDate(ManagementBaseObject item, string property) =>
        Text(item, property) is { Length: >= 8 } value && DateOnly.TryParseExact(value.AsSpan(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;

    internal static IEnumerable<T> Query<T>(string query, Func<ManagementBaseObject, T> describe, string scope = @"root\cimv2")
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query),
            new EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(5) });
        using var results = searcher.Get();
        foreach (ManagementBaseObject item in results)
        {
            using (item) yield return describe(item);
        }
    }

    private static string? PciVendor(ManagementBaseObject item) =>
        Text(item, "PNPDeviceID") is { Length: >= 12 } id && id.StartsWith(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase)
            ? id.Substring(8, 4).ToUpperInvariant()
            : null;

    private static string? Text(ManagementBaseObject item, string property, string suffix = "") =>
        item[property]?.ToString()?.Trim() is { Length: > 0 } value ? value + suffix : null;

    private static string? EdidText(ManagementBaseObject item, string property)
    {
        if (item[property] is not ushort[] chars) return null;
        string value = new string(chars.TakeWhile(c => c != 0).Select(c => (char)c).ToArray()).Trim();
        return value.Length > 0 ? value : null;
    }
}
