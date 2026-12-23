using System.Windows;
using LinkFlow.App.Services;
using LinkFlow.App.Resources;

namespace LinkFlow.App.Views;

public partial class DriverInstallDialog : Window
{
    internal DriverInstallDialog(DriverUpdate driver)
    {
        InitializeComponent();
        FitScreen();
        DriverTitle.Text = driver.Title;
        DriverDetails.Text = driver.Details;
        DriverSource.Text = Strings.Drv_WindowsUpdate;
        if (driver.LicenseTerms is not { } terms) return;
        LicensePanel.Visibility = Visibility.Visible;
        LicenseText.Text = terms;
        ConfirmButton.Content = Strings.Drv_AceitarTermosInstalar;
    }

    internal DriverInstallDialog(ManufacturerDriverPackage package)
    {
        InitializeComponent();
        FitScreen();
        ReviewTitle.Text = Strings.DrvC_ReviewOfficial;
        DriverTitle.Text = package.Title;
        DriverSource.Text = package.Source + " · " + (package.DownloadUrl?.Host ??
            (package.Publisher == DriverPublisher.Nvidia ? "download.nvidia.com" : "drivers.amd.com"));
        VersionsPanel.Visibility = Visibility.Visible;
        InstalledVersion.Text = package.InstalledText;
        AvailableVersion.Text = package.AvailableText;
        ModeDescription.Text = Strings.DrvC_ManufacturerInstallHint;
        ConfirmButton.Content = package.Action;
    }

    private void FitScreen()
    {
        MaxHeight = Math.Max(350, SystemParameters.WorkArea.Height - 40);
        Width = Math.Min(650, SystemParameters.WorkArea.Width - 40);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
