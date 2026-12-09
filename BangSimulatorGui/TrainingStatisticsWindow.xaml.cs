using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BangSimulatorTraining;
using Microsoft.Win32;
using ScottPlot.WPF;

namespace BangSimulatorGui;

public partial class TrainingStatisticsWindow : Window
{
    public string Folder { get; private set; }
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly List<WpfPlot> plots = [];
    private TrainingSessionStatistics? statistics;
    private DateTimeOffset updated;
    private bool refreshing;
    private bool exporting;

    public TrainingStatisticsWindow(string folder)
    {
        InitializeComponent();
        Folder = folder;
        timer.Tick += (_, _) => Reload();
        Closed += (_, _) => { timer.Stop(); ClearPlots(); };
        Reload();
        timer.Start();
    }

    private void Reload()
    {
        try
        {
            string path = Path.Combine(Folder, "statistics", "summary.json");
            if (!File.Exists(path)) { ReportStatus.Text = "Statistics appear after training starts. Older runs without recorded statistics cannot be reconstructed."; return; }
            var next = JsonSerializer.Deserialize<TrainingSessionStatistics>(File.ReadAllText(path), PoolTrainingRequest.JsonOptions);
            if (next is null || next.UpdatedUtc == updated) return;
            updated = next.UpdatedUtc;
            statistics = next;
            string? selected = AgentSelector.SelectedItem as string;
            refreshing = true;
            AgentSelector.ItemsSource = next.Models.Select(model => model.Name).ToArray();
            AgentSelector.SelectedItem = FollowActive.IsChecked == true ? next.Models.LastOrDefault()?.Name :
                next.Models.Any(model => model.Name == selected) ? selected : next.Models.LastOrDefault()?.Name;
            refreshing = false;
            string metadata = Path.Combine(Folder, "pool.json");
            if (File.Exists(metadata)) SettingsText.Text = File.ReadAllText(metadata);
            Render();
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    private void Agent_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing) return;
        if (FollowActive is not null) FollowActive.IsChecked = false;
        Render();
    }

    private void Render()
    {
        if (statistics is null || AgentSelector.SelectedItem is not string name) return;
        var model = statistics.Models.Single(model => model.Name == name);
        Metrics.Text = $"{model.Completed} completed · {model.Capped} capped · win rate {model.WinRate?.ToString("F1") ?? "—"}% · average turns {model.AverageTurns?.ToString("F1") ?? "—"}";
        ClearPlots();
        if (model.Completed == 0) { ReportStatus.Text = "Waiting for completed games. Statistics refresh every 250 attempts."; return; }
        foreach (var chart in TrainingCharts.Create(statistics, model))
        {
            var plot = new WpfPlot { Height = 260, Margin = new Thickness(5) };
            plot.Loaded += (_, _) => plot.Refresh();
            TrainingCharts.Draw(plot.Plot, chart);
            plot.Refresh();
            plots.Add(plot);
            (chart.Key.StartsWith("last-", StringComparison.Ordinal) || chart.Key is "hand-size" or "deputy-attacks" ? GameCharts : LearningCharts).Children.Add(plot);
        }
        if (!exporting) ReportStatus.Text = $"Snapshot updated {statistics.UpdatedUtc.ToLocalTime():HH:mm:ss} · rolling window {statistics.RollingWindow} completed games · rule verification {(statistics.RuleVerificationEnabled ? "enabled" : "disabled")}";
    }

    private void ClearPlots()
    {
        LearningCharts.Children.Clear(); GameCharts.Children.Clear();
        foreach (object plot in plots) if (plot is IDisposable disposable) disposable.Dispose();
        plots.Clear();
    }

    private void OpenRun_Click(object sender, RoutedEventArgs e)
    {
        if (exporting) return;
        var dialog = new OpenFolderDialog { Title = "Choose a training run folder" };
        if (dialog.ShowDialog(this) != true) return;
        if (!File.Exists(Path.Combine(dialog.FolderName, "statistics", "summary.json")))
        {
            ReportStatus.Text = "This folder has no recorded training statistics.";
            return;
        }
        Folder = dialog.FolderName;
        updated = default;
        FollowActive.IsChecked = true;
        Reload();
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (exporting) return;
        var dialog = new SaveFileDialog { Filter = "HTML report (*.html)|*.html", DefaultExt = ".html", AddExtension = true, FileName = "bang-training-report.html" };
        if (dialog.ShowDialog(this) != true) return;
        bool include = IncludeModels.IsChecked == true;
        string folder = Folder;
        exporting = true;
        ExportButton.IsEnabled = false;
        ReportStatus.Text = "Creating report with charts, raw data, settings and completed checkpoints…";
        try
        {
            await Task.Run(() => TrainingReportExporter.Export(folder, dialog.FileName, include));
            ReportStatus.Text = "Report saved. Open the HTML file in your browser; everything is embedded.";
        }
        catch (Exception error) { ReportStatus.Text = $"Export failed: {error.Message}"; }
        finally { exporting = false; ExportButton.IsEnabled = true; }
    }
}
