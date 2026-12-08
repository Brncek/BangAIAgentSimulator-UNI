using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace BangSimulatorGui;

public partial class RunDataWindow : Window
{
    private sealed record Metric(string Name, string Value, string Detail);
    private sealed record MatrixRow(string Attacker, int[] Counts);
    private sealed record RewardSample(int Index, float Value);
    private readonly RunDataReport report;
    private readonly CancellationTokenSource cancellation = new();
    private bool exporting;
    private bool closed;
    private GameRow? selectedGame;

    internal RunDataWindow(RunRecord record)
    {
        report = new RunDataReport(record);
        InitializeComponent();
        ConfigureColumns();
        PopulateReport();
    }

    private void PopulateReport()
    {
        var totals = report.Totals;
        string segments = report.Segments.Length == 1 ? "1 segment" : $"{report.Segments.Length:N0} segments";
        RunLabel.Text = $"{totals.Games:N0} completed games · {segments} · {report.Segments[^1].Outcome}";
        Metrics.ItemsSource = new Metric[]
        {
            new("Games completed", $"{totals.Games:N0}", $"{totals.VerifiedGames:N0} with rule checks enabled"),
            new("Game length", Format(totals.Turns?.Mean), totals.Turns is { } turns
                ? $"{turns.Minimum}–{turns.Maximum} turns · median {turns.Median:0.##}" : "Turns per game"),
            new("Average hand size", Format(totals.MeanHandSize), $"{totals.HandSamples:N0} sampled hands"),
            new("Sheriff death turn", $"{totals.GamesEndedOnSheriffDeathTurn:N0} / {totals.SheriffDeaths:N0}", "Games ended on that turn / deaths"),
            new("Deputy BANG! at Sheriff", $"{totals.DeputyBangsAtSheriff:N0}", $"{totals.GamesWithDeputyBangsAtSheriff:N0} of {totals.GamesWithDeputy:N0} eligible games"),
            new("Life snapshots", $"{totals.LifeSnapshots:N0}", $"{totals.RetainedCardEntries:N0} retained card entries"),
            new("PPO evaluation writes", totals.PpoEvaluationBufferWrites?.ToString("N0") ?? "Unverified",
                $"{totals.PpoEvaluationChecks:N0} evaluation checks")
        };
        WinsGrid.ItemsSource = totals.Wins;
        PlayersGrid.ItemsSource = report.Comparisons;
        SegmentsGrid.ItemsSource = report.Segments;
        SegmentsGrid.SelectedIndex = report.Segments.Length - 1;
        CoverageGrid.ItemsSource = report.Checks;
        CoverageDetails.Text = $"{totals.VerifiedGames:N0} of {totals.Games:N0} completed games had verification enabled. " +
            "Unverified rows have zero recorded cases.";
        RewardsGrid.ItemsSource = report.Rewards;
        RewardsGrid.SelectedItem = report.Rewards.FirstOrDefault(player => player.Samples > 0) ?? report.Rewards.FirstOrDefault();
        RewardsDetails.Text = report.RewardsCapturedThroughGame is int last
            ? $"Rewards captured through game {last:N0}. Indices follow each agent's own reward sequence."
            : "No reward sequences were captured for this run.";
        LogGrid.ItemsSource = report.Log.Messages;
        LogDetails.Text = $"{report.Log.Messages.Length:N0} captured messages, oldest first." + (report.Log.DroppedMessages > 0
            ? $" The capture limit dropped {report.Log.DroppedMessages:N0} earlier messages." : "");
        IncludeLogCheck.IsEnabled = report.Log.Messages.Length != 0;
        GameFilter.ItemsSource = new[] { "All games", "Rule violations", "Sheriff died", "Verification disabled" };
        GameFilter.SelectedIndex = 0;
    }

