using System.IO;

namespace LinkFlow.App.Services;

internal enum AppProcessExitOutcome { Confirmed, TimedOut, Unverified, IdentityChanged, Canceled }

internal sealed record AppProcessExitResult(
    AppProcessExitOutcome Outcome, bool GracefulSignalSent, bool ForcedRecoveryAttempted,
    IReadOnlyList<AppProcessIdentity> InitialTargets, IReadOnlyList<AppProcessIdentity> RemainingTargets,
    string? Detail)
{
    public bool Confirmed => Outcome == AppProcessExitOutcome.Confirmed;
}

/// <summary>Creation time is the Win32_Process UTC value (microsecond precision), never a PID alone.</summary>
internal sealed record AppProcessIdentity
{
    public AppProcessIdentity(int processId, string? imagePath, int? sessionId, DateTimeOffset? birthUtc,
        IEnumerable<string>? arguments)
    {
        ProcessId = processId;
        ImagePath = imagePath;
        SessionId = sessionId;
        BirthUtc = birthUtc;
        Arguments = arguments == null ? null : Array.AsReadOnly(arguments.ToArray());
    }

    public int ProcessId { get; }
    public string? ImagePath { get; }
    public int? SessionId { get; }
    public DateTimeOffset? BirthUtc { get; }
    public IReadOnlyList<string>? Arguments { get; }
}

internal sealed record AppProcessScope(int SelfProcessId, string ImagePath, int SessionId,
    DateTimeOffset SelfBirthUtc, bool Simulated = false, int? ParentProcessId = null);

internal sealed record AppParentAuthentication(bool Authenticated, AppProcessIdentity? Identity, string? Detail, bool AlreadyExited = false);

internal interface IAppProcessLease : IDisposable
{
    AppProcessIdentity Identity { get; }
    bool ExitSignaled { get; }
}

/// <summary>Only the Windows implementation performs OS queries; tests use an in-memory clock and identities.</summary>
internal interface IAppProcessRuntime
{
    AppProcessScope Scope { get; }
    long Timestamp { get; }
    TimeSpan Elapsed(long since);
    Task<IReadOnlyList<AppProcessIdentity>> QueryAsync(int? processId, CancellationToken cancellationToken);
    Task<IAppProcessLease> BindAsync(AppProcessIdentity identity, CancellationToken cancellationToken);
    Task TerminateAsync(IAppProcessLease lease, CancellationToken cancellationToken);
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>
/// A mutex release is not process-exit evidence. Capture identities before signaling the legacy event,
/// retain native handles, then require both a successful Win32_Process absence query and signaled handles.
/// Native/WMI calls may finish late; the caller's wait is bounded and no new termination starts after its deadline.
/// </summary>
internal sealed class AppProcessExit
{
    private const int MaximumTargets = 16;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);
    private readonly IAppProcessRuntime _runtime;

    public AppProcessExit(bool simulated = false) : this(new WindowsAppProcessRuntime(simulated)) { }
    internal AppProcessExit(IAppProcessRuntime runtime) => _runtime = runtime;

    public async Task<AppParentAuthentication> AuthenticateCurrentParentAsync(int processId,
        DateTimeOffset expectedBirthUtc, CancellationToken cancellationToken = default)
    {
        if (processId <= 0 || processId != _runtime.Scope.ParentProcessId || processId == _runtime.Scope.SelfProcessId)
            return new(false, null, "The requested process is not this helper's actual parent.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var rows = await _runtime.QueryAsync(processId, linked.Token)
                .WaitAsync(TimeSpan.FromSeconds(3), linked.Token).ConfigureAwait(false);
            if (rows.Count == 0) return new(false, null, null, AlreadyExited: true);
            if (rows.Count != 1) return new(false, null, "The parent identity is ambiguous.");
            var parent = rows[0];
            if (parent.ProcessId != processId || !Complete(parent) || parent.SessionId != _runtime.Scope.SessionId ||
                parent.ImagePath == null || !SamePath(parent.ImagePath, _runtime.Scope.ImagePath) ||
                !SameBirth(parent.BirthUtc!.Value, expectedBirthUtc) || parent.BirthUtc > _runtime.Scope.SelfBirthUtc)
                return new(false, null, "The actual parent's image, session or creation time does not match.");
            linked.Token.ThrowIfCancellationRequested();
            using var lease = await AwaitLeaseAsync(_runtime.BindAsync(parent, linked.Token), TimeSpan.FromSeconds(3), linked.Token)
                .ConfigureAwait(false);
            if (!SameIdentity(lease.Identity, parent)) return new(false, null, "The parent's bound identity changed.");
            linked.Token.ThrowIfCancellationRequested();
            return new(true, lease.Identity, null);
        }
        catch (Exception ex)
        {
            if (!linked.IsCancellationRequested)
            {
                try
                {
                    var after = await _runtime.QueryAsync(processId, linked.Token)
                        .WaitAsync(TimeSpan.FromSeconds(3), linked.Token).ConfigureAwait(false);
                    if (after.Count == 0) return new(false, null, null, AlreadyExited: true);
                }
                catch { /* A failed observation is never evidence of absence. */ }
            }
            return new(false, null, Limited(ex.Message));
        }
        finally { linked.Cancel(); }
    }

