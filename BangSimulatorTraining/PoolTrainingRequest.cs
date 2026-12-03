using System.Text.Json;
using System.Text.Json.Serialization;
using BangSimulatorLib.Game;

namespace BangSimulatorTraining;

public sealed class PoolTrainingRequest
{
    public string Output { get; set; } = "";
    public string Python { get; set; } = "python";
    public string LearnerPath { get; set; } = "";
    public PlayerRole Role { get; set; }
    public string Algorithm { get; set; } = "PPO";
    public int Games { get; set; } = 3000;
    public int Repetitions { get; set; } = 1;
    public int Seed { get; set; } = 42;
    public int[]? RunSeeds { get; set; }
    public int MaxActions { get; set; } = 5000;
    public string Selection { get; set; } = "Random";
    public double LearnerElo { get; set; } = 1500;
    public List<PoolOpponent> Opponents { get; set; } = [];

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public void Validate()
    {
        if (Algorithm != "PPO") throw new ArgumentException("Only PPO (Python backend) is supported by this trainer.");
        if (Games <= 0 || Repetitions <= 0 || Seed < 0 || MaxActions <= 0)
            throw new ArgumentException("Games, repetitions and action limit must be positive; seed must be nonnegative.");
        if (RunSeeds is not null && (RunSeeds.Length != Repetitions || RunSeeds.Any(seed => seed < 0)))
            throw new ArgumentException("Provide exactly one nonnegative seed for each independent run.");
        if (!Enum.IsDefined(Role) || !double.IsFinite(LearnerElo)) throw new ArgumentException("Invalid learner role or Elo.");
        if (Selection is not "Random" and not "CloseElo") throw new ArgumentException("Unknown opponent selection method.");
        if (string.IsNullOrWhiteSpace(Output) || string.IsNullOrWhiteSpace(Python))
            throw new ArgumentException("Choose Python and an output folder.");
        if (LearnerPath.Length != 0 && !File.Exists(LearnerPath)) throw new FileNotFoundException("Learner model does not exist.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var opponent in Opponents)
        {
            if (!Enum.IsDefined(opponent.Role) || !double.IsFinite(opponent.Elo)) throw new ArgumentException("Invalid opponent role or Elo.");
            if (opponent.Kind is not "Python" and not "Scripted" and not "Random") throw new ArgumentException("Unknown opponent type.");
            if (opponent.Kind == "Python" && !File.Exists(opponent.Path)) throw new FileNotFoundException($"Missing opponent: {opponent.Path}");
            if (!keys.Add(opponent.Key)) throw new ArgumentException("The same opponent cannot be listed twice.");
        }
        foreach (var role in Enum.GetValues<PlayerRole>())
        {
            int needed = (role == PlayerRole.Bandit ? 2 : 1) - (role == Role ? 1 : 0);
            if (Opponents.Count(opponent => opponent.Role == role) < needed)
                throw new ArgumentException($"Select at least {needed} distinct {role} opponents for a five-player game.");
        }
    }
}

public sealed class PoolOpponent
{
    public string Path { get; set; } = "";
    public PlayerRole Role { get; set; }
    public string Kind { get; set; } = "Python";
    public double Elo { get; set; } = 1500;
    [JsonIgnore] public string Key => Kind == "Python" ? System.IO.Path.GetFullPath(Path) : $"{Kind}/{Role}/{Path}";
    [JsonIgnore] public string Name => Kind == "Python" ? System.IO.Path.GetFileName(Path) : $"{Kind}/{Role}";
}
