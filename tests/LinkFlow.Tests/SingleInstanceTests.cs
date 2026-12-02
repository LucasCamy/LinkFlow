using LinkFlow.App.Services;

namespace LinkFlow.Tests;

/// <summary>Only fake named objects; no production mutex/events, process enumeration, SDK or engine.</summary>
public sealed class SingleInstanceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void First_instance_reports_actual_acquisition_not_object_creation(bool acquired)
    {
        var runtime = new FakeRuntime { OwnsMutex = acquired };
        using var instance = new SingleInstance(runtime, _ => false);
        Assert.Equal(acquired, instance.IsFirstInstance);
        Assert.Equal(acquired, WindowsSingleInstanceRuntime.AcquireOwnership(() => acquired));
    }

    [Fact]
    public void Acquiring_abandoned_mutex_is_ownership()
    {
        Assert.True(WindowsSingleInstanceRuntime.AcquireOwnership(() => throw new AbandonedMutexException()));
    }

    [Fact]
    public void Available_mutex_cannot_confirm_process_exit()
    {
        var runtime = new FakeRuntime { OwnsMutex = true };
        int proofs = 0;
        using var instance = new SingleInstance(runtime, timeout =>
        {
            Assert.Equal(TimeSpan.FromSeconds(7), timeout);
            proofs++;
            return false;
        });
        instance.SignalExit();
        Assert.False(instance.WaitForFirstInstanceExit(TimeSpan.FromSeconds(7)));
        Assert.Equal(1, proofs);
        Assert.Equal(1, runtime.ExitSignals);
    }

    [Fact]
    public void Dispose_is_idempotent_and_queued_callbacks_cannot_run_afterward()
    {
        var runtime = new FakeRuntime();
        int callbacks = 0;
        var instance = new SingleInstance(runtime, _ => false);
        instance.Listen(() => callbacks++, () => callbacks++);
        instance.Dispose();
        instance.Dispose();
        runtime.Activate!();
        runtime.Exit!();
        Assert.Equal(0, callbacks);
        Assert.Equal(1, runtime.DisposeCalls);
        Assert.Equal(1, runtime.RegistrationDisposeCalls);
        Assert.Throws<ObjectDisposedException>(instance.SignalActivate);
        Assert.Throws<ObjectDisposedException>(instance.SignalExit);
    }

    [Fact]
    public void Failing_activate_observer_does_not_break_exit_observer()
    {
        var runtime = new FakeRuntime();
        int exits = 0;
        using var instance = new SingleInstance(runtime, _ => false);
        instance.Listen(() => throw new InvalidOperationException("observer"), () => exits++);
        runtime.Activate!();
        runtime.Exit!();
        Assert.Equal(1, exits);
    }

    [Fact]
    public void Callbacks_can_dispose_the_instance_without_running_later_callbacks()
    {
        var runtime = new FakeRuntime();
        var instance = new SingleInstance(runtime, _ => false);
        int exits = 0;
        instance.Listen(instance.Dispose, () => exits++);
        runtime.Activate!();
        runtime.Exit!();
        Assert.Equal(0, exits);
        Assert.Equal(1, runtime.DisposeCalls);
    }

    [Fact]
    public void Listeners_are_registered_once_and_activation_keeps_legacy_signal_behavior()
    {
        var runtime = new FakeRuntime();
        using var instance = new SingleInstance(runtime, _ => true);
        instance.Listen(() => { }, () => { });
        Assert.Throws<InvalidOperationException>(() => instance.Listen(() => { }, () => { }));
        instance.SignalActivate();
        Assert.Equal(1, runtime.ActivateSignals);
    }

    private sealed class FakeRuntime : ISingleInstanceRuntime
    {
        public bool OwnsMutex { get; init; }
        public int ExitSignals, ActivateSignals, DisposeCalls, RegistrationDisposeCalls;
        public Action? Activate, Exit;
        public void SignalActivate() => ActivateSignals++;
        public void SignalExit() => ExitSignals++;
        public IDisposable Listen(Action onActivate, Action onExit)
        {
            Activate = onActivate;
            Exit = onExit;
            return new OnDispose(() => RegistrationDisposeCalls++);
        }
        public void Dispose() => DisposeCalls++;
    }

    private sealed class OnDispose(Action action) : IDisposable { public void Dispose() => action(); }
}
