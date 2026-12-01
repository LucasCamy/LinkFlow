namespace LinkFlow.Core;

/// <summary>One observation of the interactive agent. Presence is not SDK or physical-output readiness.</summary>
internal sealed record LogitechRgbContext(
    int SessionId,
    bool SelfElevated,
    bool? AgentElevated,
    bool? AgentPresent,
    DateTimeOffset ObservedUtc,
    int? AgentProcessId = null,
    DateTimeOffset? AgentStartedUtc = null);

internal enum LogitechRgbInitialization { Named, Legacy }

/// <summary>Native boundary only. Fakes never load the vendor DLL.</summary>
internal interface ILogitechRgbSdk : IDisposable
{
    bool HasNamedInitialization { get; }
    bool HasLegacyInitialization { get; }
    bool Initialize(LogitechRgbInitialization method);
    bool SelectTarget(int type);
    bool SetLighting(int red, int green, int blue);
    void Shutdown();
}

internal sealed record LogitechRgbSdkLoad(ILogitechRgbSdk? Sdk, EngineText? Diagnostic = null);

/// <summary>OS observations, native loading, waits and logging are replaceable together in lifecycle tests.</summary>
internal interface ILogitechRgbRuntime
{
    LogitechRgbContext CaptureContext();
    LogitechRgbSdkLoad LoadSdk();
    bool WaitForCancellation(int milliseconds, CancellationToken cancellationToken);
    void Warn(string text);
    void Debug(string text);
}

/// <summary>The production boundary, exposed internally so an isolated harness can wrap exactly this runtime.</summary>
internal sealed class LogitechSystemRgbRuntime : ILogitechRgbRuntime
{
    public LogitechRgbContext CaptureContext() => LogitechPeripheralsRgb.CaptureSystemContext();
    public LogitechRgbSdkLoad LoadSdk() => LogitechPeripheralsRgb.LoadSystemSdk();
    public bool WaitForCancellation(int milliseconds, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested || cancellationToken.WaitHandle.WaitOne(milliseconds);
    public void Warn(string text) => Log.Warn(text);
    public void Debug(string text) => Log.Debug(text);
}
