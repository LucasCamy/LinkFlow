using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Linq;
using LinkFlow.Core;
using LinkFlow.App.Resources;

namespace LinkFlow.App.Services;

internal enum DriverPublisher { Nvidia, Amd }

internal sealed record ManufacturerDriverPackage(string Title, DriverPublisher Publisher, Uri? DownloadUrl, string? ActionLabel = null,
    string? InstalledVersion = null, DriverVersionTarget? Target = null)
{
    public string Action => ActionLabel ?? Strings.DrvC_DownloadOpen;
    public string Source => Publisher == DriverPublisher.Nvidia ? "NVIDIA" : "AMD";
    public string InstalledText => InstalledVersion ?? Strings.Drv_VersaoInstaladaIndisponivel;
    public string AvailableText => Target?.Version ?? Strings.DrvC_DetectedByAssistant;
}

internal sealed record ManufacturerDriverSource(string Device, string Details, Uri? SupportUrl, ManufacturerDriverPackage? Package = null,
    string Manufacturer = "", ManufacturerDriverState State = ManufacturerDriverState.SupportOnly)
{
    public string? DownloadLabel => Package?.Action;
    public bool HasComparablePackage => Package?.Target != null && State == ManufacturerDriverState.PackageAvailable;
    public string SourceName => Manufacturer.Length > 0 ? Manufacturer : Package?.Source ?? Device;
    public string StateText => State switch
    {
        ManufacturerDriverState.Assistant => Strings.DrvC_AssistantAvailable,
        ManufacturerDriverState.PackageAvailable => Strings.DrvC_PackageAvailable,
        ManufacturerDriverState.Current => Strings.DrvC_NoNewerPackage,
        ManufacturerDriverState.Unavailable => Strings.DrvC_SourceUnavailable,
        _ => Strings.DrvC_OfficialSupport
    };
    public string SiteLabel => SupportUrl?.Host.Contains("intel.com", StringComparison.OrdinalIgnoreCase) == true
        ? Strings.DrvC_OpenIntelAssistant : Strings.DrvC_OpenSupport;
}

internal sealed record InstalledDriverEntry(string Name, string Category, string Provider, string Version, string? InfName,
    DateOnly? Date, string? HardwareId, Uri? SupportUrl, string? InstanceId = null, int? ProblemCode = null,
    DriverDeviceGroup Group = DriverDeviceGroup.Other)
{
    public string? DateText => Date?.ToString("d");
    public string ProviderGroup => string.IsNullOrWhiteSpace(Provider) ? Strings.DrvC_UnknownProvider : Provider;
    public string VersionText => Version.Length == 0 ? Strings.DrvC_VersionUnknown :
        Group == DriverDeviceGroup.Video && Provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            ? HardwareSpecs.NvidiaDriver(Version) ?? Version : Version;
    public bool NeedsAttention => ProblemCode is > 0;
    public string StatusText => ProblemCode == 28 ? Strings.DrvC_MissingDriver : ProblemCode is > 0
        ? string.Format(Strings.DrvC_DeviceProblem, ProblemCode) : Version.Length == 0 ? Strings.DrvC_VersionUnknown : string.Empty;

    public string Details => string.Join(" · ", new[] { Category, Version, Provider, InfName, DateText is { } date ? string.Format(Strings.Drv_Pacote, date) : null }
        .Where(value => !string.IsNullOrWhiteSpace(value)));

    public Uri? CatalogUrl => HardwareId == null ? null :
        new Uri($"https://www.catalog.update.microsoft.com/Search.aspx?q={Uri.EscapeDataString(HardwareId)}");
}

internal sealed record InstalledDriverInventory(IReadOnlyList<InstalledDriverEntry> Entries, bool Incomplete);

internal sealed record ManufacturerDriverSearch(IReadOnlyList<ManufacturerDriverSource> Sources, InstalledDriverInventory Installed, bool Incomplete);

internal static class ManufacturerDrivers
{
    public static readonly Uri NvidiaSupport = new("https://www.nvidia.com/en-us/drivers/");
    public static readonly Uri AmdSupport = new("https://www.amd.com/en/support/download/drivers.html");
    private static readonly Uri IntelSupport = new("https://www.intel.com/content/www/us/en/support/detect.html");
    private static readonly Uri NvidiaProducts = new("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3");
    private const string NvidiaLookup = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php";

