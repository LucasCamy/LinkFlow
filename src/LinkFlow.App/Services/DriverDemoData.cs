using LinkFlow.App.Resources;

namespace LinkFlow.App.Services;

/// <summary>Offline sample data only. No downloads, update API calls, or hardware commands.</summary>
internal static class DriverDemoData
{
    internal const string GpuId = @"PCI\VEN_10DE&DEV_2704&SUBSYS_00011043\DEMO";
    public static DriverHardware Hardware() => new(
        [new("NVIDIA GeForce RTX 4080", "32.0.16.2124", "10DE", GpuId)], "MSI", "MAG B650 TOMAHAWK WIFI",
        "AMD Ryzen 9 7900X3D", true,
        [
            new("NVIDIA GeForce RTX 4080", "DISPLAY", "NVIDIA", "32.0.16.2124", "oem18.inf", null, @"PCI\VEN_10DE&DEV_2704", GpuId, 0),
            new("AMD GPIO Controller", "SYSTEM", "Advanced Micro Devices", "2.2.0.130", "oem24.inf", null, @"PCI\VEN_1022&DEV_14D8", @"PCI\AMD_GPIO\DEMO", 0),
            new("AMD SMBus", "SYSTEM", "Advanced Micro Devices", "5.12.0.44", "oem25.inf", null, @"PCI\VEN_1022&DEV_790B", @"PCI\AMD_SMBUS\DEMO", 0),
            new("Intel Wi-Fi 6E AX210", "NET", "Intel", "23.90.0.2", "oem31.inf", null, @"PCI\VEN_8086&DEV_2725", @"PCI\INTEL_WIFI\DEMO", 0),
            new("Intel Wireless Bluetooth", "BLUETOOTH", "Intel", "23.90.0.8", "oem32.inf", null, @"USB\VID_8087&PID_0032", @"USB\INTEL_BT\DEMO", 0),
            new("Realtek Audio", "MEDIA", "Realtek", "6.0.9918.1", "oem42.inf", new DateOnly(2026, 5, 21), @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0B00", @"HDAUDIO\REALTEK\DEMO", 0),
            new(Strings.Drv_ControladorNVMExpressSimulado, "SCSIADAPTER", "Microsoft", "10.0.26100.1", "stornvme.inf", null, null, @"PCI\NVME\DEMO", 0),
            new("Logitech USB Receiver", "HIDCLASS", "Microsoft", "10.0.26100.1", "input.inf", null, @"HID\VID_046D&PID_C548", @"HID\LOGITECH\DEMO", 0, "Logitech"),
            new(Strings.DrvC_UnknownDevice, "", "", "", null, null, @"USB\VID_FFFF&PID_0001", @"USB\UNKNOWN\DEMO", 28)
        ], false);

    public static ManufacturerDriverSearch Local() => ManufacturerDrivers.ReadLocal(Hardware());

    public static DriverCenterScan Scan()
    {
        var local = Local();
        var nvidia = new ManufacturerDriverPackage("NVIDIA Game Ready 621.25", DriverPublisher.Nvidia, null,
            InstalledVersion: "621.24", Target: new(DriverPackageKind.NvidiaGraphics, GpuId, "621.25"));
        var chipset = new ManufacturerDriverPackage("AMD Chipset B650 7.02.13.148", DriverPublisher.Amd, null,
            InstalledVersion: "6.10.17.152", Target: new(DriverPackageKind.AmdChipset, null, "7.02.13.148"));
        ManufacturerDriverSource[] sources =
        [
            new("NVIDIA GeForce RTX 4080", "621.24 → 621.25 · Game Ready WHQL", ManufacturerDrivers.NvidiaSupport,
                nvidia, "NVIDIA", ManufacturerDriverState.PackageAvailable),
            new("AMD Chipset B650", "6.10.17.152 → 7.02.13.148", ManufacturerDrivers.AmdSupport,
                chipset, "AMD", ManufacturerDriverState.PackageAvailable),
            ..local.Sources.Where(source => source.SourceName != "NVIDIA")
        ];
        DriverUpdate[] updates =
        [new(new(new Guid("4319a80c-81ea-40c8-ae16-77fb270d8bb1"), 1), "Intel Wi-Fi 6E AX210 · 23.100.0.4",
            Strings.Drv_AtualizacaoDemonstracao, null, null)];
        return new(new(new(sources, local.Installed, false), DriverQueryState.Complete),
            new(new(updates, false), DriverQueryState.Complete), DateTimeOffset.Now);
    }
}