    public Task<AppProcessExitResult> RequestExitAsync(Action signalExit, TimeSpan gracePeriod,
        TimeSpan totalTimeout, bool allowForcedRecovery = false, CancellationToken cancellationToken = default) =>
        RunAsync(signalExit, gracePeriod, totalTimeout, allowForcedRecovery, null, null, cancellationToken);

    internal Task<AppProcessExitResult> WaitForOwnersExitAsync(TimeSpan timeout) =>
        RunAsync(null, timeout, timeout, false, null, null, default);

    public Task<AppProcessExitResult> WaitForPidExitAsync(int processId, DateTimeOffset? expectedBirthUtc,
        TimeSpan totalTimeout, CancellationToken cancellationToken = default)
    {
        if (processId <= 0 || processId == _runtime.Scope.SelfProcessId)
            throw new ArgumentOutOfRangeException(nameof(processId));
        return RunAsync(null, totalTimeout, totalTimeout, false, processId, expectedBirthUtc, cancellationToken);
    }

    /// <summary>The caller must authenticate its parent separately; this method never discovers additional force targets.</summary>
    public Task<AppProcessExitResult> EnsurePidExitAsync(int processId, DateTimeOffset expectedBirthUtc,
        TimeSpan gracePeriod, TimeSpan totalTimeout, bool allowForcedRecovery = false,
        CancellationToken cancellationToken = default)
    {
        if (processId <= 0 || processId == _runtime.Scope.SelfProcessId)
            throw new ArgumentOutOfRangeException(nameof(processId));
        return RunAsync(null, gracePeriod, totalTimeout, allowForcedRecovery, processId, expectedBirthUtc, cancellationToken);
    }

