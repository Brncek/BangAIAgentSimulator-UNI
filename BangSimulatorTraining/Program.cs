using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;
using BangSimulatorTraining;

Console.OutputEncoding = new UTF8Encoding(false);
if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.WriteLine("Usage: BangSimulatorTraining --output FOLDER [--games 3000] [--seed 42] [--python EXECUTABLE] [--max-actions 5000]");
    Console.WriteLine("Creates 10 fresh agents against Scripted, then 5 fresh agents against frozen stage-one agents.");
    Console.WriteLine("Games is the number of match attempts per agent. Capped matches are reported separately.");
    Console.WriteLine("Optional: --scripted-counts 2,2,4,2 --trained-counts 1,1,2,1 (Sheriff,Deputy,Bandit,Renegade).");
    return 0;
}

try
{
    if (args.Length == 2 && args[0] == "--config")
    {
        var request = JsonSerializer.Deserialize<PoolTrainingRequest>(File.ReadAllText(args[1]), PoolTrainingRequest.JsonOptions)
            ?? throw new InvalidDataException("Invalid training configuration.");
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        Environment.SetEnvironmentVariable("OMP_NUM_THREADS", "1");
        Environment.SetEnvironmentVariable("MKL_NUM_THREADS", "1");
        Deck.SetDeckMemory(0, 0);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        ListenForCancellation(stop);
        using var session = new SelectedPoolTrainer(request);
        session.Run(stop.Token);
        return 0;
    }
    var options = PoolOptions.Parse(args);
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);
    Environment.SetEnvironmentVariable("OMP_NUM_THREADS", "1");
    Environment.SetEnvironmentVariable("MKL_NUM_THREADS", "1");
    Deck.SetDeckMemory(0, 0);

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };

    using var trainer = new PoolTrainer(options);
    ListenForCancellation(cancellation);
    trainer.Run(cancellation.Token);
    Console.WriteLine($"Pool complete: {(options.Composition ?? new PoolComposition()).Total} checkpoints in {options.Output}");
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Training cancelled. Completed checkpoints remain in the output folder.");
    return 130;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Pool training failed: {error.Message}");
    return 1;
}

static void ListenForCancellation(CancellationTokenSource cancellation)
{
    if (!Console.IsInputRedirected) return;
    _ = Task.Run(() =>
    {
        while (Console.ReadLine() is { } command)
            if (command == "cancel") cancellation.Cancel();
    });
}

internal sealed record PoolOptions(string Output, string Python, int Games, int Seed, int MaxActions, string? SourcePool = null,
    PoolComposition? Composition = null)
{
    public static PoolOptions Parse(string[] args)
    {
        string? output = null;
        string python = "python";
        int games = 3000;
        int seed = 42;
        int maxActions = 5000;
        string? sourcePool = null;
        var composition = new PoolComposition();
        for (int index = 0; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length)
                throw new ArgumentException($"Missing value for {args[index]}.");
            string value = args[index + 1];
            switch (args[index])
            {
                case "--output": output = Path.GetFullPath(value); break;
                case "--source-pool": sourcePool = Path.GetFullPath(value); break;
                case "--scripted-counts": composition.Scripted = ParseCounts(value); break;
                case "--trained-counts": composition.Trained = ParseCounts(value); break;
                case "--python":
                    python = value.Contains('/') || value.Contains('\\') ? Path.GetFullPath(value) : value;
                    break;
                case "--games": games = PositiveInt(value, "Games"); break;
                case "--seed":
                    if (!int.TryParse(value, out seed) || seed < 0)
                        throw new ArgumentException("Seed must be a nonnegative integer.");
                    break;
                case "--max-actions": maxActions = PositiveInt(value, "Max actions"); break;
                default: throw new ArgumentException($"Unknown option {args[index]}.");
            }
        }

        composition.Validate();
        return new PoolOptions(output ?? throw new ArgumentException("Specify --output FOLDER."),
            python, games, seed, maxActions, sourcePool, composition);
    }

    private static int[] ParseCounts(string value)
    {
        var fields = value.Split(',');
        if (fields.Length != 4 || fields.Any(field => !int.TryParse(field, out int count) || count < 0))
            throw new ArgumentException("Agent counts must be Sheriff,Deputy,Bandit,Renegade, for example 2,2,4,2.");
        return fields.Select(int.Parse).ToArray();
    }

    private static int PositiveInt(string value, string name)
    {
        if (!int.TryParse(value, out int number) || number <= 0)
            throw new ArgumentException($"{name} must be a positive integer.");
        return number;
    }
}

internal sealed class PoolModel
{
    public required string Name { get; init; }
    public required PlayerRole Role { get; init; }
    public required string Stage { get; init; }
    public required int Seed { get; init; }
    public string State { get; set; } = "Pending";
    public int GamesPlayed { get; set; }
    public int Wins { get; set; }
    public int CappedGames { get; set; }
    public double ElapsedSeconds { get; set; }
    public string? Sha256 { get; set; }
    public int CompletedGames => GamesPlayed - CappedGames;
    public double? WinRate => CompletedGames > 0 ? (double)Wins / CompletedGames : null;
}

internal sealed class PoolManifest
{
    public int Version { get; init; } = 1;
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public string State { get; set; } = "Running";
    public string? Error { get; set; }
    public required PoolOptions Options { get; init; }
    public int PlayerCount { get; init; } = 5;
    public int MemorySize { get; init; }
    public int MemoryLimit { get; init; }
    public required int StateSize { get; init; }
    public required int ActionSize { get; init; }
    public required string EngineSha256 { get; init; }
    public required string PythonAgentSha256 { get; init; }
    public required List<PoolModel> Models { get; init; }
    public PoolEloRow[] OverallElo { get; set; } = [];

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
