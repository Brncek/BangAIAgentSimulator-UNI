using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using BangSimulatorTraining;
using Microsoft.Win32;

namespace BangSimulatorGui;

public partial class PoolTrainingWindow : Window
{
    private Process? worker;
    private bool cancelling;
    private readonly DispatcherTimer ratingTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<string> diagnostics = [];
    private readonly object diagnosticLock = new();
    private string? manifestPath;
    private string? outputFolder;
    private string outputParentPath = "";
    private string pythonExecutable = "python";
    private string lastError = "";
    private PoolComposition composition = new();
    private TrainingStatisticsWindow? statisticsWindow;

    public PoolTrainingWindow(bool selectedPool = false)
    {
        InitializeComponent();
        ConfigureSelectedPool(selectedPool);
        ratingTimer.Tick += (_, _) => RefreshElo();
        outputParentPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BangAgentPools");
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Directory.Exists(Path.Combine(folder.FullName, "agents")))
            {
                outputParentPath = Path.Combine(folder.FullName, "agents");
                break;
            }
        UpdateFolderLabel();
        Games.TextChanged += (_, _) => UpdatePlan();
        Repetitions.TextChanged += (_, _) => UpdatePlan();
        UpdatePlan();
        Closing += OnClosing;
    }

    private void UpdateFolderLabel()
    {
        SelectedFolderName.Text = new DirectoryInfo(outputParentPath).Name;
        SelectedFolderName.ToolTip = outputParentPath;
        FolderButton.ToolTip = outputFolder ?? outputParentPath;
    }

    private void UpdatePlan()
    {
        CompositionSummary.Text = $"{composition.Total} agents · {composition.Scripted.Sum(count => (long)count)} against Scripted · {composition.Trained.Sum(count => (long)count)} against pool";
        PlanSummary.Text = int.TryParse(Games.Text, out int games) && games > 0
            ? $"{composition.Total * games} games in total · 5 players per game" : "Enter a positive number of games.";
    }

    private void ConfigureAgents_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PoolCompositionWindow(composition) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        composition = dialog.Composition;
        UpdatePlan();
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) != true) return;
        outputParentPath = dialog.FolderName;
        outputFolder = null;
        UpdateFolderLabel();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(Games.Text, out int games) || games <= 0 || !int.TryParse(Seed.Text, out int seed) || seed < 0)
        {
            Status.Text = "Enter a positive game count and a nonnegative seed.";
            return;
        }
        Process? process = null;
        string? configPath = null;
        try
        {
            if (!selectedPoolMode) composition.Validate();
            pythonExecutable = PythonRuntimeLocator.Resolve();
            string output = Path.Combine(Path.GetFullPath(outputParentPath), "pool-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff"));
            var request = selectedPoolMode ? CreateRequest(output, games, seed) : null;
            string assembly = Path.Combine(AppContext.BaseDirectory, "BangSimulatorTraining.dll");
            if (!File.Exists(assembly)) throw new FileNotFoundException("Training worker is missing. Build the GUI project again.");
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppContext.BaseDirectory
            };
            start.Environment["BANG_TRAINING_PROGRESS"] = "1";
            foreach (string argument in new[]
            {
                "exec", "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "BangSimulatorGui.runtimeconfig.json"),
                "--depsfile", Path.Combine(AppContext.BaseDirectory, "BangSimulatorGui.deps.json"), assembly
            }) start.ArgumentList.Add(argument);
            if (request is not null)
            {
                configPath = Path.GetTempFileName();
                File.WriteAllText(configPath, JsonSerializer.Serialize(request, PoolTrainingRequest.JsonOptions));
                start.ArgumentList.Add("--config");
                start.ArgumentList.Add(configPath);
            }
            else
                foreach (string argument in new[]
                {
                    "--output", output, "--games", games.ToString(CultureInfo.InvariantCulture),
                    "--seed", seed.ToString(CultureInfo.InvariantCulture), "--python", pythonExecutable,
                    "--scripted-counts", string.Join(",", composition.Scripted),
                    "--trained-counts", string.Join(",", composition.Trained)
                }) start.ArgumentList.Add(argument);
            process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, data) => Append(data.Data);
            process.ErrorDataReceived += (_, data) => Append(data.Data);
            lock (diagnosticLock) diagnostics.Clear();
            EloTable.ItemsSource = null;
            EmptyRankings.Visibility = Visibility.Visible;
            DetailsButton.Visibility = Visibility.Collapsed;
            lastError = "";
            outputFolder = output;
            UpdateFolderLabel();
            manifestPath = Path.Combine(output, "pool.json");
            cancelling = false;
            Settings.IsEnabled = CustomSettings.IsEnabled = CompositionButton.IsEnabled = StartButton.IsEnabled = false;
            TrainingProgressBar.Value = 0;
            ProgressSummary.Text = $"0 / {(long)games * (request?.Repetitions ?? composition.Total)} games · 0%";
            AgentProgress.Text = "Preparing agents…";
            if (!process.Start()) throw new IOException("Could not start training worker.");
            worker = process;
            CancelButton.IsEnabled = true;
            Status.Text = "Training in progress";
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            ratingTimer.Start();
            await process.WaitForExitAsync();
            process.WaitForExit();
            bool cancelled = cancelling || process.ExitCode == 130;
            Status.Text = process.ExitCode == 0 ? "Training completed. Models saved to the selected folder." :
                cancelled ? "Cancelled. Completed agents were kept." : "Training failed. Open error details.";
            AgentProgress.Text = process.ExitCode == 0 ? "All agents completed" : cancelled ? "Training cancelled" : "Training stopped";
            if (process.ExitCode == 0)
            {
                TrainingProgressBar.Value = 100;
                long total = (long)games * (request?.Repetitions ?? composition.Total);
                ProgressSummary.Text = $"{total} / {total} games · 100%";
            }
            else if (!cancelled)
            {
                lock (diagnosticLock) lastError = string.Join(Environment.NewLine, diagnostics.TakeLast(30));
                DetailsButton.Visibility = Visibility.Visible;
            }
        }
        catch (Exception error)
        {
            lastError = error.Message;
            Status.Text = error is ArgumentException ? error.Message : "Could not start training. Open error details.";
            DetailsButton.Visibility = Visibility.Visible;
        }
        finally
        {
            ratingTimer.Stop();
            RefreshElo();
            worker = null;
            process?.Dispose();
            Settings.IsEnabled = CustomSettings.IsEnabled = CompositionButton.IsEnabled = StartButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            if (outputFolder is not null && Directory.Exists(outputFolder))
            {
                try { lock (diagnosticLock) File.WriteAllLines(Path.Combine(outputFolder, "training.log"), diagnostics); }
                catch (IOException) { }
            }
            if (configPath is not null)
            {
                try { File.Delete(configPath); }
                catch (IOException) { }
            }
        }
    }

    private void RefreshElo()
    {
        if (manifestPath is null || !File.Exists(manifestPath)) return;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!json.RootElement.TryGetProperty("OverallElo", out var ratings)) return;
            var rows = ratings.EnumerateArray().Select(row => new
            {
                Agent = DisplayAgent(row.GetProperty("Agent").GetString() ?? ""),
                Role = row.GetProperty("Role").GetString(),
                Stage = row.GetProperty("Stage").GetString() switch
                {
                    "scripted" => "vs Scripted", "trained" => "vs pool", "pool" => "Pool training", var stage => stage
                },
                Games = row.GetProperty("Games").GetInt32(), Wins = row.GetProperty("Wins").GetInt32(),
                Elo = row.GetProperty("Elo").GetDouble()
            }).ToArray();
            EloTable.ItemsSource = rows;
            EmptyRankings.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    private static string DisplayAgent(string identity) =>
        identity.EndsWith(".pth", StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(identity) : identity;

    private void Append(string? line)
    {
        if (line is null) return;
        if (!line.StartsWith("POOL_PROGRESS ", StringComparison.Ordinal))
        {
            lock (diagnosticLock) diagnostics.Add(line);
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (worker is null) return;
            try
            {
                using var json = JsonDocument.Parse(line[14..]);
                var progress = json.RootElement;
                long total = progress.GetProperty("TotalGames").GetInt64();
                long completed = progress.GetProperty("CompletedGames").GetInt64();
                double percent = total > 0 ? 100.0 * completed / total : 0;
                TrainingProgressBar.Value = Math.Clamp(percent, 0, 100);
                ProgressSummary.Text = $"{completed} / {total} games · {percent:F0}%";
                string agent = Path.GetFileNameWithoutExtension(progress.GetProperty("Agent").GetString() ?? "");
                AgentProgress.Text = $"Agent {progress.GetProperty("AgentIndex").GetInt32()} / {progress.GetProperty("TotalAgents").GetInt32()} · {agent} · {progress.GetProperty("AgentGames").GetInt32()} / {progress.GetProperty("GamesPerAgent").GetInt32()}";
            }
            catch (JsonException) { }
        });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (worker is null || cancelling) return;
        try
        {
            worker.StandardInput.WriteLine("cancel");
            worker.StandardInput.Flush();
            cancelling = true;
            CancelButton.IsEnabled = false;
            Status.Text = "Cancelling… Completed agents will be kept.";
        }
        catch (IOException) { Status.Text = "Training is stopping…"; }
    }

    private void Statistics_Click(object sender, RoutedEventArgs e)
    {
        string? folder = outputFolder;
        if (folder is null || !File.Exists(Path.Combine(folder, "statistics", "summary.json")))
        {
            var dialog = new OpenFolderDialog { Title = "Choose a training run folder" };
            if (dialog.ShowDialog(this) != true) return;
            folder = dialog.FolderName;
            if (!File.Exists(Path.Combine(folder, "statistics", "summary.json")))
            {
                Status.Text = "This folder has no recorded training statistics.";
                return;
            }
        }
        if (statisticsWindow is not null && statisticsWindow.Folder == folder)
        {
            statisticsWindow.WindowState = WindowState.Normal;
            statisticsWindow.Activate();
            return;
        }
        statisticsWindow?.Close();
        var window = new TrainingStatisticsWindow(folder) { Owner = this };
        statisticsWindow = window;
        window.Closed += (_, _) => { if (statisticsWindow == window) statisticsWindow = null; };
        window.Show();
    }

    private void Help_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        selectedPoolMode
            ? "Choose a saved learner to continue training, or leave its path empty for a fresh model. Each independent run starts from the same input model with a different seed.\n\nSelect opponents and confirm their roles. Every game has Sheriff, Deputy, two Bandits and Renegade. Opponents stay frozen. Uniform random or close-Elo selection determines who plays. Unknown Elo starts at 1500.\n\nThe progress bar counts games across all runs. Overall Elo updates for every participant; rankings refresh every 250 games. Diagnostics are saved to training.log."
            : "Stage 1 trains fresh agents against Scripted opponents. Stage 2 trains fresh agents against frozen models from stage 1. Use Configure agents to choose counts for each role and stage.\n\nEvery game has Sheriff, Deputy, two Bandits and Renegade. Each run creates a new folder; existing models are kept. Python is located automatically.\n\nThe progress bar counts games across the whole pool. Overall Elo updates for all participants; rankings refresh every 250 games. Diagnostics are saved to training.log.",
        "How training works", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Details_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, lastError, "Training details", MessageBoxButton.OK, MessageBoxImage.Information);

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string folder = outputFolder is not null && Directory.Exists(outputFolder) ? outputFolder : outputParentPath;
        if (!Directory.Exists(folder))
        {
            Status.Text = "The selected folder will be created when training starts.";
            return;
        }
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception error) { lastError = error.Message; DetailsButton.Visibility = Visibility.Visible; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (worker is null) return;
        e.Cancel = true;
        Status.Text = "Use Cancel and wait for training to stop before closing.";
    }
}