    private async Task<AppProcessExitResult> RunAsync(Action? signalExit, TimeSpan gracePeriod,
        TimeSpan totalTimeout, bool allowForcedRecovery, int? onlyPid, DateTimeOffset? expectedBirthUtc,
        CancellationToken cancellationToken)
    {
        if (totalTimeout <= TimeSpan.Zero || totalTimeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(totalTimeout));
        if (gracePeriod < TimeSpan.Zero || gracePeriod > totalTimeout)
            throw new ArgumentOutOfRangeException(nameof(gracePeriod));
        long started = _runtime.Timestamp;
        using var timeout = new CancellationTokenSource(totalTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        CancellationToken token = linked.Token;
        var leases = new List<IAppProcessLease>(MaximumTargets);
        var initial = new List<AppProcessIdentity>(MaximumTargets);
        IReadOnlyList<AppProcessIdentity> remaining = Array.Empty<AppProcessIdentity>();
        var attempted = new HashSet<int>();
        var previouslyBound = new HashSet<int>();
        bool signaled = false, forced = false, uncertain = false;
        string? detail = null;

        TimeSpan Remaining() => totalTimeout - _runtime.Elapsed(started);
        TimeSpan WaitBudget()
        {
            TimeSpan remainingBudget = Remaining();
            // The clock can cross the boundary between CheckDeadline and WaitAsync.
            return remainingBudget > TimeSpan.Zero ? remainingBudget : TimeSpan.Zero;
        }
        void CheckDeadline()
        {
            token.ThrowIfCancellationRequested();
            if (Remaining() <= TimeSpan.Zero) throw new TimeoutException("The total process-exit deadline elapsed.");
        }
        AppProcessExitResult Result(AppProcessExitOutcome outcome) => new(outcome, signaled, forced,
            Array.AsReadOnly(initial.ToArray()), remaining, detail);

        try
        {
            CheckDeadline();
            var first = await QueryAsync().ConfigureAwait(false);
            remaining = first;
            foreach (var target in first)
            {
                initial.Add(target);
                try
                {
                    CheckDeadline();
                    var lease = await AwaitLeaseAsync(_runtime.BindAsync(target, token), Remaining(), token).ConfigureAwait(false);
                    if (!SameIdentity(lease.Identity, target))
                    {
                        lease.Dispose();
                        throw new InvalidDataException("The process identity changed while binding its handle.");
                    }
                    leases.Add(lease);
                    previouslyBound.Add(target.ProcessId);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not TimeoutException)
                {
                    uncertain = true;
                    detail = Limited(ex.Message);
                }
            }
            CheckDeadline();
            // Even an unverified legacy owner can receive a graceful request; it can never be force-targeted.
            if (signalExit != null && first.Count != 0)
            {
                signalExit();
                signaled = true;
            }

            while (true)
            {
                CheckDeadline();
                remaining = await QueryAsync().ConfigureAwait(false);
                bool liveHandle = false;
                for (int index = leases.Count - 1; index >= 0; index--)
                {
                    var lease = leases[index];
                    bool exited = false;
                    try { exited = lease.ExitSignaled; liveHandle |= !exited; }
                    catch (Exception ex)
                    {
                        uncertain = true;
                        liveHandle = true;
                        detail = Limited(ex.Message);
                    }
                    if (exited)
                    {
                        // Do not keep a terminated process object alive ourselves while requiring WMI absence.
                        lease.Dispose();
                        leases.RemoveAt(index);
                    }
                }
                // A successful OS absence query is necessary even if every kernel handle is already signaled.
                if (remaining.Count == 0 && !liveHandle) return Result(AppProcessExitOutcome.Confirmed);

                foreach (var target in remaining)
                {
                    var original = initial.FirstOrDefault(x => x.ProcessId == target.ProcessId);
                    if (original == null || !SameIdentity(original, target))
                    {
                        detail = "A new or reused process identity appeared during shutdown; it was not terminated.";
                        return Result(AppProcessExitOutcome.IdentityChanged);
                    }
                }

                if (allowForcedRecovery && _runtime.Elapsed(started) >= gracePeriod)
                {
                    foreach (var target in remaining)
                    {
                        if (!previouslyBound.Contains(target.ProcessId) || !attempted.Add(target.ProcessId)) continue;
                        CheckDeadline();
                        IAppProcessLease? rebound = null;
                        try
                        {
                            var lease = leases.FirstOrDefault(x => SameIdentity(x.Identity, target)) ??
                                (rebound = await AwaitLeaseAsync(_runtime.BindAsync(target, token), Remaining(), token).ConfigureAwait(false));
                            if (!SameIdentity(lease.Identity, target))
                                throw new InvalidDataException("The target changed before guarded recovery.");
                            CheckDeadline();
                            forced = true;
                            Task termination = _runtime.TerminateAsync(lease, token);
                            CheckDeadline();
                            await termination.WaitAsync(WaitBudget(), token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException and not TimeoutException)
                        {
                            uncertain = true;
                            detail = Limited(ex.Message);
                        }
                        finally { rebound?.Dispose(); }
                    }
                }
                CheckDeadline();
                Task delay = _runtime.DelayAsync(Min(PollInterval, Remaining()), token);
                CheckDeadline();
                await delay.WaitAsync(WaitBudget(), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return Result(cancellationToken.IsCancellationRequested ? AppProcessExitOutcome.Canceled :
                uncertain ? AppProcessExitOutcome.Unverified : AppProcessExitOutcome.TimedOut);
        }
        catch (TimeoutException ex)
        {
            detail ??= Limited(ex.Message);
            return Result(uncertain ? AppProcessExitOutcome.Unverified : AppProcessExitOutcome.TimedOut);
        }
        catch (Exception ex)
        {
            detail = Limited(ex.Message);
            return Result(AppProcessExitOutcome.Unverified);
        }
        finally
        {
            // Cancel before releasing handles so a late OS operation cannot initiate another mutation.
            linked.Cancel();
            foreach (var lease in leases)
                try { lease.Dispose(); } catch { /* Cleanup cannot turn an unconfirmed exit into success. */ }
        }

        async Task<IReadOnlyList<AppProcessIdentity>> QueryAsync()
        {
            CheckDeadline();
            Task<IReadOnlyList<AppProcessIdentity>> query = _runtime.QueryAsync(onlyPid, token);
            // Runtime calls can do synchronous work before returning a Task. Never pass a negative
            // remaining budget to WaitAsync and misclassify its ArgumentOutOfRangeException as unknown.
            CheckDeadline();
            var rows = await query.WaitAsync(WaitBudget(), token).ConfigureAwait(false);
            CheckDeadline();
            var selected = new List<AppProcessIdentity>(MaximumTargets);
            var seen = new HashSet<int>();
            foreach (var row in rows)
            {
                if (!seen.Add(row.ProcessId)) throw new InvalidDataException("Duplicate process identity in the OS query.");
                if (row.ProcessId == _runtime.Scope.SelfProcessId || (onlyPid.HasValue && row.ProcessId != onlyPid)) continue;
                bool otherSession = row.SessionId.HasValue && row.SessionId != _runtime.Scope.SessionId;
                bool otherImage = row.ImagePath != null && !SamePath(row.ImagePath, _runtime.Scope.ImagePath);
                if (onlyPid.HasValue && (otherSession || otherImage))
                    throw new InvalidDataException("The requested PID has a different image or session.");
                if (otherSession || otherImage) continue;
                if (!Complete(row)) throw new InvalidDataException("The application process identity could not be verified.");
                if (onlyPid.HasValue)
                {
                    if ((expectedBirthUtc.HasValue && !SameBirth(row.BirthUtc!.Value, expectedBirthUtc.Value)) ||
                        row.BirthUtc > _runtime.Scope.SelfBirthUtc)
                        throw new InvalidDataException("The requested process ID belongs to a different creation epoch.");
                }
                else if (!IsInteractiveOwner(row.Arguments!, _runtime.Scope.Simulated)) continue;
                if (selected.Count == MaximumTargets) throw new InvalidDataException("Too many application process identities.");
                selected.Add(row);
            }
            return Array.AsReadOnly(selected.ToArray());
        }
    }

    internal static bool Complete(AppProcessIdentity identity) => identity.ProcessId > 0 &&
        identity.SessionId is >= 0 && identity.BirthUtc.HasValue &&
        identity.ImagePath is { Length: > 0 and <= 32767 } && Path.IsPathFullyQualified(identity.ImagePath) &&
        identity.Arguments is { Count: > 0 and <= 256 } && identity.Arguments.All(a => a.Length <= 32767);

    internal static bool SameIdentity(AppProcessIdentity a, AppProcessIdentity b) =>
        a.ProcessId == b.ProcessId && a.SessionId == b.SessionId && a.BirthUtc.HasValue && b.BirthUtc.HasValue &&
        SameBirth(a.BirthUtc.Value, b.BirthUtc.Value) && a.ImagePath != null && b.ImagePath != null &&
        SamePath(a.ImagePath, b.ImagePath) && a.Arguments != null && b.Arguments != null &&
        a.Arguments.SequenceEqual(b.Arguments, StringComparer.Ordinal);

    // CIM_DATETIME retains microseconds, whereas GetProcessTimes returns 100ns FILETIME ticks.
    internal static bool SameBirth(DateTimeOffset a, DateTimeOffset b) => a.UtcTicks / 10 == b.UtcTicks / 10;
    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    internal static bool IsInteractiveOwner(IReadOnlyList<string> arguments, bool simulated)
    {
        bool isSimulated = false;
        for (int index = 1; index < arguments.Count; index++)
        {
            switch (arguments[index].ToLowerInvariant())
            {
                case "--simulate": isSimulated = true; break;
                case "--exit":
                case "--screenshot":
                case "--exit-guardian":
                case "--install-driver":
                case "--install-service":
                case "--uninstall-service":
                case "--start-service":
                case "--stop-service": return false;
                // Like StartupOptions, consume values: a language/group value resembling a flag is not a switch.
                // --wait-pid is deliberately not auxiliary: the reopened UI retains it after becoming the owner.
                case "--wait-pid":
                case "--wait-start-filetime":
                case "--page":
                case "--detail":
                case "--hw-detail":
                case "--lang":
                case "--select":
                case "--screenshot-group":
                case "--size": index++; break;
            }
        }
        return simulated == isSimulated;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static string Limited(string message) => message[..Math.Min(message.Length, 1000)];

    private static async Task<IAppProcessLease> AwaitLeaseAsync(Task<IAppProcessLease> pending, TimeSpan remaining, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("The total process-exit deadline elapsed during handle binding.");
            return await pending.WaitAsync(remaining, token).ConfigureAwait(false);
        }
        catch
        {
            // A provider ignoring cancellation may return a handle after the caller's total timeout.
            // That late handle has one cleanup owner and can never become a new termination target.
            _ = pending.ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion)
                {
                    try { task.Result.Dispose(); } catch { }
                }
                else _ = task.Exception;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }
}
