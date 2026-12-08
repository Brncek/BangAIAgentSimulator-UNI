using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;
using ICSharpCode.SharpZipLib.Core;
using MessagePack;
using MessagePack.Formatters;
using Microsoft.Extensions.Configuration;

namespace BangSimulatorLib.Agent
{

    public class PythonAgent : IAgent, IDisposable
    {
        private Process pythonProcess;

        private NamedPipeServerStream pipe;

        private int pythonAgentID;
        private bool reportsPpoVerification;
        private bool verificationEnabled = true;

        public PythonAgent(Action<string> terminalPrint, bool openPythonWindow, int pythonAgentID = 0)
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("GameConfig.json", optional: false, reloadOnChange: true)
                .Build();

            bool pythonDebug = configuration.GetValue<bool>("PythonDebugConsole");

            this.pythonAgentID = pythonAgentID;

            string pipeName =$"PyAgentPipe_{Guid.NewGuid()}";

            pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.None);


            pythonProcess = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = $"-u PythonScripts\\pyAgentProcess.py {pipeName}",
                    UseShellExecute = false,
                    CreateNoWindow = !openPythonWindow,
                    RedirectStandardOutput = !openPythonWindow,
                    RedirectStandardError = !openPythonWindow
                }
            };

            pythonProcess.OutputDataReceived += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    terminalPrint(e.Data);
                }
            };
            
            pythonProcess.ErrorDataReceived += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    terminalPrint(e.Data);
                }
            };

            pythonProcess.Start();

            if (!openPythonWindow)
            {
                pythonProcess.BeginOutputReadLine();
                pythonProcess.BeginErrorReadLine();
            }

            pipe.WaitForConnection();

            Thread.Sleep(1000);
        }

        public void GameOver(PlayerRole winingRole)
        {
            SendData(new PythonAgentRequest(pythonAgentID) { RequestType = PythonAgentRequestType.GameOver, PlayerRole = winingRole });
        }

        public void Reset()
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.Reset,
                VerificationEnabled = verificationEnabled
            });
        }

        public void SetVerificationEnabled(bool enabled) => verificationEnabled = enabled;

        public AgentAction Step(GameInfo gameInfo)
        {
            var availableActions = gameInfo.AvanableActions;
            var deckMemory = gameInfo.DeckMemory;
            var cardsOut = gameInfo.CardsOut;

            var pythonActions = new PythonAction[availableActions.Count];
            var pythonMemory = new PythonMemory[deckMemory.Length];
            var cardsOutArray = new int[cardsOut.Count];

            for (int i = 0; i < availableActions.Count; i++)
            {
                var action = availableActions[i];

                pythonActions[i] = new PythonAction
                {
                    Type = action.PlayedCard != null
                        ? (int)action.PlayedCard.Type
                        : -1,

                    PotencialTargets = action.PotencialTargets
                };
            }

            for (int i = 0; i < deckMemory.Length; i++)
            {
                var memory = deckMemory[i];

                pythonMemory[i] = new PythonMemory
                {
                    Type = (int)memory.plaied.Type,
                    PId = memory.pId,
                    TargetId = memory.targetId
                };
            }

            for (int i = 0; i < cardsOut.Count; i++)
            {
                cardsOutArray[i] = (int)cardsOut[i].Type;
            }

            var embeded = gameInfo.Encode();

            var agentRequest = new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.Step,
                PlayerRole = gameInfo.PlayerRole,
                Decision = gameInfo.Decision,

                ScherifId = gameInfo.ScherifId,
                PlayerHelth = gameInfo.PlayerHelth,
                GamePlayerLifes = gameInfo.GamePlayerLifes,

                AvanableActions = pythonActions,
                DeckMemory = pythonMemory,
                CardsOut = cardsOutArray,

                EmbededState = embeded.State,
                EmbededCardMask = embeded.Mask
            };

            SendData(agentRequest);

            var response = ReceveData();
            reportsPpoVerification = response.Verification != null;

            if (response.MaskedActionIndex != -1)
                return gameInfo.ResolveEncodedAction(response.MaskedActionIndex);

            var selected = availableActions.FirstOrDefault(a => (a.PlayedCard == null ? -1 : (int)a.PlayedCard.Type) == response.Type
                && a.PotencialTargets.Contains(response.TargetId))
                ?? throw new InvalidOperationException("The Python agent returned an unavailable card or target.");
            return new AgentAction { PlayedCard = selected.PlayedCard, target = response.TargetId };
        }

        private int disposed;

        public void Dispose()
        {
            ReleaseProcess(graceful: true);
            GC.SuppressFinalize(this);
        }

        ~PythonAgent() => ReleaseProcess(graceful: false);

        private void ReleaseProcess(bool graceful)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            if (graceful)
            {
                try
                {
                    if (pythonProcess != null && !pythonProcess.HasExited && pipe?.IsConnected == true)
                    {
                        SendData(new PythonAgentRequest(pythonAgentID) { RequestType = PythonAgentRequestType.End });
                        pythonProcess.WaitForExit(250);
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Debug.WriteLine(ex.Message);
                }
            }
            try
            {
                if (pythonProcess != null && !pythonProcess.HasExited)
                    pythonProcess.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Debug.WriteLine(ex.Message);
            }
            finally
            {
                pipe?.Dispose();
                pythonProcess?.Dispose();
            }
        }

        private void SendData(PythonAgentRequest data)
        {
            byte[] bytes = MessagePackSerializer.Serialize(data);
            byte[] sizeBytes = BitConverter.GetBytes(bytes.Length);


            pipe.Write(sizeBytes, 0, sizeBytes.Length);
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
        }

        private PythonAgentResponse ReceveData()
        {
            byte[] responseSizeBytes = new byte[4];
            ReadExact( pipe, responseSizeBytes, 4);

            int responseSize = BitConverter.ToInt32(responseSizeBytes);
            byte[] responseBytes = new byte[responseSize];

            ReadExact(pipe, responseBytes, responseSize);

            return MessagePackSerializer.Deserialize<PythonAgentResponse>(responseBytes);
        }

        private void ReadExact( Stream stream, byte[] buffer, int size)
        {
            int offset = 0;

            while (offset < size)
            {
                int read = stream.Read(
                    buffer,
                    offset,
                    size - offset);

                if (read == 0)
                {
                    throw new Exception("Pipe closed");
                }

                offset += read;
            }
        }

        public bool HasReward() => true;

        public PpoVerification? GetPpoVerification()
        {
            if (!verificationEnabled || !reportsPpoVerification) return null;
            SendData(new PythonAgentRequest(pythonAgentID) { RequestType = PythonAgentRequestType.Verification });
            return ReceveData().Verification is [var checks, var failures, var writes,
                var continuing, var continuingFailures, var terminal, var terminalFailures]
                ? new PpoVerification(checks, failures, writes, continuing, continuingFailures, terminal, terminalFailures)
                : null;
        }

        public void SetEval(bool eval)
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.Eval,
                Eval = eval
            });
        }

        public List<float> GetRewards()
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.Revards
            });

            var data = ReceveData();

            return data.Rewards;
        }

        public void SetAutoSavePath(string pathFolder)
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            { 
                RequestType = PythonAgentRequestType.ConfigureAutoSave,
                Path = pathFolder
            });
        }

        public void Load(string path)
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.Load
                , Path = path
            });
        }
  
    }




    [MessagePackObject]
    public class  PythonAgentResponse 
    {
        [Key(0)]
        public int Type { get; set; }

        [Key(1)]
        public int TargetId { get; set; }

        [Key(2)]
        public int MaskedActionIndex { get; set; } = -1;

        [Key(3)]
        public List<float> Rewards { get; set; } = [];

        [Key(4)]
        public long[]? Verification { get; set; }
    }

    [MessagePackObject]
    public class PythonAgentRequest
    {
        public PythonAgentRequest(int agentId)
        {
            this.AgentId = agentId;
        }

        [Key("requestType")]
        public PythonAgentRequestType RequestType { get; set; }

        [Key("playerRole")]
        public PlayerRole PlayerRole { get; set; }

        [Key("decision")]
        public DecisionKind Decision { get; set; }

        [Key("scherifId")]
        public int ScherifId { get; set; }

        [Key("playerHelth")]
        public int PlayerHelth { get; set; }

        [Key("gamePlayerLifes")]
        public int[] GamePlayerLifes { get; set; } = [];

        [Key("avanableActions")]
        public PythonAction[] AvanableActions { get; set; } = [];

        [Key("deckMemory")]
        public PythonMemory[] DeckMemory { get; set; } = [];

        [Key("cardsOut")]
        public int[] CardsOut { get; set; } = [];

        [Key("embededState")]
        public float[] EmbededState { get; set; } = [];

        [Key("embededCardMask")]
        public float[] EmbededCardMask { get; set; } = [];

        [Key("eval")]
        public bool Eval { get; set; } = false;

        [Key("verificationEnabled")]
        public bool VerificationEnabled { get; set; } = true;

        [Key("path")]
        public string Path { get; set; } = string.Empty;

        [Key("agentId")]
        public int AgentId { get; set; } = 0;
    }

    [MessagePackObject]
    public class PythonAction
    {
        [Key(0)]
        public int Type { get; set; }
        
        [Key(1)]
        public int[] PotencialTargets { get; set; } = [];
    }

    [MessagePackObject]
    public class PythonMemory
    {
        [Key(0)]
        public int Type { get; set; }
        [Key(1)]
        public int PId { get; set; }
        [Key(2)]
        public int TargetId { get; set; }
    }

    public enum PythonAgentRequestType
    {
        Step,
        Reset,
        GameOver,
        Revards,
        Eval,
        ConfigureAutoSave,
        Load,
        End,
        Verification
    }
}
