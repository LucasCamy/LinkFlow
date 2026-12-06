using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;

namespace LinkFlow.Tests;

public sealed class ComputerSetupTests
{
    [Fact]
    public void Temporarily_unavailable_integrations_preserve_the_saved_sync_preference()
    {
        var config = new ControlConfig();
        var row = new SetupIntegrationRow("GPU", false, true, (c, selected) => c.Rgb.SyncGpu = selected);
        Assert.True(row.Selected);
        row.Selected = false;
        row.Apply(config);
        Assert.True(config.Rgb.SyncGpu);
    }

    [Fact]
    public Task Navigation_and_restart_only_edit_a_draft_and_never_calibrate() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client);
        var setup = new ComputerSetupViewModel(main); string before = Serialize(client.Config);
        Assert.True(setup.IsComputer); setup.Next(); Assert.True(setup.IsDevices);
        setup.Devices[0].Name = "Nome em revisão"; setup.Devices[0].Group = "Radiador";
        setup.Next(); Assert.True(setup.IsImport); setup.Next(); Assert.True(setup.IsReview);
        Assert.Contains(setup.Summary, s => s.Contains("Nome em revisão"));
        setup.BackCommand.Execute(null); setup.Restart();
        Assert.True(setup.IsComputer); Assert.Equal(before, Serialize(client.Config));
        Assert.Equal(0, client.Submissions); Assert.Equal(0, client.Calibrations); Assert.Equal(0, client.Mutations);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Import_requires_mapping_and_review_and_does_not_activate_profiles_while_saving() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client); byte original = client.Config.GlobalPercent;
        var setup = new ComputerSetupViewModel(main, ProfileImportReviewTests.Backup(), importOnly: true);
        Assert.True(setup.IsImport); setup.Next(); Assert.True(setup.IsMapping); Assert.False(setup.CanNext);
        foreach (var row in setup.Mappings) row.Selected = row.Options.First(o => o.Key != null);
        Assert.False(setup.CanNext); setup.MappingsConfirmed = true; Assert.True(setup.CanNext);
        setup.Next(); Assert.True(setup.IsReview); Assert.Equal(0, client.Submissions);
        await setup.ApplyAsync();
        Assert.True(setup.IsDone, setup.Error); Assert.Equal(1, client.Submissions); Assert.Equal(original, client.Config.GlobalPercent);
        Assert.Single(client.Config.Profiles); Assert.Equal(0, client.Mutations); Assert.Equal(0, client.Calibrations);
    });

    [Fact]
    public Task Changing_a_destination_clears_the_mapping_confirmation() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client);
        var setup = new ComputerSetupViewModel(main, ProfileImportReviewTests.Backup(), true); setup.Next();
        foreach (var row in setup.Mappings) row.Selected = row.Options.First(o => o.Key != null);
        setup.MappingsConfirmed = true; Assert.True(setup.CanNext);
        setup.Mappings[0].Selected = setup.Mappings[0].Options.First(o => o.Skip);
        Assert.False(setup.MappingsConfirmed); Assert.False(setup.CanNext); await Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Revision_or_hardware_changes_block_the_draft_until_restart(bool hardware) => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client); var setup = new ComputerSetupViewModel(main);
        setup.Next(); setup.Next(); setup.Next(); Assert.True(setup.CanApply);
        if (hardware) client.State.Fans.RemoveAt(0); else client.Config.Revision++;
        setup.OnSnapshot(); Assert.False(setup.CanApply); await setup.ApplyAsync(); Assert.Equal(0, client.Submissions);
        setup.Restart(); Assert.True(setup.CanNext); await Task.CompletedTask;
    });

    [Fact]
    public Task Disconnected_and_stale_snapshots_cannot_submit_or_mark_setup_complete() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client); var setup = new ComputerSetupViewModel(main);
        client.Connected = false; Assert.False(setup.CanNext); Assert.NotEmpty(setup.StateNotice);
        client.Connected = true; client.State.Timestamp = DateTime.Now.AddSeconds(-10); Assert.False(setup.CanNext);
        await setup.ApplyAsync(); Assert.Equal(0, client.Submissions); Assert.False(setup.IsDone);
    });

    [Fact]
    public Task Final_submission_uses_the_reviewed_revision_and_a_conflict_does_not_report_completion() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client);
        var setup = new ComputerSetupViewModel(main, ProfileImportReviewTests.Backup(), true); setup.Next();
        foreach (var row in setup.Mappings) row.Selected = row.Options.First(o => o.Key != null);
        setup.MappingsConfirmed = true; setup.Next();
        long reviewed = client.Config.Revision; client.BeforeSubmit = () => client.Config.Revision++;
        await setup.ApplyAsync();
        Assert.False(setup.IsDone); Assert.NotEmpty(setup.Error); Assert.Equal(reviewed, client.Request!.ExpectedRevision);
        Assert.Empty(client.Config.Profiles); Assert.Equal(0, client.Mutations); Assert.True(main.CanImportBackup);
    });

    [Fact]
    public Task Deselecting_all_profiles_does_not_enable_a_noop_import() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client);
        var setup = new ComputerSetupViewModel(main, ProfileImportReviewTests.Backup(), true);
        foreach (var p in setup.Profiles) p.Include = false;
        Assert.False(setup.CanNext); Assert.Equal(0, client.Submissions); await Task.CompletedTask;
    });

    [Fact]
    public Task Programmatic_legacy_import_cannot_bypass_device_review() => OnUi(async () =>
    {
        using var client = new Client(); using var main = CreateMain(client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => BackupService.ApplyAsync(main, ProfileImportReviewTests.Backup(), BackupSections.Profiles, "fixture"));
        Assert.Equal(0, client.Submissions);
    });

    [Fact]
    public void Computer_review_stamp_roundtrips_with_user_settings_and_defaults_to_unreviewed()
    {
        var stamp = new ComputerSetupStamp(ComputerSetupSubmission.ComputerKey, "topology", DateTimeOffset.UtcNow, 27);
        var settings = new UiSettings { ComputerSetup = stamp };
        Assert.Equal(stamp, JsonSerializer.Deserialize<UiSettings>(Serialize(settings), Json.Compact)!.ComputerSetup);
        Assert.Null(JsonSerializer.Deserialize<UiSettings>("{}", Json.Compact)!.ComputerSetup);
    }

    private static MainViewModel CreateMain(Client client) => new(client, Dispatcher.CurrentDispatcher,
        Path.Combine(Path.GetTempPath(), "linkflow-setup-alerts-" + Guid.NewGuid().ToString("N") + ".json"));
    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json.Compact);
    private static Task OnUi(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); done.TrySetResult(); } catch (Exception ex) { done.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
    private sealed class Client : IEngineClient
    {
        public ControlConfig Config { get; private set; } = new() { Revision = 7, Lcd = new() { Language = UiLanguage.Culture.Name } };
        public EngineSnapshot State { get; } = ProfileImportReviewTests.Ready();
        public bool Connected = true;
        public int Submissions, Mutations, Calibrations;
        public Action? BeforeSubmit;
        public EngineCommandRequest? Request;
        public bool IsRemote => true;
        public bool IsConnected => Connected;
        public bool IsSimulated => true;
        public string ModeDescription => "UI fixture";
        public EngineSnapshot? Snapshot => State;
        public event Action<CommandReceipt>? CommandUpdated;
        private readonly List<CommandReceipt> _operations = [];
        public IReadOnlyList<CommandReceipt> Operations => _operations;
#pragma warning disable CS0067
        public event Action<EngineSnapshot>? SnapshotUpdated;
        public event Action<ControlConfig>? ConfigChanged;
        public event Action<ControlConfig>? AnyConfigChanged;
        public event Action<EngineAlert>? AlertRaised;
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public string SubmitCommand(EngineCommandRequest request)
        {
            Submissions++; Request = request; BeforeSubmit?.Invoke();
            bool accepted = request.ExpectedRevision == Config.Revision;
            if (accepted) { Config = request.Config!.Clone(); Config.Revision++; }
            var receipt = new CommandReceipt { Id = request.Id, Kind = request.Kind, Revision = Config.Revision, State = accepted ? CommandState.Accepted : CommandState.Conflict, Message = "fixture" };
            _operations.Add(receipt); CommandUpdated?.Invoke(receipt); return request.Id;
        }
        public void UpdateConfig(Action<ControlConfig> mutate) { Mutations++; mutate(Config); }
        public void ReplaceConfig(ControlConfig config) => throw new InvalidOperationException();
        public void Start() { }
        public void RequestLcdFrame() { }
        public void NotifyResume() { }
        public void RefreshRgb() { }
        public void RescanDevices() { }
        public void SetCurveTest(float? temperature) { }
        public void StartCalibration() => Calibrations++;
        public void CancelCalibration() { }
        public void SetSensorDemand(SensorDemand demand) { }
        public Task ShutdownAsync(bool restoreHardwareMode = true) => Task.CompletedTask;
        public void Dispose() { }
    }
}
