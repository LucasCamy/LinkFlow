using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace LinkFlow.App.Services;

internal sealed record AppExitGuardianTarget(int ProcessId, long BirthFileTime)
{
    public DateTimeOffset BirthUtc => DateTimeOffset.FromFileTime(BirthFileTime);
}

internal interface IAppExitGuardianControl
{
    Task<AppParentAuthentication> AuthenticateAsync(AppExitGuardianTarget target, CancellationToken cancellationToken);
    Task<AppProcessExitResult> EnsureExitAsync(AppExitGuardianTarget target, CancellationToken cancellationToken);
}

/// <summary>
/// A short-lived child watches only its authenticated parent. It never starts an engine or SDK.
/// Launch is permitted after releasing a remote engine client, or for explicitly simulated hardware.
/// Local hardware owners are never authorized for forced termination by this policy.
/// </summary>
internal static class AppExitGuardian
{
    internal const int InvalidRequest = 87, UnconfirmedExit = 1460;

    internal static bool CanLaunch(bool simulated, bool engineWasRemote, bool engineReleased) =>
        engineReleased && (simulated || engineWasRemote);

    internal static bool TryStart(bool simulated, bool engineWasRemote, bool engineReleased,
        out int? guardianProcessId, out string? error)
    {
        guardianProcessId = null;
        error = null;
        if (!CanLaunch(simulated, engineWasRemote, engineReleased)) return false;
        try
        {
            string image = Environment.ProcessPath ?? throw new InvalidOperationException("Application image unavailable.");
            if (!Path.GetFileName(image).Equals("LinkFlow.App.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Exit guardian requires the application's own executable.");
            using var self = Process.GetCurrentProcess();
            var start = new ProcessStartInfo(image)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppContext.BaseDirectory
            };
            start.ArgumentList.Add("--exit-guardian");
            start.ArgumentList.Add(self.Id.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(self.StartTime.ToUniversalTime().ToFileTimeUtc().ToString(CultureInfo.InvariantCulture));
            if (simulated) start.ArgumentList.Add("--simulate");
            using var guardian = Process.Start(start) ?? throw new InvalidOperationException("Exit guardian did not start.");
            guardianProcessId = guardian.Id;
            return true;
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            error = failure.Message;
            return false;
        }
    }

    internal static Task<int> RunAsync(AppExitGuardianTarget target, bool simulated, Action<string> report,
        CancellationToken cancellationToken = default) =>
        RunAsync(target, new WindowsGuardianControl(new AppProcessExit(simulated)), report, cancellationToken);

    internal static async Task<int> RunAsync(AppExitGuardianTarget target, IAppExitGuardianControl control,
        Action<string> report, CancellationToken cancellationToken = default)
    {
        try
        {
            if (target.ProcessId <= 0 || target.BirthFileTime <= 0) return InvalidRequest;
            _ = target.BirthUtc; // Reject values outside the FILETIME range before any process operation.
            var authentication = await control.AuthenticateAsync(target, cancellationToken).ConfigureAwait(false);
            if (authentication.AlreadyExited) return 0;
            if (!authentication.Authenticated)
            {
                Report("Guardião de saída: identidade do processo pai não confirmada. " + authentication.Detail);
                return InvalidRequest;
            }
            var result = await control.EnsureExitAsync(target, cancellationToken).ConfigureAwait(false);
            if (result.ForcedRecoveryAttempted)
                Report($"Guardião de saída: recuperação do processo pai {target.ProcessId}; término confirmado={result.Confirmed}.");
            else if (!result.Confirmed)
                Report($"Guardião de saída: término do processo pai {target.ProcessId} não confirmado. {result.Detail}");
            return result.Confirmed ? 0 : UnconfirmedExit;
        }
        catch (OperationCanceledException) { return UnconfirmedExit; }
        catch (Exception failure)
        {
            Report("Guardião de saída: " + failure.Message);
            return UnconfirmedExit;
        }

        void Report(string text) { try { report(text); } catch { /* Reporting never authorizes another process action. */ } }
    }

    private sealed class WindowsGuardianControl(AppProcessExit verifier) : IAppExitGuardianControl
    {
        public Task<AppParentAuthentication> AuthenticateAsync(AppExitGuardianTarget target, CancellationToken cancellationToken) =>
            verifier.AuthenticateCurrentParentAsync(target.ProcessId, target.BirthUtc, cancellationToken);

        public Task<AppProcessExitResult> EnsureExitAsync(AppExitGuardianTarget target, CancellationToken cancellationToken) =>
            verifier.EnsurePidExitAsync(target.ProcessId, target.BirthUtc, TimeSpan.FromSeconds(6),
                TimeSpan.FromSeconds(12), allowForcedRecovery: true, cancellationToken);
    }
}
