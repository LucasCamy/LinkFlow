using System.Diagnostics;

namespace LinkFlow.App.Services;

public enum AppShutdownStepState { Pending, Completed, Failed, TimedOut }

/// <summary>A completed task alone must not be used to attest resource release.</summary>
public sealed record AppShutdownStepCompletion(bool Succeeded, string? Error = null)
{
    public static AppShutdownStepCompletion Success { get; } = new(true);
    public static AppShutdownStepCompletion Failure(string error) => new(false, error);
}

/// <summary>
/// The delegate is invoked on the caller's context. It must return promptly: a timeout cannot preempt
/// synchronous UI work before a Task is returned. Callers explicitly schedule only known thread-safe I/O.
/// Expiring the wait never cancels or repeats cleanup that might still own resources.
/// </summary>
public sealed record AppShutdownStep(string Name, Func<Task<AppShutdownStepCompletion>> Execute, TimeSpan Budget)
{
    public static AppShutdownStep Action(string name, Action cleanup, TimeSpan budget) => new(name, () =>
    {
        cleanup();
        return Task.FromResult(AppShutdownStepCompletion.Success);
    }, budget);
}

public sealed record AppShutdownStepResult(
    string Name, AppShutdownStepState State, TimeSpan Elapsed, bool WaitTimedOut, string? Error)
{
    public bool CompletedSuccessfully => State == AppShutdownStepState.Completed;
}

public sealed record AppShutdownReport(IReadOnlyList<AppShutdownStepResult> Steps, TimeSpan Elapsed, int ExceptionSinkFailures)
{
    public bool AllCompletedSuccessfully => Steps.All(step => step.CompletedSuccessfully);
    public bool HasPendingSteps => Steps.Any(step => step.State is AppShutdownStepState.Pending or AppShutdownStepState.TimedOut);
    public AppShutdownStepResult? Find(string name) => Steps.FirstOrDefault(step => step.Name == name);
}

/// <summary>
/// Runs each independent cleanup step once, preserving the invoking synchronization context.
/// RunAsync returns after each step's wait budget; Completion waits for actual terminal results of all
/// started tasks. Neither result authorizes process termination, instance release or local hardware handoff.
/// Exception sinks may run on a background continuation and must be thread-safe and return promptly.
/// </summary>
public sealed class AppShutdownCoordinator
{
    private sealed class Execution(AppShutdownStep step)
    {
        internal readonly AppShutdownStep Step = step;
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal Task<AppShutdownStepResult> Task = null!;
        internal int WaitTimedOut;
    }

    private readonly AppShutdownStep[] _steps;
    private readonly Action<Exception>? _exceptionSink;
    private readonly object _gate = new();
    private readonly List<Execution> _executions = [];
    private readonly TaskCompletionSource<AppShutdownReport> _bounded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<AppShutdownReport> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started, _sinkFailures;
    private long _startedAt;

    public AppShutdownCoordinator(IEnumerable<AppShutdownStep> steps, Action<Exception>? exceptionSink = null)
    {
        _steps = steps?.ToArray() ?? throw new ArgumentNullException(nameof(steps));
        if (_steps.Length > 32) throw new ArgumentException("Shutdown has more than32steps.", nameof(steps));
        if (_steps.Any(step => step == null || string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 64 ||
            step.Execute == null || step.Budget < TimeSpan.Zero || step.Budget > TimeSpan.FromMinutes(1)) ||
            _steps.Select(step => step.Name).Distinct(StringComparer.Ordinal).Count() != _steps.Length)
            throw new ArgumentException("Shutdown steps need unique bounded names, delegates and finite budgets up to one minute.", nameof(steps));
        _exceptionSink = exceptionSink;
    }

    public bool HasStarted => Volatile.Read(ref _started) != 0;
    public Task<AppShutdownReport> Completion => _completion.Task;

    public Task<AppShutdownReport> RunAsync()
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) == 0)
        {
            _startedAt = Stopwatch.GetTimestamp();
            _ = RunStepsAsync(); // Deliberately no Task.Run: UI-owned cleanup stays on its owner.
        }
        return _bounded.Task;
    }

    private async Task RunStepsAsync()
    {
        try
        {
            foreach (var step in _steps)
            {
                var execution = new Execution(step);
                lock (_gate) _executions.Add(execution);
                Task<AppShutdownStepCompletion> cleanup;
                try { cleanup = step.Execute() ?? throw new InvalidOperationException("Shutdown delegate returned no task."); }
                catch (Exception error) { cleanup = Task.FromException<AppShutdownStepCompletion>(error); }
                execution.Task = ObserveAsync(execution, cleanup);
                try { await execution.Task.WaitAsync(step.Budget); }
                catch (TimeoutException) { Volatile.Write(ref execution.WaitTimedOut, 1); }
            }
            _bounded.TrySetResult(Snapshot());
            Task<AppShutdownStepResult>[] tasks;
            lock (_gate) tasks = _executions.Select(execution => execution.Task).ToArray();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            _completion.TrySetResult(Snapshot());
        }
        catch (Exception error)
        {
            // Unexpected orchestration failure is explicit; a failed observer must not masquerade as cleanup.
            ObserveException(error);
            _bounded.TrySetException(error);
            _completion.TrySetException(error);
            _ = _bounded.Task.Exception;
            _ = _completion.Task.Exception;
        }
    }

    private async Task<AppShutdownStepResult> ObserveAsync(Execution execution, Task<AppShutdownStepCompletion> cleanup)
    {
        try
        {
            var result = await cleanup.ConfigureAwait(false);
            if (result == null) throw new InvalidOperationException("Shutdown task returned no completion evidence.");
            return new(execution.Step.Name, result.Succeeded ? AppShutdownStepState.Completed : AppShutdownStepState.Failed,
                Stopwatch.GetElapsedTime(execution.Started), false, result.Succeeded ? null : Bound(result.Error ?? "Resource release was not confirmed."));
        }
        catch (Exception error)
        {
            ObserveException(error);
            return new(execution.Step.Name, AppShutdownStepState.Failed, Stopwatch.GetElapsedTime(execution.Started), false,
                Bound(error.GetType().Name + ": " + error.Message));
        }
    }

    private AppShutdownReport Snapshot()
    {
        AppShutdownStepResult[] rows;
        lock (_gate) rows = _executions.Select(execution => execution.Task?.IsCompletedSuccessfully == true
            ? execution.Task.Result with { WaitTimedOut = Volatile.Read(ref execution.WaitTimedOut) != 0 }
            : new AppShutdownStepResult(execution.Step.Name,
                Volatile.Read(ref execution.WaitTimedOut) != 0 ? AppShutdownStepState.TimedOut : AppShutdownStepState.Pending,
                Stopwatch.GetElapsedTime(execution.Started), Volatile.Read(ref execution.WaitTimedOut) != 0, null)).ToArray();
        return new(Array.AsReadOnly(rows), Stopwatch.GetElapsedTime(_startedAt), Volatile.Read(ref _sinkFailures));
    }

    private void ObserveException(Exception error)
    {
        try { _exceptionSink?.Invoke(error); }
        catch (Exception) { Interlocked.Increment(ref _sinkFailures); }
    }

    private static string Bound(string value) => value.Length <= 1024 ? value : value[..1024];
}