    private void ConfigureColumns()
    {
        Columns(WinsGrid, ("Team", "Team", 160), ("Wins", "Wins", 95), ("Win %", "Percent", 90));
        Columns(PlayersGrid, ("Player", "Player", 72), ("Role", "Role", 100), ("Agent", "Agent", 126),
            ("Games", "Games", 72), ("Wins", "Wins", 65), ("Win %", "WinRatePercent", 76), ("Survived", "Survived", 85),
            ("Survival %", "SurvivalRatePercent", 82), ("BANG! played", "BangsPlayed", 120), ("BANG! targeted", "BangsTargetedAtPlayer", 125));
        Columns(GamesGrid, ("Game", "Number", 60), ("Winner", "Winner", 92), ("Turns", "Turns", 56),
            ("Death turn", "SheriffDeathTurn", 80), ("Violations", "Violations", 74));
        Columns(GamePlayersGrid, ("Player", "Player", 64), ("Role", "Role", 94), ("Agent", "Agent", 118),
            ("Seat", "Seat", 52), ("Winner", "Winner", 66), ("Opening life", "StartingLife", 94), ("Final life", "FinalLife", 73),
            ("BANG! played", "BangsPlayed", 105), ("BANG! targeted", "BangsTargetedAtPlayer", 115));
        Columns(LifeGrid, ("Completed turns", "TurnsCompleted", 130));
        Columns(BangsGrid, ("Attacker", "Attacker", 120));
        var playerOrder = report.PlayerOrder;
        for (int i = 0; i < playerOrder.Length; i++)
        {
            AddColumn(LifeGrid, playerOrder[i], $"LifePointsByPlayer[{i}]", 82);
            AddColumn(BangsGrid, playerOrder[i], $"Counts[{i}]", 82);
            AddColumn(PlayersGrid, $"Seat {i + 1}", $"GamesBySeat[{i}]", 70);
        }
        Columns(MemoryGrid, ("Newest first", "NewestFirstIndex", 98), ("Card", "Card", 120), ("Suit", "Suit", 80),
            ("Rank", "Rank", 80), ("Color", "Color", 72), ("Actor", "Actor", 70), ("Target", "Target", 70),
            ("Raw target ID", "RawTargetId", 103));
        CheckColumns(GameChecksGrid);
        CheckColumns(CoverageGrid);
        Columns(SegmentsGrid, ("Segment", "Segment", 80), ("Games", "GameRange", 100), ("Requested", "RequestedGames", 100),
            ("Completed", "CompletedGames", 100), ("Outcome", "Outcome", 105), ("Seed", "Seed", 95),
            ("Seconds", "ElapsedSeconds", 86), ("Started (UTC)", "StartedUtc", 165), ("Finished (UTC)", "FinishedUtc", 165));
        Columns(SegmentPlayersGrid, ("Player", "Player", 70), ("Role", "Role", 110), ("Agent", "Agent", 125),
            ("Evaluation", "Evaluation", 105), ("Python ID", "PythonAgentId", 92), ("Loads checkpoint", "LoadsCheckpoint", 138),
            ("Saves checkpoints", "SavesCheckpoints", 145));
        Columns(RewardsGrid, ("Player", "Player", 72), ("Role", "Role", 102), ("Agent", "Agent", 120),
            ("Samples", "Samples", 84), ("Mean", "Mean", 96));
        Columns(RewardHistoryGrid, ("Reward index", "Index", 115), ("Reward", "Value", 115));
        Columns(LogGrid, ("Segment", "Segment", 82), ("Time (UTC)", "TimeUtc", 180));
        AddColumn(LogGrid, "Message", "Message", -1, wrap: true);
    }

    private static void Columns(DataGrid grid, params (string Header, string Path, int Width)[] columns)
    {
        foreach (var column in columns) AddColumn(grid, column.Header, column.Path, column.Width);
    }

