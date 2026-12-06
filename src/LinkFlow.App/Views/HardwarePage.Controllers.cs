using System.Windows;
using System.Windows.Controls;
using LinkFlow.App.ViewModels;
using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.Views;

public partial class HardwarePage
{
    private sealed record GpuOption(string? Id, string Label, bool Selectable = true)
    {
        public override string ToString() => Label;
    }
    private sealed record HubRow(string Name, string State, string Detail, string Channels);
    private string? _routingSignature;
    private bool _routingLoading, _routingDirty;

    private void ShowControllers()
    {
        if (_vm == null || !IsVisible) return;
        var snapshot = _vm.Snapshot;
        var config = _vm.Engine.Config;
        bool current = HardwareCompatibility.IsCurrent(snapshot, _vm.Engine.IsConnected);
        bool canChange = current && _vm.CanControl && config.SchemaVersion == ConfigurationSchema.CurrentVersion;
        SensorGpuSelector.IsEnabled = RgbGpuSelector.IsEnabled = canChange;
        RoutingApply.IsEnabled = canChange && _routingDirty;
        RoutingReset.IsEnabled = _routingDirty;
        RoutingNotice.Text = !current ? CompatibilityUiText.Disconnected : !_vm.CanControl ? CompatibilityUiText.ReadOnly :
            snapshot.IsSimulated ? CompatibilityUiText.Simulation : string.Empty;
        RoutingNotice.Visibility = RoutingNotice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        string signature = string.Join("|", snapshot.SensorGpuChoices.Select(c => c.ToString())) + ":" +
            string.Join("|", snapshot.RgbGpuChoices.Select(c => c.ToString())) + ":" + config.SensorGpuId + ":" + config.RgbGpuId;
        if (signature != _routingSignature)
        {
            string? sensor = _routingDirty ? (SensorGpuSelector.SelectedItem as GpuOption)?.Id : config.SensorGpuId;
            string? rgb = _routingDirty ? (RgbGpuSelector.SelectedItem as GpuOption)?.Id : config.RgbGpuId;
            _routingLoading = true;
            try
            {
                SetOptions(SensorGpuSelector, snapshot.SensorGpuChoices, sensor);
                SetOptions(RgbGpuSelector, snapshot.RgbGpuChoices, rgb);
                _routingSignature = signature;
            }
            finally { _routingLoading = false; }
        }
        SensorGpuState.Text = HardwareRoutingText.Active + (current && snapshot.GpuName is { Length: > 0 } name
            ? name : HardwareRoutingText.Waiting);
        RgbGpuState.Text = HardwareRoutingText.RgbState + (!current ? HardwareRoutingText.Waiting :
            config.Rgb.SyncGpu && snapshot.GpuRgbAvailable ? snapshot.GpuRgbName :
            !config.Rgb.SyncGpu ? (LinkFlow.App.Services.UiLanguage.Culture.TwoLetterISOLanguageName == "pt" ? "sincronização desativada" : "sync disabled") : HardwareRoutingText.Waiting);
        RoutingStatus.Text = _routingDirty ? HardwareRoutingText.Dirty : HardwareRoutingText.Saved;
        if (snapshot.HubSettingsNeedReview) RoutingStatus.Text += " " + HardwareRoutingText.Review;
        HubControllers.ItemsSource = snapshot.Hubs.Select(h =>
        {
            bool fresh = current && h.Connected && h.LastRpmUtc is { } at && DateTimeOffset.UtcNow - at < TimeSpan.FromSeconds(5);
            string state = !current ? HardwareRoutingText.Waiting : !h.Connected ? HardwareRoutingText.Disconnected :
                !fresh ? HardwareRoutingText.Stale : h.ProtectionActive ? HardwareRoutingText.Protecting :
                h.SpeedAccepted == true ? HardwareRoutingText.Accepted : HardwareRoutingText.Pending;
            var fans = snapshot.Fans.Where(f => f.HubId == h.Id || snapshot.IsSimulated && snapshot.Hubs.Count == 1 && f.HubId == null);
            string channels = string.Join(" · ", fans.Select(f => $"{HardwareRoutingText.Channel} {f.PhysicalChannel ?? f.Channel}: " +
                (current && f.RpmAvailable && f.RpmValidity == ReadingValidity.Fresh ? $"{f.Rpm} RPM" : "—")));
            return new HubRow(h.Name, state, $"{h.DeviceCount} {HardwareRoutingText.Devices}" +
                (h.Firmware.Length > 0 ? $" · FW {h.Firmware}" : string.Empty), channels);
        }).ToArray();
        HubControllersEmpty.Visibility = snapshot.Hubs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetOptions(ComboBox selector, IEnumerable<GpuChoice> choices, string? selected)
    {
        var options = new List<GpuOption> { new(null, HardwareRoutingText.Auto) };
        options.AddRange(choices.Select(c => new GpuOption(c.Id, c.Name + " · " + c.Id[..Math.Min(6, c.Id.Length)] +
            (c.Selectable ? string.Empty : " · " + HardwareRoutingText.Unselectable), c.Selectable)));
        if (selected != null && options.All(c => c.Id != selected)) options.Add(new(selected, HardwareRoutingText.Missing + " · " + selected[..Math.Min(6, selected.Length)], false));
        selector.ItemsSource = options;
        selector.SelectedItem = options.First(c => c.Id == selected);
    }

    private void RoutingSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_routingLoading || _vm == null) return;
        _routingDirty = (SensorGpuSelector.SelectedItem as GpuOption)?.Id != _vm.Engine.Config.SensorGpuId ||
            (RgbGpuSelector.SelectedItem as GpuOption)?.Id != _vm.Engine.Config.RgbGpuId;
        ShowControllers();
    }

    private void RoutingApply_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { CanControl: true } || !HardwareCompatibility.IsCurrent(_vm.Snapshot, _vm.Engine.IsConnected)) return;
        string? sensor = (SensorGpuSelector.SelectedItem as GpuOption)?.Id;
        string? rgb = (RgbGpuSelector.SelectedItem as GpuOption)?.Id;
        _vm.Engine.UpdateConfig(c => { c.SensorGpuId = sensor; c.RgbGpuId = rgb; });
        _routingDirty = false;
        _routingSignature = null;
        ShowControllers();
    }

    private void RoutingReset_Click(object sender, RoutedEventArgs e)
    {
        _routingDirty = false; _routingSignature = null; ShowControllers();
    }

    public Task ShowControllersAsync()
    {
        HardwareTabs.SelectedIndex = 2;
        ShowControllers();
        return Task.CompletedTask;
    }
}
