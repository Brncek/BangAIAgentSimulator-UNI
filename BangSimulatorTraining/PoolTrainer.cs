using System.Diagnostics;
using System.Text.Json;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;

namespace BangSimulatorTraining;

internal sealed class PoolTrainer : IDisposable
{
    private static readonly PlayerRole[] Roles =
        [PlayerRole.Sheriff, PlayerRole.Deputy, PlayerRole.Bandit, PlayerRole.Bandit, PlayerRole.Renegade];
    private readonly PoolOptions options;
    private readonly PoolManifest manifest;
    private readonly string manifestPath;
    private readonly Dictionary<string, PythonAgent> opponents = [];
    private readonly PoolElo elo = new();
    private readonly TrainingTelemetry telemetry;

    public PoolTrainer(PoolOptions options)
    {
        this.options = options;
        var composition = options.Composition ?? new PoolComposition();
        composition.Validate();
        if (Directory.Exists(options.Output) && Directory.EnumerateFileSystemEntries(options.Output).Any())
            throw new IOException("Choose a new or empty output folder for this pool.");
        Directory.CreateDirectory(options.Output);
        manifestPath = Path.Combine(options.Output, "pool.json");
        var seeds = new Random(options.Seed);
        var models = new List<PoolModel>();
        foreach (var (stage, counts) in new[]
        {
            ("scripted", composition.Scripted),
            ("trained", composition.Trained)
        })
        {
            foreach (var role in Enum.GetValues<PlayerRole>())
            {
                for (int index = 1; index <= counts[(int)role]; index++)
                    models.Add(new PoolModel
                    {
                        Name = $"{role.ToString().ToLowerInvariant()}_{stage}_{index:00}.pth",
                        Role = role,
                        Stage = stage,
                        Seed = seeds.Next()
                    });
            }
        }

        var encoded = new GameInfo { GamePlayerLifes = new int[Roles.Length] }.Encode();
        foreach (var model in models)
            elo.Register(model.Name, model.Role, model.Stage);
        foreach (var role in Enum.GetValues<PlayerRole>())
            elo.Register($"Scripted/{role}", role, "Baseline");
        manifest = new PoolManifest
        {
            Options = options,
            Models = models,
            OverallElo = elo.Snapshot(),
            StateSize = encoded.State.Length,
            ActionSize = encoded.Mask.Length,
            EngineSha256 = PoolManifest.HashFile(typeof(GameEngine).Assembly.Location),
            PythonAgentSha256 = PoolManifest.HashFile(Path.Combine(AppContext.BaseDirectory, "PythonScripts", "pyAgent.py"))
        };
        if (options.SourcePool is { } sourcePool)
        {
            var source = JsonSerializer.Deserialize<PoolManifest>(
                File.ReadAllText(Path.Combine(sourcePool, "pool.json")), PoolManifest.JsonOptions)
                ?? throw new InvalidDataException("Invalid source pool manifest.");
            if (source.StateSize != manifest.StateSize || source.ActionSize != manifest.ActionSize)
                throw new InvalidDataException("Source pool observation/action dimensions do not match the current engine.");
            var imports = source.Models.Where(model => model.Stage == "scripted" && model.State == "Completed").ToArray();
            if (imports.Length != models.Count(model => model.Stage == "scripted"))
                throw new InvalidDataException("Source pool must contain the requested completed stage-one models.");
            foreach (var imported in imports)
            {
                if (Path.GetFileName(imported.Name) != imported.Name)
                    throw new InvalidDataException("Invalid checkpoint filename in source pool.");
                string path = Path.Combine(sourcePool, imported.Name);
                if (PoolManifest.HashFile(path) != imported.Sha256)
                    throw new InvalidDataException($"Checkpoint hash mismatch: {imported.Name}");
            }
            foreach (var imported in imports)
            {
                int index = models.FindIndex(model => model.Name == imported.Name && model.Role == imported.Role);
                if (index < 0) throw new InvalidDataException("Unexpected source pool model.");
                models[index] = imported;
                File.Copy(Path.Combine(sourcePool, imported.Name), Path.Combine(options.Output, imported.Name));
            }
            Console.WriteLine($"Imported {imports.Length} completed models. Historical Elo was not reconstructed; this run starts Elo at 1500.");
        }
        // Claim the run before starting Python, even if two invocations race.
        using var stream = new FileStream(manifestPath, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, manifest, PoolManifest.JsonOptions);
        telemetry = new TrainingTelemetry(options.Output);
    }

    public void Run(CancellationToken cancellation)
    {
        Console.WriteLine($"Output: {options.Output}");
        Console.WriteLine($"{manifest.Models.Count} agents, {options.Games} match attempts each; {(long)options.Games * manifest.Models.Count} total.");
        Console.WriteLine($"Stage 1: {manifest.Models.Count(model => model.Stage == "scripted")} agents against Scripted.");
        Console.WriteLine($"Stage 2: {manifest.Models.Count(model => model.Stage == "trained")} agents against frozen stage-one models.");
        try
        {
            foreach (var model in manifest.Models)
            {
                cancellation.ThrowIfCancellationRequested();
                if (model.State != "Completed") Train(model, cancellation);
            }
            manifest.State = "Completed";
        }
        catch (OperationCanceledException)
        {
            manifest.State = "Cancelled";
            foreach (var active in manifest.Models.Where(model => model.State == "Training"))
                active.State = "Cancelled";
            throw;
        }
        catch (Exception error)
        {
            manifest.State = "Failed";
            manifest.Error = error.Message;
            foreach (var active in manifest.Models.Where(model => model.State == "Training"))
                active.State = "Failed";
            throw;
        }
        finally
        {
            manifest.FinishedAt = DateTimeOffset.UtcNow;
            SaveManifest();
        }
    }