    public static InstalledDriverInventory ReadInstalled()
    {
        var hardware = HardwareInventory.ReadDriverHardware();
        return ToInventory(hardware);
    }

    public static ManufacturerDriverSearch ReadLocal() => ReadLocal(HardwareInventory.ReadDriverHardware());

    internal static ManufacturerDriverSearch ReadLocal(DriverHardware hardware)
    {
        var sources = hardware.Graphics.Where(gpu => gpu.PciVendor == "10DE")
            .Select(gpu => NvidiaSite(gpu, Strings.Drv_NVIDIAConsulteCatalogoOficial)).ToList();
        if (hardware.RyzenProcessor != null || hardware.Graphics.Any(gpu => gpu.PciVendor == "1002"))
            sources.Add(AmdAssistant(hardware));
        sources.AddRange(SupportSources(hardware));
        return new(sources, ToInventory(hardware), hardware.Incomplete);
    }

    public static async Task<ManufacturerDriverSearch> SearchAsync()
    {
        var hardware = await Task.Run(HardwareInventory.ReadDriverHardware).ConfigureAwait(false);
        var sources = new List<ManufacturerDriverSource>();
        bool incomplete = hardware.Incomplete;
        var chipsetSearch = IsWindowsX64 ? AmdChipsetDrivers.SearchAsync(hardware.BoardModel, hardware.RyzenProcessor) :
            Task.FromResult<ManufacturerDriverSource?>(null);
        var nvidia = hardware.Graphics.Where(gpu => gpu.PciVendor == "10DE").ToArray();
        if (nvidia.Length > 0)
        {
            try
            {
                var found = await ReadNvidiaAsync(nvidia).ConfigureAwait(false);
                sources.AddRange(found.Sources);
                incomplete |= found.Incomplete;
            }
            catch (Exception ex)
            {
                incomplete = true;
                Log.Warn($"Catálogo de drivers NVIDIA: {ex.Message}");
                sources.AddRange(nvidia.Select(gpu => new ManufacturerDriverSource(gpu.Name,
                    Strings.Drv_ConsultaNVIDIAFalhouAbra, NvidiaSupport, Manufacturer: "NVIDIA", State: ManufacturerDriverState.Unavailable)));
            }
        }

        ManufacturerDriverSource? chipset = null;
        try { chipset = await chipsetSearch.ConfigureAwait(false); }
        catch (Exception ex)
        {
            incomplete = true;
            Log.Warn($"Catálogo do chipset AMD: {ex.Message}");
            sources.Add(new(Strings.Drv_ChipsetRyzen, Strings.DrvC_SourceUnavailable, AmdSupport,
                Manufacturer: "AMD", State: ManufacturerDriverState.Unavailable));
        }
        if (chipset != null)
        {
            sources.Add(chipset);
            incomplete |= chipset.State == ManufacturerDriverState.Unavailable;
        }

        var amd = hardware.Graphics.Where(gpu => gpu.PciVendor == "1002").Select(gpu => gpu.Name).ToList();
        if (hardware.RyzenProcessor != null && chipset == null) amd.Add(Strings.Drv_ChipsetRyzen);
        if (amd.Count > 0)
        {
            var installer = IsWindowsX64 ? new ManufacturerDriverPackage("AMD Auto-Detect", DriverPublisher.Amd, null, Strings.DrvC_DownloadAssistant) : null;
            sources.Add(new ManufacturerDriverSource(string.Join(" · ", amd),
                Strings.Drv_AMDAutoDetectIdentifica, AmdSupport, installer, "AMD", ManufacturerDriverState.Assistant));
        }

        sources.AddRange(SupportSources(hardware));
        return new ManufacturerDriverSearch(sources, ToInventory(hardware), incomplete);
    }

