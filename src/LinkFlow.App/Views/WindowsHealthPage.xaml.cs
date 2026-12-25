using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LinkFlow.App.Resources;
using LinkFlow.App.Services;
using LinkFlow.App.ViewModels;
using LinkFlow.Core;

namespace LinkFlow.App.Views;

public partial class WindowsHealthPage : UserControl
{
    private sealed record Metric(string Label, string Value, string Note, Brush Color, double[] Points);
    private WindowsHealthHistory _history = new();
    private HealthEvents? _events;
    private HandleReading[] _processes = [];
    private readonly List<string> _messages = [];
    private CancellationTokenSource? _session;
    private bool _settingList;
    private bool _reading;
    private static bool IsDemo => Application.Current is App { Options.Simulate: true };

    public WindowsHealthPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => ChangeVisibility();
        Loaded += (_, _) => ChangeVisibility();
        Unloaded += (_, _) => Stop();
    }

    private void Stop()
    {
        _session?.Cancel();
        _session = null;
    }

    private async void ChangeVisibility()
    {
        if (!IsVisible || !IsLoaded) { Stop(); return; }
        if (_session != null) return;
        using var session = new CancellationTokenSource();
        _session = session;
        var token = session.Token;
        _history = new();
        _events = null;
        Tips.ItemsSource = null;
        _messages.Clear();
        Notices.Text = Strings.Health_Idle;
        Notices.Foreground = (Brush)FindResource("TextMutedBrush");
        Live.Text = IsDemo ? Strings.Health_Demo : Strings.Health_Live;
        Startup.IsEnabled = TaskManager.IsEnabled = !IsDemo;
        Session.Text = EventCounts.Text = EventNote.Text = "";
        Copy.IsEnabled = Export.IsEnabled = false;
        Metrics.ItemsSource = null;
        int tick = 0;
        try
        {
            if (IsDemo) { Preview(); return; }
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var data = await Task.Run(WindowsHealthReader.Read, token);
                    if (token.IsCancellationRequested) return;
                    _processes = data.Processes;
                    if (tick == 0) BindProcesses();
                    var selected = Selected;
                    var process = _processes.FirstOrDefault(x => x.Id == selected?.Id && x.Name == selected.Name);
                    var vm = DataContext as MainViewModel;
                    var snapshot = vm is { IsEngineDisconnected: false } ? vm.Snapshot : null;
                    Add(new(DateTimeOffset.Now, snapshot?.CpuLoad, snapshot?.RamUsage, data.Tcp, data.Udp, process));
                    Live.Text = Strings.Health_Live;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Live.Text = Strings.Health_Failed;
                    Log.Warn($"Monitor: {ex.GetType().Name}");
                }
                if (tick++ % 12 == 0)
                {
                    try
                    {
                        var events = await Task.Run(HealthEvents.Read, token);
                        if (!token.IsCancellationRequested) ShowEvents(events);
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        Tips.ItemsSource = null;
                        EventCounts.Text = Strings.Health_NoLog;
                        EventNote.Text = "";
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally { if (_session == session) _session = null; }
    }

    private HandleReading? Selected => Processes.SelectedItem as HandleReading;

    private void BindProcesses()
    {
        var previous = Selected;
        _settingList = true;
        Processes.ItemsSource = _processes;
        Processes.SelectedItem = _processes.FirstOrDefault(x => x.Id == previous?.Id && x.Name == previous.Name)
            ?? _processes.FirstOrDefault(x => x.Name.Equals("mtkbtsvc", StringComparison.OrdinalIgnoreCase))
            ?? _processes.MaxBy(x => x.Count);
        _settingList = false;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var before = Selected?.Id;
        BindProcesses();
        if (before != Selected?.Id) ResetHistory();
    }

    private void Process_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingList && Selected != null) ResetHistory();
    }

    private void ResetHistory()
    {
        _history = new();
        if (IsDemo) { Preview(); return; }
        var snapshot = DataContext is MainViewModel { IsEngineDisconnected: false } vm ? vm.Snapshot : null;
        Add(new(DateTimeOffset.Now, snapshot?.CpuLoad, snapshot?.RamUsage, null, null,
            _processes.FirstOrDefault(x => x.Id == Selected?.Id && x.Name == Selected.Name)));
    }

    private void Add(HealthSample s)
    {
        foreach (var alert in _history.Append(s)) Notify(alert);
        var samples = _history.Samples;
        double[] Series(Func<HealthSample, double?> pick) =>
            samples.Select(pick).Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        Brush Color(string name) => (Brush)FindResource(name);
        string Percent(double? value) => value is double v ? $"{v:N0}%" : "—";
        Metrics.ItemsSource = new Metric[]
        {
            new(Strings.Health_CPU, Percent(s.Cpu), string.Format(Strings.Health_Pressure, 95),
                Color("CpuBrush"), Series(x => x.Cpu)),
            new(Strings.Health_RAM, Percent(s.Ram), string.Format(Strings.Health_Pressure, 90),
                Color("RamBrush"), Series(x => x.Ram)),
            new(Strings.Health_Network, s.Tcp?.ToString("N0") ?? "—", string.Format(Strings.Health_Ports, s.Udp?.ToString("N0") ?? "—"),
                Color("SuccessBrush"), Series(x => x.Tcp)),
            new(Strings.Health_Handles, s.Process?.Count.ToString("N0") ?? "—",
                _history.Delta is int delta ? string.Format(Strings.Health_Delta, delta) : Strings.Win_Indisponivel,
                Color("WarningBrush"), Series(x => x.Process?.Count))
        };
        if (s.Process == null) Hint.Text = Strings.Health_NoProcess;
        else if (samples.Count == 1) Hint.Text = Strings.Health_Pick;
        Session.Text = string.Format(Strings.Health_Session, samples.Count, s.Time);
        Copy.IsEnabled = true;
        Export.IsEnabled = !IsDemo;
    }

    private void ShowEvents(HealthEvents events)
    {
        foreach (var notice in events.Since(_events)) Notify(notice);
        _events = events;
        Tips.ItemsSource = events.Tips().ToArray();
        EventCounts.Text = string.Format(Strings.Health_Events, events.Tcp, events.Udp, events.Bluetooth);
        EventNote.Text = string.Format(Strings.Health_More, events.Services, events.Power)
            + (events.Truncated ? " " + Strings.Health_Capped : "");
    }

    private void Notify(HealthNotice notice)
    {
        _messages.Insert(0, $"{DateTime.Now:HH:mm}  {notice.Text}");
        if (_messages.Count > 5) _messages.RemoveAt(5);
        Notices.Text = string.Join(Environment.NewLine, _messages);
        Notices.Foreground = (Brush)FindResource("WarningBrush");
        if (!IsDemo && DataContext is MainViewModel vm) vm.ReportWindowsAlert(notice);
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_reading) return;
        _reading = true;
        Scan.IsEnabled = false;
        ReviewNote.Text = Strings.Win_ConsultandoWindows;
        Rows.ItemsSource = null;
        try
        {
            StartupReview review = IsDemo
                ? new([new("Game Hub", true, false), new("Sync", false, false)], 120, 64, ["Sync"], false)
                : await Task.Run(WindowsStartupReview.Read);
            ReviewNote.Text = review.Partial ? Strings.Health_Partial : Strings.Health_AuditHint;
            Rows.ItemsSource = WindowsStartupReview.Describe(review).ToArray();
        }
        catch (Exception ex)
        {
            Log.Warn($"Startup review: {ex.GetType().Name}");
            ReviewNote.Text = Strings.Health_Failed;
        }
        finally { Scan.IsEnabled = true; _reading = false; }
    }

    private void Startup_Click(object sender, RoutedEventArgs e) => Open("ms-settings:startupapps");
    private void Task_Click(object sender, RoutedEventArgs e) => Open(System.IO.Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"));
    private void Open(string target)
    {
        if (IsDemo) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { ReviewNote.Text = Strings.Win_NaoFoiPossivelAbrir; }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Samples.Count == 0 || IsDemo) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV|*.csv", FileName = $"LinkFlow-monitor-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await System.IO.File.WriteAllTextAsync(dialog.FileName, _history.ToCsv());
            Hint.Text = Strings.Health_Saved;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Hint.Text = Strings.Health_SaveError;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Metrics.ItemsSource is not Metric[] metrics) return;
        string report = string.Join(Environment.NewLine, metrics.Select(x => $"{x.Label}  {x.Value} · {x.Note}"));
        try
        {
            Clipboard.SetText($"{Live.Text}\n{Session.Text}\n{Selected?.Label}\n{report}\n{EventCounts.Text}\n{EventNote.Text}\n{Notices.Text}");
            Live.Text = Strings.Win_RelatorioCopiado;
        }
        catch (ExternalException) { Live.Text = Strings.Win_AreaTransferenciaEstaIndisponivel; }
    }

    private void Preview()
    {
        _processes = [new(1234, "mtkbtsvc", 179), new(4012, "LinkFlow.App", 628)];
        BindProcesses();
        var start = DateTimeOffset.Now.AddMinutes(-3);
        for (int i = 0; i <= 36; i++)
            Add(new(start.AddSeconds(i * 5), 17 + 5 * Math.Cos(i) + 8 * Math.Sin(i / 2.0), 34 + Math.Sin(i / 4.0),
                100 + (int)(18 * Math.Sin(i / 3.0)), 78, Selected! with { Count = Selected!.Count + i % 3 }));
        ShowEvents(new(1, 2, 3, 0, 0, 1, 2));
    }
}
