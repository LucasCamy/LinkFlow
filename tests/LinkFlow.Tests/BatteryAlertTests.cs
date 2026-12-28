using System.IO;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;

namespace LinkFlow.Tests;

public sealed class BatteryAlertTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "LinkFlow-alerts-" + Guid.NewGuid().ToString("N"));
    private UiSettingsService Settings() => new(Path.Combine(_directory, "ui.json"));

    public BatteryAlertTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, true);

    private static PeripheralBattery Mouse(int percent) => new("G502 X", percent, BatteryState.OnBattery);

    [Fact]
    public async Task TenPercentReplacesLegacyDefaultsAndExplicitChoicesSurviveRestart()
    {
        File.WriteAllText(Path.Combine(_directory, "ui.json"), """
            {"alertNotifications":false,"batteryAlerts":{
              "old":{"name":"Mouse","threshold":20},
              "off":{"name":"Keyboard","threshold":0},
              "custom":{"name":"Headset","threshold":13}
            }}
            """);
        var settings = Settings();
        using var vm = new BatteryPanelViewModel();
        vm.AttachSettings(settings);
        var mouse = new PeripheralBattery("Mouse", 11, BatteryState.OnBattery) { DeviceId = "old" };
        vm.Show([mouse, new("Pad", 10, BatteryState.OnBattery)], "");
        Assert.False(vm.Items[0].IsLow);
        Assert.True(vm.Items[1].IsLow);
        Assert.Equal(10, vm.AlertOptions.Single(o => o.Name == "Mouse").Threshold);
        Assert.Equal(10, vm.AlertOptions.Single(o => o.Name == "Pad").Threshold);
        Assert.Equal(0, vm.AlertOptions.Single(o => o.Name == "Keyboard").Threshold);
        Assert.Equal(13, vm.AlertOptions.Single(o => o.Name == "Headset").Threshold);
        Assert.Equal(10, new BatteryAlertPreference("invalid", 150).Limit);
        vm.AlertOptions.Single(o => o.Name == "Mouse").Threshold = 20;
        Assert.True(await settings.StopAndFlushAsync());
        var restored = Settings();
        Assert.False(restored.Current.AlertNotifications);
        Assert.Equal(20, restored.Current.BatteryAlerts!["old"].Limit);
        Assert.Equal(10, restored.Current.BatteryAlerts["Pad"].Limit);
        Assert.True(await restored.StopAndFlushAsync());
    }

    [Fact]
    public void WarnsOnceAtOrBelowThresholdAndRearmsAfterRecovery()
    {
        var policy = new BatteryAlertPolicy();
        bool Warn(int percent) => policy.ShouldNotify(Mouse(percent), 25, true);
        Assert.False(Warn(26));
        Assert.True(Warn(25));
        Assert.False(Warn(20));
        Assert.False(Warn(27));
        Assert.False(Warn(25));
        Assert.False(Warn(30));
        Assert.True(Warn(19));
        Assert.False(policy.ShouldNotify(Mouse(100) with { State = BatteryState.Full }, 25, true));
        Assert.True(Warn(0));
    }

    [Fact]
    public void InvalidStaleChargingAndDisabledNeverAlert()
    {
        var policy = new BatteryAlertPolicy();
        var low = Mouse(5);
        Assert.False(policy.ShouldNotify(low with { Percent = null }, 20, true));
        Assert.False(policy.ShouldNotify(low with { Percent = -1 }, 20, true));
        Assert.False(policy.ShouldNotify(low with { LastSeen = DateTimeOffset.Now }, 20, true));
        Assert.False(policy.ShouldNotify(low with { State = BatteryState.Unknown }, 20, true));
        Assert.False(policy.ShouldNotify(low with { State = BatteryState.Charging }, 20, true));
        Assert.False(policy.ShouldNotify(Mouse(0), 0, true));
        Assert.False(policy.ShouldNotify(low, 20, false));
        Assert.True(policy.ShouldNotify(low, 20, true));
        Assert.False(policy.ShouldNotify(Mouse(85) with { LastSeen = DateTimeOffset.Now }, 20, true));
        Assert.False(policy.ShouldNotify(low, 20, true));
    }

    [Fact]
    public async Task DeviceLimitsSurviveRestartAndWorkOfflineEvenForIdenticalModels()
    {
        string first = PeripheralBatteryReader.DeviceKey("hid-one", "G502 X");
        string second = PeripheralBatteryReader.DeviceKey("hid-two", "G502 X");
        Assert.Equal(first, PeripheralBatteryReader.DeviceKey("HID-ONE", "G502 X"));
        var a = Mouse(35) with { DeviceId = first };
        var b = Mouse(35) with { DeviceId = second };
        var settings = Settings();
        using var vm = new BatteryPanelViewModel();
        vm.AttachSettings(settings);
        vm.Show([a, b], "ok");
        Assert.Equal(2, vm.AlertOptions.Count);
        var label = vm.Items[0].Name;
        Assert.NotEqual(label, vm.Items[1].Name);
        vm.AlertOptions.Single(o => o.Name == label).Threshold = 40;
        vm.AlertOptions.Single(o => o.Name != label).Threshold = 0;
        Assert.True(vm.Items[0].IsLow);
        Assert.False(vm.Items[1].IsLow);
        Assert.True(await settings.StopAndFlushAsync());

        var restored = Settings();
        using var next = new BatteryPanelViewModel();
        next.AttachSettings(restored);
        Assert.Empty(next.Items);
        Assert.Equal(40, next.AlertOptions.Single(o => o.Name == label).Threshold);
        Assert.Equal(0, next.AlertOptions.Single(o => o.Name != label).Threshold);
        var notices = new List<string>();
        next.LowBattery += (_, text) => notices.Add(text);
        next.Show([b with { Percent = 1 }, a], "ok");
        Assert.Contains(label, Assert.Single(notices));
        next.Show([], "offline");
        next.Show([a, b], "ok");
        Assert.Single(notices);
        Assert.True(await restored.StopAndFlushAsync());
    }

    [Fact]
    public async Task SettingsAndBatchingApplyWithoutRestart()
    {
        var settings = Settings();
        using var panel = new BatteryPanelViewModel();
        panel.AttachSettings(settings);
        var notices = new List<string>();
        panel.LowBattery += (_, text) => notices.Add(text);
        PeripheralBattery[] devices = [Mouse(10), new("DualSense", 5, BatteryState.OnBattery, true)];
        settings.Update(s => s.AlertNotifications = false);
        panel.Show(devices, "off");
        Assert.Empty(notices);
        settings.Update(s => s.AlertNotifications = true);
        panel.Show(devices, "on");
        var notification = Assert.Single(notices);
        Assert.Contains("G502 X 10%", notification);
        Assert.Contains("DualSense ≈5%", notification);
        panel.Show(devices, "refresh");
        Assert.Single(notices);
        var mouse = panel.AlertOptions.Single(o => o.Name == "G502 X");
        mouse.Threshold = 0;
        panel.Show(devices, "off");
        Assert.False(panel.Items[0].IsLow);
        Assert.Single(notices);
        mouse.Threshold = 10;
        panel.Show(devices, "on");
        Assert.Equal(2, notices.Count);
        Assert.DoesNotContain("DualSense", notices[1]);
        Assert.True(await settings.StopAndFlushAsync());
    }
}