    private static async Task<(IReadOnlyList<ManufacturerDriverSource> Sources, bool Incomplete)> ReadNvidiaAsync(IReadOnlyList<GraphicsAdapter> adapters)
    {
        if (!IsWindowsX64 || !adapters.Any(IsGeForce))
            return (adapters.Select(gpu => NvidiaSite(gpu, Strings.Drv_NVIDIAConsulteCatalogoOficial)).ToArray(), false);

        string xml = await OfficialDriverInstaller.GetMetadataAsync(NvidiaProducts).ConfigureAwait(false);
        var products = XDocument.Parse(xml).Descendants("LookupValue")
            .Where(value => value.Element("Name") != null)
            .ToLookup(value => NvidiaModelName(value.Element("Name")!.Value), value => (string?)value.Element("Value"),
                StringComparer.OrdinalIgnoreCase);
        if (products.Count == 0) throw new InvalidOperationException(Strings.Drv_CatalogoModelosNVIDIAEsta);

        var results = new List<ManufacturerDriverSource>(adapters.Count);
        bool incomplete = false;
        foreach (var gpu in adapters)
        {
            var ids = products[NvidiaModelName(gpu.Name)].Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToArray();
            if (!IsGeForce(gpu) || ids.Length != 1 || !int.TryParse(ids[0], NumberStyles.None, CultureInfo.InvariantCulture, out int productId) || productId <= 0)
            {
                results.Add(NvidiaSite(gpu, Strings.Drv_NVIDIAConsulteCatalogoOficial));
                continue;
            }

            try { results.Add(await ReadNvidiaReleaseAsync(gpu, productId).ConfigureAwait(false)); }
            catch (Exception ex)
            {
                incomplete = true;
                Log.Warn($"Driver de {gpu.Name}: {ex.Message}");
                results.Add(new(gpu.Name, Strings.Drv_ConsultaNVIDIAFalhouAbra, NvidiaSupport,
                    Manufacturer: "NVIDIA", State: ManufacturerDriverState.Unavailable));
            }
        }
        return (results, incomplete);
    }

