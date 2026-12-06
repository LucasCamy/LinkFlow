using LinkFlow.App.ViewModels;
using LinkFlow.App.Views;
using LinkFlow.Core;

namespace LinkFlow.App.Services;

/// <summary>Screenshot-only simulated data. No submission or calibration is performed.</summary>
internal static class SetupPreview
{
    internal static ComputerSetupDialog Open(MainWindow owner, string detail, double? width, double? height)
    {
        var dialog = new ComputerSetupDialog(owner.ViewModel, importOnly: detail == "setup-import-only") { Owner = owner, ShowActivated = false,
            Width = Math.Clamp(width ?? 940, 700, 1000), Height = Math.Clamp(height ?? 820, 580, 920) };
        if (detail != "setup") dialog.Model.Next();
        if (detail is "setup-import" or "setup-import-only" or "setup-mapping" or "setup-review")
        {
            var source = new ControlConfig { Mode = FanControlMode.Curve, Curve = new() { Source = CurveSource.Coolant } };
            source.EditFan("source-fan").Name = OperationalText.Pick("Ventoinha do radiador", "Radiator fan");
            source.EditFan("source-fan").Group = "Radiador antigo";
            source.GroupCurves["Radiador antigo"] = new() { Source = CurveSource.Gpu };
            source.EditFan("source-pump").Name = OperationalText.Pick("Bomba do circuito", "Loop pump");
            source.Profiles.Add(FanProfile.Capture(OperationalText.Pick("Resfriamento do PC anterior", "Previous PC cooling"), source));
            var backup = ConfigBackup.Create(source, null, "3.2.8", includeMedia: false);
            backup.Hardware = new() { Devices = [new("source-fan", source.Fans["source-fan"].Name!, nameof(LinkDeviceModel.FanRxSeries), LinkDeviceRole.Fan),
                new("source-pump", source.Fans["source-pump"].Name!, nameof(LinkDeviceModel.LiquidCoolerTitanSeries), LinkDeviceRole.Pump)] };
            dialog.Model.Devices.First(d => !d.Device.IsPump).Group = "Radiador";
            dialog.Model.SetBackup(backup, "LinkFlow-outro-PC.linkflow");
            if (detail is not ("setup-import" or "setup-import-only")) dialog.Model.Next();
            if (detail == "setup-review")
            {
                foreach (var mapping in dialog.Model.Mappings) mapping.Selected = mapping.Options.First(o => o.Key != null);
                foreach (var curve in dialog.Model.Curves.Where(c => c.IsGroup)) curve.Group = curve.GroupOptions.First(o => o.Key != null);
                dialog.Model.MappingsConfirmed = true; dialog.Model.Next();
            }
        }
        dialog.Show(); return dialog;
    }
}
