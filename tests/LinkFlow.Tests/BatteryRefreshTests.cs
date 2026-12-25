using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public class BatteryRefreshTests
{
    [Fact]
    public async Task ConnectionBurstsScheduleOneRefreshAndOneConfirmation()
    {
        var queue = new BatteryRefreshQueue();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(30), queue.NextInterval(false));
        Assert.Equal(TimeSpan.FromSeconds(10), queue.NextInterval(true));

        var pending = queue.WaitAsync(false, timeout.Token);
        Parallel.For(0, 32, _ => queue.Request(devicesChanged: true));
        await pending;
        Assert.Equal(TimeSpan.FromSeconds(3), queue.NextInterval(false));
        var confirmation = queue.WaitAsync(true, timeout.Token);
        Assert.False(confirmation.IsCompleted);
        await confirmation;
        Assert.Equal(TimeSpan.FromSeconds(10), queue.NextInterval(true));
    }

    [Fact]
    public async Task ChangeDuringCollectionIsNotLostBehindManualRequest()
    {
        var queue = new BatteryRefreshQueue();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        queue.Request();
        queue.Request(devicesChanged: true);
        await queue.WaitAsync(false, timeout.Token);
        Assert.Equal(TimeSpan.FromSeconds(3), queue.NextInterval(true));
        queue.Request();
        await queue.WaitAsync(false, timeout.Token);
        Assert.Equal(TimeSpan.FromSeconds(30), queue.NextInterval(false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShutdownCancelsBothIdleAndSettlingWaits(bool changing)
    {
        var queue = new BatteryRefreshQueue();
        using var stop = new CancellationTokenSource();
        if (changing) queue.Request(devicesChanged: true);
        var pending = queue.WaitAsync(false, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }
}
