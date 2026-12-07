using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LinkFlow.App.Resources;
using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.Views;

public partial class DriversPage : UserControl
{
    public static readonly DependencyProperty CanInstallDriversProperty = DependencyProperty.Register(nameof(CanInstallDrivers),
        typeof(bool), typeof(DriversPage), new PropertyMetadata(true));
    public bool CanInstallDrivers => (bool)GetValue(CanInstallDriversProperty);

    private IReadOnlyList<DriverUpdate> _updates = [];
    private IReadOnlyList<ManufacturerDriverSource> _sources = [];
    private InstalledDriverInventory? _installed;
    private bool _busy, _localStarted, _checked, _verifying, _scanIncomplete;
    private CancellationTokenSource? _download;
    private IDisposable? _installLease;
    private PendingInstall? _pending;

    private sealed class PendingInstall(ManufacturerDriverPackage package, DriverInstallerSession session, bool simulated)
    {
        public ManufacturerDriverPackage Package { get; } = package;
        public DriverInstallerSession Session { get; } = session;
        public bool Simulated { get; } = simulated;
        public bool Exited { get; set; }
        public bool ObservationEnded { get; set; }
        public int? ExitCode { get; set; }
        public bool Following { get; set; } = true;
    }

    public DriversPage() => InitializeComponent();

