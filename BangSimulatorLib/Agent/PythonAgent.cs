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
        private bool disposed = true;
        private bool reportsPpoVerification;
        private bool verificationEnabled = true;

        public PythonAgent(Action<string> terminalPrint, bool openPythonWindow, int pythonAgentID = 0,
            string pythonExecutable = "python", bool asynchronousPipe = false, int? randomSeed = null)
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("GameConfig.json", optional: false, reloadOnChange: true)
                .Build();

            bool pythonDebug = configuration.GetValue<bool>("PythonDebugConsole");

            this.pythonAgentID = pythonAgentID;

            string pipeName = $"PyAgentPipe_{Guid.NewGuid()}";

            pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                asynchronousPipe ? PipeOptions.Asynchronous : PipeOptions.None);


            pythonProcess = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = pythonExecutable,
                    Arguments = $"-u PythonScripts\\pyAgentProcess.py {pipeName}",
                    UseShellExecute = false,
                    CreateNoWindow = !openPythonWindow,
                    RedirectStandardOutput = !openPythonWindow,
                    RedirectStandardError = !openPythonWindow,
                    RedirectStandardInput = true
                }
            };

            if (randomSeed is int seed)
                pythonProcess.StartInfo.Environment["BANG_AGENT_SEED"] =
                    seed.ToString(System.Globalization.CultureInfo.InvariantCulture);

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

            try
            {
                pythonProcess.Start();
                pythonProcess.StandardInput.Close();
                if (!openPythonWindow)
                {
                    pythonProcess.BeginOutputReadLine();
                    pythonProcess.BeginErrorReadLine();
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                Task connection = asynchronousPipe
                    ? pipe.WaitForConnectionAsync(timeout.Token)
                    : Task.Run(() => pipe.WaitForConnection());
                Task exited = pythonProcess.WaitForExitAsync(timeout.Token);
                if (Task.WhenAny(connection, exited).GetAwaiter().GetResult() == exited && !pipe.IsConnected)
                    throw new InvalidOperationException("Python exited before connecting. Check the Python executable and its numpy, torch, and msgpack packages.");

                connection.GetAwaiter().GetResult();
                timeout.Cancel();
                disposed = false;
            }
            catch
            {
                pipe.Dispose();
                try
                {
                    if (!pythonProcess.HasExited)
                        pythonProcess.Kill();
                }
                catch (InvalidOperationException)
                {
                    // The process failed to start or already exited.
                }
                pythonProcess.Dispose();
                throw;
            }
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

            Card? playedCard = null;
            CardBangType? targetType = null;
            int targetId = -1;

            if (response.MaskedActionIndex != -1)
            {
                var output = gameInfo.DecodeAction(response.MaskedActionIndex);

                if (output.EndTurn)
                {
                    return new AgentAction { PlayedCard = null, target = -1 };
                }

                targetType = output.Card;
                targetId = output.Target;
            }
            else
            {
                if (response.Type != -1)
                {
                    targetType = (CardBangType)response.Type;
                    targetId = response.TargetId;
                }
            }

            if (targetType != null)
            {
                for (int i = 0; i < availableActions.Count; i++)
                {
                    var action = availableActions[i];

                    if (action.PlayedCard?.Type == targetType)
                    {
                        playedCard = action.PlayedCard;
                        break;
                    }
                }
            }

            return new AgentAction
            {
                PlayedCard = playedCard,
                target = targetId
            };
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            try
            {
                if (!pythonProcess.HasExited)
                {
                    SendData(new PythonAgentRequest(pythonAgentID) { RequestType = PythonAgentRequestType.End });

                    Thread.Sleep(150);
                }
            }
            catch
            {
            }

            if (!pythonProcess.HasExited)
            {
                pythonProcess.Kill();
            }

            pythonProcess.Dispose();

            pipe.Close();
            pipe.Dispose();
            GC.SuppressFinalize(this);
        }

        ~PythonAgent()
        {
            Dispose();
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
            ReadExact(pipe, responseSizeBytes, 4);

            int responseSize = BitConverter.ToInt32(responseSizeBytes);
            byte[] responseBytes = new byte[responseSize];

            ReadExact(pipe, responseBytes, responseSize);

            return MessagePackSerializer.Deserialize<PythonAgentResponse>(responseBytes);
        }

        private void ReadExact(Stream stream, byte[] buffer, int size)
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
                RequestType = PythonAgentRequestType.Save,
                Path = pathFolder
            });
        }

        public void Load(string path)
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.Load
                ,
                Path = path
            });
        }

        public void SaveCheckpoint(string path)
        {
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = PythonAgentRequestType.SaveCheckpoint,
                Path = path
            });
            if (ReceveData().Error is { } error)
                throw new IOException($"Could not save final checkpoint {path}. {error}");
        }

        public void LoadForEvaluation(string path, int playerCount)
            => LoadWithDimensions(path, playerCount, PythonAgentRequestType.LoadForEvaluation);

        public void LoadForTraining(string path, int playerCount)
            => LoadWithDimensions(path, playerCount, PythonAgentRequestType.LoadForTraining);

        private void LoadWithDimensions(string path, int playerCount, PythonAgentRequestType requestType)
        {
            var gameInfo = new GameInfo { GamePlayerLifes = new int[playerCount] };
            var encoded = gameInfo.Encode();
            SendData(new PythonAgentRequest(pythonAgentID)
            {
                RequestType = requestType,
                Path = path,
                EmbededState = encoded.State,
                EmbededCardMask = encoded.Mask
            });

            if (ReceveData().Error is { } error)
                throw new InvalidDataException($"Could not load {path}. {error}");
        }

    }




    [MessagePackObject]
    public class PythonAgentResponse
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

        [Key(5)]
        public string? Error { get; set; }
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
        Save,
        Load,
        End,
        Verification,
        LoadForEvaluation,
        SaveCheckpoint,
        LoadForTraining
    }
}
