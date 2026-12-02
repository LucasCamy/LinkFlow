using System.Collections.Concurrent;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

/// <summary>Lifecycle fakes only: no vendor library, process query, engine, pipe or real logger.</summary>
public sealed class PeripheralRgbShutdownTests : IAsyncLifetime
{
    private readonly ConcurrentBag<PeripheralRgbBridge> _owned = [];
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        foreach (var bridge in _owned) bridge.RequestStop();
        await Task.WhenAll(_owned.Select(bridge => bridge.Completion)).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private PeripheralRgbBridge CreateBridge(FakeClient client, Func<CancellationToken, IPeripheralRgbBackend> factory,
        Action<Exception>? exceptionSink = null)
    {
        var bridge = new PeripheralRgbBridge(client, factory, exceptionSink: exceptionSink);
        _owned.Add(bridge);
        return bridge;
    }

    [Fact]
    public async Task Inflight_initialization_times_out_without_unload_or_a_following_color_then_finishes_on_owner()
    {
        using var release = new ManualResetEventSlim();
        var sdk = new FakeBackend { InitializeAction = () => release.Wait() };
        var bridge = CreateBridge(new FakeClient(), _ => sdk);
        try
        {
            await sdk.InitializeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var result = await bridge.StopAsync(TimeSpan.FromMilliseconds(20));
            Assert.Equal(PeripheralRgbStopState.TimedOut, result.State);
            Assert.Null(result.Completion);
            Assert.False(bridge.Completion.IsCompleted);
            Assert.Equal(0, sdk.DisposeCalls);
            bridge.Dispose();
            bridge.RequestStop();
            release.Set();
            var actual = await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(actual.Succeeded);
            Assert.True(actual.WorkerExited);
            Assert.Equal(0, sdk.ColorCalls);
            Assert.Equal(1, sdk.DisposeCalls);
            Assert.Equal(sdk.InitializeThread, sdk.DisposeThread);
        }
        finally { release.Set(); bridge.Dispose(); await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task A_blocked_dispose_stays_pending_without_a_second_dispose_and_later_completes()
    {
        using var release = new ManualResetEventSlim();
        var sdk = new FakeBackend { DisposeAction = () => release.Wait() };
        var bridge = CreateBridge(new FakeClient(), _ => sdk);
        try
        {
            await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bridge.RequestStop();
            await sdk.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var first = await bridge.StopAsync(TimeSpan.FromMilliseconds(20));
            Assert.Equal(PeripheralRgbStopState.TimedOut, first.State);
            Assert.False(bridge.Completion.IsCompleted);
            Assert.Equal(1, sdk.DisposeCalls);
            bridge.Dispose();
            release.Set();
            var second = await bridge.StopAsync(TimeSpan.FromSeconds(5));
            Assert.True(second.CompletedSuccessfully);
            Assert.Equal(1, sdk.DisposeCalls);
        }
        finally { release.Set(); bridge.Dispose(); await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task Backend_dispose_exception_is_observed_as_failure_instead_of_success_or_thread_crash()
    {
        var errors = new ConcurrentQueue<Exception>();
        var sdk = new FakeBackend { DisposeAction = () => throw new InvalidOperationException("fake shutdown failed") };
        var bridge = CreateBridge(new FakeClient(), _ => sdk, exceptionSink: errors.Enqueue);
        await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopped = await bridge.StopAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PeripheralRgbStopState.Failed, stopped.State);
        var actual = Assert.IsType<PeripheralRgbCompletionResult>(stopped.Completion);
        Assert.True(actual.WorkerExited);
        Assert.False(actual.NativeReleased);
        Assert.Contains(actual.Failures, failure => failure.Stage == "backend.dispose");
        Assert.Single(errors);
        bridge.Dispose();
        Assert.Equal(1, sdk.DisposeCalls);
    }

    [Fact]
    public async Task Quarantined_native_provider_is_not_reported_as_released_even_when_dispose_returns()
    {
        var sdk = new FakeBackend { Quarantined = true };
        var bridge = CreateBridge(new FakeClient(), _ => sdk);
        await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopped = await bridge.StopAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PeripheralRgbStopState.Failed, stopped.State);
        Assert.False(stopped.Completion!.NativeReleased);
        Assert.True(stopped.Completion.WorkerExited);
        Assert.Equal(1, sdk.DisposeCalls);
    }

    [Fact]
    public async Task Failed_config_unsubscribe_does_not_skip_native_disposal_or_completion()
    {
        var sdk = new FakeBackend();
        var bridge = CreateBridge(new FakeClient { ThrowOnUnsubscribe = true }, _ => sdk);
        await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var actual = await bridge.StopAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PeripheralRgbStopState.Failed, actual.State);
        Assert.True(actual.Completion!.NativeReleased);
        Assert.Equal(1, sdk.DisposeCalls);
        Assert.Contains(actual.Completion.Failures, failure => failure.Stage == "config.unsubscribe");
    }

    [Fact]
    public async Task Cancellation_callback_failure_is_captured_and_does_not_skip_backend_cleanup()
    {
        CancellationTokenRegistration registration = default;
        var sdk = new FakeBackend();
        var bridge = CreateBridge(new FakeClient(), token =>
        {
            registration = token.Register(() => throw new InvalidOperationException("fake cancellation callback"));
            return sdk;
        });
        try
        {
            await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var actual = await bridge.StopAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(PeripheralRgbStopState.Failed, actual.State);
            Assert.True(actual.Completion!.NativeReleased);
            Assert.Contains(actual.Completion.Failures, failure => failure.Stage == "cancellation.callbacks");
            Assert.Equal(1, sdk.DisposeCalls);
        }
        finally { bridge.Dispose(); await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5)); registration.Dispose(); }
    }

    [Fact]
    public async Task Canceling_a_wait_does_not_cancel_the_stop_request_or_claim_cleanup()
    {
        using var release = new ManualResetEventSlim();
        using var canceledWait = new CancellationTokenSource();
        var sdk = new FakeBackend { InitializeAction = () => release.Wait() };
        var bridge = CreateBridge(new FakeClient(), _ => sdk);
        try
        {
            await sdk.InitializeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            canceledWait.Cancel();
            var actual = await bridge.StopAsync(TimeSpan.FromSeconds(5), canceledWait.Token);
            Assert.Equal(PeripheralRgbStopState.WaitCanceled, actual.State);
            Assert.False(bridge.Completion.IsCompleted);
            release.Set();
            Assert.True((await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        }
        finally { release.Set(); bridge.Dispose(); await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task Concurrent_stop_waiters_share_terminal_evidence_and_do_not_repeat_disposal()
    {
        var sdk = new FakeBackend();
        var bridge = CreateBridge(new FakeClient(), _ => sdk);
        await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var completion = bridge.Completion;
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => bridge.StopAsync(TimeSpan.FromSeconds(5))));
        Assert.All(results, result => Assert.True(result.CompletedSuccessfully));
        Assert.Same(completion, bridge.Completion);
        Assert.Equal(1, sdk.DisposeCalls);
        bridge.Dispose();
    }

    [Fact]
    public async Task A_throwing_exception_sink_does_not_lose_terminal_failure_or_prevent_release()
    {
        var sdk = new FakeBackend();
        var bridge = CreateBridge(new FakeClient { ThrowOnUnsubscribe = true }, _ => sdk,
            exceptionSink: _ => throw new InvalidOperationException("fake log sink"));
        await sdk.ColorSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var actual = await bridge.StopAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PeripheralRgbStopState.Failed, actual.State);
        Assert.True(actual.Completion!.NativeReleased);
        Assert.Equal(1, actual.Completion.ExceptionSinkFailures);
    }

    private sealed class FakeBackend : IPeripheralRgbBackend
    {
        private bool _available;
        private int _disposeCalls, _colorCalls;
        public Action? InitializeAction, DisposeAction;
        public bool Quarantined;
        public int InitializeThread, DisposeThread;
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);
        public int ColorCalls => Volatile.Read(ref _colorCalls);
        public TaskCompletionSource InitializeEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DisposeEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ColorSent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAvailable => _available;
        public EngineText? DiagnosticText => Quarantined && DisposeCalls > 0 ? EngineText.Of(EngineTexts.GHubCleanupFailed) : null;
        public string? Diagnostic => null;
        public void Initialize()
        {
            InitializeThread = Environment.CurrentManagedThreadId;
            InitializeEntered.TrySetResult();
            InitializeAction?.Invoke();
            _available = true;
        }
        public bool SetColor(byte r, byte g, byte b, byte brightness)
        {
            Interlocked.Increment(ref _colorCalls);
            ColorSent.TrySetResult();
            return true;
        }
        public (byte R, byte G, byte B, byte Brightness)? Resend(
            Func<(byte R, byte G, byte B, byte Brightness)?> readColor, Action<int, int> attempt) => readColor();
        public void Disconnect() => _available = false;
        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCalls);
            DisposeThread = Environment.CurrentManagedThreadId;
            DisposeEntered.TrySetResult();
            DisposeAction?.Invoke();
            _available = false;
        }
    }

    private sealed class FakeClient : IEngineClient
    {
        private Action<ControlConfig>? _changed;
        public bool ThrowOnUnsubscribe;
        public bool IsRemote => true;
        public bool IsConnected => true;
        public bool IsSimulated => true;
        public string ModeDescription => "fake shutdown client";
        public ControlConfig Config { get; } = new() { Rgb = new() { SyncPeripherals = true, Effect = RgbEffect.Static } };
        public EngineSnapshot? Snapshot => null;
#pragma warning disable CS0067
        public event Action<EngineSnapshot>? SnapshotUpdated;
        public event Action<ControlConfig>? ConfigChanged;
        public event Action<EngineAlert>? AlertRaised;
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public event Action<ControlConfig>? AnyConfigChanged
        {
            add => _changed += value;
            remove { if (ThrowOnUnsubscribe) throw new InvalidOperationException("fake unsubscribe"); _changed -= value; }
        }
        public void Start() { }
        public void UpdateConfig(Action<ControlConfig> mutate) { mutate(Config); _changed?.Invoke(Config); }
        public void ReplaceConfig(ControlConfig config) { }
        public void RequestLcdFrame() { }
        public void NotifyResume() { }
        public void RefreshRgb() { }
        public void RescanDevices() { }
        public void SetCurveTest(float? temperature) { }
        public void StartCalibration() { }
        public void CancelCalibration() { }
        public void SetSensorDemand(SensorDemand demand) { }
        public Task ShutdownAsync(bool restoreHardwareMode = true) => Task.CompletedTask;
        public void Dispose() { }
    }
}
