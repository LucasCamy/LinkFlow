using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public class WindowsHealthTests
{
    private static HealthSample Sample(int seconds, int count = 180, int pid = 1, double? cpu = 20, double? ram = 30) =>
        new(DateTimeOffset.UnixEpoch.AddSeconds(seconds), cpu, ram, 100, 50, new(pid, "mtkbtsvc", count));

    [Fact]
    public void Observed_old_growth_alerts_once_while_post_update_trace_stays_quiet()
    {
        int[] seconds = [0,9,19,28,38,47,57,66,75,85,94,104,113,123,132,141,151,160,170];
        int[] old = [46726,46741,46777,46789,46819,46833,46924,46938,46949,46969,46996,47033,47081,47130,47181,47223,47234,47250,47267];
        var history = new WindowsHealthHistory();
        var alerts = seconds.SelectMany((s, i) => history.Append(Sample(s, old[i]))).ToArray();
        Assert.Equal("handles", Assert.Single(alerts).Key);
        Assert.Equal(541, history.Delta);
        var refreshed = new WindowsHealthHistory();
        foreach (var secondsAfter in Enumerable.Range(0, 61))
            Assert.Empty(refreshed.Append(Sample(secondsAfter * 5, 177 + secondsAfter % 5)));
    }

    [Fact]
    public void A_step_or_a_process_restart_is_not_a_leak()
    {
        var history = new WindowsHealthHistory();
        for (int i = 0; i < 40; i++) Assert.Empty(history.Append(Sample(i * 5, i < 10 ? 30 : 2000)));
        Assert.Empty(history.Append(Sample(200, 42, pid: 5)));
        Assert.Equal(0, history.Delta);
        Assert.Single(history.Samples);
        Assert.Empty(history.Append(Sample(205) with { Process = null }));
        Assert.Null(history.Delta);
        Assert.Single(history.Samples);
    }

    [Fact]
    public void Sustained_load_rearms_only_after_recovery_and_resets_on_sleep()
    {
        var h = new WindowsHealthHistory();
        for (int i = 0; i < 12; i++) Assert.Empty(h.Append(Sample(i * 5, cpu: 99, ram: 93)));
        Assert.Equal(new[] { "cpu", "ram" }, h.Append(Sample(60, cpu: 98, ram: 90)).Select(x => x.Key));
        Assert.Empty(h.Append(Sample(65, cpu: 99, ram: 95)));
        Assert.Empty(h.Append(Sample(70)));
        for (int i = 0; i < 12; i++) Assert.Empty(h.Append(Sample(75 + i * 5, cpu: 98, ram: null)));
        Assert.Equal("cpu", Assert.Single(h.Append(Sample(135, cpu: 97))).Key);
        Assert.Empty(h.Append(Sample(900, cpu: 98, ram: 92)));
        Assert.Single(h.Samples);
        for (int i = 1; i <= 160; i++) h.Append(Sample(900 + 5 * i));
        Assert.Equal(121, h.Samples.Count);
    }

    [Fact]
    public void Only_new_events_produce_alerts()
    {
        var baseline = new HealthEvents(2, 3, 4, 0, 0, 42, 64);
        Assert.Empty(baseline.Since(null));
        Assert.Empty(baseline.Since(baseline));
        Assert.Equal("network", Assert.Single((baseline with { LastNetworkId = 43 }).Since(baseline)).Key);
        Assert.Equal("bluetooth", Assert.Single((baseline with { LastBluetoothId = 90 }).Since(baseline)).Key);
    }

    [Fact]
    public void Csv_keeps_invariant_numbers_and_omits_process_names()
    {
        var history = new WindowsHealthHistory();
        history.Append(Sample(0, cpu: 15.75, ram: null));
        var csv = history.ToCsv();
        Assert.DoesNotContain("mtkbtsvc", csv);
        Assert.Contains(",15.75,,100,50,1,180", csv);
    }

    [Fact]
    public void Recommendations_only_cover_observed_events()
    {
        var empty = new HealthEvents(0, 0, 0, 0, 0, 0, 0);
        Assert.Empty(empty.Tips());
        Assert.Single((empty with { Tcp = 2, Udp = 1 }).Tips());
        Assert.Equal(3, (empty with { Bluetooth = 1, Power = 1, Services = 1 }).Tips().Count());
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Demo\\test.exe\" --quiet", @"C:\Program Files\Demo\test.exe")]
    [InlineData(@"C:\Demo\test.exe --silent", @"C:\Demo\test.exe")]
    [InlineData(@"\\server\share\app.exe", null)]
    [InlineData(@"C:\Program Files\Demo\test.exe /s", null)]
    [InlineData("rundll32.exe something", null)]
    [InlineData("\"C:\\broken.exe", null)]
    public void Startup_validation_skips_unc_relative_and_ambiguous_commands(string command, string? expected)
        => Assert.Equal(expected, WindowsStartupReview.DirectProgram(command));

    [Fact]
    public void Startup_review_never_labels_all_registrations_enabled()
    {
        var rows = WindowsStartupReview.Describe(new([new("demo", true, true)], 100, 60, [], false)).ToArray();
        Assert.Contains(rows, x => x.Value == "demo");
        Assert.Equal("demo", rows[^1].Title);
    }
}
