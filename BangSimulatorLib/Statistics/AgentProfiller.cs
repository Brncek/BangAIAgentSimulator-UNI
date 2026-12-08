using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;

namespace BangSimulatorLib.Statistics
{
    public class AgentProfiller : IAgent
    {
        private long ticks = 0;
        private int calls = 0;
        private IAgent agent;
        public IAgent InnerAgent => agent;

        Stopwatch stopwatch = new Stopwatch();
        
        public AgentProfiller(IAgent agent)
        {
            if (agent is AgentProfiller)
            {
                throw new ArgumentException("Profiler agent is forbiden input");
            }

            this.agent = agent;
        }

        public void GameOver(PlayerRole winingRole)
        {
            agent.GameOver(winingRole);
        }

        public void Reset()
        {
            agent.Reset();
        }

        public AgentAction Step(GameInfo gameInfo)
        {
            calls++;
            stopwatch.Start();
           
            var action = agent.Step(gameInfo);

            stopwatch.Stop();

            ticks += stopwatch.ElapsedTicks;
        
            stopwatch.Reset();

            return action;
        }

        public void ResetPrfiler()
        {
            stopwatch.Reset();

            calls = 0;
            ticks = 0;
        }

        public long GetProfiledTicks()
        {
            return ticks;
        }

        public int GetCalls()
        {
            return calls;
        }

        public bool HasReward()
        {
            return agent.HasReward();
        }

        public PpoVerification? GetPpoVerification() => agent.GetPpoVerification();

        public void SetVerificationEnabled(bool enabled) => agent.SetVerificationEnabled(enabled);

        public void SetEval(bool eval)
        {
            agent.SetEval(eval);
        }

        public List<float> GetRewards()
        {
            return agent.GetRewards();
        }

        public void SetAutoSavePath(string pathFolder)
        {
            agent.SetAutoSavePath(pathFolder);
        }

        public void Load(string path)
        {
            agent.Load(path);
        }

    }
}