    private static async Task<ManufacturerDriverSource> ReadNvidiaReleaseAsync(GraphicsAdapter gpu, int productId)
    {
        int osId = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 135 : 57;
        var request = new Uri(FormattableString.Invariant($"{NvidiaLookup}?func=DriverManualLookup&pfid={productId}&osID={osId}&dch=1&isWHQL=1&beta=0&dltype=1&languageCode=1033&numberOfResults=1"));
        string json = await OfficialDriverInstaller.GetMetadataAsync(request).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var rows = document.RootElement.GetProperty("IDS");
        foreach (var row in rows.EnumerateArray())
        {
            var item = row.GetProperty("downloadInfo");
            string? version = ReadJsonValue(item, "Version");
            if (ReadJsonValue(item, "IsWHQL") != "1" || !Version.TryParse(version, out var release) || release.Build != -1 ||
                !int.TryParse(ReadJsonValue(item, "ID"), NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0 ||
                !Uri.TryCreate(ReadJsonValue(item, "DownloadURL"), UriKind.Absolute, out var download) ||
                !OfficialDriverInstaller.IsOfficialDownload(DriverPublisher.Nvidia, download) ||
                !download.AbsolutePath.StartsWith($"/Windows/{version}/", StringComparison.OrdinalIgnoreCase)) continue;

            var current = NvidiaInstalledRelease(gpu.DriverVersion);
            string currentText = current == null ? Strings.Drv_VersaoInstaladaIndisponivel : string.Format(Strings.Drv_Instalada, current.Major, current.Minor);
            string name = Uri.UnescapeDataString(ReadJsonValue(item, "Name") ?? Strings.Drv_DriverNVIDIA);
            string details = string.Format(Strings.Drv_WHQLDisponivel, name, currentText, version);
            if (current == release) details += Strings.Drv_VersaoAtual;
            if (current > release) details += Strings.Drv_VersaoInstaladaMaisRecente;

            var support = new Uri($"https://www.nvidia.com/en-us/drivers/details/{id}/");
            var package = current == null || current < release
                ? new ManufacturerDriverPackage($"{name} {version}", DriverPublisher.Nvidia, download,
                    InstalledVersion: current == null ? null : FormattableString.Invariant($"{current.Major}.{current.Minor:00}"),
                    Target: new(DriverPackageKind.NvidiaGraphics, gpu.InstanceId, version!))
                : null;
            return new ManufacturerDriverSource(gpu.Name, details, support, package, "NVIDIA",
                package != null ? ManufacturerDriverState.PackageAvailable : ManufacturerDriverState.Current);
        }

        return NvidiaSite(gpu, Strings.Drv_NVIDIANaoRetornouPacote);
    }

    private static string? ReadJsonValue(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static ManufacturerDriverSource NvidiaSite(GraphicsAdapter gpu, string details) => new(gpu.Name, details, NvidiaSupport, Manufacturer: "NVIDIA");

    internal static InstalledDriverInventory ToInventory(DriverHardware hardware) => new(
        hardware.Devices.Select(device => InstalledEntry(device, DriverSupportRouting.Computer(hardware.ComputerManufacturer, hardware.ComputerModel),
            DriverSupportRouting.Board(hardware.BoardManufacturer))).OrderBy(entry => entry.Group).ThenBy(entry => entry.Name).ToArray(),
        hardware.Incomplete);

    private static InstalledDriverEntry InstalledEntry(InstalledDeviceDriver device, Uri? computerSupport, Uri? boardSupport)
    {
        var group = DriverCenter.GroupFor(device.DeviceClass);
        var support = DriverSupportRouting.Device(device.Provider.Length > 0 ? device.Provider : device.DeviceManufacturer,
            device.HardwareId ?? device.InstanceId, computerSupport, boardSupport);
        return new InstalledDriverEntry(device.Name, DriverCenter.GroupTitle(group), device.Provider, device.Version, device.InfName,
            device.DriverDate, device.HardwareId, support, device.InstanceId, device.ProblemCode, group);
    }

    private static bool IsWindowsX64 => OperatingSystem.IsWindowsVersionAtLeast(10) && RuntimeInformation.OSArchitecture == Architecture.X64;

    private static bool IsGeForce(GraphicsAdapter gpu) => NvidiaModelName(gpu.Name).StartsWith("GeForce ", StringComparison.OrdinalIgnoreCase);

    private static string NvidiaModelName(string name)
    {
        name = name.Trim();
        return name.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase) ? name[7..].TrimStart() : name;
    }

    internal static Version? NvidiaInstalledRelease(string? windowsVersion)
    {
        if (!Version.TryParse(windowsVersion, out var version) || version.Build < 0 || version.Revision is < 0 or > 9999) return null;
        int release = (version.Build % 10) * 10000 + version.Revision;
        return new Version(release / 100, release % 100);
    }

    private static ManufacturerDriverSource AmdAssistant(DriverHardware hardware) => new(
        string.Join(" · ", hardware.Graphics.Where(gpu => gpu.PciVendor == "1002").Select(gpu => gpu.Name)
            .Concat(hardware.RyzenProcessor == null ? [] : new[] { Strings.Drv_ChipsetRyzen })),
        Strings.Drv_AMDAutoDetectIdentifica, AmdSupport,
        IsWindowsX64 ? new("AMD Auto-Detect", DriverPublisher.Amd, null, Strings.DrvC_DownloadAssistant) : null,
        "AMD", ManufacturerDriverState.Assistant);

    private static IEnumerable<ManufacturerDriverSource> SupportSources(DriverHardware hardware)
    {
        var computer = DriverSupportRouting.Computer(hardware.ComputerManufacturer, hardware.ComputerModel);
        var board = DriverSupportRouting.Board(hardware.BoardManufacturer);
        if (computer != null && computer != board)
            yield return new(hardware.ComputerModel ?? Strings.DrvC_ComputerSupport, Strings.DrvC_OemSupport,
                computer, Manufacturer: DriverSupportRouting.Brand(computer));
        if (board != null)
            yield return new(hardware.BoardModel ?? Strings.DrvC_MotherboardChipset, Strings.DrvC_BoardSupport,
                board, Manufacturer: DriverSupportRouting.Brand(board));
        if (hardware.HasIntel)
            yield return new(Strings.Drv_DispositivosIntel, Strings.DrvC_IntelSupport, IntelSupport,
                Manufacturer: "Intel", State: ManufacturerDriverState.Assistant);
        var peripheral = hardware.Devices.Select(device => new
        {
            Device = device,
            Url = DriverSupportRouting.Device(device.Provider.Length > 0 ? device.Provider : device.DeviceManufacturer,
                device.HardwareId ?? device.InstanceId, computer, board)
        }).Where(item => item.Url != null && item.Url != board && item.Url != computer &&
            !item.Url.Host.EndsWith("nvidia.com", StringComparison.OrdinalIgnoreCase) &&
            !item.Url.Host.EndsWith("amd.com", StringComparison.OrdinalIgnoreCase) &&
            !item.Url.Host.EndsWith("intel.com", StringComparison.OrdinalIgnoreCase)).GroupBy(item => item.Url);
        foreach (var group in peripheral)
            yield return new(string.Join(" · ", group.Select(item => item.Device.Name).Distinct().Take(3)),
                Strings.DrvC_OfficialSupport, group.Key, Manufacturer: DriverSupportRouting.Brand(group.Key!));
    }
}
