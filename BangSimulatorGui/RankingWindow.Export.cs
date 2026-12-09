using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace BangSimulatorGui;

public partial class RankingWindow
{
    private readonly List<RankingProgress> history = [];
    private string exportSettings = "{}";
    private string exportFolder = "";

    private void ResetExport(string folder, string method, int games, double precision, string python)
    {
        history.Clear();
        exportFolder = folder;
        ExportButton.IsEnabled = false;
        RankingProgressBar.Value = 0;
        RankingProgressLabel.Text = $"0 / {games} matches";
        exportSettings = JsonSerializer.Serialize(new
        {
            Folder = folder, Method = method, Games = games, Precision = precision, Python = python,
            Opponents = (string)((ComboBoxItem)Pool.SelectedItem).Tag,
            FocusRole = method is "comparison" or "uncertainty" ? (string)((ComboBoxItem)RankRole.SelectedItem).Tag : "",
            Seed = 42, SessionEloReference = sessionRatings,
            Models = Directory.EnumerateFiles(folder, "*.pth").Select(path => new
            {
                Name = Path.GetFileName(path), Sha256 = Hash(path)
            }).ToArray()
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    private void RecordProgress(RankingProgress progress, int games)
    {
        history.Add(progress with { Rows = progress.Rows.Select(row => WithSessionElo(row, exportFolder)).ToArray() });
        RankingProgressBar.Value = Math.Clamp(100.0 * progress.Matches / games, 0, 100);
        RankingProgressLabel.Text = $"{progress.Matches} / {games} matches · {progress.Draws} draws";
        ExportButton.IsEnabled = progress.Rows.Length > 0 && worker is null;
    }

    private void Help_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Every match has five players. Self-play uses saved agents only; Mixed uses 90% saved-only matches and 10% with one Random or Scripted agent.\n\nFixed games and Elo methods run to the game limit. Uncertainty can stop at the requested win-rate precision; Comparison can stop when win-rate differences are resolved within the equivalence margin. Focus role controls the stopping criteria, not which saved participants receive results.\n\nOverall Elo ranks all roles together. Role difficulty and team composition still affect the ratings. Session Elo is a training reference, not a separate evaluation.\n\nExport report saves settings, model fingerprints, leaderboard data, history and charts from this ranking run.",
        "How ranking works", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (history.Count == 0) return;
        var dialog = new SaveFileDialog { Filter = "HTML report (*.html)|*.html", DefaultExt = ".html", AddExtension = true, FileName = "bang-ranking-report.html" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ExportReport(dialog.FileName);
            Status.Text = "Report saved. Open the HTML file in your browser.";
        }
        catch (Exception error) { Status.Text = $"Export failed: {error.Message}"; }
    }

    private void ExportReport(string destination)
    {
        string temporary = Path.Combine(Path.GetTempPath(), "bang-ranking-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            File.WriteAllText(Path.Combine(temporary, "settings.json"), exportSettings);
            File.WriteAllText(Path.Combine(temporary, "history.json"), JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true }));
            var latest = history[^1];
            static string Q(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
            File.WriteAllLines(Path.Combine(temporary, "leaderboard.csv"),
                new[] { "Role,Rank,Agent,Wins,Games,Draws,Elo,WinRate,Interval,SessionElo,EloDifference" }.Concat(latest.Rows.Select(row =>
                    string.Join(",", Q(row.Role), row.Rank, Q(row.Name), row.Wins, row.Games, row.Draws, Q(row.Elo), Q(row.WinRate), Q(row.Interval), Q(row.SessionElo), Q(row.EloDifference)))));
            var html = new StringBuilder("<!doctype html><html lang='en'><meta charset='utf-8'><title>BANG ranking report</title><style>body{font:15px Segoe UI,sans-serif;background:#f0f0f0;color:#222;max-width:1100px;margin:30px auto}section{background:white;border:1px solid #ccc;padding:20px;margin:18px 0}img{width:100%}pre{white-space:pre-wrap;overflow-wrap:anywhere}td,th{padding:8px;border:1px solid #ccc}table{border-collapse:collapse}</style><h1>BANG ranking report</h1><section><table><tr><th>Agent</th><th>Role</th><th>Rank</th><th>Elo</th><th>Win rate</th><th>Games</th></tr>");
            foreach (var row in latest.Rows) html.Append($"<tr><td>{WebUtility.HtmlEncode(row.Name)}</td><td>{row.Role}</td><td>{row.Rank}</td><td>{row.Elo}</td><td>{row.WinRate}</td><td>{row.Games}</td></tr>");
            html.Append("</table></section>");
            foreach (bool rating in new[] { true, false })
            {
                var chart = new ScottPlot.Plot();
                chart.Title(rating ? "Elo history · final top 10 agents" : "Win rate history · final top 10 agents");
                chart.XLabel("Completed matches");
                int count = 0;
                foreach (var candidate in latest.Rows.Take(10))
                {
                    var series = history.Select(update => (update.Matches, Row: update.Rows.FirstOrDefault(row => row.Name == candidate.Name)))
                        .Where(point => point.Row is not null)
                        .Select(point => (X: (double)point.Matches, Y: Value(rating ? point.Row!.Elo : point.Row!.WinRate))).Where(point => point.Y is not null).ToArray();
                    if (series.Length == 0) continue;
                    var line = chart.Add.Scatter(series.Select(point => point.X).ToArray(), series.Select(point => point.Y!.Value).ToArray());
                    line.LegendText = candidate.Name; line.MarkerSize = series.Length == 1 ? 3 : 0; count++;
                }
                if (count == 0) continue;
                chart.ShowLegend();
                string image = rating ? "elo.png" : "win-rate.png";
                chart.SavePng(Path.Combine(temporary, image), 1200, 800);
                html.Append($"<section><img src='{image}'></section>");
            }
            html.Append("<section><h2>Settings</h2><pre>" + WebUtility.HtmlEncode(exportSettings) + "</pre></section></html>");
            File.WriteAllText(Path.Combine(temporary, "report.html"), html.ToString());
            SingleFileReport.Save(temporary, destination);

        }

        finally
        {
            TrainingReportExporter.DeleteTemporary(temporary);
        }
    }

    private static double? Value(string text)
    {
        string number = text.Trim().TrimEnd('%').Trim();
        return double.TryParse(number, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
            double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : null;
    }
}
