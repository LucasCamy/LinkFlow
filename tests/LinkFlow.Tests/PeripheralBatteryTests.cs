using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;

namespace LinkFlow.Tests;

public class PeripheralBatteryTests
{
    [Fact]
    public void SleepingReceiverNeverShowsOldDataAsLive()
    {
        var at = DateTimeOffset.UnixEpoch;
        var live = new PeripheralBattery("G502 X", 15, BatteryState.OnBattery);
        var cached = PeripheralBatteryReader.Unavailable(live, at, at.AddMinutes(1));
        var item = new BatteryPanelViewModel.Item(cached);
        Assert.Equal("15%", item.Value);
        Assert.True(item.IsStale);
        Assert.False(item.IsLow);
        Assert.False(item.IsCharging);
        Assert.Null(PeripheralBatteryReader.Unavailable(live, at, at.AddMinutes(5)).Percent);
        Assert.Null(PeripheralBatteryReader.Unavailable(live, at, at.AddMinutes(-1)).Percent);
    }

    [Theory]
    [InlineData("G915 X LIGHTSPEED TKL", "56080000", 86)]
    [InlineData("G502 X LIGHTSPEED", "4C080000", 76)]
    public void UnifiedBatteryReadsStateOfCharge(string name, string payload, int expected)
    {
        var b = PeripheralBattery.Unified(name, Convert.FromHexString(payload));
        Assert.Equal(new PeripheralBattery(name, expected, BatteryState.OnBattery), b);
    }

    [Fact]
    public void UnifiedBatteryChecksStatusAndBounds()
    {
        Assert.Null(PeripheralBattery.Unified("G", [80, 1]));
        Assert.Null(PeripheralBattery.Unified("G", [255, 8, 0]));
        Assert.Equal(BatteryState.Charging, PeripheralBattery.Unified("G", [15, 2, 2])!.State);
        Assert.Equal(BatteryState.Full, PeripheralBattery.Unified("G", [100, 8, 3])!.State);
        Assert.Equal(BatteryState.Unknown, PeripheralBattery.Unified("G", [0, 1, 4])!.State);
    }

    [Theory]
    [InlineData(0x0CE6, "DualSense", 0x02, 25, false)]
    [InlineData(0x0DF2, "DualSense Edge", 0x12, 25, true)]
    [InlineData(0x0DF2, "DualSense Edge", 0x0A, 100, false)]
    public void DualSenseUsesDifferentOffsetsForUsbAndBluetooth(int pid, string name, byte status, int expected, bool charging)
    {
        foreach (bool bluetooth in new[] { true, false })
        {
            byte[] report = new byte[bluetooth ? 78 : 64];
            report[0] = bluetooth ? (byte)0x31 : (byte)1;
            report[bluetooth ? 54 : 53] = status;
            var b = PeripheralBattery.Controller(0x054C, pid, report);
            Assert.Equal(new PeripheralBattery(name, expected, charging ? BatteryState.Charging : BatteryState.OnBattery, true), b);
        }
    }

    [Fact]
    public void ControllerIgnoresWrongDeviceBasicReportsAndErrors()
    {
        byte[] report = new byte[78];
        report[0] = 1;
        Assert.Null(PeripheralBattery.Controller(0x054C, 0x0CE6, report));
        report[0] = 0x31;
        Assert.Null(PeripheralBattery.Controller(0x054C, 0x1234, report));
        Assert.Null(PeripheralBattery.Controller(0x054C, 0x0CE6, report[..54]));
        report[54] = 0xF0;
        Assert.Null(PeripheralBattery.Controller(0x054C, 0x0CE6, report));
        report[54] = 0x2A;
        Assert.Equal(BatteryState.Full, PeripheralBattery.Controller(0x054C, 0x0CE6, report)!.State);
    }

    [Fact]
    public void Sn30ProDecodesEnhancedAndStandardReports()
    {
        byte[] report = new byte[32];
        report[0] = 4;
        report[14] = 10;
        var low = PeripheralBattery.Controller(0x2DC8, 0x6101, report)!;
        Assert.Equal(10, low.Percent);
        Assert.True(new BatteryPanelViewModel.Item(low).IsLow);
        report[14] |= 128;
        Assert.Equal(BatteryState.Charging, PeripheralBattery.Controller(0x2DC8, 0x6101, report)!.State);
        report[14] = 127;
        Assert.Null(PeripheralBattery.Controller(0x2DC8, 0x6101, report));
        report[0] = 6;
        report[1] = 68;
        Assert.Equal(68, PeripheralBattery.Controller(0x2DC8, 0x6101, report)!.Percent);
    }

    [Fact]
    public void ProXPreservesBaselineAcrossObservedPauseAndCanIncrease()
    {
        var headset = new ProXBattery();
        Assert.Equal(16, headset.Update(3650, 1, 0)!.Percent);
        Assert.Equal(16, headset.Update(3727, 3, 2000)!.Percent);
        var paused = headset.Update(3766, 3, 46450)!;
        Assert.Equal(16, paused.Percent);
        Assert.True(paused.Estimated);
        Assert.Equal(20, headset.Update(4001, 3, 76450)!.Percent);
        Assert.Equal(100, headset.Update(4250, 7, 106450)!.Percent);
        Assert.Null(headset.Update(3750, 3, 136450)!.Percent);
    }

    [Fact]
    public void ProXNeverInventsPercentWithoutReference()
    {
        var headset = new ProXBattery();
        var cold = headset.Update(3766, 3, 0)!;
        Assert.Equal(BatteryState.Charging, cold.State);
        Assert.Equal(3766, cold.Millivolts);
        Assert.Equal("—", new BatteryPanelViewModel.Item(cold).Value);
        Assert.Null(headset.Update(3250, 1, 5000)!.Percent);
        Assert.Equal(17, headset.Update(3654, 1, 6000)!.Percent);
        Assert.Null(headset.Update(4200, 3, 7000)!.Percent);
        Assert.Null(headset.Update(3750, 3, 307001)!.Percent);
        Assert.Null(headset.Update(3100, 1, 308000)!.Percent);
    }

    [Fact]
    public void ProXRejectsInvalidSamplesAndResetsAfterDisconnect()
    {
        var headset = new ProXBattery();
        headset.Update(3650, 1, 5000);
        Assert.Null(headset.Update(4000, 1, 4000));
        Assert.Null(headset.Update(0, 1, 6000));
        Assert.Null(headset.Update(4500, 3, 7000));
        Assert.Equal(16, headset.Update(3750, 3, 8000)!.Percent);
        Assert.Null(headset.Update(3750, 15, 9000));
        Assert.Null(headset.Update(3750, 3, 10000)!.Percent);
        Assert.Equal(30, headset.Update(3707, 1, 11000)!.Percent);
        Assert.Equal(30, headset.Update(3750, 3, 12000)!.Percent);
    }
}
