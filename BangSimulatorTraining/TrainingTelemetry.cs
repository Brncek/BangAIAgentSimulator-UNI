using System.Text.Json;
using BangSimulatorLib.Game;
using BangSimulatorLib.Statistics;

namespace BangSimulatorTraining;

public sealed class TrainingSessionStatistics
{
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public int RollingWindow { get; set; } = 100;
    public bool RuleVerificationEnabled { get; set; }
    public List<AgentTrainingStatistics> Models { get; set; } = [];
    public List<TrainingRatingSample> Ratings { get; set; } = [];
    public Dictionary<string, string> InputCheckpoints { get; set; } = [];
    public string EngineSha256 { get; set; } = "";
}

public sealed record TrainingRatingSample(long Game, Dictionary<string, double> Values);

public sealed class AgentTrainingStatistics
{
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public int Attempts { get; set; }
    public int Completed { get; set; }
    public int Capped { get; set; }
    public int Wins { get; set; }
    public long TotalTurns { get; set; }
    public long HandCardTotal { get; set; }
    public long HandCardSamples { get; set; }
    public long DeputyBangsAtSheriff { get; set; }
    public int SheriffDeaths { get; set; }
    public int EndedOnSheriffDeath { get; set; }
    public double Elo { get; set; } = 1500;
    public float[] Rewards { get; set; } = [];
    public List<TrainingPoint> Points { get; set; } = [];
    public TrainingGame? LastGame { get; set; }
    public double? WinRate => Completed == 0 ? null : 100.0 * Wins / Completed;
    public double? AverageTurns => Completed == 0 ? null : (double)TotalTurns / Completed;
    public double? AverageHandSize => HandCardSamples == 0 ? null : (double)HandCardTotal / HandCardSamples;
}

public sealed record TrainingPoint(int Game, double LearnerWinRate, double SheriffWinRate, double BanditWinRate,
    double RenegadeWinRate, double AverageTurns, double? AverageHandSize, double DeputyBangsAtSheriff, double Elo);

public sealed class TrainingGame
{
    public string Learner { get; set; } = "";
    public int Attempt { get; set; }
    public bool Capped { get; set; }
    public string? Winner { get; set; }
    public int Turns { get; set; }
    public long HandCardTotal { get; set; }
    public long HandCardSamples { get; set; }
    public int DeputyBangsAtSheriff { get; set; }
    public int? SheriffDeathTurn { get; set; }
    public string[] Players { get; set; } = [];
    public string[] Roles { get; set; } = [];
    public int[] SeatOrder { get; set; } = [];
    public int[][] Bangs { get; set; } = [];
    public int[][] Lives { get; set; } = [];
}

internal sealed class TrainingTelemetry : IDisposable
{
    private readonly string folder;
    private readonly StreamWriter games;
    private readonly TrainingSessionStatistics snapshot = new();
    private readonly Dictionary<string, Queue<(bool Won, PlayerRole Winner, int Turns, long Cards, long Samples, int Bangs)>> windows = [];

