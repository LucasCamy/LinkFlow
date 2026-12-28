using System.IO;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;

namespace LinkFlow.Tests;

public sealed class Pro3DockEstimatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"LinkFlow-pro3-{Guid.NewGuid():N}");
    private string History => Path.Combine(_dir, "history.json");
    private static readonly DateTimeOffset Epoch = new(2026, 12, 28, 17, 43, 0, TimeSpan.Zero);

    public Pro3DockEstimatorTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static PeripheralBattery Read(Pro3DockEstimator estimator, double seconds, int percent,
        bool docked = true, string id = "A") =>
        estimator.Update(new PeripheralBattery("8BitDo Pro 3", percent,
            docked ? BatteryState.ReceiverOnly : BatteryState.OnBattery, Estimated: true)
            { DeviceId = id }, Epoch.AddSeconds(seconds));

    private static void Cycle(Pro3DockEstimator estimator, int start, int end, int minutes, int at = 0, string id = "A")
    {
        Read(estimator, at - 5, start, false, id);
        for (int m = 0; m < minutes; m++) Read(estimator, at + 60 * m, start, true, id);
        int off = at + minutes * 60;
        foreach (int seconds in new[] { 0, 30, 60, 90, 120 }) Read(estimator, off + seconds, end, false, id);
    }

    [Fact]
    public void ChargeSlowsNearTheEndAndNeverClaimsFullWithoutAReading()
    {
        var estimator = new Pro3DockEstimator(History);
        var initial = Read(estimator, 0, 75);
        Assert.Equal(BatteryState.DockEstimate, initial.State);
        Assert.True(initial.Estimated);
        Assert.Equal(75, initial.Percent);
        Assert.Equal(80, Read(estimator, 600, 75).Percent);
        Assert.Equal(85, Read(estimator, 1800, 75).Percent);
        Assert.Equal(99, Read(estimator, 24 * 3600, 75).Percent);
        Assert.Equal(100, Read(estimator, 24 * 3600 + 10, 100, false).Percent);
        Assert.Equal(100, Read(estimator, 24 * 3600 + 20, 100).Percent);
    }

    [Fact]
    public void ProjectionDoesNotNotifyOrRearmAndStopsOnRemoval()
    {
        var estimator = new Pro3DockEstimator(History);
        var policy = new BatteryAlertPolicy();
        var low = Read(estimator, 0, 7, false);
        Assert.True(policy.ShouldNotify(low, 10, true));
        var initial = Read(estimator, 10, 7);
        var item = new BatteryPanelViewModel.Item(initial);
        Assert.Equal("≈7%", item.Value);
        Assert.NotNull(item.DockHint);
        Assert.True(item.IsCharging);
        Assert.False(item.IsStale);
        Assert.False(item.IsLow);
        Assert.False(new BatteryAlertPolicy().ShouldNotify(initial, 10, true));
        var higher = Read(estimator, 2410, 7);
        Assert.Equal(27, higher.Percent);
        Assert.False(policy.ShouldNotify(higher, 10, true));
        var live = Read(estimator, 2415, 9, false);
        Assert.Equal(9, live.Percent);
        Assert.Null(new BatteryPanelViewModel.Item(live).DockHint);
        Assert.False(policy.ShouldNotify(live, 10, true));
    }

    [Fact]
    public void RecordedSessionLearnsFromSettledReadingsNotTheInitialSpike()
    {
        var estimator = new Pro3DockEstimator(History);
        Read(estimator, -3, 74, false);
        for (int t = 0; t < 250; t += 10) Read(estimator, t, 74);
        Assert.Equal(83, Read(estimator, 250, 83, false).Percent);
        Read(estimator, 253, 82, false);
        Read(estimator, 275, 82, false);
        Read(estimator, 280, 80, false);
        Read(estimator, 285, 81, false);
        Read(estimator, 295, 80, false);
        Read(estimator, 305, 81, false);
        Read(estimator, 315, 80, false);
        var next = Read(estimator, 320, 74);
        Assert.Equal(1, next.DockCycles);
        Assert.Equal(79, Read(estimator, 800, 74).Percent);
        // Mesmo perfil de receptor, mas sem observações acima de 80%.
        Read(estimator, 805, 80, false);
        Read(estimator, 810, 80);
        Assert.Equal(85, Read(estimator, 2010, 80).Percent);
    }

    [Fact]
    public void EachHubPortKeepsItsOwnCurveAndRestoresTheDockAnchor()
    {
        var estimator = new Pro3DockEstimator(History);
        Cycle(estimator, 20, 40, 20);
        Cycle(estimator, 20, 40, 80, id: "B");
        Read(estimator, 6000, 20);
        Read(estimator, 6000, 20, id: "B");
        var restarted = new Pro3DockEstimator(History);
        var fast = Read(restarted, 7200, 20);
        var slow = Read(restarted, 7200, 20, id: "B");
        Assert.Equal(35, fast.Percent);
        Assert.Equal(26, slow.Percent);
        Assert.Equal(1, fast.DockCycles);
        Assert.Equal(1, slow.DockCycles);
        Assert.NotEqual(new BatteryPanelViewModel.Item(fast).DockHint,
            new BatteryPanelViewModel.Item(Read(restarted, 7200, 20, id: "C")).DockHint);
        Assert.DoesNotContain("8BitDo", File.ReadAllText(History));
    }

    [Theory]
    [InlineData(20, 22, 10)]
    [InlineData(20, 10, 10)]
    [InlineData(40, 100, 180)]
    [InlineData(40, 60, 3)]
    [InlineData(40, 50, 300)]
    [InlineData(60, 63, 2)]
    public void BadShortOrSaturatedCyclesDoNotTrain(int from, int to, int minutes)
    {
        var estimator = new Pro3DockEstimator(History);
        Cycle(estimator, from, to, minutes);
        Assert.Equal(0, Read(estimator, minutes * 60 + 130, to).DockCycles);
    }

    [Fact]
    public void IncompleteSessionsCannotTrainOrFeedBackTheirProjection()
    {
        var estimator = new Pro3DockEstimator(History);
        var first = Read(estimator, 0, 60);
        Assert.Same(first, estimator.Update(first, Epoch.AddMinutes(5)));
        for (int t = 30; t < 600; t += 30) Read(estimator, t, 60);
        foreach (int t in new[] { 600, 650, 670, 690 }) Read(estimator, t, 68, false);
        Assert.Equal(0, Read(estimator, 700, 68).DockCycles);
        Read(estimator, 760, 68);
        // Long interruption, then a different frozen report, then a clock rollback.
        Assert.Equal(73, Read(estimator, 1300, 68).Percent);
        Assert.Equal(70, Read(estimator, 1310, 70).Percent);
        Assert.Equal(70, Read(estimator, 1200, 70).Percent);
        for (int t = 1260; t < 1800; t += 60) Read(estimator, t, 70);
        foreach (int t in new[] { 1800, 1850, 1870, 1890 }) Read(estimator, t, 78, false);
        Assert.Equal(0, Read(estimator, 1900, 78).DockCycles);
    }

    [Fact]
    public void UnknownAndStalePacketsAreNeverExtrapolated()
    {
        var estimator = new Pro3DockEstimator(History);
        var pad = PeripheralBattery.Pro3Receiver(0x3109, 64, "8BitDo Pro 3 Receiver")!;
        foreach (var sample in new[] { pad, pad with { Estimated = true, Percent = 101 },
            pad with { Estimated = true, Percent = 65, LastSeen = Epoch },
            pad with { Percent = 65 }, pad with { Estimated = true, Percent = 65, State = BatteryState.Unknown } })
            Assert.Same(sample, estimator.Update(sample, Epoch));
        Assert.False(File.Exists(History));
    }

    [Fact]
    public void LimitsHistoryAndDiscardsInvalidImportedData()
    {
        File.WriteAllText(History, """
            {"A":{"cycles":[null,{"from":65,"to":75,"minutes":0}],"dock":{"level":-1}},"B":null}
            """);
        var estimator = new Pro3DockEstimator(History);
        for (int i = 0; i < 15; i++) Cycle(estimator, 30, 40, 20, at: i * 1500);
        Assert.Equal(12, Read(new Pro3DockEstimator(History), 23000, 20).DockCycles);
    }
}