    private static void CheckColumns(DataGrid grid)
    {
        Columns(grid, ("Rule check", "Check", 194), ("Cases", "Result.Cases", 67), ("Violations", "Result.Violations", 76),
            ("Status", "Result.Status", 96), ("Game", "Result.FirstGame", 60), ("Turn", "Result.FirstTurn", 60));
        AddColumn(grid, "First violation", "Result.FirstViolation", -1, wrap: true);
    }

    private static void AddColumn(DataGrid grid, string header, string path, int width, bool wrap = false)
    {
        var binding = new Binding(path) { TargetNullValue = "—" };
        if (path.EndsWith("Utc", StringComparison.Ordinal)) binding.StringFormat = "yyyy-MM-dd HH:mm:ss";
        else if (path.EndsWith("Percent", StringComparison.Ordinal) || path is "Mean" or "Value" or "ElapsedSeconds")
            binding.StringFormat = "0.####";
        var column = new DataGridTextColumn
        {
            Header = header, Binding = binding, Width = width < 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width)
        };
        if (wrap)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 140d));
            column.ElementStyle = style;
        }
        grid.Columns.Add(column);
    }

    private void GameFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        var prior = selectedGame;
        GameRow[] rows = GameFilter.SelectedIndex switch
        {
            1 => report.Games.Where(game => game.Violations > 0).ToArray(),
            2 => report.Games.Where(game => game.SheriffDeathTurn != null).ToArray(),
            3 => report.Games.Where(game => !game.VerificationEnabled).ToArray(),
            _ => report.Games
        };
        GamesGrid.ItemsSource = rows;
        GamesGrid.SelectedItem = prior != null && rows.Contains(prior) ? prior : rows.LastOrDefault();
        if (GamesGrid.SelectedItem is GameRow current)
            GamesGrid.ScrollIntoView(current);
        else
            DisplayGame(null);
    }

    private void GoToGame_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(GameNumberBox.Text, out int number) || number < 1 || number > report.Games.Length)
        {
            StatusText.Text = report.Games.Length == 0 ? "This run has no completed games." : $"Enter a game number from 1 to {report.Games.Length:N0}.";
            return;
        }
        GameFilter.SelectedIndex = 0;
        var row = report.Games[number - 1];
        GamesGrid.SelectedItem = row;
        GamesGrid.ScrollIntoView(row);
    }

    private void Game_Changed(object sender, SelectionChangedEventArgs e) => DisplayGame(GamesGrid.SelectedItem as GameRow);

    private void DisplayGame(GameRow? row)
    {
        selectedGame = row;
        GameTabs.IsEnabled = row != null;
        if (row == null)
        {
            GameTitle.Text = "No game selected";
            GameDetails.Text = report.Games.Length == 0 ? "The run ended before a game completed." : "Choose another filter to see matching games.";
            GamePlayersGrid.ItemsSource = LifeGrid.ItemsSource = BangsGrid.ItemsSource = MemoryGrid.ItemsSource = GameChecksGrid.ItemsSource = null;
        }
        else
        {
            var game = report.RawGame(row.Number);
            long? ppoWrites = game.Verification.Checks.ContainsKey(BangSimulatorLib.Game.RuleCheck.PpoEvaluation)
                ? game.Verification.PpoEvaluationWrites : null;
            GameTitle.Text = $"Game {row.Number:N0} · {row.Winner} win";
            GameDetails.Text = $"Segment {row.Segment} · {row.Turns:N0} turns · Sheriff death turn {row.SheriffDeathTurn?.ToString() ?? "—"}\n" +
                $"Average hand {Format(row.MeanHandSize)} ({game.HandCardTotal:N0} cards across {game.HandCardSamples:N0} samples) · " +
                $"{game.LastRoundmemory.Length:N0} retained cards · " +
                (game.Verification.Enabled ? $"{row.Violations:N0} rule violations" : "verification disabled") +
                (ppoWrites is long writes ? $" · {writes:N0} PPO evaluation writes" : "");
            GamePlayersGrid.ItemsSource = report.PlayersFor(row.Number).OrderBy(player => player.Seat);
            LifeGrid.ItemsSource = report.LifeFor(row.Number).ToArray();
            int[,] matrix = game.PlayerToPlayerBang;
            var playerOrder = report.PlayerOrder;
            BangsGrid.ItemsSource = Enumerable.Range(0, matrix.GetLength(0)).Select(index =>
                new MatrixRow(playerOrder[index], Enumerable.Range(0, matrix.GetLength(1)).Select(target => matrix[index, target]).ToArray())).ToArray();
            MemoryGrid.ItemsSource = report.MemoryFor(row.Number).ToArray();
            GameChecksGrid.ItemsSource = report.ChecksFor(row.Number);
        }
        if (!exporting)
            StatusText.Text = row == null ? "LLM export uses the run summary and available evidence games." :
                $"Game {row.Number:N0} will be included in the LLM report alongside the run summary.";
    }

    private void Segment_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SegmentsGrid.SelectedItem is not RunSegment segment) return;
        var totals = report.SegmentSummaries[segment.Segment - 1].Totals;
        string outcomes = string.Join(" · ", totals.Wins.Select(team => $"{team.Team} {team.Wins:N0}"));
        SegmentDetails.Text =
            $"Moving average window {segment.MovingAverageWindow} · Card memory size {segment.CardMemorySize} / limit {segment.CardMemoryLimit}\n" +
            $"Verification {(segment.VerifyRulesAndPpo ? "on" : "off")} · Automatic Barrel {(segment.AutomaticBarrel ? "on" : "off")} · " +
            $"Agent profiling {(segment.ProfileAgentTiming ? $"{Format(segment.AgentSeconds)} seconds" : "off")}" +
            (segment.Error == null ? "" : $" · {segment.Error} (see Run log)") + $"\nWins · {outcomes} · {totals.VerifiedGames:N0} verified games";
        SegmentPlayersGrid.ItemsSource = segment.Players;
    }

    private void RewardPlayer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (RewardsGrid.SelectedItem is not RewardRow player) return;
        RewardPlayerLabel.Text = $"{player.Player} · {player.Samples:N0} rewards";
        RewardHistoryGrid.ItemsSource = report.RewardsFor(player.Player)
            .Select((value, index) => new RewardSample(index + 1, value)).ToArray();
    }

    private static string Format(double? value) => value?.ToString("0.##") ?? "—";

    private async void FullExport_Click(object sender, RoutedEventArgs e) => await Export(forLlm: false);
    private async void LlmExport_Click(object sender, RoutedEventArgs e) => await Export(forLlm: true);

    private async Task Export(bool forLlm)
    {
        if (exporting) return;
        var dialog = new SaveFileDialog
        {
            Title = forLlm ? "Export evaluation report for an LLM" : "Export all collected run data",
            Filter = "JSON files (*.json)|*.json", DefaultExt = ".json",
            FileName = forLlm ? "bang-llm-report.json" : "bang-run-data.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        exporting = true;
        FullExportButton.IsEnabled = LlmExportButton.IsEnabled = false;
        int? focus = selectedGame?.Number;
        bool includeLog = IncludeLogCheck.IsChecked == true;
        StatusText.Text = forLlm ? "Building the LLM report…" : "Exporting all completed games…";
        try
        {
            await Task.Run(() => report.WriteAsync(dialog.FileName, forLlm, focus, includeLog, cancellation.Token));
            if (!closed) StatusText.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex)
        {
            if (!closed) StatusText.Text = $"Export failed. {ex.Message}";
        }
        finally
        {
            exporting = false;
            if (closed) cancellation.Dispose();
            else FullExportButton.IsEnabled = LlmExportButton.IsEnabled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        cancellation.Cancel();
        if (!exporting) cancellation.Dispose();
        base.OnClosed(e);
    }
}
