using BangSimulatorLib.Agent;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;

namespace BangSimulatorTraining;

internal sealed class TrainingActionLimitException : Exception;

internal sealed class TrainingMatchBudget(CancellationToken cancellation, int limit)
{
    private int actions;

    public void Reset() => actions = 0;

    public void CountAction()
    {
        cancellation.ThrowIfCancellationRequested();
        if (++actions > limit)
            throw new TrainingActionLimitException();
    }
}

internal sealed class TrainingGuardAgent(IAgent agent, TrainingMatchBudget budget) : IAgent
{
    public AgentAction Step(GameInfo info)
    {
        budget.CountAction();
        return agent.Step(info);
    }

    public void Reset() => agent.Reset();
    public void GameOver(PlayerRole role) => agent.GameOver(role);
    public void SetEval(bool eval) => agent.SetEval(eval);
    public bool HasReward() => agent.HasReward();
    public List<float> GetRewards() => agent.GetRewards();
    public void SetAutoSavePath(string path) => agent.SetAutoSavePath(path);
    public void Load(string path) => agent.Load(path);
    public void SetVerificationEnabled(bool enabled) => agent.SetVerificationEnabled(enabled);
    public PpoVerification? GetPpoVerification() => agent.GetPpoVerification();
}
