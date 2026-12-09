using System.Diagnostics;
using System.Text.Json;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Game;

namespace BangSimulatorTraining;

internal sealed class SelectedPoolTrainer : IDisposable
{
    private readonly PoolTrainingRequest request;
    private readonly PoolElo elo = new();
    private readonly Dictionary<string, IAgent> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PoolModel> models = [];
    private string state = "Running";
    private string? error;
    private int capped;
    private readonly TrainingTelemetry telemetry;
    private static readonly PlayerRole[] Roles = [PlayerRole.Sheriff, PlayerRole.Deputy, PlayerRole.Bandit, PlayerRole.Bandit, PlayerRole.Renegade];

    public SelectedPoolTrainer(PoolTrainingRequest request)
    {
        request.Validate();
        this.request = request;
        if (Directory.Exists(request.Output) && Directory.EnumerateFileSystemEntries(request.Output).Any())
            throw new IOException("Choose a new or empty output folder.");
        Directory.CreateDirectory(request.Output);
        telemetry = new TrainingTelemetry(request.Output);
        if (request.LearnerPath.Length != 0) telemetry.Input(request.LearnerPath);
        foreach (var opponent in request.Opponents.Where(opponent => opponent.Kind == "Python")) telemetry.Input(opponent.Path);
        var seeds = new Random(request.Seed);
        foreach (var opponent in request.Opponents)
            elo.Register(opponent.Key, opponent.Role, "Frozen opponent", opponent.Elo);
        for (int run = 1; run <= request.Repetitions; run++)
        {
            string name = $"{request.Role.ToString().ToLowerInvariant()}_pool_{run:00}.pth";
            models.Add(new PoolModel { Name = name, Role = request.Role, Stage = "pool", Seed = request.RunSeeds?[run - 1] ?? seeds.Next() });
            elo.Register(name, request.Role, "Learner", request.LearnerElo);
        }
        Save();
    }

