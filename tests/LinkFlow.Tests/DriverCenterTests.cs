using LinkFlow.App.Resources;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public sealed class DriverCenterTests
{
    private static DriverHardware EmptyHardware => new([], null, null, null, false, [], false);
    private static ManufacturerDriverPackage GpuPackage(string? instance = DriverDemoData.GpuId) => new("GeForce", DriverPublisher.Nvidia,
        new("https://download.nvidia.com/Windows/621.25/driver.exe"), InstalledVersion: "621.24",
        Target: new(DriverPackageKind.NvidiaGraphics, instance, "621.25"));

    [Fact]
    public async Task Manufacturer_failure_keeps_windows_offers_and_does_not_claim_a_complete_check()
    {
        DriverUpdate update = new(new(Guid.NewGuid(), 1), "Wi-Fi", "Intel", null, null);
        var result = await DriverCenter.SearchAsync(() => throw new InvalidOperationException("catalog unavailable"),
            () => Task.FromResult(new DriverSearchResult([update], false)));
        Assert.True(result.Incomplete);
        Assert.Equal(DriverQueryState.Unavailable, result.Manufacturers.State);
        Assert.Null(result.Manufacturers.Value);
        Assert.Equal(update, Assert.Single(result.Windows.Value!.Updates));
        Assert.Equal(DriverQueryState.Complete, result.Windows.State);
    }

    [Fact]
    public async Task Windows_failure_keeps_official_packages()
    {
        var scan = DriverDemoData.Scan();
        var result = await DriverCenter.SearchAsync(() => Task.FromResult(scan.Manufacturers.Value!),
            () => Task.FromException<DriverSearchResult>(new InvalidOperationException("Windows unavailable")));
        Assert.Equal(2, result.Manufacturers.Value!.Sources.Count(source => source.HasComparablePackage));
        Assert.Equal(DriverQueryState.Unavailable, result.Windows.State);
        Assert.True(result.Incomplete);
    }

    [Fact]
    public async Task Partial_source_preserves_results_and_its_partial_status()
    {
        var local = DriverDemoData.Local();
        var result = await DriverCenter.SearchAsync(() => Task.FromResult(local with { Incomplete = true }),
            () => Task.FromResult(new DriverSearchResult([], false)));
        Assert.True(result.Incomplete);
        Assert.Equal(DriverQueryState.Incomplete, result.Manufacturers.State);
        Assert.NotEmpty(result.Manufacturers.Value!.Installed.Entries);
    }

    [Theory]
    [InlineData("DISPLAY", (int)DriverDeviceGroup.Video)]
    [InlineData("monitor", (int)DriverDeviceGroup.Video)]
    [InlineData("SYSTEM", (int)DriverDeviceGroup.Motherboard)]
    [InlineData("NET", (int)DriverDeviceGroup.Network)]
    [InlineData("BLUETOOTH", (int)DriverDeviceGroup.Network)]
    [InlineData("MEDIA", (int)DriverDeviceGroup.Audio)]
    [InlineData("SCSIADAPTER", (int)DriverDeviceGroup.Storage)]
    [InlineData("HIDCLASS", (int)DriverDeviceGroup.Peripherals)]
    [InlineData("CAMERA", (int)DriverDeviceGroup.Peripherals)]
    [InlineData("PRINTQUEUE", (int)DriverDeviceGroup.Peripherals)]
    [InlineData("unknown", (int)DriverDeviceGroup.Other)]
    [InlineData("", (int)DriverDeviceGroup.Other)]
    public void Physical_device_classes_have_groups_and_unknown_classes_never_default_to_network(string category, int expected)
        => Assert.Equal((DriverDeviceGroup)expected, DriverCenter.GroupFor(category));

    [Theory]
    [InlineData(@"HID\VID_046D&PID_0001", true)]
    [InlineData(@"BTHENUM\DEV_0001", true)]
    [InlineData(@"BTHLEDEVICE\DEV_0001", true)]
    [InlineData(@"DISPLAY\SAM0001", true)]
    [InlineData(@"USBPRINT\Printer", true)]
    [InlineData(@"PRINTENUM\Printer", true)]
    [InlineData(@"ROOT\Virtual", false)]
    [InlineData(@"SWD\Software", false)]
    public void Inventory_includes_peripherals_but_not_software_only_instances(string id, bool physical)
        => Assert.Equal(physical, HardwareInventory.IsPhysicalDriverDevice(id));

    [Fact]
    public void Missing_signed_metadata_is_unknown_and_only_code_28_means_missing_driver()
    {
        PresentDriverDevice[] present =
        [new(@"USB\ONE", "Unknown version", "USB", null, null, 0), new(@"USB\TWO", "Missing", "USB", null, null, 28)];
        var merged = HardwareInventory.MergeDriverInventory(present, []);
        var inventory = ManufacturerDrivers.ToInventory(EmptyHardware with { Devices = merged, Incomplete = true });
        Assert.True(inventory.Incomplete);
        Assert.All(inventory.Entries, driver => Assert.Empty(driver.Version));
        Assert.False(inventory.Entries.Single(driver => driver.Name == "Unknown version").NeedsAttention);
        Assert.True(inventory.Entries.Single(driver => driver.Name == "Missing").NeedsAttention);
        Assert.Equal(Strings.DrvC_MissingDriver, inventory.Entries.Single(driver => driver.Name == "Missing").StatusText);
    }

    [Fact]
    public void Code_28_does_not_display_stale_signed_driver_metadata_as_installed()
    {
        PresentDriverDevice[] present = [new(@"USB\ONE", "Missing", "USB", null, null, 28)];
        InstalledDeviceDriver[] signed = [new("Old driver", "USB", "Vendor", "1.2", "old.inf", null, null, @"usb\one")];
        var entry = Assert.Single(HardwareInventory.MergeDriverInventory(present, signed));
        Assert.Empty(entry.Version);
        Assert.Null(entry.InfName);
        Assert.Equal(28, entry.ProblemCode);
    }

    [Fact]
    public void Inventory_joins_by_instance_identity_and_excludes_disconnected_signed_entries()
    {
        PresentDriverDevice[] present = [new(@"HID\ONE", "Receiver", "HIDCLASS", "Logitech", @"HID\VID_046D", 0)];
        InstalledDeviceDriver[] signed =
        [new("Receiver driver", "HIDCLASS", "Microsoft", "10.0", "input.inf", null, null, @"hid\one"),
         new("Disconnected", "USB", "Other", "99.0", null, null, null, @"USB\OTHER")];
        var entry = Assert.Single(HardwareInventory.MergeDriverInventory(present, signed));
        Assert.Equal("10.0", entry.Version);
        Assert.Equal("Logitech", entry.DeviceManufacturer);
        Assert.Equal(@"HID\VID_046D", entry.HardwareId);
    }

    [Fact]
    public void Filtering_preserves_versions_ids_and_accent_insensitive_category_search()
    {
        var inventory = DriverDemoData.Local().Installed;
        var audio = Assert.Single(DriverCenter.Filter(inventory, "audio", false));
        Assert.Equal(DriverDeviceGroup.Audio, audio.Group);
        Assert.Equal(audio, Assert.Single(DriverCenter.Filter(inventory, "oem42.inf", true)));
        Assert.Equal(audio, Assert.Single(DriverCenter.Filter(inventory, "VEN_10EC", false)));
        Assert.Single(DriverCenter.Filter(inventory, "28", true));
        Assert.Empty(DriverCenter.Filter(inventory, "not a device", false));
    }

    [Theory]
    [InlineData("NVIDIA", "PCI\\VEN_10DE", "www.nvidia.com")]
    [InlineData("Microsoft", "HID\\VID_046D", "support.logi.com")]
    [InlineData("Realtek", "HDAUDIO\\VEN_10EC", "www.dell.com")]
    [InlineData("Intel", "PCI\\VEN_8086", "www.dell.com")]
    [InlineData("Microsoft", "PCI\\VEN_9999", "www.dell.com")]
    [InlineData("Corsair", "USB\\VID_1B1C", "help.corsair.com")]
    public void Support_routing_separates_oem_components_and_recognized_peripherals(string provider, string id, string host)
    {
        var support = DriverSupportRouting.Device(provider, id, DriverSupportRouting.Computer("Dell Inc."), DriverSupportRouting.Board("MSI"));
        Assert.Equal(host, support!.Host);
        Assert.Equal("https", support.Scheme);
    }

    [Fact]
    public void Unknown_peripherals_are_not_redirected_to_an_unrelated_motherboard()
    {
        Assert.Null(DriverSupportRouting.Device("Unknown", @"USB\VID_FFFF", null, DriverSupportRouting.Board("ASUS")));
        Assert.Null(DriverSupportRouting.Device("Unknown", @"PCI\VEN_FFFF", null, DriverSupportRouting.Board("ASUS")));
        Assert.Null(DriverSupportRouting.Computer("To Be Filled By O.E.M."));
        Assert.Null(DriverSupportRouting.Computer("Microsoft Corporation", "Virtual Machine"));
        Assert.Equal("support.microsoft.com", DriverSupportRouting.Computer("Microsoft Corporation", "Surface Pro")!.Host);
    }

    [Fact]
    public void Detected_support_brands_are_independent_of_Microsoft_or_blank_device_manufacturers()
    {
        var hardware = EmptyHardware with
        {
            BoardManufacturer = "Micro-Star International Co., Ltd.", BoardModel = "MAG X670E TOMAHAWK WIFI",
            Devices =
            [
                new("USB Input Device", "HIDCLASS", "Microsoft", "10.0", null, null, @"HID\VID_1B1C&PID_0001", DeviceManufacturer: "Microsoft"),
                new("G915 X LIGHTSPEED TKL", "HIDCLASS", "Microsoft", "10.0", null, null, @"HID\VID_046D&PID_0001", DeviceManufacturer: "")
            ]
        };
        var sources = ManufacturerDrivers.ReadLocal(hardware).Sources;
        Assert.Contains(sources, source => source.SourceName == "Corsair" && source.SupportUrl!.Host == "help.corsair.com");
        Assert.Contains(sources, source => source.SourceName == "Logitech" && source.Device == "G915 X LIGHTSPEED TKL");
        Assert.Contains(sources, source => source.SourceName == "MSI" && source.Device == hardware.BoardModel);
        Assert.DoesNotContain(sources, source => source.SourceName == "Microsoft" || source.SourceName == source.Device);
    }

    [Fact]
    public void Assistant_and_manual_support_are_not_counted_as_comparable_updates()
    {
        var local = DriverDemoData.Local();
        Assert.DoesNotContain(local.Sources, source => source.HasComparablePackage);
        Assert.Contains(local.Sources, source => source.State == ManufacturerDriverState.Assistant);
        var scan = DriverDemoData.Scan();
        Assert.Equal(2, scan.Manufacturers.Value!.Sources.Count(source => source.HasComparablePackage));
    }

    [Fact]
    public void Nvidia_confirmation_requires_the_selected_instance_and_normalizes_windows_version()
    {
        var hardware = EmptyHardware with { Graphics = [new("Same model", "32.0.16.2125", "10DE", DriverDemoData.GpuId.ToLowerInvariant())] };
        Assert.Equal(DriverVerificationState.Confirmed, DriverCenter.Verify(GpuPackage(), hardware, null, 0));
        Assert.Equal(DriverVerificationState.Pending, DriverCenter.Verify(GpuPackage(@"PCI\OTHER_GPU"), hardware, null, 0));
        Assert.Equal(DriverVerificationState.Pending, DriverCenter.Verify(GpuPackage(null), hardware, null, 0));
        Assert.Equal("621.25", ManufacturerDrivers.NvidiaInstalledRelease("32.0.16.2125")!.ToString());
    }

    [Fact]
    public void Version_presence_does_not_hide_a_reported_device_problem()
    {
        var hardware = EmptyHardware with
        {
            Graphics = [new("GeForce", "32.0.16.2125", "10DE", DriverDemoData.GpuId)],
            Devices = [new("GeForce", "DISPLAY", "NVIDIA", "32.0.16.2125", null, null, null, DriverDemoData.GpuId, 31)]
        };
        Assert.Equal(DriverVerificationState.Pending, DriverCenter.Verify(GpuPackage(), hardware, null, 0));
    }

    [Fact]
    public void Chipset_package_version_is_not_inferred_from_individual_device_versions()
    {
        var package = new ManufacturerDriverPackage("AMD Chipset", DriverPublisher.Amd, null,
            Target: new(DriverPackageKind.AmdChipset, null, "7.02.13.148"));
        Assert.Equal(DriverVerificationState.Confirmed, DriverCenter.Verify(package, EmptyHardware, "7.2.13.148", 0));
        Assert.Equal(DriverVerificationState.Pending, DriverCenter.Verify(package, EmptyHardware, "6.10.17.152", 0));
        Assert.Equal(DriverVerificationState.Pending, DriverCenter.Verify(package, EmptyHardware, null, 0));
    }

    [Theory]
    [InlineData(0, (int)DriverVerificationState.Pending)]
    [InlineData(1, (int)DriverVerificationState.Pending)]
    [InlineData(3010, (int)DriverVerificationState.RequiresRestart)]
    public void A_launcher_exit_is_not_installation_evidence(int exitCode, int expected)
    {
        Assert.Equal((DriverVerificationState)expected, DriverCenter.Verify(GpuPackage(), EmptyHardware, null, exitCode));
        var assistant = new ManufacturerDriverPackage("AMD Auto-Detect", DriverPublisher.Amd, null);
        Assert.Equal((DriverVerificationState)expected, DriverCenter.Verify(assistant, EmptyHardware, "7.2.13.148", exitCode));
    }

    [Fact]
    public async Task Only_one_concurrent_driver_operation_can_acquire_the_gate()
    {
        var gate = new DriverOperationGate();
        var leases = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(gate.TryEnter)));
        var lease = Assert.Single(leases, item => item != null)!;
        Assert.True(gate.IsHeld);
        lease.Dispose();
        var next = gate.TryEnter();
        Assert.NotNull(next);
        lease.Dispose();
        Assert.True(gate.IsHeld);
        next.Dispose();
        Assert.False(gate.IsHeld);
    }

    [Theory]
    [InlineData("https://download.nvidia.com/Windows/test.exe", true)]
    [InlineData("https://download.nvidia.com.evil.invalid/test.exe", false)]
    [InlineData("http://download.nvidia.com/test.exe", false)]
    [InlineData("https://example.com/test.exe", false)]
    public void Official_download_restrictions_are_preserved(string url, bool allowed)
        => Assert.Equal(allowed, OfficialDriverInstaller.IsOfficialDownload(DriverPublisher.Nvidia, new(url)));

    [Fact]
    public async Task Installer_files_are_retained_until_follow_up_ends_and_the_process_has_exited()
    {
        var exit = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int released = 0;
        var session = new DriverInstallerSession("test", exit.Task, () => Interlocked.Increment(ref released));
        var cleanup = session.ReleaseDownloadAsync();
        Assert.False(cleanup.IsCompleted);
        Assert.Equal(0, released);
        exit.SetResult(0);
        await cleanup;
        Assert.Equal(1, released);
        await session.ReleaseDownloadAsync();
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task A_finished_launcher_keeps_its_files_while_verification_is_pending()
    {
        int released = 0;
        var session = new DriverInstallerSession("test", Task.FromResult<int?>(0), () => released++);
        await session.Completion;
        Assert.Equal(0, released);
        await session.ReleaseDownloadAsync();
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task Lost_process_tracking_does_not_delete_files_that_might_still_be_in_use()
    {
        int released = 0;
        var session = new DriverInstallerSession("test", Task.FromResult<int?>(null), () => released++);
        await session.ReleaseDownloadAsync();
        Assert.Equal(0, released);
    }
}
