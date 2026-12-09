using System.Text.Json;

namespace BangSimulatorTraining;

internal static class TrainingProgress
{
    public static void Report(IReadOnlyCollection<PoolModel> models, PoolModel active, int gamesPerAgent)
    {
        if (Environment.GetEnvironmentVariable("BANG_TRAINING_PROGRESS") != "1" ||
            (active.GamesPlayed != 0 && active.GamesPlayed % 10 != 0 && active.GamesPlayed != gamesPerAgent))
            return;
        Console.WriteLine("POOL_PROGRESS " + JsonSerializer.Serialize(new
        {
            CompletedGames = models.Sum(model => (long)Math.Min(model.GamesPlayed, gamesPerAgent)),
            TotalGames = (long)models.Count * gamesPerAgent,
            Agent = active.Name,
            AgentGames = active.GamesPlayed,
            GamesPerAgent = gamesPerAgent,
            AgentIndex = models.TakeWhile(model => !ReferenceEquals(model, active)).Count() + 1,
            TotalAgents = models.Count
        }));
    }
}