    public void Run(CancellationToken cancellation)
    {
        Console.WriteLine($"Output: {request.Output}");
        Console.WriteLine($"PPO, {request.Repetitions} independent runs, {request.Games} games each; 5 players per game.");
        Console.WriteLine("Each run starts from the selected input model, or fresh weights. Opponents stay in Eval mode.");
        Console.WriteLine(request.Selection == "CloseElo"
            ? "Selection: 20% uniform + 80% Elo proximity, independently within each required role."
            : "Selection: uniform within each required role, without replacement in a match.");
        try
        {
            foreach (var model in models)
            {
                cancellation.ThrowIfCancellationRequested();
                model.State = "Training";
                telemetry.Begin(model.Name, model.Role);
                Save();
                TrainingProgress.Report(models, model, request.Games);
                using var learner = new PythonAgent(Console.WriteLine, false, pythonExecutable: request.Python, randomSeed: model.Seed);
                if (request.LearnerPath.Length != 0) learner.LoadForTraining(request.LearnerPath, 5);
                learner.SetEval(false);
                var budget = new TrainingMatchBudget(cancellation, request.MaxActions);
                var random = new Random(model.Seed);
                var timer = Stopwatch.StartNew();
                for (int game = 0; game < request.Games; game++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    budget.Reset();
                    var identities = new Dictionary<Player, string>();
                    var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool learnerPlaced = false;
                    var players = Roles.Select(role =>
                    {
                        IAgent agent;
                        string identity;
                        if (!learnerPlaced && role == model.Role)
                        {
                            learnerPlaced = true;
                            agent = learner;
                            identity = model.Name;
                        }
                        else
                        {
                            var choices = request.Opponents.Where(candidate => candidate.Role == role && !picked.Contains(candidate.Key)).ToArray();
                            var opponent = Pick(choices, elo.Rating(model.Name), random);
                            picked.Add(opponent.Key);
                            identity = opponent.Key;
                            agent = GetOpponent(opponent);
                        }
                        var player = new Player(role, new TrainingGuardAgent(agent, budget));
                        identities.Add(player, identity);
                        return player;
                    }).ToArray();
                    random.Shuffle(players);
                    GlobalRnd.SetSeed(random.Next());
                    try
                    {
                        var result = new GameEngine(players) { RunVerification = false }.Play();
                        elo.Observe(players.Select(player => identities[player]).ToArray(), result.WinningRole);
                        telemetry.Observe(model.Name, result, players, identities, elo.Rating(model.Name));
                        if (BangSimulatorLib.Statistics.FactionElo.TeamFor(model.Role) == result.WinningRole) model.Wins++;
                    }
                    catch (TrainingActionLimitException) { model.CappedGames++; capped++; telemetry.Capped(model.Name); }
                    model.GamesPlayed++;
                    TrainingProgress.Report(models, model, request.Games);
                    model.ElapsedSeconds = timer.Elapsed.TotalSeconds;
                    if (model.GamesPlayed % 250 == 0 || model.GamesPlayed == request.Games)
                    {
                        telemetry.Rewards(model.Name, learner.GetRewards());
                        Save();
                        Console.WriteLine($"{model.Name}: {model.GamesPlayed}/{request.Games}, wins {model.Wins}, capped {model.CappedGames}, Elo {elo.Rating(model.Name):F0}, elapsed {timer.Elapsed:g}");
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                string destination = Path.Combine(request.Output, model.Name);
                learner.SaveCheckpoint(destination);
                model.Sha256 = PoolManifest.HashFile(destination);
                model.State = "Completed";
                telemetry.Rewards(model.Name, learner.GetRewards());
                Save();
                Console.WriteLine($"Saved final checkpoint: {destination}");
            }
            state = "Completed";
        }
        catch (OperationCanceledException) { state = "Cancelled"; throw; }
        catch (Exception failure) { state = "Failed"; error = failure.Message; throw; }
        finally
        {
            foreach (var model in models.Where(model => model.State == "Training")) model.State = state;
            Save();
        }
    }

    private PoolOpponent Pick(PoolOpponent[] choices, double learnerElo, Random random)
    {
        if (request.Selection == "Random" || random.NextDouble() < 0.2)
            return choices[random.Next(choices.Length)];
        var weights = choices.Select(opponent => Math.Exp(-Math.Abs(elo.Rating(opponent.Key) - learnerElo) / 200)).ToArray();
        double sum = weights.Sum();
        if (sum == 0) return choices[random.Next(choices.Length)];
        double sample = random.NextDouble() * sum;
        for (int i = 0; i < choices.Length; i++)
        {
            sample -= weights[i];
            if (sample <= 0) return choices[i];
        }
        return choices[^1];
    }

    private IAgent GetOpponent(PoolOpponent opponent)
    {
        if (cache.TryGetValue(opponent.Key, out var agent)) return agent;
        if (opponent.Kind == "Scripted") agent = new ScriptedAgent();
        else if (opponent.Kind == "Random") agent = new RandomAgent();
        else
        {
            var python = new PythonAgent(Console.WriteLine, false, pythonExecutable: request.Python);
            try { python.LoadForEvaluation(opponent.Path, 5); }
            catch { python.Dispose(); throw; }
            agent = python;
        }
        cache.Add(opponent.Key, agent);
        return agent;
    }

    private void Save()
    {
        var rows = elo.Snapshot();
        telemetry.Ratings(rows);
        telemetry.Save();
        string temporary = Path.Combine(request.Output, "pool.json.tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(new
        {
            Version = 1, State = state, Error = error, Request = request, PlayerCount = 5,
            Models = models, OverallElo = rows, CappedGames = capped
        }, PoolTrainingRequest.JsonOptions));
        File.Move(temporary, Path.Combine(request.Output, "pool.json"), true);
        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        File.WriteAllText(Path.Combine(request.Output, "overall-elo.csv"),
            "Agent,Role,Stage,Games,Wins,Elo\n" + string.Join("\n", rows.Select(row =>
                FormattableString.Invariant($"{Quote(row.Agent)},{row.Role},{row.Stage},{row.Games},{row.Wins},{row.Elo:F2}"))));
    }

    public void Dispose()
    {
        telemetry.Dispose();
        foreach (var agent in cache.Values.OfType<IDisposable>()) agent.Dispose();
    }
}
