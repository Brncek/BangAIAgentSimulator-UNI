using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BangSimulatorGui;

public partial class PoolTrainingWindow : Window
{
    private Process? worker;
    private bool cancelling;
    private readonly DispatcherTimer ratingTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? manifestPath;

    public PoolTrainingWindow(bool selectedPool = false)
    {
        InitializeComponent();
        ConfigureSelectedPool(selectedPool);
        ratingTimer.Tick += (_, _) => RefreshElo();
        string python = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Python", "pythoncore-3.15-64", "python.exe");
        if (File.Exists(python)) PythonPath.Text = python;
        OutputParent.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BangAgentPools");
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Directory.Exists(Path.Combine(folder.FullName, "agents")))
            {
                OutputParent.Text = Path.Combine(folder.FullName, "agents");
                break;
            }
        Closing += OnClosing;
    }

    private void BrowsePython_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true) PythonPath.Text = dialog.FileName;
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true) OutputParent.Text = dialog.FolderName;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(Games.Text, out int games) || games <= 0 ||
            !int.TryParse(Seed.Text, out int seed) || seed < 0 ||
            string.IsNullOrWhiteSpace(PythonPath.Text) || string.IsNullOrWhiteSpace(OutputParent.Text))
        {
            Status.Text = "Enter a Python executable, output folder, positive game count and nonnegative seed.";
            return;
        }
        Process? process = null;
        string? configPath = null;
        try
        {
            string output = Path.Combine(Path.GetFullPath(OutputParent.Text.Trim()), "pool-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff"));
            string assembly = Path.Combine(AppContext.BaseDirectory, "BangSimulatorTraining.dll");
            var request = selectedPoolMode ? CreateRequest(output, games, seed) : null;
            if (!File.Exists(assembly)) throw new FileNotFoundException("Training worker is missing. Build the GUI project again.");
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppContext.BaseDirectory
            };
            foreach (string argument in new[]
            {
                "exec", "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "BangSimulatorGui.runtimeconfig.json"),
                "--depsfile", Path.Combine(AppContext.BaseDirectory, "BangSimulatorGui.deps.json"),
                assembly
            }) start.ArgumentList.Add(argument);
            if (request is not null)
            {
                configPath = Path.GetTempFileName();
                File.WriteAllText(configPath, JsonSerializer.Serialize(request, BangSimulatorTraining.PoolTrainingRequest.JsonOptions));
                start.ArgumentList.Add("--config");
                start.ArgumentList.Add(configPath);
            }
            else
                foreach (string argument in new[] { "--output", output, "--games", games.ToString(CultureInfo.InvariantCulture),
                    "--seed", seed.ToString(CultureInfo.InvariantCulture), "--python", PythonPath.Text.Trim() })
                    start.ArgumentList.Add(argument);
            process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, data) => Append(data.Data);
            process.ErrorDataReceived += (_, data) => Append(data.Data);
            Log.Clear();
            EloTable.ItemsSource = null;
            manifestPath = Path.Combine(output, "pool.json");
            cancelling = false;
            Settings.IsEnabled = StartButton.IsEnabled = false;
            CustomSettings.IsEnabled = false;
            if (!process.Start()) throw new IOException("Could not start training worker.");
            worker = process;
            CancelButton.IsEnabled = true;
            Status.Text = $"Training {(long)games * (request?.Repetitions ?? 15)} games. Output: {output}";
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            ratingTimer.Start();
            await process.WaitForExitAsync();
            process.WaitForExit();
            Status.Text = process.ExitCode == 0 ? $"Pool completed: {output}" :
                cancelling ? $"Cancelled. Completed agents remain in {output}" : "Training failed. See the log above.";
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            ratingTimer.Stop();
            RefreshElo();
            worker = null;
            process?.Dispose();
            Settings.IsEnabled = StartButton.IsEnabled = true;
            CustomSettings.IsEnabled = true;
            CancelButton.IsEnabled = false;
            if (configPath is not null) File.Delete(configPath);
        }
    }

    private void RefreshElo()
    {
        if (manifestPath is null || !File.Exists(manifestPath)) return;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!json.RootElement.TryGetProperty("OverallElo", out var ratings)) return;
            EloTable.ItemsSource = ratings.EnumerateArray().Select(row => new
            {
                Agent = row.GetProperty("Agent").GetString(),
                Role = row.GetProperty("Role").GetString(),
                Stage = row.GetProperty("Stage").GetString(),
                Games = row.GetProperty("Games").GetInt32(),
                Wins = row.GetProperty("Wins").GetInt32(),
                Elo = row.GetProperty("Elo").GetDouble()
            }).ToArray();
        }
        catch (IOException) { /* Retry on the next timer tick. */ }
        catch (JsonException) { /* Retry on the next timer tick. */ }
    }

    private void Append(string? line)
    {
        if (line is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (Log.LineCount > 1500) Log.Clear();
            Log.AppendText(line + Environment.NewLine);
            Log.ScrollToEnd();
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
            Status.Text = "Cancelling... Completed agents will be kept.";
        }
        catch (IOException) { Status.Text = "Worker is exiting."; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (worker is null) return;
        e.Cancel = true;
        Status.Text = "Use Cancel and wait for training to stop before closing this window.";
    }
}
