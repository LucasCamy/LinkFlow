using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;

namespace LinkFlow.Tests;

public class BatteryDetailsTests
{
    [Fact]
    public void Pro3CountsOneGamepadAndOneReceiverWithoutTreatingEitherAsFull()
    {
        const string receiver = "8BitDo Pro 3 Receiver";
        var pad = PeripheralBattery.Pro3Receiver(0x310B, 64, receiver)!;
        var other = PeripheralBattery.Pro3Receiver(0x3109, 64, receiver)!;
        Assert.Equal("8BitDo Pro 3", pad.Name);
        Assert.Equal(BatteryState.ReceiverOnly, other.State);
        Assert.Equal(BatteryState.Connected, pad.State);
        Assert.Null(PeripheralBattery.Controller(0x2DC8, 0x310B, new byte[15]));
        Assert.Null(PeripheralBattery.Pro3Receiver(0x310B, 64, "8BitDo Ultimate 2 Wireless"));
        Assert.Null(PeripheralBattery.Pro3Receiver(0x3109, 64, null));
        foreach (int size in new[] { 3, 8, 9, 15 })
            Assert.Null(PeripheralBattery.Pro3Receiver(0x310B, size, receiver));

        using var panel = new BatteryPanelViewModel();
        panel.Show([pad with { DeviceId = "A" }, other with { DeviceId = "B" }], "");
        Assert.Equal(2, panel.Items.Count);
        Assert.Empty(panel.AlertOptions);
        Assert.NotEqual(panel.Items[0].Name, panel.Items[1].Name);
        Assert.NotEqual(panel.Items[0].Detail, panel.Items[1].Detail);
        Assert.All(panel.Items, item =>
        {
            Assert.False(item.HasLevel);
            Assert.False(item.IsLow);
            Assert.DoesNotContain("%", item.Value);
        });
    }

    private static byte[] ReceiverReport(byte battery, byte status = 0)
    {
        var report = new byte[64];
        new byte[] { 2, 4, 4, 0, 3, 0, 24, 0 }.CopyTo(report, 0);
        report[22] = 128;
        report[40] = status;
        report[41] = battery;
        return report;
    }

    [Theory]
    [InlineData(66, 73)]
    [InlineData(67, 74)]
    [InlineData(88, 98)]
    [InlineData(89, 99)]
    [InlineData(90, 100)]
    [InlineData(0, 0)]
    public void Pro3ReceiverScalesEstimatedLevelAndSeparatesChargeBit(byte raw, int percent)
    {
        var pad = PeripheralBattery.Pro3Receiver(0x310B, 64, "8BitDo Pro 3 Receiver")!;
        var live = pad.Pro3Status(ReceiverReport(raw))!;
        Assert.True(live.Estimated);
        Assert.Equal(percent, live.Percent);
        Assert.Equal(BatteryState.OnBattery, live.State);
        var charging = pad.Pro3Status(ReceiverReport((byte)(raw | 128)))!;
        Assert.Equal(percent, charging.Percent);
        Assert.Equal(BatteryState.Charging, charging.State);
        Assert.False(new BatteryPanelViewModel.Item(charging).IsLow);
    }

    [Fact]
    public void Pro3RejectsTruncatedEmptyForeignAndInvalidReplies()
    {
        var pad = PeripheralBattery.Pro3Receiver(0x310B, 64, "8BitDo Pro 3 Receiver")!;
        var report = ReceiverReport(66);
        Assert.Null(pad.Pro3Status(report[..42]));
        foreach (int offset in Enumerable.Range(0, 8))
        {
            var foreign = ReceiverReport(66);
            foreign[offset] ^= 1;
            Assert.Null(pad.Pro3Status(foreign));
        }
        report.AsSpan(18).Clear();
        Assert.Null(pad.Pro3Status(report));
        Assert.Null(pad.Pro3Status(ReceiverReport(101)));
        Assert.Null(pad.Pro3Status(ReceiverReport(255)));
    }

    [Fact]
    public void Pro3DockedSamplesStayStaleAndCannotFireOrRearmAlerts()
    {
        var idle = PeripheralBattery.Pro3Receiver(0x3109, 64, "8BitDo Pro 3 Receiver")!;
        Assert.Null(idle.Pro3Status(ReceiverReport(66, 9)));
        Assert.Null(idle.Pro3Status(ReceiverReport(194)));
        var docked = idle.Pro3Status(ReceiverReport(194, 9))!;
        Assert.Equal(73, docked.Percent);
        Assert.Equal(98, idle.Pro3Status(ReceiverReport(216, 9))!.Percent);
        var policy = new BatteryAlertPolicy();
        var low = new PeripheralBattery(idle.Name, 10, BatteryState.OnBattery);
        Assert.True(policy.ShouldNotify(low, 10, true));
        Assert.False(policy.ShouldNotify(docked, 10, true));
        Assert.False(policy.ShouldNotify(low, 10, true));
        var item = new BatteryPanelViewModel.Item(docked with { Percent = 4 });
        Assert.True(item.IsStale);
        Assert.False(item.IsCharging);
        Assert.False(item.IsLow);
        Assert.DoesNotContain(":", item.Detail);
    }

