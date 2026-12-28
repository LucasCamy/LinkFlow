using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage() => InitializeComponent();

    public void ShowSafety() => SettingsTabs.SelectedItem = SafetyTab;
    public void ShowUpdates() => SettingsTabs.SelectedItem = UpdatesTab;

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await App.Current.Updates.CheckAsync();
    private async void UpdateAction_Click(object sender, RoutedEventArgs e) => await App.Current.Updates.RunActionAsync();
    private void CancelUpdateDownload_Click(object sender, RoutedEventArgs e) => App.Current.Updates.CancelDownload();
    private void OpenUpdateDownloads_Click(object sender, RoutedEventArgs e) => App.Current.Updates.OpenDownloads();
    private async void RestoreUpdateConfiguration_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this), ViewModels.ReliabilityUiText.RestoreReview,
                ViewModels.ReliabilityUiText.RestoreConfiguration, MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await App.Current.Updates.RestorePreviousConfigurationAsync();
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Não foi possível abrir {path}: {ex.Message}");
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenFolder(Log.CurrentLogDir);
    private void OpenConfig_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.SharedDir);
    private void ExitApp_Click(object sender, RoutedEventArgs e) => App.Current.ExitApplication();
    private void RestartForLanguage_Click(object sender, RoutedEventArgs e) => App.Current.RestartInterface();
    private async void Diagnostic_Click(object sender, RoutedEventArgs e) => await DiagnosticService.GenerateAsync(Owner, Owner.ViewModel);

    private MainWindow Owner => (MainWindow)Window.GetWindow(this);

    private async void ExportBackup_Click(object sender, RoutedEventArgs e) => await BackupService.ExportAsync(Owner, Owner.ViewModel);
    private async void ImportBackup_Click(object sender, RoutedEventArgs e) => await BackupService.ImportAsync(Owner, Owner.ViewModel);

    private void Backup_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = Owner.ViewModel.CanImportBackup && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } f &&
                    (f[0].EndsWith(ConfigBackup.Extension, StringComparison.OrdinalIgnoreCase) || f[0].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Backup_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } f)
        {
            e.Handled = true;
            await BackupService.ImportAsync(Owner, Owner.ViewModel, f[0]);
        }
    }

    private void InstallService_Click(object sender, RoutedEventArgs e) => App.Current.SettingsVm.InstallService();
    private void UninstallService_Click(object sender, RoutedEventArgs e) => App.Current.SettingsVm.UninstallService();
    private void RestartService_Click(object sender, RoutedEventArgs e) => App.Current.SettingsVm.RestartService();
    private void RestartAsAdmin_Click(object sender, RoutedEventArgs e) => App.Current.SettingsVm.RestartAsAdmin();
}
