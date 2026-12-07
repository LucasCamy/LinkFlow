namespace LinkFlow.App.Services;

/// <summary>Known official destinations; a model label is never interpolated into a guessed URL.</summary>
internal static class DriverSupportRouting
{
    public static Uri? Computer(string? manufacturer, string? model = null) => Normalize(manufacturer) switch
    {
        var name when name.Contains("DELL") => new("https://www.dell.com/support/home/"),
        var name when name is "HP" || name.Contains("HEWLETT") || name.StartsWith("HP ") => new("https://support.hp.com/drivers"),
        var name when name.Contains("LENOVO") => new("https://pcsupport.lenovo.com/"),
        var name when name.Contains("ACER") => new("https://www.acer.com/support/drivers-and-manuals"),
        var name when name.Contains("SAMSUNG") => new("https://www.samsung.com/support/downloads/"),
        var name when name.Contains("ASUSTEK") || name == "ASUS" => new("https://www.asus.com/support/download-center/"),
        var name when name.Contains("MICRO-STAR") || name == "MSI" => new("https://www.msi.com/support/download/"),
        var name when name.Contains("MICROSOFT") && model?.StartsWith("Surface", StringComparison.OrdinalIgnoreCase) == true =>
            new("https://support.microsoft.com/surface"),
        _ => null
    };

    public static Uri? Board(string? manufacturer) => Normalize(manufacturer) switch
    {
        var name when name.Contains("MICRO-STAR") || name == "MSI" => new("https://www.msi.com/support/download/"),
        var name when name.Contains("ASUSTEK") || name == "ASUS" => new("https://www.asus.com/support/download-center/"),
        var name when name.Contains("GIGABYTE") => new("https://www.gigabyte.com/Support"),
        var name when name.Contains("ASROCK") => new("https://www.asrock.com/support/index.asp?cat=Drivers"),
        _ => null
    };

    public static Uri? Device(string? provider, string? hardwareId, Uri? computer, Uri? board)
    {
        string name = Normalize(provider), id = Normalize(hardwareId);
        if (name.Contains("NVIDIA") || id.Contains("VEN_10DE")) return ManufacturerDrivers.NvidiaSupport;
        if (name.Contains("ADVANCED MICRO DEVICES") || name == "AMD" || id.Contains("VEN_1002") || id.Contains("VEN_1022"))
            return ManufacturerDrivers.AmdSupport;
        if (name.StartsWith("INTEL") || id.Contains("VEN_8086") || id.Contains("VID_8087"))
            return computer ?? new Uri("https://www.intel.com/content/www/us/en/support/detect.html");
        if (name.Contains("LOGITECH") || name.Contains("LOGI ") || id.Contains("VID_046D")) return new("https://support.logi.com/");
        if (name.Contains("CORSAIR") || id.Contains("VID_1B1C")) return new("https://help.corsair.com/");
        if (name.Contains("RAZER") || id.Contains("VID_1532")) return new("https://mysupport.razer.com/");
        if (name.Contains("STEELSERIES")) return new("https://support.steelseries.com/");
        if (name == "HP" || name.StartsWith("HP ") || name.Contains("HEWLETT")) return new("https://support.hp.com/drivers");
        if (name.Contains("EPSON")) return new("https://epson.com/Support/sl/s");
        if (name.Contains("CANON")) return new("https://www.usa.canon.com/support");
        if (name.Contains("BROTHER")) return new("https://support.brother.com/");
        if (name.Contains("REALTEK") || name.Contains("MEDIATEK") || name.Contains("QUALCOMM") || name.Contains("BROADCOM") ||
            id.Contains("VEN_10EC") || id.Contains("VEN_14C3") || id.Contains("VID_0BDA")) return computer ?? board;
        if (id.StartsWith("HDAUDIO\\") || id.StartsWith("INTELAUDIO\\")) return computer ?? board;
        return id.StartsWith("PCI\\") && computer != board ? computer : null;
    }

    // Device publishers can be Microsoft or blank; the selected official route identifies the support brand.
    public static string Brand(Uri support) => support.Host.ToLowerInvariant() switch
    {
        "www.nvidia.com" => "NVIDIA",
        "www.amd.com" => "AMD",
        "www.intel.com" => "Intel",
        "www.msi.com" => "MSI",
        "www.asus.com" => "ASUS",
        "www.gigabyte.com" => "GIGABYTE",
        "www.asrock.com" => "ASRock",
        "www.dell.com" => "Dell",
        "support.hp.com" => "HP",
        "pcsupport.lenovo.com" => "Lenovo",
        "www.acer.com" => "Acer",
        "www.samsung.com" => "Samsung",
        "support.microsoft.com" => "Microsoft Surface",
        "support.logi.com" => "Logitech",
        "help.corsair.com" => "Corsair",
        "mysupport.razer.com" => "Razer",
        "support.steelseries.com" => "SteelSeries",
        "epson.com" => "Epson",
        "www.usa.canon.com" => "Canon",
        "support.brother.com" => "Brother",
        _ => support.Host
    };

    private static string Normalize(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;
}
