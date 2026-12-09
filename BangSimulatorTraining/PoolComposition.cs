using BangSimulatorLib.Game;

namespace BangSimulatorTraining;

public sealed class PoolComposition
{
    // Order matches PlayerRole: Sheriff, Deputy, Bandit, Renegade.
    public int[] Scripted { get; set; } = [2, 2, 4, 2];
    public int[] Trained { get; set; } = [1, 1, 2, 1];
    public long Total => Scripted.Sum(count => (long)count) + Trained.Sum(count => (long)count);

    public void Validate()
    {
        if (Scripted.Length != 4 || Trained.Length != 4 || Scripted.Concat(Trained).Any(count => count < 0))
            throw new ArgumentException("Enter four nonnegative agent counts for each stage.");
        if (Total == 0) throw new ArgumentException("Choose at least one agent to train.");
        int[] seats = [1, 1, 2, 1];
        foreach (var learner in Enum.GetValues<PlayerRole>().Where(role => Trained[(int)role] > 0))
            foreach (var opponent in Enum.GetValues<PlayerRole>())
            {
                int needed = seats[(int)opponent] - (learner == opponent ? 1 : 0);
                if (Scripted[(int)opponent] < needed)
                    throw new ArgumentException($"Stage 2 {learner} needs at least {needed} {opponent} agents from stage 1.");
            }
    }

    public PoolComposition Copy() => new() { Scripted = (int[])Scripted.Clone(), Trained = (int[])Trained.Clone() };
}