    private async void Page_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _localStarted) return;
        _localStarted = true;
        await ReadLocalAsync();
    }

    private async void CheckDrivers_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        ScanStatus.Text = Strings.DrvC_Checking;
        OfficialStatus.Text = Strings.DrvC_ManufacturersChecking;
        WindowsStatus.Text = Strings.Drv_BuscandoDriversWindowsUpdate;
        try
        {
            var result = App.Current.Options.Simulate ? DriverDemoData.Scan() : await DriverCenter.SearchAsync();
            _checked = true;
            _scanIncomplete = result.Incomplete;
            _updates = result.Windows.Value?.Updates ?? [];
            if (result.Manufacturers.Value is { } manufacturers)
            {
                _sources = manufacturers.Sources;
                ShowInstalled(manufacturers.Installed);
            }
            else
            {
                // Keep offline support links, but discard old installable packages after a failed rescan.
                _sources = _sources.Select(source => source with { Package = null, State = ManufacturerDriverState.Unavailable }).ToArray();
            }
            OfficialStatus.Text = Strings.Drv_Fabricantes + ": " + QueryText(result.Manufacturers.State);
            WindowsStatus.Text = Strings.Drv_WindowsUpdate + ": " + QueryText(result.Windows.State);
            ScanStatus.Text = string.Format(result.Incomplete ? Strings.DrvC_CheckPartial : Strings.DrvC_CheckFinished,
                result.CheckedAt.ToLocalTime().ToString("t"));
            ShowSources();
            ShowUpdates(result.Incomplete);
        }
        catch (Exception error)
        {
            Log.Error("Central de drivers", error);
            ScanStatus.Text = Strings.DrvC_CheckUnavailable;
        }
        finally { SetBusy(false); }
    }

    private static string QueryText(DriverQueryState state) => state switch
    {
        DriverQueryState.Complete => Strings.DrvC_QueryComplete,
        DriverQueryState.Incomplete => Strings.DrvC_QueryPartial,
        _ => Strings.DrvC_SourceUnavailable
    };

    private async void ReadInstalled_Click(object sender, RoutedEventArgs e) => await ReadLocalAsync();

    private async Task ReadLocalAsync()
    {
        if (_busy) return;
        SetBusy(true);
        InstalledStatus.Text = Strings.Drv_LendoDriversDispositivosConectados;
        try
        {
            var local = App.Current.Options.Simulate ? DriverDemoData.Local() : await Task.Run(ManufacturerDrivers.ReadLocal);
            ShowInstalled(local.Installed);
            if (!_checked) { _sources = local.Sources; ShowSources(); }
        }
        catch (Exception error)
        {
            Log.Error("Inventário da central de drivers", error);
            InstalledStatus.Text = Strings.Drv_NaoFoiPossivelLer;
            _localStarted = false;
        }
        finally { SetBusy(false); }
    }

    private void ShowInstalled(InstalledDriverInventory inventory)
    {
        _installed = inventory;
        FilterInstalled();
    }

    private void InstalledFilter_Changed(object sender, TextChangedEventArgs e) => FilterInstalled();
    private void InstalledGrouping_Changed(object sender, SelectionChangedEventArgs e) => FilterInstalled();

    private void FilterInstalled()
    {
        if (_installed == null || InstalledList == null) return;
        bool byProvider = InstalledGrouping.SelectedIndex == 1;
        var entries = DriverCenter.Filter(_installed, InstalledFilter.Text, byProvider);
        var view = new ListCollectionView(entries.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(byProvider ? nameof(InstalledDriverEntry.ProviderGroup) : nameof(InstalledDriverEntry.Category)));
        InstalledList.ItemsSource = view;
        InstalledEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InstalledEmpty.Text = _installed.Entries.Count == 0 ? Strings.Drv_NenhumDriverDispositivoEncontrado : Strings.Drv_NenhumDriverCorrespondeFiltro;
        InstalledStatus.Text = string.Format(Strings.DrvC_InventorySummary, entries.Count, _installed.Entries.Count, view.Groups?.Count ?? 0);
        int problems = entries.Count(entry => entry.NeedsAttention);
        if (problems > 0) InstalledStatus.Text += " · " + string.Format(Strings.DrvC_AttentionCount, problems);
        if (_installed.Incomplete) InstalledStatus.Text += Strings.Drv_ParteInventarioFicouIndisponivel;
    }

    private void ShowSources()
    {
        ManufacturerList.ItemsSource = _sources.OrderBy(source => source.SourceName).ThenBy(source => source.Device).ToArray();
        ManufacturersEmpty.Visibility = _sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowUpdates(bool? incomplete = null)
    {
        bool partial = incomplete ?? _scanIncomplete;
        var packages = _sources.Where(source => source.HasComparablePackage).ToArray();
        OfficialPackageList.ItemsSource = packages;
        WindowsOfferList.ItemsSource = _updates;
        OfficialPackagesPanel.Visibility = packages.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WindowsOffersPanel.Visibility = _updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatesEmpty.Visibility = packages.Length + _updates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatesEmptyTitle.Text = !_checked ? Strings.DrvC_ReadyToCheck : partial ? Strings.DrvC_CheckUnavailable : Strings.DrvC_NoPackages;
        UpdatesEmptyDetail.Text = !_checked ? Strings.DrvC_ReadyToCheckHint : partial ? Strings.DrvC_PartialHint : Strings.DrvC_NoPackagesHint;
    }

    private bool BeginInstallation()
    {
        if (_busy || _installLease != null) return false;
        _installLease = DriverOperationGate.Shared.TryEnter();
        if (_installLease != null) return true;
        ActivityPanel.Visibility = Visibility.Visible;
        ActivityStatus.Text = Strings.DrvC_OperationBusy;
        return false;
    }

    private void ReleaseInstallation()
    {
        _installLease?.Dispose();
        _installLease = null;
        UpdateControls();
    }

    private void BeginActivity(string title)
    {
        ActivityPanel.Visibility = Visibility.Visible;
        ActivityTitle.Text = title;
        ActivityStage.Text = Strings.DrvC_StageInstall;
        ActivityStatus.Text = string.Empty;
        VerifyInstallationButton.Visibility = FinishManufacturerButton.Visibility = RestartSettingsButton.Visibility = Visibility.Collapsed;
    }

    private async void InstallWindows_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DriverUpdate { CanInstall: true } driver } || !CanInstallDrivers) return;
        var review = new DriverInstallDialog(driver) { Owner = Window.GetWindow(this) };
        if (review.ShowDialog() != true || !BeginInstallation()) return;
        _pending = null;
        SetBusy(true);
        BeginActivity(driver.Title);
        ActivityStatus.Text = string.Format(Strings.Drv_VerificandoBaixandoInstalando, driver.Title);
        DownloadProgress.IsIndeterminate = true;
        DownloadProgress.Visibility = Visibility.Visible;
        string operationId = SystemOperationJournal.Shared.Start("windows-update-driver", driver.Title);
        try
        {
            if (App.Current.Options.Simulate)
            {
                _updates = _updates.Where(update => update.Identity != driver.Identity).ToArray();
                ActivityStatus.Text = Strings.Drv_InstalacaoSimuladaConcluida;
                SystemOperationJournal.Shared.Complete(operationId, WindowsOperationState.Unconfirmed, detail: "simulation");
            }
            else
            {
                int? code = await WindowsDrivers.InstallAsync(driver.Identity, driver.LicenseTerms != null);
                var status = (DriverInstallStatus?)code;
                SystemOperationJournal.Shared.Complete(operationId, status switch
                {
                    DriverInstallStatus.Installed => WindowsOperationState.Succeeded,
                    DriverInstallStatus.InstalledRequiresRestart or DriverInstallStatus.RestartPending => WindowsOperationState.RequiresRestart,
                    null => WindowsOperationState.Canceled,
                    _ => WindowsOperationState.Unconfirmed
                }, code);
                if (status is DriverInstallStatus.Installed or DriverInstallStatus.InstalledRequiresRestart or DriverInstallStatus.NoLongerOffered)
                    _updates = _updates.Where(update => update.Identity != driver.Identity).ToArray();
                ActivityStatus.Text = status switch
                {
                    null => Strings.Drv_InstalacaoCanceladaConfirmacaoWindows,
                    DriverInstallStatus.Installed => string.Format(Strings.Drv_Instalado, driver.Title),
                    DriverInstallStatus.InstalledRequiresRestart => string.Format(Strings.Drv_InstaladoReinicieWindowsConcluir, driver.Title),
                    DriverInstallStatus.NoLongerOffered => Strings.Drv_WindowsUpdateDeixouOferecer,
                    DriverInstallStatus.RestartPending => Strings.Drv_WindowsPrecisaSerReiniciado,
                    DriverInstallStatus.InstallerBusy => Strings.Drv_WindowsUpdateEstaInstalando,
                    DriverInstallStatus.RequiresReview => Strings.Drv_EsteDriverPrecisaSer,
                    DriverInstallStatus.DownloadFailed => Strings.Drv_WindowsUpdateNaoConcluiu,
                    DriverInstallStatus.InstallationFailed => Strings.Drv_WindowsUpdateNaoConfirmou,
                    _ => string.Format(Strings.Drv_WindowsUpdateRetornouErro, code)
                };
                RestartSettingsButton.Visibility = status is DriverInstallStatus.InstalledRequiresRestart or DriverInstallStatus.RestartPending ? Visibility.Visible : Visibility.Collapsed;
                await RefreshAfterInstallationAsync();
            }
            ActivityStage.Text = Strings.DrvC_StageResult;
            ShowUpdates();
        }
        catch (Exception error)
        {
            Log.Error("Instalação pelo Windows Update", error);
            SystemOperationJournal.Shared.Complete(operationId, WindowsOperationState.Failed, detail: error.Message);
            ActivityStatus.Text = Strings.Drv_NaoFoiPossivelIniciar;
        }
        finally
        {
            DownloadProgress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            ReleaseInstallation();
        }
    }

    private async void InstallManufacturer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ManufacturerDriverPackage package } || !CanInstallDrivers) return;
        var review = new DriverInstallDialog(package) { Owner = Window.GetWindow(this) };
        if (review.ShowDialog() != true || !BeginInstallation()) return;
        _pending = null;
        SetBusy(true);
        BeginActivity(package.Title);
        using var cancellation = new CancellationTokenSource();
        _download = cancellation;
        ActivityStage.Text = Strings.DrvC_StageDownload;
        CancelDownloadButton.Visibility = DownloadProgress.Visibility = Visibility.Visible;
        CancelDownloadButton.IsEnabled = true;
        DownloadProgress.IsIndeterminate = true;
        bool launched = false;
        try
        {
            ActivityStatus.Text = string.Format(Strings.Drv_PreparandoDownload, package.Title);
            DriverInstallerSession session;
            bool simulate = App.Current.Options.Simulate;
            if (simulate)
            {
                string id = SystemOperationJournal.Shared.Start("manufacturer-driver", package.Title);
                SystemOperationJournal.Shared.Complete(id, WindowsOperationState.Unconfirmed, detail: "simulation");
                session = new(id, Task.FromResult<int?>(0));
            }
            else
            {
                var progress = new Progress<DriverDownloadProgress>(state =>
                {
                    if (_download != cancellation || cancellation.IsCancellationRequested) return;
                    DownloadProgress.IsIndeterminate = state.Verifying || state.TotalBytes is not > 0;
                    if (state.TotalBytes is > 0) DownloadProgress.Value = 100.0 * state.Bytes / state.TotalBytes.Value;
                    ActivityStatus.Text = state.Verifying ? Strings.Drv_VerificandoAssinaturaInstalador :
                        state.TotalBytes is > 0 ? string.Format(Strings.Drv_Baixando, package.Title, 100.0 * state.Bytes / state.TotalBytes) :
                        string.Format(Strings.Drv_BaixandoMiB, package.Title, state.Bytes / 1048576.0);
                });
                session = await OfficialDriverInstaller.DownloadAndOpenAsync(package, progress, cancellation.Token);
            }
            var pending = new PendingInstall(package, session, simulate);
            _pending = pending;
            launched = true;
            ActivityStage.Text = Strings.DrvC_StageExternal;
            ActivityStatus.Text = simulate ? Strings.DrvC_SimulationPending : string.Format(Strings.Drv_InstaladorAbertoContinueJanela, package.Title);
            VerifyInstallationButton.Visibility = FinishManufacturerButton.Visibility = Visibility.Visible;
            _ = ObserveInstallerAsync(pending);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { ActivityStatus.Text = Strings.Set_DownloadCancelado; }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { ActivityStatus.Text = Strings.Drv_AberturaInstaladorFoiCancelada; }
        catch (Exception error)
        {
            Log.Error("Instalador oficial", error);
            ActivityStatus.Text = error is InvalidOperationException or TimeoutException ? error.Message : Strings.Drv_DownloadOuAberturaFalhou;
        }
        finally
        {
            _download = null;
            CancelDownloadButton.Visibility = DownloadProgress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            if (!launched) ReleaseInstallation();
        }
    }

    private async Task ObserveInstallerAsync(PendingInstall pending)
    {
        try
        {
            pending.ExitCode = await pending.Session.Completion;
            pending.Exited = pending.ExitCode.HasValue;
            pending.ObservationEnded = true;
            UpdateControls();
            // Download completion can be synchronous in simulation; let the initiating handler leave its busy state.
            await System.Windows.Threading.Dispatcher.Yield();
            if (_pending == pending) await VerifyPendingAsync(pending, false);
        }
        catch (Exception error)
        {
            Log.Error("Acompanhamento do instalador", error);
            pending.ObservationEnded = true;
            if (_pending == pending) { ActivityStatus.Text = Strings.DrvC_VerificationPending; UpdateControls(); }
        }
    }

    private async void VerifyInstallation_Click(object sender, RoutedEventArgs e)
    {
        if (_pending is { } pending) await VerifyPendingAsync(pending, false);
    }

    private async void FinishManufacturer_Click(object sender, RoutedEventArgs e)
    {
        if (_pending is { ObservationEnded: true } pending) await VerifyPendingAsync(pending, true);
    }

    private async Task VerifyPendingAsync(PendingInstall pending, bool endFollowing)
    {
        if (_verifying || _busy || _pending != pending) return;
        _verifying = true;
        SetBusy(true);
        ActivityStage.Text = Strings.DrvC_StageVerify;
        ActivityStatus.Text = Strings.DrvC_VerifyingVersion;
        var result = DriverVerificationState.Pending;
        try
        {
            if (!pending.Simulated)
            {
                var read = await Task.Run(() =>
                {
                    var hardware = HardwareInventory.ReadDriverHardware();
                    var chipset = pending.Package.Target?.Kind == DriverPackageKind.AmdChipset ? AmdChipsetDrivers.InstalledVersion().Text : null;
                    return (Hardware: hardware, Chipset: chipset);
                });
                ShowInstalled(ManufacturerDrivers.ToInventory(read.Hardware));
                result = DriverCenter.Verify(pending.Package, read.Hardware, read.Chipset, pending.ExitCode);
            }
            ActivityStatus.Text = pending.Simulated ? Strings.DrvC_SimulationPending : result switch
            {
                DriverVerificationState.Confirmed => string.Format(Strings.DrvC_VersionConfirmed, pending.Package.Target!.Version),
                DriverVerificationState.RequiresRestart => Strings.DrvC_VerificationRestart,
                _ => endFollowing || !pending.Following ? Strings.DrvC_VerificationUnconfirmed :
                    pending.Package.Target == null ? Strings.DrvC_AssistantPending : Strings.DrvC_VerificationPending
            };
            SystemOperationJournal.Shared.Complete(pending.Session.OperationId, pending.Simulated ? WindowsOperationState.Unconfirmed : result switch
            {
                DriverVerificationState.Confirmed => WindowsOperationState.Succeeded,
                DriverVerificationState.RequiresRestart => WindowsOperationState.RequiresRestart,
                _ => WindowsOperationState.Unconfirmed
            }, pending.ExitCode, ActivityStatus.Text);
            if (result == DriverVerificationState.Confirmed)
            {
                _sources = _sources.Select(source => source.Package == pending.Package ? source with
                { Package = null, State = ManufacturerDriverState.Current, Details = ActivityStatus.Text } : source).ToArray();
                ShowSources(); ShowUpdates();
            }
            RestartSettingsButton.Visibility = result == DriverVerificationState.RequiresRestart ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error)
        {
            Log.Error("Verificação da versão instalada", error);
            result = DriverVerificationState.Pending;
            ActivityStatus.Text = Strings.DrvC_VerificationPending;
            SystemOperationJournal.Shared.Complete(pending.Session.OperationId, WindowsOperationState.Unconfirmed, pending.ExitCode, ActivityStatus.Text);
        }
        finally
        {
            if ((pending.Exited || endFollowing && pending.ObservationEnded) && (endFollowing || result != DriverVerificationState.Pending))
            {
                pending.Following = false;
                _ = pending.Session.ReleaseDownloadAsync();
                ReleaseInstallation();
                FinishManufacturerButton.Visibility = Visibility.Collapsed;
            }
            _verifying = false;
            SetBusy(false);
        }
    }

    private async Task RefreshAfterInstallationAsync()
    {
        try { ShowInstalled(await Task.Run(ManufacturerDrivers.ReadInstalled)); }
        catch (Exception error) { Log.Warn($"Inventário após instalação: {error.Message}"); InstalledStatus.Text = Strings.Drv_NaoFoiPossivelLer; }
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        CancelDownloadButton.IsEnabled = false;
        _download?.Cancel();
        ActivityStatus.Text = Strings.Drv_CancelandoDownload;
    }

    private void SetBusy(bool busy) { _busy = busy; UpdateControls(); }
    private void UpdateControls()
    {
        CheckDriversButton.IsEnabled = ReadInstalledButton.IsEnabled = !_busy;
        SetValue(CanInstallDriversProperty, !_busy && !DriverOperationGate.Shared.IsHeld);
        OfficialPackageList.IsEnabled = WindowsOfferList.IsEnabled = CanInstallDrivers;
        VerifyInstallationButton.IsEnabled = !_busy;
        FinishManufacturerButton.IsEnabled = !_busy && _pending is { ObservationEnded: true, Following: true };
    }

    private void ShowManufacturers_Click(object sender, RoutedEventArgs e) => DriversTabs.SelectedIndex = 2;
    private void OpenManufacturer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ManufacturerDriverSource { SupportUrl: { } url } }) OpenDriverLink(url, ScanStatus);
    }
    private void OpenInstalledLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Uri url }) OpenDriverLink(url, InstalledStatus);
    }
    private void CopyModel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string model }) return;
        try { Clipboard.SetText(model); ScanStatus.Text = Strings.DrvC_ModelCopied; }
        catch (ExternalException) { ScanStatus.Text = Strings.DrvC_CopyFailed; }
    }
    private static void OpenDriverLink(Uri url, TextBlock status)
    {
        if (url.Scheme != Uri.UriSchemeHttps) return;
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) { Log.Error("Suporte oficial de drivers", error); status.Text = Strings.Drv_NaoFoiPossivelAbrir; }
    }
    private void OpenUpdate_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) { Log.Error("Windows Update", error); ScanStatus.Text = Strings.Drv_NaoFoiPossivelAbrir2; }
    }

    internal Window? PreparePreview(string? detail)
    {
        if (!App.Current.Options.Simulate || App.Current.Options.ScreenshotPath == null) return null;
        if (detail == "drivers-initial") return null;
        CheckDrivers_Click(this, new RoutedEventArgs());
        DriversTabs.SelectedIndex = detail is "drivers-installed" or "drivers-collapsed" or "drivers-providers" or "drivers-missing" ? 1 :
            detail == "drivers-manufacturers" ? 2 : 0;
        if (detail == "drivers-providers") InstalledGrouping.SelectedIndex = 1;
        if (detail == "drivers-missing") InstalledFilter.Text = "28";
        if (DriversTabs.SelectedIndex == 1 && detail != "drivers-collapsed")
        {
            InstalledList.UpdateLayout();
            var group = VisualDescendants<Expander>(InstalledList).FirstOrDefault();
            if (group != null) group.IsExpanded = true;
            InstalledList.UpdateLayout();
        }
        if (detail is "drivers-review" or "drivers-license")
        {
            DriverInstallDialog dialog = detail == "drivers-review"
                ? new(_sources.First(source => source.HasComparablePackage).Package!)
                : new(new DriverUpdate(new(Guid.NewGuid(), 1), "Intel Wi-Fi 6E AX210", Strings.Drv_AtualizacaoDemonstracao,
                    Strings.DrvC_PreviewLicense, null));
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowActivated = false;
            dialog.Show();
            return dialog;
        }
        if (detail == "drivers-pending")
        {
            var package = _sources.First(source => source.HasComparablePackage).Package!;
            _installLease = DriverOperationGate.Shared.TryEnter();
            _pending = new(package, new(Guid.NewGuid().ToString("N"), Task.FromResult<int?>(0)), true) { Exited = true, ObservationEnded = true };
            BeginActivity(package.Title);
            ActivityStage.Text = Strings.DrvC_StageVerify;
            ActivityStatus.Text = Strings.DrvC_VerificationPending;
            VerifyInstallationButton.Visibility = FinishManufacturerButton.Visibility = Visibility.Visible;
            UpdateControls();
        }
        if (detail == "drivers-partial")
        {
            _scanIncomplete = true;
            _updates = [];
            _sources = _sources.Select(source => source with { Package = null, State = ManufacturerDriverState.Unavailable }).ToArray();
            ScanStatus.Text = string.Format(Strings.DrvC_CheckPartial, DateTime.Now.ToString("t"));
            OfficialStatus.Text = Strings.Drv_Fabricantes + ": " + Strings.DrvC_SourceUnavailable;
            WindowsStatus.Text = Strings.Drv_WindowsUpdate + ": " + Strings.DrvC_QueryPartial;
            ShowSources(); ShowUpdates();
        }
        return null;
    }

    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in VisualDescendants<T>(child)) yield return descendant;
        }
    }
}
