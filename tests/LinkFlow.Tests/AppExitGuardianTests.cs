using LinkFlow.App;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public sealed class AppExitGuardianTests
{
    private static readonly AppExitGuardianTarget Target = new(1234,
        new DateTimeOffset(2026, 12, 1, 23, 0, 0, TimeSpan.Zero).ToFileTime());

    [Theory]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    public void Only_a_released_remote_client_or_simulation_authorizes_a_guardian(
        bool simulated, bool remote, bool released, bool expected)
    {
        Assert.Equal(expected, AppExitGuardian.CanLaunch(simulated, remote, released));
    }

    [Fact]
    public async Task An_unverified_parent_never_reaches_the_termination_boundary_even_if_reporting_throws()
    {
        var control = new Control { Authentication = new(false, null, "wrong birth or session") };
        int result = await AppExitGuardian.RunAsync(Target, control, _ => throw new InvalidOperationException("observer"));
        Assert.Equal(AppExitGuardian.InvalidRequest, result);
        Assert.Equal(0, control.EnsureCalls);
    }

    [Fact]
    public async Task Successful_absence_of_the_actual_parent_needs_no_recovery_or_warning()
    {
        var control = new Control { Authentication = new(false, null, null, AlreadyExited: true) };
        var messages = new List<string>();
        Assert.Equal(0, await AppExitGuardian.RunAsync(Target, control, messages.Add));
        Assert.Empty(messages);
        Assert.Equal(0, control.EnsureCalls);
    }

    [Fact]
    public async Task Recovery_uses_only_the_authenticated_parent_epoch_and_requires_actual_exit_confirmation()
    {
        var control = new Control
        {
            Result = new(AppProcessExitOutcome.Confirmed, false, true, [], [], null)
        };
        Assert.Equal(0, await AppExitGuardian.RunAsync(Target, control, _ => { }));
        Assert.Equal(Target, control.EnsuredTarget);
        Assert.Equal(1, control.EnsureCalls);
    }

    [Fact]
    public async Task A_termination_request_that_does_not_confirm_exit_returns_failure()
    {
        var control = new Control
        {
            Result = new(AppProcessExitOutcome.TimedOut, false, true, [], [], "still held by Windows")
        };
        Assert.Equal(AppExitGuardian.UnconfirmedExit, await AppExitGuardian.RunAsync(Target, control, _ => { }));
    }

    [Fact]
    public async Task Canceling_authentication_never_starts_recovery()
    {
        var control = new Control { AuthenticationFailure = new OperationCanceledException() };
        Assert.Equal(AppExitGuardian.UnconfirmedExit, await AppExitGuardian.RunAsync(Target, control, _ => { }));
        Assert.Equal(0, control.EnsureCalls);
    }

    [Fact]
    public void Guardian_and_relaunch_arguments_preserve_the_process_birth_and_reject_conflicting_modes()
    {
        string birth = Target.BirthFileTime.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var guardian = StartupOptions.Parse(["--exit-guardian", "1234", birth, "--simulate"]);
        Assert.Equal(Target, guardian.ExitGuardian);
        Assert.True(guardian.ExitGuardianRequested);
        var relaunch = StartupOptions.Parse(["--wait-pid", "1234", "--wait-start-filetime", birth]);
        Assert.Equal(1234, relaunch.WaitPid);
        Assert.Equal(Target.BirthFileTime, relaunch.WaitStartFileTime);
        Assert.False(relaunch.InvalidWaitIdentity);
        Assert.Null(StartupOptions.Parse(["--exit-guardian", "1234", birth, "--install-service"]).ExitGuardian);
        Assert.Null(StartupOptions.Parse(["--exit-guardian", "1234", birth, "--exit-guardian", "1234", birth]).ExitGuardian);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("not-a-pid")]
    public void Invalid_wait_pids_are_not_silently_treated_as_absent(string value)
    {
        var options = StartupOptions.Parse(["--wait-pid", value]);
        Assert.True(options.WaitPidRequested);
        Assert.True(options.InvalidWaitIdentity);
    }

    [Fact]
    public void A_birth_without_a_pid_and_an_out_of_range_guardian_birth_are_invalid()
    {
        Assert.True(StartupOptions.Parse(["--wait-start-filetime", "123"]).InvalidWaitIdentity);
        var guardian = StartupOptions.Parse(["--exit-guardian", "1234", long.MaxValue.ToString()]);
        Assert.True(guardian.ExitGuardianRequested);
        Assert.Null(guardian.ExitGuardian);
    }

    private sealed class Control : IAppExitGuardianControl
    {
        public AppParentAuthentication Authentication = new(true, null, null);
        public AppProcessExitResult Result = new(AppProcessExitOutcome.Confirmed, false, false, [], [], null);
        public Exception? AuthenticationFailure;
        public int EnsureCalls;
        public AppExitGuardianTarget? EnsuredTarget;
        public Task<AppParentAuthentication> AuthenticateAsync(AppExitGuardianTarget target, CancellationToken cancellationToken) =>
            AuthenticationFailure is { } failure ? Task.FromException<AppParentAuthentication>(failure) : Task.FromResult(Authentication);
        public Task<AppProcessExitResult> EnsureExitAsync(AppExitGuardianTarget target, CancellationToken cancellationToken)
        {
            EnsureCalls++;
            EnsuredTarget = target;
            return Task.FromResult(Result);
        }
    }
}
