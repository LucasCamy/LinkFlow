using System.IO;
using System.Security.Cryptography;
using System.Text;
using LinkFlow.App.ViewModels;
using LinkFlow.Core;

namespace LinkFlow.App.Services;

public sealed record ComputerSetupStamp(string Computer, string Topology, DateTimeOffset ReviewedAtUtc, long Revision);

internal static class ComputerSetupSubmission
{
    internal static string ComputerKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName.ToUpperInvariant())));
    internal static void Validate(IEngineClient client, long revision, string topology)
    {
        if (!client.CanWrite || client.Snapshot is not { } snapshot || !ComputerTopology.Current(snapshot, client.IsConnected))
            throw new InvalidOperationException(SetupUiText.ReadOnly);
        if (client.Config.Revision != revision || ComputerTopology.Fingerprint(snapshot) != topology)
            throw new InvalidOperationException(SetupUiText.Stale);
    }
    internal static async Task<CommandReceipt> ApplyAsync(MainViewModel vm, ControlConfig before, ControlConfig prepared,
        string topology, ConfigBackup? backup, BackupSections sections, CancellationToken token, bool markComputerReviewed, Action? validateReview = null)
    {
        Validate(vm.Engine, before.Revision, topology);
        validateReview?.Invoke();
        vm.SetBackupStatus(SetupUiText.Applying);
        PreparedBackupImport? files = backup == null ? null : await BackupFileOperations.PrepareImportAsync(backup, sections, AppPaths.MediaDir,
            Path.Combine(AppPaths.UserDir, "media"), token);
        token.ThrowIfCancellationRequested();
        Validate(vm.Engine, before.Revision, topology);
        validateReview?.Invoke();
        var next = prepared.Clone();
        if (files?.MediaMap is { } map && sections.HasFlag(BackupSections.Lcd))
        {
            foreach (var item in next.Lcd.Media) if (map.TryGetValue(item.Path, out var path)) item.Path = path;
            if (next.Lcd.BackgroundPath is { } background && map.TryGetValue(background, out var imported)) next.Lcd.BackgroundPath = imported;
        }
        var receipt = await ReviewedConfigSubmission.SubmitAsync(vm.Engine, next, before.Revision, token);
        token.ThrowIfCancellationRequested();
        if (vm.Engine.Config.Revision > receipt.Revision) throw new InvalidOperationException(SetupUiText.Stale);
        string message = SetupUiText.Accepted;
        if (files?.MissingIncludedMedia > 0) message += OperationalText.Pick(" Algumas mídias não puderam ser copiadas.", " Some media could not be copied.");
        vm.OfferBackupUndo(before, message);
        if (files?.Ui is { } ui)
            App.Current.Settings.Update(s =>
            {
                if (ui.BatteryAlerts != null) s.BatteryAlerts = ui.BatteryAlerts;
                s.CloseToTray = ui.CloseToTray; s.MinimizeToTray = ui.MinimizeToTray;
                s.ShowTrayTemperature = ui.ShowTrayTemperature; s.AlertNotifications = ui.AlertNotifications; s.GlobalHotkeys = ui.GlobalHotkeys;
            });
        if (markComputerReviewed)
            App.Current.Settings.Update(s => s.ComputerSetup = new(ComputerKey, topology, DateTimeOffset.UtcNow, receipt.Revision));
        if (files?.Ui != null) App.Current.SettingsVm.NotifyAllChanged();
        return receipt;
    }
}
