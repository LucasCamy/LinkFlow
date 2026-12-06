using System.Windows;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;
using LinkFlow.Core;

namespace LinkFlow.App.Views;

public partial class HardwarePage
{
    private void ShowSetupStatus()
    {
        if (_vm == null || !IsVisible) return;
        var stamp = App.Current.Settings.Current.ComputerSetup;
        SetupStatus.Text = stamp == null || stamp.Computer != ComputerSetupSubmission.ComputerKey ? SetupUiText.NewComputer :
            stamp.Topology != ComputerTopology.Fingerprint(_vm.Snapshot) ? SetupUiText.ChangedComputer :
            SetupUiText.ReviewedComputer + " · " + stamp.ReviewedAtUtc.ToLocalTime().ToString("g", UiLanguage.Culture);
    }
    private void ComputerSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { CanBackup: true }) new ComputerSetupDialog(_vm) { Owner = Window.GetWindow(this) }.ShowDialog();
        ShowSetupStatus();
    }
}
