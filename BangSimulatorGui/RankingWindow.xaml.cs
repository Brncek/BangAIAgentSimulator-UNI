using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace BangSimulatorGui;

public partial class RankingWindow : Window
{
    private Process? worker;
    private bool closed;
    private bool cancelling;
    private readonly Func<IReadOnlyDictionary<string, double>>? sessionEloProvider;
    private IReadOnlyDictionary<string, double> sessionRatings = new Dictionary<string, double>();

    public RankingWindow(Func<IReadOnlyDictionary<string, double>>? sessionEloProvider = null)
    {
        InitializeComponent();
        this.sessionEloProvider = sessionEloProvider;
        PythonExecutable.Text = PythonRuntimeLocator.Resolve();
        CheckpointFolder.TextChanged += (_, _) =>
        {
            if (Directory.Exists(CheckpointFolder.Text)) FolderName.Text = new DirectoryInfo(CheckpointFolder.Text).Name;
            FolderName.ToolTip = CheckpointFolder.Text;
        };

        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            string agents = Path.Combine(folder.FullName, "agents");
            if (Directory.Exists(agents))
            {
                CheckpointFolder.Text = agents;
                break;
            }
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true)
            CheckpointFolder.Text = dialog.FolderName;
    }

    private void BrowsePython_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true)
            PythonExecutable.Text = dialog.FileName;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        string folder = CheckpointFolder.Text.Trim();
        string python = PythonRuntimeLocator.Resolve();
        string method = (string)((ComboBoxItem)Method.SelectedItem).Tag;
        bool uncertainty = method is "uncertainty" or "comparison";
        if (!Directory.Exists(folder) || python.Length == 0 ||
            !int.TryParse(GameLimit.Text, out int games) || games <= 0)
        {
            Status.Text = "Choose a checkpoint folder and a positive game limit.";
            return;
        }

        double precision = 5;
        if (uncertainty && (!double.TryParse(Precision.Text, out precision) || !(precision > 0 && precision < 100)))
        {
            Status.Text = "Enter a precision between 0 and 100 percentage points.";
            return;
        }

        string executable = Path.Combine(AppContext.BaseDirectory, "BangSimulatorRanking.exe");
        if (!File.Exists(executable))
        {
            Status.Text = "The ranking worker is missing. Build the GUI project again.";
            return;
        }

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in new[]
        {
            Path.GetFullPath(folder), "--json",
            "--method", method,
            "--pool", (string)((ComboBoxItem)Pool.SelectedItem).Tag,
            "--games", games.ToString(CultureInfo.InvariantCulture),
            "--batch", Math.Min(games, 50).ToString(CultureInfo.InvariantCulture),
            "--precision", precision.ToString(CultureInfo.InvariantCulture),
            "--python", python
            , "--seed", "42"
        })
            start.ArgumentList.Add(argument);
        string role = (string)((ComboBoxItem)RankRole.SelectedItem).Tag;
        if (uncertainty && role.Length > 0)
        {
            start.ArgumentList.Add("--role");
            start.ArgumentList.Add(role);
        }

        SettingsPanel.IsEnabled = false;
        RunButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        Leaderboard.ItemsSource = null;
        sessionRatings = sessionEloProvider?.Invoke() ?? new Dictionary<string, double>();
        bool compareSession = sessionRatings.Count > 0 && method is "elo" or "elo-overall";
        SessionEloColumn.Visibility = compareSession ? Visibility.Visible : Visibility.Collapsed;
        EloDifferenceColumn.Visibility = compareSession ? Visibility.Visible : Visibility.Collapsed;
        SessionComparisonNote.Visibility = compareSession ? Visibility.Visible : Visibility.Collapsed;
        EloColumn.Visibility = method is "elo" or "elo-overall" ? Visibility.Visible : Visibility.Collapsed;
        ConfidenceColumn.Visibility = uncertainty ? Visibility.Visible : Visibility.Collapsed;
        Comparisons.Text = "";
        Comparisons.Visibility = Visibility.Collapsed;
        cancelling = false;
        Status.Text = "Starting ranking…";

        try
        {
            ResetExport(folder, method, games, precision, python);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the ranking worker.");
            worker = process;
            try
            {
                var stderr = ReadDiagnosticsAsync(process);
                RankingProgress? latest = null;
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    latest = JsonSerializer.Deserialize<RankingProgress>(line)
                        ?? throw new InvalidDataException("The ranking worker returned an empty update.");
                    RecordProgress(latest, games);
                    if (!closed)
                    {
                        Leaderboard.ItemsSource = latest.Rows.Select(row => WithSessionElo(row, folder)).ToArray();
                        Comparisons.Text = string.Join(Environment.NewLine, latest.Comparisons ?? []);
                        Comparisons.Visibility = string.IsNullOrEmpty(Comparisons.Text) ? Visibility.Collapsed : Visibility.Visible;
                        if (!cancelling)
                            Status.Text = Describe(latest);
                    }
                }

                await process.WaitForExitAsync();
                string? diagnostics = await stderr;
                if (!closed)
                {
                    string result = process.ExitCode switch
                    {
                        130 => "Cancelled.",
                        0 when method == "comparison" && latest?.TargetReached == true => "Comparisons resolved.",
                        0 when method == "comparison" => "Game limit reached. Some comparisons remain uncertain.",
                        0 when uncertainty && latest?.TargetReached == true => "Precision reached.",
                        0 when uncertainty => "Game limit reached before the precision target.",
                        0 => "Ranking complete.",
                        _ => diagnostics ?? $"Ranking failed with exit code {process.ExitCode}."
                    };
                    Status.Text = latest is null ? result : $"{Describe(latest)}  {result}";
                }
            }
            finally
            {
                StopWorker(process);
                worker = null;
            }
        }
        catch (Exception error)
        {
            if (!closed)
                Status.Text = error.Message;
        }
        finally
        {
            SettingsPanel.IsEnabled = true;
            RunButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            ExportButton.IsEnabled = history.Count > 0;
        }
    }

    private async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (worker is not { } process)
            return;

        CancelButton.IsEnabled = false;
        cancelling = true;
        Status.Text = "Cancelling after the current match…";
        try
        {
            await process.StandardInput.WriteLineAsync("cancel");
            await process.StandardInput.FlushAsync();
        }
        catch (IOException)
        {
            // The worker can exit before it receives the cancellation request.
        }
        catch (InvalidOperationException)
        {
            // The run may already have disposed the process.
        }
    }

    private async Task<string?> ReadDiagnosticsAsync(Process process)
    {
        string? lastMessage = null;
        while (await process.StandardError.ReadLineAsync() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            lastMessage = line;
            if (!closed && !cancelling)
                Status.Text = line;
        }

        return lastMessage;
    }

    private RankingRow WithSessionElo(RankingRow row, string folder)
    {
        string path = Path.GetFullPath(Path.Combine(folder, row.Name));
        if (sessionRatings.TryGetValue(path, out double sessionRating) &&
            double.TryParse(row.Elo, out double evaluatedRating))
            return row with
            {
                SessionElo = sessionRating.ToString("F0"),
                EloDifference = (evaluatedRating - sessionRating).ToString("+0;-0;0")
            };
        return row;
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        if (worker is not null)
            StopWorker(worker);

        base.OnClosed(e);
    }

    private static void StopWorker(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The worker can exit between checking its state and stopping it.
        }
    }

    private static string Describe(RankingProgress progress) =>
        $"{progress.Matches:N0} matches · " +
        $"{progress.Draws:N0} draws · {TimeSpan.FromSeconds(progress.ElapsedSeconds):hh\\:mm\\:ss}";

    private sealed record RankingProgress(
        long Matches, long Draws, double ElapsedSeconds,
        bool TargetReached, RankingRow[] Rows, string[]? Comparisons);

    private sealed record RankingRow(
        string Role, int Rank, string Name, int Wins, int Games, int Draws, string Score, string Interval,
        string WinRate, string Elo, string SessionElo = "", string EloDifference = "");
}