    public TrainingTelemetry(string output)
    {
        folder = Path.Combine(output, "statistics");
        Directory.CreateDirectory(folder);
        games = new StreamWriter(new FileStream(Path.Combine(folder, "games.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        snapshot.EngineSha256 = PoolManifest.HashFile(typeof(GameEngine).Assembly.Location);
        string configuration = Path.Combine(AppContext.BaseDirectory, "GameConfig.json");
        if (File.Exists(configuration)) File.Copy(configuration, Path.Combine(folder, "GameConfig.json"));
        string scripts = Path.Combine(AppContext.BaseDirectory, "PythonScripts");
        if (Directory.Exists(scripts))
            foreach (string file in Directory.EnumerateFiles(scripts, "*.py")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
    }

    public void Begin(string name, PlayerRole role)
    {
        snapshot.Models.Add(new AgentTrainingStatistics { Name = name, Role = role.ToString() });
        windows.Add(name, new());
        Save();
    }

    public void Observe(string name, GameResoult result, Player[] players, Dictionary<Player, string> identities, double elo)
    {
        var stats = snapshot.Models.Single(model => model.Name == name);
        stats.Attempts++;
        stats.Completed++;
        bool won = FactionElo.TeamFor(Enum.Parse<PlayerRole>(stats.Role)) == result.WinningRole;
        if (won) stats.Wins++;
        stats.Elo = elo;
        stats.TotalTurns += result.Turns;
        stats.HandCardTotal += result.HandCardTotal;
        stats.HandCardSamples += result.HandCardSamples;
        stats.DeputyBangsAtSheriff += result.DeputyBangsAtSheriff;
        if (result.SheriffDeathTurn is int death)
        {
            stats.SheriffDeaths++;
            if (death == result.Turns) stats.EndedOnSheriffDeath++;
        }
        var window = windows[name];
        window.Enqueue((won, result.WinningRole, result.Turns, result.HandCardTotal, result.HandCardSamples, result.DeputyBangsAtSheriff));
        if (window.Count > snapshot.RollingWindow) window.Dequeue();
        var ordered = players.OrderBy(player => player.Id).ToArray();
        var bangs = Enumerable.Range(0, result.PlayerToPlayerBang.GetLength(0))
            .Select(i => Enumerable.Range(0, result.PlayerToPlayerBang.GetLength(1)).Select(j => result.PlayerToPlayerBang[i, j]).ToArray()).ToArray();
        var game = new TrainingGame
        {
            Learner = name, Attempt = stats.Attempts, Winner = result.WinningRole.ToString(), Turns = result.Turns,
            HandCardTotal = result.HandCardTotal, HandCardSamples = result.HandCardSamples,
            DeputyBangsAtSheriff = result.DeputyBangsAtSheriff, SheriffDeathTurn = result.SheriffDeathTurn,
            Players = ordered.Select(player => identities[player]).ToArray(), Roles = ordered.Select(player => player.Role.ToString()).ToArray(),
            SeatOrder = result.SeatOrder.ToArray(), Bangs = bangs
        };
        games.WriteLine(JsonSerializer.Serialize(game));
        game.Lives = result.LivesData.Select(lives => lives.ToArray()).ToArray();
        stats.LastGame = game;
        if (stats.Completed % 25 == 0) AddPoint(stats);
    }

    public void Capped(string name)
    {
        var stats = snapshot.Models.Single(model => model.Name == name);
        stats.Attempts++;
        stats.Capped++;
        games.WriteLine(JsonSerializer.Serialize(new TrainingGame { Learner = name, Attempt = stats.Attempts, Capped = true }));
    }

    public void Rewards(string name, List<float> rewards) => snapshot.Models.Single(model => model.Name == name).Rewards = rewards.ToArray();
    public void Input(string path) => snapshot.InputCheckpoints[Path.GetFullPath(path)] = PoolManifest.HashFile(path);

    public void Ratings(PoolEloRow[] rows)
    {
        long game = snapshot.Models.Sum(model => (long)model.Completed);
        if (snapshot.Ratings.LastOrDefault()?.Game == game) snapshot.Ratings.RemoveAt(snapshot.Ratings.Count - 1);
        snapshot.Ratings.Add(new TrainingRatingSample(game, rows.ToDictionary(row => row.Agent, row => row.Elo)));
        foreach (var model in snapshot.Models)
            if (snapshot.Ratings[^1].Values.TryGetValue(model.Name, out double rating)) model.Elo = rating;
    }

    private void AddPoint(AgentTrainingStatistics stats)
    {
        var window = windows[stats.Name];
        if (window.Count == 0 || stats.Points.LastOrDefault()?.Game == stats.Attempts) return;
        long samples = window.Sum(game => game.Samples);
        stats.Points.Add(new TrainingPoint(stats.Attempts, 100.0 * window.Count(game => game.Won) / window.Count,
            100.0 * window.Count(game => game.Winner == PlayerRole.Sheriff) / window.Count,
            100.0 * window.Count(game => game.Winner == PlayerRole.Bandit) / window.Count,
            100.0 * window.Count(game => game.Winner == PlayerRole.Renegade) / window.Count,
            window.Average(game => game.Turns), samples == 0 ? null : (double)window.Sum(game => game.Cards) / samples,
            window.Average(game => game.Bangs), stats.Elo));
    }

    public void Save()
    {
        foreach (var model in snapshot.Models) AddPoint(model);
        snapshot.UpdatedUtc = DateTimeOffset.UtcNow;
        games.Flush();
        string temporary = Path.Combine(folder, "summary.json.tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot, PoolTrainingRequest.JsonOptions));
        File.Move(temporary, Path.Combine(folder, "summary.json"), true);
    }

    public void Dispose() => games.Dispose();
}
