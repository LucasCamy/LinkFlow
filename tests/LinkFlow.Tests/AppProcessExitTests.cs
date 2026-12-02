using LinkFlow.App.Services;

namespace LinkFlow.Tests;

/// <summary>Fake process table, handles and clock only; never queries processes or starts an SDK/engine.</summary>
public sealed class AppProcessExitTests
{
    private static readonly DateTimeOffset Birth = new(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);
    private const string Image = @"D:\Program Files\LinkFlow\LinkFlow.App.exe";

    [Fact]
    public async Task Captures_identity_and_handle_before_signaling_and_confirms_real_absence()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).RequestExitAsync(() =>
        {
            Assert.Single(runtime.Leases);
            runtime.KernelExited.Add(42);
            runtime.Rows.Clear();
        }, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        Assert.True(result.Confirmed);
        Assert.True(result.GracefulSignalSent);
        Assert.False(result.ForcedRecoveryAttempted);
        Assert.Single(result.InitialTargets, p => p.ProcessId == 42);
        Assert.Empty(result.RemainingTargets);
        Assert.Equal(1, runtime.Leases[0].DisposeCalls);
    }

    [Fact]
    public async Task Legacy_process_still_in_WMI_is_not_absent_when_mutex_or_dotnet_lookup_says_gone()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        // No .NET Process lookup is part of the proof: the authoritative fake WMI row remains present.
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { },
            TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1));
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.False(result.Confirmed);
        Assert.False(result.ForcedRecoveryAttempted);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Signaled_kernel_handle_alone_does_not_confirm_WMI_absence_and_is_released()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.KernelExited.Add(42);
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { },
            TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.False(result.Confirmed);
        Assert.Equal(1, runtime.Leases[0].DisposeCalls);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Our_exited_handle_is_closed_before_a_later_successful_absence_query()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.KernelExited.Add(42);
        runtime.BeforeQuery = (_, _) =>
        {
            if (runtime.Leases.Any(p => p.DisposeCalls != 0)) runtime.Rows.Clear();
        };
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { },
            TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.True(result.Confirmed);
        Assert.Equal(1, runtime.Leases[0].DisposeCalls);
        Assert.True(runtime.QueryCalls >= 3);
    }

    [Fact]
    public async Task WMI_absence_alone_does_not_confirm_a_still_live_bound_process()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).RequestExitAsync(runtime.Rows.Clear,
            TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.False(result.Confirmed);
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Force_requires_explicit_opt_in_and_grace_then_waits_for_real_exit()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.OnTerminate = lease => runtime.Exit(lease.Identity.ProcessId);
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth,
            TimeSpan.FromMilliseconds(600), TimeSpan.FromSeconds(2), allowForcedRecovery: true);
        Assert.True(result.Confirmed);
        Assert.False(result.GracefulSignalSent);
        Assert.True(result.ForcedRecoveryAttempted);
        Assert.Equal([42], runtime.Terminated);
        Assert.True(runtime.TerminatedAt.Single() >= TimeSpan.FromMilliseconds(600));
        Assert.All(runtime.QueriedPids, p => Assert.Equal(42, p));
    }

    [Fact]
    public async Task A_stale_signaled_process_can_only_be_reaped_after_rebinding_its_same_identity()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.KernelExited.Add(42);
        runtime.OnTerminate = lease => runtime.Exit(lease.Identity.ProcessId);
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth,
            TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(2), true);
        Assert.True(result.Confirmed);
        Assert.Equal(2, runtime.Leases.Count);
        Assert.All(runtime.Leases, l => Assert.Equal(1, l.DisposeCalls));
        Assert.Equal([42], runtime.Terminated);
    }

    [Fact]
    public async Task Termination_returning_success_is_not_process_exit_evidence()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth,
            TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.False(result.Confirmed);
        Assert.True(result.ForcedRecoveryAttempted);
        Assert.Single(runtime.Terminated); // No repeated kill loop.
    }

    [Fact]
    public async Task Failed_process_handle_authentication_never_allows_force()
    {
        var runtime = new FakeRuntime { BindError = new UnauthorizedAccessException("denied") };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth,
            TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
        Assert.False(result.ForcedRecoveryAttempted);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Process_vanishing_before_bind_can_still_be_confirmed_by_successful_OS_absence()
    {
        var runtime = new FakeRuntime { BindError = new InvalidOperationException("exited") };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).RequestExitAsync(runtime.Rows.Clear,
            TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.True(result.Confirmed);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task PID_reuse_after_capture_is_rejected_and_new_process_is_not_terminated()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.OnDelay = () => runtime.Rows[0] = Owner(birth: Birth.AddSeconds(1));
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { },
            TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.IdentityChanged, result.Outcome);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task New_instance_during_shutdown_is_not_added_to_force_targets()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.OnDelay = () => { if (runtime.Rows.Count == 1) runtime.Rows.Add(Owner(43)); };
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { },
            TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.IdentityChanged, result.Outcome);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Directed_guardian_never_acts_on_other_app_instances_and_accepts_a_simulated_parent()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner(arguments: [Image, "--simulate"]));
        runtime.Rows.Add(Owner(43));
        runtime.OnTerminate = lease => runtime.Exit(lease.Identity.ProcessId);
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth,
            TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.True(result.Confirmed);
        Assert.Equal([42], runtime.Terminated);
        Assert.Single(runtime.Rows, p => p.ProcessId == 43);
        Assert.All(runtime.QueriedPids, p => Assert.Equal(42, p));
    }

    [Theory]
    [InlineData(false, 42)]
    [InlineData(true, 43)]
    public async Task Exit_request_separates_production_from_explicit_simulation(bool simulated, int expected)
    {
        var runtime = new FakeRuntime();
        runtime.Scope = runtime.Scope with { Simulated = simulated };
        runtime.Rows.Add(Owner());
        runtime.Rows.Add(Owner(43, arguments: [Image, "--simulate"]));
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => runtime.Exit(expected),
            TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.True(result.Confirmed);
        Assert.Single(result.InitialTargets, p => p.ProcessId == expected);
        Assert.Single(runtime.Rows, p => p.ProcessId != expected);
    }

    [Fact]
    public async Task Other_paths_sessions_self_screenshots_and_auxiliary_helpers_are_excluded()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.AddRange([
            Owner(900), Owner(43, path: @"D:\Other\LinkFlow.App.exe"), Owner(44, session: 2),
            Owner(45, arguments: [Image, "--screenshot", @"D:\shot.png"]),
            Owner(46, arguments: [Image, "--exit"]), Owner(47, arguments: [Image, "--install-service"]),
            Owner(48, arguments: [Image, "--exit-guardian", "42", "123"])
        ]);
        int signals = 0;
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => signals++, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.True(result.Confirmed);
        Assert.Empty(result.InitialTargets);
        Assert.Equal(0, signals);
        Assert.Empty(runtime.Leases);
    }

    [Fact]
    public async Task Reopened_UI_with_wait_pid_remains_an_owner_after_migration()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner(arguments: [Image, "--wait-pid", "10", "--tray"]));
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => runtime.Exit(42), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.True(result.Confirmed);
        Assert.Single(result.InitialTargets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Missing_image_session_or_arguments_is_unknown_and_never_forced(int missing)
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(new AppProcessIdentity(42, missing == 0 ? null : Image, missing == 1 ? null : 1,
            Birth, missing == 2 ? null : [Image]));
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task An_OS_query_error_is_not_an_empty_process_table()
    {
        var runtime = new FakeRuntime { QueryError = new UnauthorizedAccessException("WMI denied") };
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { }, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
        Assert.False(result.Confirmed);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Already_canceled_request_has_no_queries_signals_or_termination()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var runtime = new FakeRuntime();
        int signals = 0;
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => signals++, TimeSpan.Zero, TimeSpan.FromSeconds(1), true, cancel.Token);
        Assert.Equal(AppProcessExitOutcome.Canceled, result.Outcome);
        Assert.Equal(0, runtime.QueryCalls);
        Assert.Equal(0, signals);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Cancellation_at_grace_boundary_prevents_a_new_termination()
    {
        using var cancel = new CancellationTokenSource();
        var runtime = new FakeRuntime { OnDelay = cancel.Cancel };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth,
            TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), true, cancel.Token);
        Assert.Equal(AppProcessExitOutcome.Canceled, result.Outcome);
        Assert.Empty(runtime.Terminated);
        Assert.All(runtime.Leases, l => Assert.Equal(1, l.DisposeCalls));
    }

    [Fact]
    public async Task Total_timeout_does_not_wait_forever_for_an_OS_provider_ignoring_cancellation()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<AppProcessIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new FakeRuntime { PendingQuery = pending.Task };
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { }, TimeSpan.Zero, TimeSpan.FromMilliseconds(40))
            .WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.Empty(runtime.Terminated);
        pending.SetResult(Array.Empty<AppProcessIdentity>());
    }

    [Fact]
    public async Task Handle_returned_after_timeout_is_disposed_and_cannot_be_terminated()
    {
        var pending = new TaskCompletionSource<IAppProcessLease>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new FakeRuntime { PendingBind = pending.Task };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromMilliseconds(40), true)
            .WaitAsync(TimeSpan.FromSeconds(3));
        var late = new FakeLease(runtime, Owner());
        pending.SetResult(late);
        await late.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.Equal(1, late.DisposeCalls);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task OS_discovery_time_is_part_of_the_grace_and_total_budget()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.BeforeQuery = (_, _) => runtime.Advance(TimeSpan.FromMilliseconds(600));
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.FromMilliseconds(900), TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.Empty(runtime.Terminated); // The second observation already exhausted the total budget.
    }

    [Fact]
    public async Task Synchronous_binding_exhausting_the_budget_disposes_its_handle_without_signal_or_force()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.BeforeBind = () => runtime.Advance(TimeSpan.FromSeconds(2));
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => throw new InvalidOperationException("must not signal"),
            TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.False(result.GracefulSignalSent);
        Assert.False(result.ForcedRecoveryAttempted);
        Assert.Equal(1, Assert.Single(runtime.Leases).DisposeCalls);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Synchronous_termination_exhausting_the_budget_stays_timed_out_without_a_second_action()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.OnTerminate = _ => runtime.Advance(TimeSpan.FromSeconds(2));
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.False(result.Confirmed);
        Assert.True(result.ForcedRecoveryAttempted);
        Assert.Single(runtime.Terminated);
        Assert.Equal(1, runtime.Leases[0].DisposeCalls);
    }

    [Fact]
    public async Task Delay_overshoot_is_a_deadline_instead_of_a_negative_timeout_observation_error()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        runtime.OnDelay = () => runtime.Advance(TimeSpan.FromSeconds(2));
        var result = await new AppProcessExit(runtime).RequestExitAsync(() => { }, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.False(result.Confirmed);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Native_binding_to_a_different_identity_is_disposed_and_never_eligible_for_force()
    {
        var runtime = new FakeRuntime { BoundIdentity = Owner(43) };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
        Assert.False(result.ForcedRecoveryAttempted);
        Assert.All(runtime.Leases, p => Assert.Equal(1, p.DisposeCalls));
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Failed_termination_stays_unconfirmed_is_not_repeated_and_has_bounded_diagnostic()
    {
        var runtime = new FakeRuntime { TerminateError = new UnauthorizedAccessException(new string('x', 5000)) };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
        Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
        Assert.True(result.ForcedRecoveryAttempted);
        Assert.Single(runtime.Terminated);
        Assert.Equal(1000, result.Detail!.Length);
    }

    [Fact]
    public async Task Unresponsive_termination_does_not_extend_the_callers_total_deadline()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new FakeRuntime { PendingTermination = pending.Task };
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromMilliseconds(40), true)
            .WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(result.Confirmed);
        Assert.Equal(AppProcessExitOutcome.TimedOut, result.Outcome);
        Assert.Single(runtime.Terminated);
        Assert.Equal(1, runtime.Leases[0].DisposeCalls);
        pending.SetResult();
    }

    [Fact]
    public async Task Wrong_image_or_session_for_directed_PID_is_rejected_and_not_claimed_absent()
    {
        foreach (var identity in new[] { Owner(path: @"D:\Other\LinkFlow.App.exe"), Owner(session: 2) })
        {
            var runtime = new FakeRuntime();
            runtime.Rows.Add(identity);
            var result = await new AppProcessExit(runtime).EnsurePidExitAsync(42, Birth, TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
            Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
            Assert.Empty(runtime.Terminated);
            Assert.Empty(runtime.Leases);
        }
    }

    [Fact]
    public async Task Duplicate_or_excessive_identity_rows_fail_closed()
    {
        foreach (int count in new[] { 2, 17 })
        {
            var runtime = new FakeRuntime();
            for (int i = 0; i < count; i++) runtime.Rows.Add(Owner(count == 2 ? 42 : 42 + i));
            var result = await new AppProcessExit(runtime).RequestExitAsync(() => { }, TimeSpan.Zero, TimeSpan.FromSeconds(1), true);
            Assert.Equal(AppProcessExitOutcome.Unverified, result.Outcome);
            Assert.Empty(runtime.Terminated);
        }
    }

    [Fact]
    public async Task Wait_pid_rejects_a_reused_creation_epoch_instead_of_waiting_or_killing_the_new_UI()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner(birth: Birth.AddSeconds(1)));
        var result = await new AppProcessExit(runtime).WaitForPidExitAsync(42, Birth, TimeSpan.FromSeconds(1));
        Assert.False(result.Confirmed);
        Assert.Empty(runtime.Leases);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Legacy_wait_pid_without_birth_cannot_adopt_a_process_created_after_the_helper()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner(birth: runtime.Scope.SelfBirthUtc.AddSeconds(1)));
        var result = await new AppProcessExit(runtime).WaitForPidExitAsync(42, null, TimeSpan.FromSeconds(1));
        Assert.False(result.Confirmed);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Guardian_authenticates_its_actual_parent_by_handle_path_session_and_creation_time()
    {
        var runtime = new FakeRuntime();
        runtime.Rows.Add(Owner());
        var result = await new AppProcessExit(runtime).AuthenticateCurrentParentAsync(42, Birth);
        Assert.True(result.Authenticated);
        Assert.False(result.AlreadyExited);
        Assert.Equal(42, result.Identity!.ProcessId);
        Assert.Equal(1, runtime.Leases[0].DisposeCalls);
        Assert.All(runtime.QueriedPids, p => Assert.Equal(42, p));
    }

    [Fact]
    public async Task Guardian_rejects_an_arbitrary_nonparent_without_any_process_query()
    {
        var runtime = new FakeRuntime();
        var result = await new AppProcessExit(runtime).AuthenticateCurrentParentAsync(43, Birth);
        Assert.False(result.Authenticated);
        Assert.False(result.AlreadyExited);
        Assert.Equal(0, runtime.QueryCalls);
    }

    [Fact]
    public async Task Guardian_accepts_already_exited_only_from_successful_absence_of_its_actual_parent()
    {
        var runtime = new FakeRuntime();
        var result = await new AppProcessExit(runtime).AuthenticateCurrentParentAsync(42, Birth);
        Assert.False(result.Authenticated);
        Assert.True(result.AlreadyExited);
        Assert.Null(result.Detail);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Guardian_handles_parent_exiting_between_query_and_handle_binding()
    {
        var runtime = new FakeRuntime { BindError = new InvalidOperationException("parent exited") };
        runtime.Rows.Add(Owner());
        runtime.BeforeQuery = (count, _) => { if (count == 2) runtime.Rows.Clear(); };
        var result = await new AppProcessExit(runtime).AuthenticateCurrentParentAsync(42, Birth);
        Assert.True(result.AlreadyExited);
        Assert.False(result.Authenticated);
        Assert.Empty(runtime.Terminated);
    }

    [Fact]
    public async Task Guardian_query_denied_or_PID_reused_is_neither_authenticated_nor_already_exited()
    {
        var denied = new FakeRuntime { QueryError = new UnauthorizedAccessException("denied") };
        var reused = new FakeRuntime();
        reused.Rows.Add(Owner(birth: Birth.AddMilliseconds(1)));
        foreach (var runtime in new[] { denied, reused })
        {
            var result = await new AppProcessExit(runtime).AuthenticateCurrentParentAsync(42, Birth);
            Assert.False(result.Authenticated);
            Assert.False(result.AlreadyExited);
            Assert.NotNull(result.Detail);
            Assert.Empty(runtime.Terminated);
        }
    }

    [Fact]
    public void CIM_microsecond_comparison_does_not_invent_a_time_tolerance_or_accept_another_microsecond()
    {
        Assert.True(AppProcessExit.SameBirth(Birth.AddTicks(9), Birth));
        Assert.False(AppProcessExit.SameBirth(Birth.AddTicks(10), Birth));
    }

    [Fact]
    public void Identity_arguments_are_defensively_copied()
    {
        string[] args = [Image, "--tray"];
        var identity = Owner(arguments: args);
        args[1] = "--simulate";
        Assert.Equal("--tray", identity.Arguments![1]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)identity.Arguments)[1] = "--exit");
    }

    [Fact]
    public void Values_resembling_flags_do_not_change_the_process_simulation_or_helper_role()
    {
        Assert.True(AppProcessExit.IsInteractiveOwner([Image, "--lang", "--simulate"], simulated: false));
        Assert.True(AppProcessExit.IsInteractiveOwner([Image, "--wait-pid", "42", "--tray"], simulated: false));
        Assert.False(AppProcessExit.IsInteractiveOwner([Image, "--simulate", "--tray"], simulated: false));
    }

    private static AppProcessIdentity Owner(int pid = 42, string? path = Image, int session = 1,
        DateTimeOffset? birth = null, string[]? arguments = null) => new(pid, path, session, birth ?? Birth, arguments ?? [Image]);

    private sealed class FakeRuntime : IAppProcessRuntime
    {
        private long _ticks;
        public AppProcessScope Scope { get; set; } = new(900, Image, 1, Birth.AddMinutes(1), ParentProcessId: 42);
        public long Timestamp => _ticks;
        public TimeSpan Elapsed(long since) => TimeSpan.FromTicks(_ticks - since);
        public List<AppProcessIdentity> Rows { get; } = [];
        public List<FakeLease> Leases { get; } = [];
        public HashSet<int> KernelExited { get; } = [];
        public List<int> Terminated { get; } = [];
        public List<TimeSpan> TerminatedAt { get; } = [];
        public List<int?> QueriedPids { get; } = [];
        public int QueryCalls;
        public Exception? QueryError, BindError, TerminateError;
        public AppProcessIdentity? BoundIdentity;
        public Task<IReadOnlyList<AppProcessIdentity>>? PendingQuery;
        public Task<IAppProcessLease>? PendingBind;
        public Task? PendingTermination;
        public Action<int, int?>? BeforeQuery;
        public Action? BeforeBind;
        public Action? OnDelay;
        public Action<IAppProcessLease>? OnTerminate;
        public void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
        public Task<IReadOnlyList<AppProcessIdentity>> QueryAsync(int? processId, CancellationToken cancellationToken)
        {
            QueriedPids.Add(processId);
            BeforeQuery?.Invoke(++QueryCalls, processId);
            if (QueryError != null) return Task.FromException<IReadOnlyList<AppProcessIdentity>>(QueryError);
            if (PendingQuery != null) return PendingQuery;
            return Task.FromResult<IReadOnlyList<AppProcessIdentity>>(Rows.Where(x => !processId.HasValue || x.ProcessId == processId).ToArray());
        }
        public Task<IAppProcessLease> BindAsync(AppProcessIdentity identity, CancellationToken cancellationToken)
        {
            BeforeBind?.Invoke();
            if (BindError != null) return Task.FromException<IAppProcessLease>(BindError);
            if (PendingBind != null) return PendingBind;
            var lease = new FakeLease(this, BoundIdentity ?? identity);
            Leases.Add(lease);
            return Task.FromResult<IAppProcessLease>(lease);
        }
        public Task TerminateAsync(IAppProcessLease lease, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Terminated.Add(lease.Identity.ProcessId);
            TerminatedAt.Add(TimeSpan.FromTicks(_ticks));
            if (TerminateError != null) return Task.FromException(TerminateError);
            if (PendingTermination != null) return PendingTermination;
            OnTerminate?.Invoke(lease);
            return Task.CompletedTask;
        }
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Advance(delay);
            OnDelay?.Invoke();
            return Task.CompletedTask;
        }
        public void Exit(int pid) { KernelExited.Add(pid); Rows.RemoveAll(p => p.ProcessId == pid); }
    }

    private sealed class FakeLease(FakeRuntime runtime, AppProcessIdentity identity) : IAppProcessLease
    {
        public AppProcessIdentity Identity { get; } = identity;
        public bool ExitSignaled => runtime.KernelExited.Contains(Identity.ProcessId);
        public int DisposeCalls;
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() { DisposeCalls++; Disposed.TrySetResult(); }
    }
}
