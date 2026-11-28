
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;

namespace BangSimulatorLib.Agent
{
    public interface IAgent
    {

        public AgentAction Step(GameInfo gameInfo);

        public PpoVerification? GetPpoVerification() => null;

        public void SetVerificationEnabled(bool enabled) { }

        public void GameOver(PlayerRole winingRole);

        public void Reset();

        public void SetEval(bool eval);

        public bool HasReward();

        public List<float> GetRewards();

        public void SetAutoSavePath(string pathFolder);

        public void Load(string path);
    }
}
