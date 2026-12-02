using System.Collections.Concurrent;
using System.IO;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public sealed class AppShutdownCoordinatorTests
{
    [Fact]
    public async Task Settings_and_tray_errors_do_not_skip_engine_or_instance_cleanup()
    {
        var called = new List<string>();
        var errors = new List<Exception>();
        var shutdown = new AppShutdownCoordinator([
            AppShutdownStep.Action("settings", () => { called.Add("settings"); throw new IOException("fake settings"); }, TimeSpan.FromSeconds(1)),
            AppShutdownStep.Action("tray", () => { called.Add("tray"); throw new InvalidOperationException("fake tray"); }, TimeSpan.FromSeconds(1)),
            AppShutdownStep.Action("engine", () => called.Add("engine"), TimeSpan.FromSeconds(1)),
            AppShutdownStep.Action("instance", () => called.Add("instance"), TimeSpan.FromSeconds(1))], errors.Add);
        var result = await shutdown.RunAsync();
        Assert.Equal(new[] { "settings", "tray", "engine", "instance" }, called);
        Assert.Equal(2, errors.Count);
        Assert.False(result.AllCompletedSuccessfully);
        Assert.True(result.Find("engine")!.CompletedSuccessfully);
        Assert.True(result.Find("instance")!.CompletedSuccessfully);
        Assert.False(result.HasPendingSteps);
    }

    [Fact]
    public async Task Timeout_does_not_attest_completion_and_late_success_is_separately_observed()
    {
        var pending = new TaskCompletionSource<AppShutdownStepCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0, engine = 0;
        var shutdown = new AppShutdownCoordinator([
            new("peripherals", () => { starts++; return pending.Task; }, TimeSpan.FromMilliseconds(20)),
            AppShutdownStep.Action("engine", () => engine++, TimeSpan.FromSeconds(1))]);
        try
        {
            var early = await shutdown.RunAsync();
            Assert.Equal(AppShutdownStepState.TimedOut, early.Find("peripherals")!.State);
            Assert.False(early.Find("peripherals")!.CompletedSuccessfully);
            Assert.True(early.Find("engine")!.CompletedSuccessfully);
            Assert.True(early.HasPendingSteps);
            Assert.False(shutdown.Completion.IsCompleted);
            pending.SetResult(AppShutdownStepCompletion.Success);
            var final = await shutdown.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(final.AllCompletedSuccessfully);
            Assert.True(final.Find("peripherals")!.WaitTimedOut);
            Assert.Equal(AppShutdownStepState.TimedOut, early.Find("peripherals")!.State);
            Assert.Equal(1, starts);
            Assert.Equal(1, engine);
        }
        finally { pending.TrySetResult(AppShutdownStepCompletion.Success); await shutdown.Completion.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task A_terminal_task_with_unconfirmed_engine_release_is_failed_not_successful()
    {
        var shutdown = new AppShutdownCoordinator([
            new("engine", () => Task.FromResult(AppShutdownStepCompletion.Failure("local hardware lease retained")), TimeSpan.FromSeconds(1))]);
        var result = await shutdown.RunAsync();
        Assert.Equal(AppShutdownStepState.Failed, result.Find("engine")!.State);
        Assert.False(result.Find("engine")!.CompletedSuccessfully);
        Assert.False(result.AllCompletedSuccessfully);
        Assert.False(result.HasPendingSteps);
        Assert.Contains("lease retained", result.Find("engine")!.Error!);
    }

    [Fact]
    public async Task A_late_exception_is_consumed_and_reported_without_repeating_the_step()
    {
        var pending = new TaskCompletionSource<AppShutdownStepCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<Exception>();
        var shutdown = new AppShutdownCoordinator([new("engine", () => pending.Task, TimeSpan.FromMilliseconds(20))], errors.Enqueue);
        try
        {
            var early = await shutdown.RunAsync();
            Assert.Equal(AppShutdownStepState.TimedOut, early.Find("engine")!.State);
            pending.SetException(new IOException("fake late restoration failure"));
            var final = await shutdown.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AppShutdownStepState.Failed, final.Find("engine")!.State);
            Assert.False(final.Find("engine")!.CompletedSuccessfully);
            Assert.True(final.Find("engine")!.WaitTimedOut);
            Assert.Single(errors);
        }
        finally { pending.TrySetResult(AppShutdownStepCompletion.Success); await shutdown.Completion.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task Run_is_idempotent_and_an_exception_sink_cannot_skip_following_cleanup()
    {
        int attempts = 0, engine = 0;
        var shutdown = new AppShutdownCoordinator([
            AppShutdownStep.Action("settings", () => { attempts++; throw new IOException("fake settings"); }, TimeSpan.FromSeconds(1)),
            AppShutdownStep.Action("engine", () => engine++, TimeSpan.FromSeconds(1))], _ => throw new InvalidOperationException("fake sink"));
        var first = shutdown.RunAsync();
        Assert.Same(first, shutdown.RunAsync());
        var result = await first;
        await shutdown.Completion;
        Assert.Equal(1, attempts);
        Assert.Equal(1, engine);
        Assert.Equal(1, result.ExceptionSinkFailures);
        Assert.True(result.Find("engine")!.CompletedSuccessfully);
    }

    [Fact]
    public async Task Async_and_subsequent_ui_steps_keep_the_callers_owned_synchronization_context()
    {
        await OnOwnedContextAsync(async () =>
        {
            int owner = Environment.CurrentManagedThreadId;
            var calls = new List<int>();
            var shutdown = new AppShutdownCoordinator([
                new("async-ui", async () => { calls.Add(Environment.CurrentManagedThreadId); await Task.Yield(); calls.Add(Environment.CurrentManagedThreadId); return AppShutdownStepCompletion.Success; }, TimeSpan.FromSeconds(1)),
                AppShutdownStep.Action("viewmodel", () => calls.Add(Environment.CurrentManagedThreadId), TimeSpan.FromSeconds(1))]);
            Assert.True((await shutdown.RunAsync()).AllCompletedSuccessfully);
            await shutdown.Completion;
            Assert.Equal(3, calls.Count);
            Assert.All(calls, thread => Assert.Equal(owner, thread));
        });
    }

    private static async Task OnOwnedContextAsync(Func<Task> action)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var context = new OwnedContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var work = action();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!work.IsCompleted)
                {
                    if (clock.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Fake UI context did not finish.");
                    context.Pump();
                }
                work.GetAwaiter().GetResult();
                finished.TrySetResult();
            }
            catch (Exception error) { finished.TrySetException(error); }
            finally { SynchronizationContext.SetSynchronizationContext(null); }
        }) { IsBackground = true, Name = "LinkFlow fake shutdown context" };
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.True(thread.Join(1000));
    }

    private sealed class OwnedContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        public override void Post(SendOrPostCallback callback, object? state) => _queue.Add((callback, state));
        public void Pump() { if (_queue.TryTake(out var item, 20)) item.Callback(item.State); }
        public void Dispose() => _queue.Dispose();
    }
}
