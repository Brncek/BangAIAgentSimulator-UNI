using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using BangSimulatorLib.Game;
using BangSimulatorTraining;
using Microsoft.Win32;

namespace BangSimulatorGui;

public partial class PoolTrainingWindow
{
    private bool selectedPoolMode;
    private readonly ObservableCollection<OpponentChoice> opponentChoices = [];

    private void ConfigureSelectedPool(bool enabled)
    {
        selectedPoolMode = enabled;
        OpponentTable.ItemsSource = opponentChoices;
        LearnerRole.ItemsSource = Enum.GetValues<PlayerRole>();
        LearnerRole.SelectedIndex = 0;
        OpponentRoleColumn.ItemsSource = Enum.GetValues<PlayerRole>();
        if (!enabled) return;
        Title = "Train with pool";
        Height = 920;
        MinHeight = 800;
        CustomSettings.Visibility = Visibility.Visible;
        Description.Text = "Train one PPO agent against your selected pool. Four frozen opponents are chosen for each game according to their roles. Overall Elo updates for all participants.";
        StartButton.Content = "Train agent";
        Status.Text = "Choose an existing learner or leave its path empty to train from scratch.";
    }

    private PoolTrainingRequest CreateRequest(string output, int games, int seed)
    {
        OpponentTable.CommitEdit(DataGridEditingUnit.Cell, true);
        OpponentTable.CommitEdit(DataGridEditingUnit.Row, true);
        if (!int.TryParse(Repetitions.Text, out int repetitions) || repetitions <= 0 ||
            !double.TryParse(InitialElo.Text, out double initial))
            throw new ArgumentException("Enter a positive number of independent runs and a valid initial Elo.");
        var request = new PoolTrainingRequest
        {
            Output = output, Python = PythonPath.Text.Trim(), LearnerPath = LearnerPath.Text.Trim(),
            Role = (PlayerRole)LearnerRole.SelectedItem, Games = games, Repetitions = repetitions,
            Seed = seed, LearnerElo = initial, Selection = (string)((ComboBoxItem)Selection.SelectedItem).Tag,
            Opponents = opponentChoices.Where(choice => choice.Selected).Select(choice => new PoolOpponent
                { Path = choice.Path, Role = choice.Role, Elo = choice.Elo, Kind = choice.Kind }).ToList()
        };
        request.Validate();
        return request;
    }

    private void BrowseLearner_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "PPO models (*.pth)|*.pth" };
        if (dialog.ShowDialog(this) != true) return;
        LearnerPath.Text = dialog.FileName;
        var role = InferRole(dialog.FileName);
        if (role is not null) LearnerRole.SelectedItem = role.Value;
        InitialElo.Text = ReadElo(dialog.FileName).ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    private void FreshLearner_Click(object sender, RoutedEventArgs e)
    {
        LearnerPath.Clear();
        InitialElo.Text = "1500";
    }

    private void AddPoolFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) != true) return;
        try { AddModels(Directory.EnumerateFiles(dialog.FolderName, "*.pth")); }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void AddModels_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "PPO models (*.pth)|*.pth", Multiselect = true };
        if (dialog.ShowDialog(this) == true) AddModels(dialog.FileNames);
    }

    private void AddModels(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (opponentChoices.Any(choice => string.Equals(choice.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            var role = InferRole(path);
            opponentChoices.Add(new OpponentChoice
            {
                Path = path, Name = System.IO.Path.GetFileName(path), Role = role ?? PlayerRole.Sheriff,
                Elo = ReadElo(path), Selected = role is not null
            });
        }
        Status.Text = "Confirm roles and check participating opponents. Models with unknown roles are unchecked.";
    }

    private static PlayerRole? InferRole(string path)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        return Enum.GetValues<PlayerRole>().Cast<PlayerRole?>().FirstOrDefault(role =>
            name.Equals(role.ToString(), StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(role + "_", StringComparison.OrdinalIgnoreCase));
    }

    private static double ReadElo(string path)
    {
        string manifest = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "pool.json");
        if (!File.Exists(manifest)) return 1500;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            if (!json.RootElement.TryGetProperty("OverallElo", out var rows)) return 1500;
            foreach (var row in rows.EnumerateArray())
            {
                string? agent = row.GetProperty("Agent").GetString();
                if (string.Equals(agent, path, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(agent, System.IO.Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    return row.GetProperty("Elo").GetDouble();
            }
        }
        catch (IOException) { }
        catch (JsonException) { }
        return 1500;
    }

    private void AddBaseline(string kind)
    {
        foreach (var role in Enum.GetValues<PlayerRole>())
            for (int seat = 1; seat <= (role == PlayerRole.Bandit ? 2 : 1); seat++)
            {
                string slot = seat.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!opponentChoices.Any(choice => choice.Kind == kind && choice.Role == role && choice.Path == slot))
                    opponentChoices.Add(new OpponentChoice { Kind = kind, Role = role, Path = slot, Name = $"{kind}/{role}/{seat}" });
            }
    }
    private void AddScripted_Click(object sender, RoutedEventArgs e) => AddBaseline("Scripted");
    private void AddRandom_Click(object sender, RoutedEventArgs e) => AddBaseline("Random");
    private void ClearOpponents_Click(object sender, RoutedEventArgs e) => opponentChoices.Clear();
}

public sealed class OpponentChoice
{
    public bool Selected { get; set; } = true;
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "Python";
    public PlayerRole Role { get; set; }
    public double Elo { get; set; } = 1500;
}
