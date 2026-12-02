namespace LinkFlow.App.Services;

public enum PeripheralRgbStopState { Completed, Failed, TimedOut, WaitCanceled }

public sealed record PeripheralRgbShutdownFailure(string Stage, string Detail);

/// <summary>Terminal evidence, including a quarantine that prevents confirmed native release.</summary>
public sealed record PeripheralRgbCompletionResult(
    bool WorkerExited, bool NativeReleased, bool DiagnosticWriterStopped,
    bool CancellationCallbacksCompleted, TimeSpan Elapsed,
    IReadOnlyList<PeripheralRgbShutdownFailure> Failures, int ExceptionSinkFailures)
{
    public bool Succeeded => WorkerExited && NativeReleased && DiagnosticWriterStopped &&
        CancellationCallbacksCompleted && Failures.Count == 0;
}

/// <summary>A bounded wait result; timeout/cancellation do not imply completion or release.</summary>
public sealed record PeripheralRgbStopResult(
    PeripheralRgbStopState State, TimeSpan WaitElapsed, PeripheralRgbCompletionResult? Completion)
{
    public bool CompletedSuccessfully => State == PeripheralRgbStopState.Completed && Completion?.Succeeded == true;
}
