using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using NetworkMonitor.Core;
using IOPath = System.IO.Path;
using Forms = System.Windows.Forms;

namespace NetworkMonitor.Desktop;

public partial class MainWindow : Window
{
    private readonly TrafficSampler sampler = new();
    private readonly ProcessTraffic processes = new();
    private readonly AppFirewall firewall = new(new WindowsFirewallRules());
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly string folder = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetworkMonitor-Windows");
    private UsageHistory? history;
    private EtwTraffic? etw;
    private Forms.NotifyIcon? tray;
    private CancellationTokenSource? speedCancellation;
    private ConnectionCost cost;
    private bool costAvailable;
    private bool initialized, exiting, refreshingConnections;
    private bool elevated;
    private int tick;
    private IReadOnlyList<Connection> connections = [];
    private IReadOnlyList<UsagePoint> points = [];
    private const string AllNetworks = "All networks";

    public MainWindow()
    {
        InitializeComponent();
        Loaded += Start;
        Closing += WindowClosing;
        timer.Tick += Sample;
    }

    private void Start(object sender, RoutedEventArgs e)
    {
        if (initialized) return;
        using (var identity = WindowsIdentity.GetCurrent())
            elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var historyPath = IOPath.Combine(folder, "usage.json");
        try { history = new UsageHistory(historyPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            Footer.Text = $"Usage History could not be opened and will not be overwritten: {error.Message}";
        }
        Hotspot.SelectedIndex = (int)ReadHotspotPreference();
        initialized = true;
        BlockFile.IsEnabled = UnblockFile.IsEnabled = BlockSelected.IsEnabled = elevated;
        ProcessStatus.Text = "Per-app TCP/UDP traffic is an estimate and may not match adapter totals.";
        if (elevated)
        {
            try { etw = new EtwTraffic(processes); }
            catch (Exception error) { ProcessStatus.Text = $"Per-app capture could not start: {error.Message}"; }
        }
        else
            ProcessStatus.Text = "Run as administrator for per-app capture. Adapter totals are still recorded.";
        StartTray();
        UpdateCost();
        Sample(this, EventArgs.Empty);
        Views.SelectionChanged += ViewChanged;
        timer.Start();
    }

    private void StartTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open NetworkMonitor", null, (_, _) => ShowView(0));
        menu.Items.Add("Usage History", null, (_, _) => ShowView(1));
        menu.Items.Add("Connections", null, (_, _) => ShowView(2));
        menu.Items.Add("Speed Test", null, (_, _) => ShowView(5));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => { exiting = true; Close(); });
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Information,
            Text = "NetworkMonitor",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowView(Views.SelectedIndex);
        };
    }

    private void ShowView(int index)
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Views.SelectedIndex = index;
        Activate();
    }

    private void HideWindow(object sender, RoutedEventArgs e) => Hide();

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (!exiting)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        timer.Stop();
        speedCancellation?.Cancel();
        http.Dispose();
        try { etw?.Dispose(); }
        catch (Exception error) { Debug.WriteLine(error); }
        SaveHistory();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
    }

    private void Sample(object? sender, EventArgs e)
    {
        if (etw?.Completion.IsCompleted == true)
            ProcessStatus.Text = $"Per-app capture stopped: {etw.Completion.Exception?.GetBaseException().Message ?? "ETW session ended."}";
        try
        {
            var sample = sampler.Read();
            var now = DateTimeOffset.Now;
            history?.Record(now, sample.Network, sample.Delta, processes.Drain());
            if (history is null) processes.Drain();
            DownloadRate.Text = Rate(sample.DownloadPerSecond);
            UploadRate.Text = Rate(sample.UploadPerSecond);
            NetworkSummary.Text = sample.Network;
            if (tray is not null) tray.Text = $"NetworkMonitor  ↓ {DownloadRate.Text}  ↑ {UploadRate.Text}";
            InterfacesGrid.ItemsSource = sample.Interfaces.Select(row => new AmountRow(row.Name,
                Rate(row.DownloadPerSecond), Rate(row.UploadPerSecond))).ToArray();
            if (IsVisible && Views.SelectedIndex == 0)
            {
                var start = LocalMidnight(DateOnly.FromDateTime(now.DateTime));
                var total = Sum(history?.Query(start, now.AddSeconds(1)) ?? []);
                TodaySummary.Text = $"Today across all adapters: ↓ {Size(total.Download)}   ↑ {Size(total.Upload)}";
                AppsGrid.ItemsSource = AppRows(history?.Query(start, now.AddSeconds(1), byApp: true) ?? []);
            }
            if (++tick % 5 == 0)
            {
                UpdateCost();
                if (IsVisible && Views.SelectedIndex == 1) RefreshHistory();
            }
            if (tick % 30 == 0) SaveHistory();
        }
        catch (Exception error) when (error is System.Net.NetworkInformation.NetworkInformationException or InvalidOperationException)
        {
            Footer.Text = $"Network sampling paused: {error.Message}";
        }
    }

    private void HistoryFilterChanged(object sender, RoutedEventArgs e)
    {
        if (initialized) RefreshHistory();
    }

    private (DateOnly Start, int Days, IReadOnlyList<UsageEntry> Rows) HistoryRange()
    {
        var days = Period.SelectedIndex switch { 0 => 1, 2 => 30, 3 => 365, _ => 7 };
        var today = DateOnly.FromDateTime(DateTime.Now);
        var start = today.AddDays(1 - days);
        var network = HistoryNetwork.SelectedItem as string;
        var rows = history?.Query(LocalMidnight(start), LocalMidnight(today.AddDays(1)),
            network == AllNetworks ? null : network, ByApp.IsChecked == true) ?? [];
        return (start, days, rows);
    }

    private void RefreshHistory()
    {
        var networks = new[] { AllNetworks }.Concat(history?.Networks() ?? []).ToArray();
        if (HistoryNetwork.ItemsSource is not IEnumerable<string> old || !networks.SequenceEqual(old))
        {
            var selected = HistoryNetwork.SelectedItem as string;
            HistoryNetwork.ItemsSource = networks;
            HistoryNetwork.SelectedItem = selected is not null && networks.Contains(selected) ? selected : AllNetworks;
        }
        var range = HistoryRange();
        var total = Sum(range.Rows);
        points = UsageHistory.Chart(range.Rows, range.Start, range.Days, TimeZoneInfo.Local);
        HistoryGrid.ItemsSource = ByApp.IsChecked == true ? AppRows(range.Rows) :
            points.Reverse().Select(p => Row(p.Date.ToString("ddd, MMM d"), p.Bytes)).ToArray();
        HistorySummary.Text = $"Downloaded {Size(total.Download)}  ·  Uploaded {Size(total.Upload)}" +
            (ByApp.IsChecked == true ? "  ·  Attributed TCP/UDP only" : "");
        ChartRange.Text = $"{range.Start:MMM d, yyyy} – {range.Start.AddDays(range.Days - 1):MMM d, yyyy}  ·  Green: download  ·  Blue: upload";
        DrawChart();
    }

    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

    private void DrawChart()
    {
        if (UsageChart is null) return;
        UsageChart.Children.Clear();
        var width = UsageChart.ActualWidth - 20;
        var height = UsageChart.ActualHeight - 16;
        if (points.Count == 0 || width <= 0 || height <= 0) return;
        var max = Math.Max(1, points.Max(p => p.Bytes.Total));
        var slot = width / points.Count;
        var green = new SolidColorBrush(Color.FromRgb(111, 229, 186));
        var blue = new SolidColorBrush(Color.FromRgb(103, 151, 244));
        for (var i = 0; i < points.Count; i++)
        {
            var bytes = points[i].Bytes;
            var down = height * bytes.Download / max;
            var up = height * bytes.Upload / max;
            var toolTip = $"{points[i].Date:d}: ↓ {Size(bytes.Download)}  ↑ {Size(bytes.Upload)}";
            AddBar(green, down, up);
            AddBar(blue, up, 0);
            void AddBar(Brush brush, double value, double offset)
            {
                if (value <= 0) return;
                var bar = new Rectangle { Height = value, Width = Math.Min(95, slot * 0.75), Fill = brush, ToolTip = toolTip };
                Canvas.SetLeft(bar, 10 + (i + 0.5) * slot - bar.Width / 2);
                Canvas.SetBottom(bar, 8 + offset);
                UsageChart.Children.Add(bar);
            }
        }
    }

    private void ExportHistory(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "network-usage.csv", Filter = "CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllLines(dialog.FileName, UsageHistory.Csv(HistoryRange().Rows)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Footer.Text = error.Message; }
    }

    private static IReadOnlyList<AmountRow> AppRows(IEnumerable<UsageEntry> rows) =>
        rows.GroupBy(x => x.AppKey).Select(g => (Name: g.Last().App ?? "Unknown", Bytes: Sum(g)))
            .OrderByDescending(x => x.Bytes.Total).Select(x => Row(x.Name, x.Bytes)).ToArray();

    private static AmountRow Row(string name, Bytes bytes) => new(name, Size(bytes.Download), Size(bytes.Upload));
    private static Bytes Sum(IEnumerable<UsageEntry> values) => values.Aggregate(default(Bytes), (sum, x) => sum + x.Bytes);
    private static DateTimeOffset LocalMidnight(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
    private static string Rate(double bytes) => $"{Size(bytes)}/s";
    private static string Size(double bytes) => bytes switch
    {
        >= 1_073_741_824 => $"{bytes / 1_073_741_824:F1} GiB",
        >= 1_048_576 => $"{bytes / 1_048_576:F1} MiB",
        >= 1024 => $"{bytes / 1024:F1} KiB",
        _ => $"{bytes:F0} B"
    };

    private void SaveHistory()
    {
        try { history?.Save(DateTimeOffset.Now); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Footer.Text = $"Usage History could not be saved: {error.Message}"; }
    }

    private async void ViewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Views)) return;
        switch (Views.SelectedIndex)
        {
            case 1: RefreshHistory(); break;
            case 2: await RefreshConnections(); break;
            case 3: RefreshFirewall(); break;
            case 4: UpdateCost(); break;
        }
    }

    private async void RefreshConnectionsClick(object sender, RoutedEventArgs e) => await RefreshConnections();

    private async Task RefreshConnections()
    {
        if (refreshingConnections) return;
        refreshingConnections = true;
        ConnectionStatus.Text = "Reading Windows connection tables…";
        try
        {
            connections = await Task.Run(Connections.Read);
            ApplyConnectionFilter();
        }
        catch (Exception error) { ConnectionStatus.Text = $"Could not read connections: {error.Message}"; }
        finally { refreshingConnections = false; }
    }

    private void FilterConnections(object sender, TextChangedEventArgs e)
    {
        if (initialized) ApplyConnectionFilter();
    }

    private void ApplyConnectionFilter()
    {
        var filter = ConnectionFilter.Text.Trim();
        var filtered = connections.Where(row => filter.Length == 0 ||
            new[] { row.App.Name, row.Pid.ToString(), row.Protocol, row.Local.ToString(), row.Remote?.ToString(), row.State }
                .Any(value => value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
        ConnectionsGrid.ItemsSource = filtered;
        ConnectionStatus.Text = $"{filtered.Length} of {connections.Count} endpoints shown";
    }

    private void BlockConnection(object sender, RoutedEventArgs e)
    {
        if (ConnectionsGrid.SelectedItem is not Connection { App.Executable: { } path })
        {
            ConnectionStatus.Text = "Select an endpoint whose app has an accessible executable path.";
            return;
        }
        ChangeFirewall(path, block: true, ConnectionStatus);
    }

    private void RefreshFirewallClick(object sender, RoutedEventArgs e) => RefreshFirewall();

    private void RefreshFirewall()
    {
        try
        {
            var blocked = firewall.BlockedExecutables();
            BlockedApps.ItemsSource = blocked;
            FirewallStatus.Text = elevated ? $"{blocked.Count} blocked apps" : "Run as administrator to change firewall rules.";
        }
        catch (Exception error) { FirewallStatus.Text = $"Could not read Windows Firewall: {error.Message}"; }
    }

    private void PickExecutable(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Windows applications|*.exe", CheckFileExists = true };
        if (picker.ShowDialog(this) == true) ChangeFirewall(picker.FileName, block: true, FirewallStatus);
    }

    private void UnblockExecutable(object sender, RoutedEventArgs e)
    {
        if (BlockedApps.SelectedItem is string path) ChangeFirewall(path, block: false, FirewallStatus);
        else FirewallStatus.Text = "Select a blocked app first.";
    }

    private void ChangeFirewall(string path, bool block, TextBlock status)
    {
        if (!elevated) return;
        var action = block ? "Block" : "Unblock";
        if (MessageBox.Show(this, $"{action} outbound network access for:\n\n{path}?", "Windows Firewall",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            if (block) firewall.Block(path);
            else firewall.Unblock(path);
            RefreshFirewall();
            if (!ReferenceEquals(status, FirewallStatus)) status.Text = $"Blocked {IOPath.GetFileName(path)}.";
        }
        catch (Exception error) { status.Text = $"{action} failed: {error.Message}"; }
    }

    private HotspotMode Mode => (HotspotMode)Math.Max(0, Hotspot.SelectedIndex);

    private HotspotMode ReadHotspotPreference()
    {
        try
        {
            return Enum.TryParse<HotspotMode>(File.ReadAllText(IOPath.Combine(folder, "hotspot.txt")), out var mode) &&
                Enum.IsDefined(mode) ? mode : HotspotMode.FollowWindows;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return HotspotMode.FollowWindows; }
    }

    private void HotspotChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized) return;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(IOPath.Combine(folder, "hotspot.txt"), Mode.ToString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Footer.Text = error.Message; }
        UpdateCost();
    }

    private void UpdateCost()
    {
        try { cost = NetworkCost.Read(); costAvailable = true; }
        catch (Exception) { cost = ConnectionCost.Unknown; costAvailable = false; }
        var protectedMode = NetworkCost.Protect(Mode, cost);
        CostStatus.Text = $"Windows connection cost: {(costAvailable ? cost : "Unavailable")}  ·  Hotspot protection: {(protectedMode ? "On" : "Off")}";
        RunSpeed.IsEnabled = !protectedMode && speedCancellation is null;
        if (protectedMode) speedCancellation?.Cancel();
        if (speedCancellation is null && protectedMode) SpeedStatus.Text = "Speed test is paused by Hotspot mode.";
        else if (speedCancellation is null && SpeedStatus.Text == "Speed test is paused by Hotspot mode.") SpeedStatus.Text = "Ready";
    }

    private void OpenNetworkSettings(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); }
        catch (Win32Exception error) { Footer.Text = error.Message; }
    }

    private async void RunSpeedTest(object sender, RoutedEventArgs e)
    {
        UpdateCost();
        if (!RunSpeed.IsEnabled) return;
        using var cancellation = new CancellationTokenSource();
        speedCancellation = cancellation;
        RunSpeed.IsEnabled = false;
        CancelSpeed.IsEnabled = true;
        SpeedStatus.Text = "Measuring HTTP latency, download and upload…";
        try
        {
            var result = await new SpeedTest(http).RunAsync(cancellation.Token);
            LatencyResult.Text = $"Latency: {result.Latency.TotalMilliseconds:F0} ms";
            DownloadResult.Text = $"Download: {result.DownloadMbps:F1} Mbps";
            UploadResult.Text = $"Upload: {result.UploadMbps:F1} Mbps";
            SpeedStatus.Text = "Complete";
        }
        catch (OperationCanceledException)
        {
            SpeedStatus.Text = cancellation.IsCancellationRequested ? "Cancelled" : "Speed test timed out.";
        }
        catch (Exception error) when (error is IOException or HttpRequestException) { SpeedStatus.Text = $"Speed test failed: {error.Message}"; }
        finally
        {
            speedCancellation = null;
            CancelSpeed.IsEnabled = false;
            UpdateCost();
        }
    }

    private void CancelSpeedTest(object sender, RoutedEventArgs e) => speedCancellation?.Cancel();

    public record AmountRow(string Name, string Download, string Upload);
}