    private void Train(PoolModel model, CancellationToken cancellation)
    {
        Console.WriteLine($"\n[{manifest.Models.IndexOf(model) + 1}/{manifest.Models.Count}] {model.Name}");
        model.State = "Training";
        telemetry.Begin(model.Name, model.Role);
        SaveManifest();
        TrainingProgress.Report(manifest.Models, model, options.Games);
        var timer = Stopwatch.StartNew();
        using var learner = new PythonAgent(line => Console.WriteLine($"[{model.Name}] {line}"),
            false, pythonExecutable: options.Python, randomSeed: model.Seed);
        learner.SetEval(false);
        var schedule = new Random(model.Seed);
        var budget = new TrainingMatchBudget(cancellation, options.MaxActions);
        for (int game = 0; game < options.Games; game++)
        {
            cancellation.ThrowIfCancellationRequested();
            budget.Reset();
            Player[] players = CreatePlayers(model, learner, schedule, budget, out var identities);
            schedule.Shuffle(players);
            GlobalRnd.SetSeed(schedule.Next());
            try
            {
                var result = new GameEngine(players) { RunVerification = false }.Play();
                elo.Observe(players.Select(player => identities[player]).ToArray(), result.WinningRole);
                telemetry.Observe(model.Name, result, players, identities, elo.Rating(model.Name));
                PlayerRole team = model.Role == PlayerRole.Deputy ? PlayerRole.Sheriff : model.Role;
                if (result.WinningRole == team)
                    model.Wins++;
            }
            catch (TrainingActionLimitException)
            {
                model.CappedGames++;
                telemetry.Capped(model.Name);
            }
            model.GamesPlayed++;
            TrainingProgress.Report(manifest.Models, model, options.Games);
            if (model.GamesPlayed % 250 == 0 || model.GamesPlayed == options.Games)
            {
                model.ElapsedSeconds = timer.Elapsed.TotalSeconds;
                telemetry.Rewards(model.Name, learner.GetRewards());
                SaveManifest();
                Console.WriteLine($"{model.Name}: {model.GamesPlayed}/{options.Games}, " +
                    $"wins {model.Wins}, capped {model.CappedGames}, elapsed {timer.Elapsed:g}");
            }
        }

        cancellation.ThrowIfCancellationRequested();
        string destination = Path.Combine(options.Output, model.Name);
        learner.SaveCheckpoint(destination);
        model.Sha256 = PoolManifest.HashFile(destination);
        model.ElapsedSeconds = timer.Elapsed.TotalSeconds;
        model.State = "Completed";
        telemetry.Rewards(model.Name, learner.GetRewards());
        SaveManifest();
        Console.WriteLine($"Saved final checkpoint: {destination}");
    }

    private Player[] CreatePlayers(
        PoolModel model, PythonAgent learner, Random schedule, TrainingMatchBudget budget,
        out Dictionary<Player, string> identities)
    {
        int learnerSeat = Array.IndexOf(Roles, model.Role);
        var selectedModels = new HashSet<string>();
        var players = new Player[Roles.Length];
        identities = [];
        for (int seat = 0; seat < Roles.Length; seat++)
        {
            IAgent agent;
            string identity;
            if (seat == learnerSeat)
            {
                agent = learner;
                identity = model.Name;
            }
            else if (model.Stage == "scripted")
            {
                agent = new ScriptedAgent();
                identity = $"Scripted/{Roles[seat]}";
            }
            else
            {
                var choices = manifest.Models.Where(candidate => candidate.Stage == "scripted" &&
                    candidate.State == "Completed" && candidate.Role == Roles[seat] &&
                    !selectedModels.Contains(candidate.Name)).ToArray();
                if (choices.Length == 0)
                    throw new InvalidOperationException($"No completed stage-one opponent for {Roles[seat]}.");
                var opponent = choices[schedule.Next(choices.Length)];
                selectedModels.Add(opponent.Name);
                agent = GetOpponent(opponent);
                identity = opponent.Name;
            }
            players[seat] = new Player(Roles[seat], new TrainingGuardAgent(agent, budget));
            identities.Add(players[seat], identity);
        }
        return players;
    }

    private PythonAgent GetOpponent(PoolModel model)
    {
        if (opponents.TryGetValue(model.Name, out var agent))
            return agent;
        Console.WriteLine($"Loading frozen opponent {model.Name}");
        agent = new PythonAgent(Console.WriteLine, false, pythonExecutable: options.Python);
        try
        {
            telemetry.Input(Path.Combine(options.Output, model.Name));
            agent.LoadForEvaluation(Path.Combine(options.Output, model.Name), Roles.Length);
            opponents.Add(model.Name, agent);
            return agent;
        }
        catch
        {
            agent.Dispose();
            throw;
        }
    }

    private void SaveManifest()
    {
        manifest.OverallElo = elo.Snapshot();
        telemetry.Ratings(manifest.OverallElo);
        telemetry.Save();
        string temporary = manifestPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(manifest, PoolManifest.JsonOptions));
        File.Move(temporary, manifestPath, overwrite: true);
        string csv = "Agent,Role,Stage,Games,Wins,Elo\n" + string.Join("\n", manifest.OverallElo.Select(row =>
            FormattableString.Invariant($"{row.Agent},{row.Role},{row.Stage},{row.Games},{row.Wins},{row.Elo:F2}")));
        File.WriteAllText(Path.Combine(options.Output, "overall-elo.csv"), csv);
    }

    public void Dispose()
    {
        telemetry.Dispose();
        foreach (var agent in opponents.Values)
            agent.Dispose();
    }
}
