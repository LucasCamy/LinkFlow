using System.ComponentModel;
using System.Windows;
using LinkFlow.App.ViewModels;
using LinkFlow.Core;

namespace LinkFlow.App.Views;

public partial class ComputerSetupDialog : Window
{
    private readonly MainViewModel _main;
    public ComputerSetupViewModel Model { get; }
    public ComputerSetupDialog(MainViewModel main, ConfigBackup? backup = null, bool importOnly = false)
    {
        InitializeComponent(); _main = main; Model = new(main, backup, importOnly); DataContext = Model;
        Model.ApplyRequested += Apply;
        main.SnapshotApplied += Model.OnSnapshot;
        Closed += (_, _) => { main.SnapshotApplied -= Model.OnSnapshot; Model.ApplyRequested -= Apply; };
    }
    private async void Apply() => await Model.ApplyAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) { if (!Model.IsBusy) Close(); }
    protected override void OnClosing(CancelEventArgs e) { if (Model.IsBusy) e.Cancel = true; base.OnClosing(e); }
    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = SetupUiText.ChooseFile, Filter = "LinkFlow (*.linkflow)|*.linkflow|JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) == true) await Model.LoadBackupAsync(dialog.FileName);
    }
    private void Calibration_Click(object sender, RoutedEventArgs e)
    {
        if (_main.CanControl && Model.ShowCalibration) new CalibrationDialog(_main) { Owner = this }.ShowDialog();
    }
}
