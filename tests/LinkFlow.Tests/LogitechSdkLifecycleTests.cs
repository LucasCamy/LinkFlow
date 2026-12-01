using System.Collections.Concurrent;
using LinkFlow.Core;

namespace LinkFlow.Tests;

/// <summary>Pure fake boundary: no process/registry queries, SDK library, engine, logs or hardware.</summary>
public sealed class LogitechSdkLifecycleTests
{
    [Fact]
    public void Canceled_before_initialization_does_not_observe_or_load_the_native_runtime()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var runtime = new FakeRuntime();
        using var device = new LogitechPeripheralsRgb(cancel.Token, runtime);
        device.Initialize();
        Assert.False(device.IsAvailable);
        Assert.Equal(0, runtime.CaptureCalls);
        Assert.Equal(0, runtime.LoadCalls);
    }

    [Fact]
    public void Confirmed_agent_absence_does_not_load_the_sdk()
    {
        var runtime = new FakeRuntime { AgentPresent = false };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.Equal(0, runtime.LoadCalls);
        Assert.Equal(EngineTexts.GHubOpenHub, device.DiagnosticText!.Code);
    }

    [Fact]
    public void Unknown_agent_observation_is_not_reported_as_confirmed_absence()
    {
        var runtime = new FakeRuntime { AgentPresent = null, AgentProcessId = null, AgentStartedUtc = null };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(1, runtime.LoadCalls);
    }

    [Theory]
    [InlineData(0, false, false, EngineTexts.GHubNeedsSession)]
    [InlineData(1, true, false, EngineTexts.GHubElevated)]
    public void Session_and_elevation_guards_still_precede_native_loading(int session, bool selfElevated, bool agentElevated, string code)
    {
        var runtime = new FakeRuntime { SessionId = session, SelfElevated = selfElevated, AgentElevated = agentElevated };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.Equal(0, runtime.LoadCalls);
        Assert.Equal(code, device.DiagnosticText!.Code);
    }

    [Fact]
    public void A_recent_agent_settles_before_loading_and_connecting_once()
    {
        var runtime = new FakeRuntime();
        runtime.AgentStartedUtc = runtime.Now.AddSeconds(-2);
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(new[] { 3000, 1000 }, runtime.Waits.ToArray());
        AssertBefore(runtime, "wait:3000", "load:1");
        Assert.Equal(new[] { LogitechRgbInitialization.Named }, runtime.Methods.ToArray());
        Assert.Equal(7, runtime.Created.Single().LastTarget);
    }

    [Fact]
    public void Canceling_during_agent_warmup_prevents_load_and_all_native_calls()
    {
        using var cancel = new CancellationTokenSource();
        var runtime = new FakeRuntime();
        runtime.AgentStartedUtc = runtime.Now.AddSeconds(-1);
        runtime.OnWait = _ => cancel.Cancel();
        using var device = new LogitechPeripheralsRgb(cancel.Token, runtime);
        device.Initialize();
        Assert.Equal(0, runtime.LoadCalls);
        Assert.Empty(runtime.Methods);
        Assert.False(device.IsAvailable);
    }

    [Fact]
    public void Agent_replacement_during_warmup_defers_without_an_unbounded_wait_or_load()
    {
        var runtime = new FakeRuntime();
        runtime.AgentStartedUtc = runtime.Now.AddSeconds(-2);
        runtime.OnWait = milliseconds =>
        {
            if (milliseconds != 3000) return;
            runtime.AgentProcessId = 200;
            runtime.AgentStartedUtc = runtime.Now;
        };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.Equal(0, runtime.LoadCalls);
        Assert.Single(runtime.Waits);
        Assert.Equal(EngineTexts.GHubAgentStarting, device.DiagnosticText!.Code);
        runtime.Now = runtime.Now.AddSeconds(10);
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(1, runtime.LoadCalls);
    }

    [Fact]
    public void Agent_disappearing_during_warmup_is_rechecked_before_loading()
    {
        var runtime = new FakeRuntime();
        runtime.AgentStartedUtc = runtime.Now.AddSeconds(-1);
        runtime.OnWait = _ => runtime.AgentPresent = false;
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.Equal(0, runtime.LoadCalls);
        Assert.Equal(EngineTexts.GHubOpenHub, device.DiagnosticText!.Code);
    }

    [Fact]
    public void Cancellation_after_loading_but_before_init_releases_untouched_library_without_shutdown()
    {
        using var cancel = new CancellationTokenSource();
        var runtime = new FakeRuntime { OnLoad = cancel.Cancel };
        using var device = new LogitechPeripheralsRgb(cancel.Token, runtime);
        device.Initialize();
        var sdk = Assert.Single(runtime.Created);
        Assert.Equal(0, sdk.InitializeCalls);
        Assert.Equal(0, sdk.ShutdownCalls);
        Assert.Equal(1, sdk.DisposeCalls);
        Assert.False(device.IsAvailable);
    }

    [Fact]
    public void Cancellation_during_sdk_settle_cleans_touched_session_without_target_or_color()
    {
        using var cancel = new CancellationTokenSource();
        var runtime = new FakeRuntime { OnWait = _ => cancel.Cancel() };
        using var device = new LogitechPeripheralsRgb(cancel.Token, runtime);
        device.Initialize();
        var sdk = Assert.Single(runtime.Created);
        Assert.Equal(1, sdk.InitializeCalls);
        Assert.Equal(1, sdk.ShutdownCalls);
        Assert.Equal(1, sdk.DisposeCalls);
        Assert.Equal(0, sdk.TargetCalls);
        Assert.Equal(0, sdk.ColorCalls);
        Assert.False(device.IsAvailable);
    }

    [Fact]
    public void Cancellation_during_successful_target_selection_cleans_instead_of_publishing_available()
    {
        using var cancel = new CancellationTokenSource();
        var runtime = new FakeRuntime { Configure = sdk => sdk.TargetAction = _ => { cancel.Cancel(); return true; } };
        using var device = new LogitechPeripheralsRgb(cancel.Token, runtime);
        device.Initialize();
        var sdk = runtime.Created.Single();
        Assert.Equal(1, sdk.TargetCalls);
        Assert.False(device.IsAvailable);
        Assert.Equal(1, sdk.ShutdownCalls);
        Assert.Equal(1, sdk.DisposeCalls);
        AssertBefore(runtime, "sdk1.target", "sdk1.shutdown");
        AssertBefore(runtime, "sdk1.shutdown", "sdk1.free");
    }

    [Fact]
    public void Agent_replacement_during_sdk_settle_closes_old_session_before_target_selection()
    {
        var runtime = new FakeRuntime();
        runtime.OnWait = _ =>
        {
            runtime.AgentProcessId = 200;
            runtime.AgentStartedUtc = runtime.Now;
        };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        var sdk = Assert.Single(runtime.Created);
        Assert.False(device.IsAvailable);
        Assert.Equal(0, sdk.TargetCalls);
        Assert.Equal(1, sdk.ShutdownCalls);
        Assert.Equal(1, sdk.DisposeCalls);
        Assert.Equal(EngineTexts.GHubAgentStarting, device.DiagnosticText!.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_or_throwing_init_is_shutdown_before_unload_and_next_attempt(bool throws)
    {
        var runtime = new FakeRuntime();
        runtime.Configure = sdk =>
        {
            if (sdk.Id == 1) sdk.InitializeAction = _ => throws ? throw new InvalidOperationException("fake init failure") : false;
        };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        var first = Assert.Single(runtime.Created);
        Assert.False(device.IsAvailable);
        Assert.Equal(1, first.ShutdownCalls);
        Assert.Equal(1, first.DisposeCalls);
        AssertBefore(runtime, "sdk1.init:Named", "sdk1.shutdown");
        AssertBefore(runtime, "sdk1.shutdown", "sdk1.free");
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(2, runtime.LoadCalls);
        AssertBefore(runtime, "sdk1.free", "load:2");
        device.Dispose();
        Assert.All(runtime.Created, sdk => Assert.Equal(1, sdk.ShutdownCalls));
        Assert.All(runtime.Created, sdk => Assert.Equal(1, sdk.DisposeCalls));
    }

    [Fact]
    public void Automatic_retries_cycle_named_named_legacy_once_per_call_without_spinning()
    {
        var runtime = new FakeRuntime { Configure = sdk => sdk.InitializeAction = _ => false };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        for (int i = 0; i < 6; i++) device.Initialize();
        Assert.Equal(new[] { LogitechRgbInitialization.Named, LogitechRgbInitialization.Named, LogitechRgbInitialization.Legacy,
            LogitechRgbInitialization.Named, LogitechRgbInitialization.Named, LogitechRgbInitialization.Legacy }, runtime.Methods.ToArray());
        Assert.Equal(6, runtime.LoadCalls);
        Assert.All(runtime.Created, sdk =>
        {
            Assert.Equal(1, sdk.InitializeCalls);
            Assert.Equal(1, sdk.ShutdownCalls);
            Assert.Equal(1, sdk.DisposeCalls);
        });
    }

    [Fact]
    public void Legacy_fallback_can_connect_and_success_resets_the_next_reconnection_to_named()
    {
        var runtime = new FakeRuntime
        {
            Configure = sdk =>
            {
                sdk.InitializeAction = method => sdk.Id > 3 || method == LogitechRgbInitialization.Legacy;
                if (sdk.Id == 3) sdk.ColorAccepted = false;
            }
        };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize(); device.Initialize(); device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.False(device.SetColor(10, 20, 30, 100));
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(new[] { LogitechRgbInitialization.Named, LogitechRgbInitialization.Named,
            LogitechRgbInitialization.Legacy, LogitechRgbInitialization.Named }, runtime.Methods.ToArray());
    }

    [Fact]
    public void Observation_failure_after_refused_init_does_not_advance_the_fallback_twice()
    {
        var runtime = new FakeRuntime
        {
            Configure = sdk => sdk.InitializeAction = method => method == LogitechRgbInitialization.Legacy
        };
        runtime.OnCapture = () =>
        {
            if (runtime.CaptureCalls == 2) throw new InvalidOperationException("fake observation failure after refused Init");
        };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.False(device.IsAvailable);
        device.Initialize();
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(new[] { LogitechRgbInitialization.Named, LogitechRgbInitialization.Named,
            LogitechRgbInitialization.Legacy }, runtime.Methods.ToArray());
        Assert.Equal(3, runtime.LoadCalls);
        Assert.Equal(1, runtime.Created.First().ShutdownCalls);
        Assert.Equal(1, runtime.Created.First().DisposeCalls);
    }

    [Fact]
    public void A_new_agent_identity_resets_failed_named_attempts_without_reusing_old_sdk()
    {
        var runtime = new FakeRuntime { Configure = sdk => sdk.InitializeAction = _ => sdk.Id >= 3 };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize(); device.Initialize();
        runtime.AgentProcessId = 200;
        runtime.AgentStartedUtc = runtime.Now.AddSeconds(-10);
        device.Initialize();
        Assert.True(device.IsAvailable);
        Assert.Equal(new[] { LogitechRgbInitialization.Named, LogitechRgbInitialization.Named, LogitechRgbInitialization.Named }, runtime.Methods.ToArray());
        AssertBefore(runtime, "sdk2.free", "load:3");
    }

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 1)]
    public void A_single_export_is_used_without_extra_initialization_calls(bool named, bool legacy, int expected)
    {
        var runtime = new FakeRuntime
        {
            Configure = sdk => { sdk.HasNamedInitialization = named; sdk.HasLegacyInitialization = legacy; sdk.InitializeAction = _ => false; }
        };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize(); device.Initialize(); device.Initialize();
        Assert.Equal(3, runtime.Methods.Count);
        Assert.All(runtime.Methods, method => Assert.Equal((LogitechRgbInitialization)expected, method));
    }

    [Fact]
    public void Target_refusal_cleans_before_retry_and_never_sends_a_color()
    {
        var runtime = new FakeRuntime { Configure = sdk => sdk.TargetAccepted = sdk.Id != 1 };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.False(device.IsAvailable);
        Assert.Equal(EngineTexts.GHubSelectRefused, device.DiagnosticText!.Code);
        Assert.False(device.SetColor(1, 2, 3, 100));
        var first = runtime.Created.Single();
        Assert.Equal(0, first.ColorCalls);
        Assert.Equal(1, first.ShutdownCalls);
        Assert.Equal(1, first.DisposeCalls);
        device.Initialize();
        Assert.True(device.IsAvailable);
        AssertBefore(runtime, "sdk1.free", "load:2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cleanup_failure_quarantines_one_library_and_stays_sticky_across_all_public_operations(bool shutdownFails)
    {
        var runtime = new FakeRuntime
        {
            Configure = sdk => { sdk.InitializeAction = _ => false; sdk.ShutdownThrows = shutdownFails; sdk.DisposeThrows = !shutdownFails; }
        };
        var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        var sdk = runtime.Created.Single();
        device.Initialize();
        int callbacks = 0;
        Assert.Null(device.Resend(() => { callbacks++; return ((byte)1, (byte)2, (byte)3, (byte)100); }, (_, _) => callbacks++));
        device.Disconnect();
        device.Dispose(); device.Dispose();
        device.Initialize();
        Assert.False(device.SetColor(1, 2, 3, 100));
        Assert.Equal(0, callbacks);
        Assert.Equal(1, runtime.LoadCalls);
        Assert.Equal(1, sdk.InitializeCalls);
        Assert.Equal(1, sdk.ShutdownCalls);
        Assert.Equal(shutdownFails ? 0 : 1, sdk.DisposeCalls);
        Assert.False(device.IsAvailable);
        Assert.Equal(EngineTexts.GHubCleanupFailed, device.DiagnosticText!.Code);
    }

    [Fact]
    public void Color_percentage_conversion_and_brightness_clamp_are_unchanged()
    {
        var runtime = new FakeRuntime();
        using var device = new LogitechPeripheralsRgb(default, runtime);
        device.Initialize();
        Assert.True(device.SetColor(128, 64, 255, 50));
        Assert.Equal((25, 13, 50), runtime.Created.Single().LastColor);
        Assert.True(device.SetColor(255, 128, 0, 255));
        Assert.Equal((100, 50, 0), runtime.Created.Single().LastColor);
    }

    [Fact]
    public void Manual_resend_keeps_three_bounded_attempts_and_returns_the_current_color()
    {
        var runtime = new FakeRuntime { Configure = sdk => sdk.InitializeAction = method => method == LogitechRgbInitialization.Legacy };
        using var device = new LogitechPeripheralsRgb(default, runtime);
        var color = ((byte)255, (byte)100, (byte)20, (byte)67);
        var attempts = new List<(int, int)>();
        Assert.Equal(color, device.Resend(() => color, (attempt, total) => attempts.Add((attempt, total))));
        Assert.Equal(new[] { (1, 3), (2, 3), (3, 3) }, attempts);
        Assert.Equal(new[] { LogitechRgbInitialization.Named, LogitechRgbInitialization.Named, LogitechRgbInitialization.Legacy }, runtime.Methods.ToArray());
        Assert.Equal((67, 26, 5), runtime.Created.Last().LastColor);
    }

    [Fact]
    public void Disposed_device_does_not_observe_load_or_invoke_resend_callbacks()
    {
        var runtime = new FakeRuntime();
        var device = new LogitechPeripheralsRgb(default, runtime);
        device.Dispose(); device.Dispose();
        device.Initialize(); device.Disconnect();
        Assert.Null(device.Resend(() => throw new InvalidOperationException("callback after disposal"), (_, _) => throw new InvalidOperationException()));
        Assert.False(device.SetColor(1, 2, 3, 100));
        Assert.Equal(0, runtime.CaptureCalls);
        Assert.Equal(0, runtime.LoadCalls);
    }

    [Fact]
    public async Task Cancellation_and_disposal_do_not_unload_while_initialization_is_in_flight()
    {
        using var cancel = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new FakeRuntime
        {
            Configure = sdk => sdk.InitializeAction = _ => { entered.TrySetResult(); release.Wait(); return false; }
        };
        var device = new LogitechPeripheralsRgb(cancel.Token, runtime);
        Task initialize = Task.Run(device.Initialize);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            Task dispose = Task.Run(device.Dispose);
            var sdk = runtime.Created.Single();
            Assert.Equal(0, sdk.ShutdownCalls);
            Assert.Equal(0, sdk.DisposeCalls);
            release.Set();
            await Task.WhenAll(initialize, dispose).WaitAsync(TimeSpan.FromSeconds(5));
            device.Initialize();
            Assert.Equal(1, runtime.LoadCalls);
            Assert.Equal(1, sdk.ShutdownCalls);
            Assert.Equal(1, sdk.DisposeCalls);
            AssertBefore(runtime, "sdk1.init-return", "sdk1.shutdown");
        }
        finally { release.Set(); await initialize.WaitAsync(TimeSpan.FromSeconds(5)); device.Dispose(); }
    }

    private static void AssertBefore(FakeRuntime runtime, string earlier, string later)
    {
        var trace = runtime.Trace.ToArray();
        int first = Array.IndexOf(trace, earlier), second = Array.IndexOf(trace, later);
        Assert.True(first >= 0 && second > first, $"Expected {earlier} before {later}: {string.Join(", ", trace)}");
    }

    private sealed class FakeRuntime : ILogitechRgbRuntime
    {
        public DateTimeOffset Now = new(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);
        public int SessionId = 1;
        public bool SelfElevated;
        public bool? AgentElevated = false, AgentPresent = true;
        public int? AgentProcessId = 100;
        public DateTimeOffset? AgentStartedUtc = new DateTimeOffset(2026, 12, 1, 21, 59, 0, TimeSpan.Zero);
        public int CaptureCalls, LoadCalls;
        public Action? OnCapture;
        public Action? OnLoad;
        public Action<int>? OnWait;
        public Action<FakeSdk>? Configure;
        public readonly ConcurrentQueue<string> Trace = new();
        public readonly ConcurrentQueue<int> Waits = new();
        public readonly ConcurrentQueue<LogitechRgbInitialization> Methods = new();
        public readonly ConcurrentQueue<FakeSdk> Created = new();
        public LogitechRgbContext CaptureContext()
        {
            CaptureCalls++;
            OnCapture?.Invoke();
            return new(SessionId, SelfElevated, AgentElevated, AgentPresent, Now, AgentProcessId, AgentStartedUtc);
        }
        public LogitechRgbSdkLoad LoadSdk()
        {
            int id = ++LoadCalls;
            Trace.Enqueue("load:" + id);
            var sdk = new FakeSdk(id, this);
            Configure?.Invoke(sdk);
            Created.Enqueue(sdk);
            OnLoad?.Invoke();
            return new(sdk);
        }
        public bool WaitForCancellation(int milliseconds, CancellationToken cancellationToken)
        {
            Waits.Enqueue(milliseconds);
            Trace.Enqueue("wait:" + milliseconds);
            Now = Now.AddMilliseconds(milliseconds);
            OnWait?.Invoke(milliseconds);
            return cancellationToken.IsCancellationRequested;
        }
        public void Warn(string text) => Trace.Enqueue("warning:" + text);
        public void Debug(string text) => Trace.Enqueue("debug:" + text);
    }

    private sealed class FakeSdk(int id, FakeRuntime runtime) : ILogitechRgbSdk
    {
        public int Id => id;
        public bool HasNamedInitialization { get; set; } = true;
        public bool HasLegacyInitialization { get; set; } = true;
        public Func<LogitechRgbInitialization, bool>? InitializeAction;
        public Func<int, bool>? TargetAction;
        public bool TargetAccepted = true, ColorAccepted = true, ShutdownThrows, DisposeThrows;
        private int _initializeCalls, _shutdownCalls, _disposeCalls, _targetCalls, _colorCalls;
        public int InitializeCalls => Volatile.Read(ref _initializeCalls);
        public int ShutdownCalls => Volatile.Read(ref _shutdownCalls);
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);
        public int TargetCalls => Volatile.Read(ref _targetCalls);
        public int ColorCalls => Volatile.Read(ref _colorCalls);
        public int LastTarget;
        public (int R, int G, int B) LastColor;
        public bool Initialize(LogitechRgbInitialization method)
        {
            Interlocked.Increment(ref _initializeCalls);
            runtime.Trace.Enqueue($"sdk{id}.init:{method}");
            runtime.Methods.Enqueue(method);
            try { return InitializeAction?.Invoke(method) ?? true; }
            finally { runtime.Trace.Enqueue($"sdk{id}.init-return"); }
        }
        public bool SelectTarget(int type)
        {
            Interlocked.Increment(ref _targetCalls);
            runtime.Trace.Enqueue($"sdk{id}.target");
            LastTarget = type;
            return TargetAction?.Invoke(type) ?? TargetAccepted;
        }
        public bool SetLighting(int red, int green, int blue)
        {
            Interlocked.Increment(ref _colorCalls);
            runtime.Trace.Enqueue($"sdk{id}.color");
            LastColor = (red, green, blue);
            return ColorAccepted;
        }
        public void Shutdown()
        {
            Interlocked.Increment(ref _shutdownCalls);
            runtime.Trace.Enqueue($"sdk{id}.shutdown");
            if (ShutdownThrows) throw new InvalidOperationException("fake cleanup not confirmed");
        }
        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCalls);
            runtime.Trace.Enqueue($"sdk{id}.free");
            if (DisposeThrows) throw new InvalidOperationException("fake unload not confirmed");
        }
    }
}