    [Fact]
    public void Pro3ReceiversKeepIndividualLimitsWhenOneIsDocked()
    {
        var active = PeripheralBattery.Pro3Receiver(0x310B, 64, "8BitDo Pro 3 Receiver")!;
        var first = active.Pro3Status(ReceiverReport(9))! with { Name = "8BitDo Pro 3 · USB #3", DeviceId = "A" };
        var second = first with { Name = "8BitDo Pro 3 · USB #4", DeviceId = "B" };
        using var panel = new BatteryPanelViewModel();
        panel.Show([first, second], "");
        panel.AlertOptions.Single(o => o.Name == second.Name).Threshold = 5;
        Assert.True(panel.Items[0].IsLow);
        Assert.False(panel.Items[1].IsLow);
        panel.Show([second with { State = BatteryState.ReceiverOnly }, first], "");
        Assert.True(panel.Items[0].IsStale);
        Assert.True(panel.Items[1].IsLow);
        panel.Show([second, first], "");
        Assert.False(panel.Items[0].IsLow);
        Assert.True(panel.Items[1].IsLow);
        Assert.Equal(2, panel.AlertOptions.Count);
    }

    [Theory]
    [InlineData(32, 4)]
    [InlineData(34, 1)]
    public void Pro3UsesBatteryOnlyFromValidDirectReports(int length, byte id)
    {
        var report = new byte[length];
        report[0] = id;
        report[14] = 57;
        var b = PeripheralBattery.Controller(0x2DC8, 0x6009, report);
        Assert.Equal(new PeripheralBattery("8BitDo Pro 3", 57, BatteryState.OnBattery), b);
        report[14] |= 128;
        Assert.Equal(BatteryState.Charging, PeripheralBattery.Controller(0x2DC8, 0x6009, report)!.State);
        report[14] = 101;
        Assert.Null(PeripheralBattery.Controller(0x2DC8, 0x6009, report));
        Assert.Null(PeripheralBattery.Controller(0x2DC8, 0x6009, report[..14]));
    }

    [Fact]
    public void HeadsetShowsEstimatedUseAndNeverExposesVoltageOrClock()
    {
        var headset = new ProXBattery();
        var cold = new BatteryPanelViewModel.Item(headset.Update(3766, 3, 0)!);
        Assert.DoesNotContain("mV", cold.Detail);
        Assert.DoesNotContain("≈", cold.Detail);
        var reading = headset.Update(3650, 1, 1000)!;
        var item = new BatteryPanelViewModel.Item(reading);
        Assert.Equal("≈16%", item.Value);
        Assert.Contains("≈1 h", item.Detail);
        Assert.DoesNotContain("mV", item.Detail);
        var stale = PeripheralBatteryReader.Unavailable(reading, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(30));
        Assert.Null(stale.Runtime);
        var last = new BatteryPanelViewModel.Item(stale);
        Assert.DoesNotContain(":", last.Detail);
        Assert.DoesNotContain("≈", last.Detail);
        Assert.Null(ProXBattery.Runtime(-1));
        Assert.Null(ProXBattery.Runtime(101));
        Assert.Equal(TimeSpan.FromMinutes(42), ProXBattery.Runtime(10));
        Assert.Equal(TimeSpan.FromMinutes(1312), ProXBattery.Runtime(100));
    }

    [Fact]
    public void RuntimeUsesCompleteIntervalsAndNeverCrossesDevicesOrSessions()
    {
        var estimator = new BatteryRuntimeEstimator();
        var first = new PeripheralBattery("Pad", 23, BatteryState.OnBattery) { DeviceId = "A" };
        var second = first with { DeviceId = "B" };
        TimeSpan? Read(int minute, int percent)
        {
            List<PeripheralBattery> batch = [first with { Percent = percent }, second];
            estimator.Update(batch, minute * 60_000L);
            Assert.Null(batch[1].Runtime);
            return batch[0].Runtime;
        }
        Assert.Null(Read(0, 23));
        for (int minute = 1; minute <= 10; minute++)
            Assert.Null(Read(minute, minute < 6 ? 22 : 21));
        Assert.Equal(TimeSpan.FromMinutes(100), Read(11, 20));
        Assert.Equal(TimeSpan.FromMinutes(99), Read(12, 20));
        Assert.Null(Read(15, 20));
        Assert.Null(Read(16, 19));
        estimator.Update([], 17 * 60_000);
        Assert.Null(Read(18, 18));
    }

    [Fact]
    public void ChargingAndMissingSamplesDiscardHistory()
    {
        foreach (var state in new[] { BatteryState.Charging, BatteryState.Full, BatteryState.Unknown })
        {
            var estimator = new BatteryRuntimeEstimator();
            var b = new PeripheralBattery("Mouse", 60, BatteryState.OnBattery);
            for (int minute = 0; minute <= 12; minute++)
            {
                List<PeripheralBattery> batch = [b with
                {
                    State = minute == 6 ? state : BatteryState.OnBattery,
                    Percent = 60 - minute
                }];
                estimator.Update(batch, minute * 60_000);
                Assert.Null(batch[0].Runtime);
            }
        }
    }
}
