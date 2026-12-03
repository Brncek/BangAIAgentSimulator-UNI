using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Reflection.Emit;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Xml.Linq;
using BangSimulatorGui.Graphs;
using BangSimulatorGui.Model;
using BangSimulatorLib.Game;
using BangSimulatorLib.Statistics;
using Microsoft.Win32;
using ScottPlot;

namespace BangSimulatorGui
{
    public partial class MainWindow : Window
    {
        private List<AgentMenuItem> agentSettings = [];

        private LinkedList<string> terminal = [];
        private int maxTerminalLines = 1000;

        private Thread? simThread;
        private GameEngine? lastGame;
        private List<GameResoult> lastResults = [];

        private bool stopSim = false;
        private Mutex stopSimMutex = new Mutex();

        private bool profileIngMog = false;
        private bool inWait = false;

        private Mutex terminalMutex = new();

        private List<ISavableGraph> savableGraphs = [];

        private RankingWindow? rankingWindow;
        private PoolTrainingWindow? poolTrainingWindow;
        private PoolTrainingWindow? selectedPoolWindow;
        private TrainingSessionElo? sessionElo;
        private SessionEloRow[] sessionEloRows = [];
        private DataGrid? sessionEloTable;

        private SimulatorSettings settings = new();

        public MainWindow()
        {
            InitializeComponent();
            InitAgentMenu();
            SetProgress(0, 0);
        }

        private void InitAgentMenu()
        {
            List<int> selected = [1, 2, 2, 3, 0];


            for (int i = 0; i < 7; i++)
            {
                var agentMenu = new AgentMenuItem($"Agent {i + 1}");
                agentSettings.Add(agentMenu);
                PlayersSettings.Children.Add(agentMenu);

                var separator = new Separator();
                separator.Margin = new Thickness(2);

                if (selected.Count > 0)
                {
                    var index = GlobalRnd.Rnd.Next(selected.Count);
                    agentMenu.PreselectRole(selected[index]);
                    selected.RemoveAt(index);
                }

                PlayersSettings.Children.Add(separator);
            }
        }

        private void TrainWithPool_Click(object sender, RoutedEventArgs e)
        {
            if (selectedPoolWindow is not null)
            {
                selectedPoolWindow.WindowState = WindowState.Normal;
                selectedPoolWindow.Activate();
                return;
            }
            selectedPoolWindow = new PoolTrainingWindow(true) { Owner = this };
            selectedPoolWindow.Closed += (_, _) => selectedPoolWindow = null;
            selectedPoolWindow.Show();
        }

        private void CreatePool_Click(object sender, RoutedEventArgs e)
        {
            if (poolTrainingWindow is not null)
            {
                poolTrainingWindow.WindowState = WindowState.Normal;
                poolTrainingWindow.Activate();
                return;
            }
            poolTrainingWindow = new PoolTrainingWindow { Owner = this };
            poolTrainingWindow.Closed += (_, _) => poolTrainingWindow = null;
            poolTrainingWindow.Show();
        }

        private void Ranking_Click(object sender, RoutedEventArgs e)
        {
            if (rankingWindow is not null)
            {
                if (rankingWindow.WindowState == WindowState.Minimized)
                    rankingWindow.WindowState = WindowState.Normal;

                rankingWindow.Activate();
                return;
            }

            rankingWindow = new RankingWindow(GetSessionEloRatings) { Owner = this };
            rankingWindow.Closed += (_, _) => rankingWindow = null;
            rankingWindow.Show();
        }

        private void Step_Click(object sender, RoutedEventArgs e)
        {
            //TODO: Step_Click
        }

        private void Stepping_CLick(object sender, RoutedEventArgs e)
        {
            //TODO: Stepping_CLick
        }

        private void Start_Click(object sender, RoutedEventArgs e)
        {
            List<Player?> players = [];

            if (!LoadDataFromFormular() || !LoadPlayers(ref players, false)) { return; }

            Start_BT.Visibility = Visibility.Collapsed;
            Stepping_BT.Visibility = Visibility.Collapsed;
            Stop_BT.Visibility = Visibility.Visible;
            Continue_BT.Visibility = Visibility.Visible;
            Continue_BT.IsEnabled = false;
            agentSettings.ForEach(a => a.DisableEdit(false, false));

            SetProgress(0, settings.Rounds);

            lastGame = new GameEngine(players.ToArray()!);
            lastResults = [];
            sessionElo = new TrainingSessionElo(lastGame.Players,
                GetPlayerSettings().Where(player => player.Role != AgentRole.NONE).ToArray());
            sessionEloRows = sessionElo.Snapshot();
            StatisticsPanel.Children.Clear();
            AddSessionEloTable();

            var agentsSetInfo = GetPlayerSettings().Where(s => s.Role != AgentRole.NONE).ToArray();

            Action saveA = () =>
            {
                for (int i = 0; i < players.Count(); i++)
                {
                    players[i]!.Agent.SetAutoSavePath(agentsSetInfo[i].SavePath);
                }
            };

            RunGames(settings.Rounds, settings.AvgLen, saveA);
        }

        private void Continue_Click(object sender, RoutedEventArgs e)
        {

            if (!LoadDataFromFormular()) { return; }

            inWait = false;
            Stop_BT.IsEnabled = true;
            Continue_BT.IsEnabled = false;
            agentSettings.ForEach(a => a.DisableEdit(false, false));

            var agents = lastGame!.Players.Select(p => p.Agent).ToArray();
            var agentsSetInfo = GetPlayerSettings().Where(s => s.Role != AgentRole.NONE).ToArray();

            for (int i = 0; i < agents.Count(); i++)
            {
                agents[i].SetEval(agentsSetInfo[i].EvalMode);
                agents[i].SetAutoSavePath(agentsSetInfo[i].SavePath);
            }

            SetProgress(lastResults.Count, settings.Rounds + lastResults.Count);

            sessionElo?.UpdateSettings(agentsSetInfo);
            RunGames(settings.Rounds, settings.AvgLen);
        }


        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            if (inWait)
            {
                Reset();
                return;
            }

            stopSimMutex.WaitOne();

            stopSim = true;

            stopSimMutex.ReleaseMutex();

            Stop_BT.IsEnabled = false;
        }

        private void DoneActions()
        {
            inWait = true;

            Stop_BT.IsEnabled = true;
            Continue_BT.IsEnabled = true;
            RunVerificationCheck.IsEnabled = true;

            agentSettings.ForEach(a => a.DisableEdit(false, true));
        }

        private void Reset()
        {
            lastResults = [];
            lastGame = null;
            sessionElo = null;

            stopSim = false;
            inWait = false;

            Stop_BT.IsEnabled = true;
            Continue_BT.IsEnabled = true;

            Stepping_BT.Visibility = Visibility.Visible;
            Start_BT.Visibility = Visibility.Visible;

            Step_BT.Visibility = Visibility.Collapsed;
            Continue_BT.Visibility = Visibility.Collapsed;
            Stop_BT.Visibility = Visibility.Collapsed;

            agentSettings.ForEach(a => a.DisableEdit(true, true));
        }

        private void SetProgress(int done, int total)
        {
            var val = 0.0;

            if (done > 0)
            {
                val = done / (double)total * 100;
            }

            App.Current.Dispatcher.Invoke(new Action(() =>
            {
                ProgressText.Text = $"Progress: {done}/{total}";
                ProgressBar.Value = val;
            }));
        }

        private void WriteLnToTerminal(string text)
        {

            terminalMutex.WaitOne();

            if (maxTerminalLines < terminal.Count)
            {
                terminal.RemoveLast();
            }

            terminal.AddFirst($"> {text}");


            StringBuilder stringBuilder = new StringBuilder();

            foreach (var line in terminal)
            {
                stringBuilder.AppendLine(line);
            }

            var guiText = stringBuilder.ToString();

            terminalMutex.ReleaseMutex();

            App.Current.Dispatcher.Invoke(new Action(() =>
            {

                TerminalBlock.Text = guiText;

            }));
        }

        private bool LoadDataFromFormular()
        {
            if (!int.TryParse(MemSizeBox.Text, out var memSize))
            {
                MessageBox.Show("Memory size has to be number", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (memSize <= 0)
            {
                memSize = 0;
                MemSizeBox.Text = "0";
            }

            settings.MemSize = memSize;

            bool useMemory = memSize > 0;


            if (!int.TryParse(MemLimitBox.Text, out var memLimit))
            {
                MessageBox.Show("Memory limit has to be number", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (memLimit <= 0)
            {
                memLimit = 0;
                MemLimitBox.Text = "0";
            }

            settings.MemLimit = memLimit;

            if (memLimit < memSize)
            {
                MessageBox.Show("Memory limit has to bigger or equal as memory size", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (!int.TryParse(RoundsCountBox.Text, out var roundsCount))
            {
                MessageBox.Show("Round count has to be number", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (roundsCount <= 0)
            {
                MessageBox.Show("Round count has to be bigger than 0", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            settings.Rounds = roundsCount;

            Deck.SetDeckMemory(memSize, memLimit);

            if (!int.TryParse(RndSeedBox.Text, out var rndSeed))
            {
                MessageBox.Show("Seed has to be number", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (rndSeed < -1)
            {
                MessageBox.Show("Seed has to be bigger or equal -1", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            settings.RndSeed = rndSeed;

            GlobalRnd.SetSeed(rndSeed);

            if (!int.TryParse(AVGLenBox.Text, out var avgLen))
            {
                MessageBox.Show("AVG len has to be number", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (avgLen <= 0)
            {
                MessageBox.Show("AVG len has to be bigger than 0", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            settings.AvgLen = avgLen;
            settings.RunVerification = RunVerificationCheck.IsChecked == true;

            return true;
        }

        private bool LoadPlayers(ref List<Player?> players, bool stepping)
        {
            profileIngMog = ProfileSimulatorCheck.IsChecked!.Value;

            Action<string> terminalPrint = (s) =>
            {
                WriteLnToTerminal(s);
            };

            try
            {
                players = agentSettings.Select(m => m.GetSelectedPlayer(profileIngMog, stepping, terminalPrint)).Where(s => s != null).ToList();
            }
            catch (Exception e)
            {
                WriteLnToTerminal(e.ToString());
            }

            if (players.Count <= 2)
            {
                MessageBox.Show("Minimum player count is 3", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            return true;
        }

        private List<SimulatorSettingsPlayer> GetPlayerSettings()
        {
            return agentSettings.Select(a => a.GetSettings()).ToList();
        }

        private IReadOnlyDictionary<string, double> GetSessionEloRatings() =>
            sessionEloRows.Where(row => row.Rated && !string.IsNullOrEmpty(row.ModelPath))
                .GroupBy(row => row.ModelPath, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single().Elo, StringComparer.OrdinalIgnoreCase);

        private void AddSessionEloTable()
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = "Starts at 1500. Baselines stay fixed. Continue keeps the session ratings.",
                Margin = new Thickness(4)
            });
            sessionEloTable = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserSortColumns = false,
                ItemsSource = sessionEloRows,
                MinWidth = 700,
                Margin = new Thickness(4)
            };
            foreach (string column in new[] { "Player", "Role", "Model", "Mode", "Games", "WinRate", "Elo" })
            {
                sessionEloTable.Columns.Add(new DataGridTextColumn
                {
                    Header = column == "WinRate" ? "Win rate" : column,
                    Binding = new Binding(column) { StringFormat = column == "Elo" ? "F0" : null }
                });
            }
            panel.Children.Add(sessionEloTable);
            StatisticsPanel.Children.Add(new GroupBox { Header = "Session Overall Elo", Content = panel });
        }

        private void RefreshSessionElo()
        {
            if (sessionElo is null)
                return;
            var rows = sessionElo.Snapshot();
            App.Current.Dispatcher.Invoke(() =>
            {
                sessionEloRows = rows;
                if (sessionEloTable is not null)
                    sessionEloTable.ItemsSource = rows;
            });
        }

        private void RunGames(int roundsCount, int avgLen, Action? SetSaveAgents = null)
        {
            stopSim = false;
            var game = lastGame!;
            game.RunVerification = settings.RunVerification;
            RunVerificationCheck.IsEnabled = false;

            int runnedBeforeCount = lastResults.Count;

            simThread = new Thread(() =>
            {
                try
                {

                    var stopWatch = new Stopwatch();


                    try
                    {
                        stopWatch.Start();

                        for (int i = 0; i < roundsCount; i++)
                        {
                            var result = game.Play();
                            lastResults.Add(result);
                            sessionElo?.Observe(result.WinningRole);
                            if (lastResults.Count % 100 == 0)
                                RefreshSessionElo();

                            SetProgress(i + 1 + runnedBeforeCount, roundsCount + runnedBeforeCount);

                            stopSimMutex.WaitOne();
                            if (stopSim)
                            {
                                i = roundsCount;
                            }
                            stopSimMutex.ReleaseMutex();

                            if (i == 0)
                            {
                                SetSaveAgents?.Invoke();
                            }
                        }

                        stopWatch.Stop();
                    }
                    catch (Exception e)
                    {
                        RefreshSessionElo();
                        WriteLnToTerminal(e.ToString());

                        App.Current.Dispatcher.Invoke(new Action(() =>
                        {
                            DoneActions();
                            WriteLnToTerminal("=-=-=-=-=-=-=-=-=-=-=-=-=");
                        }));

                        return;
                    }

                    RefreshSessionElo();
                    foreach (var row in sessionEloRows)
                        WriteLnToTerminal($"{row.Player} {row.Role}: session Elo {row.Elo:F0}, {row.Games} games, win rate {row.WinRate}");
                    long elapsedTicks = stopWatch.ElapsedTicks;

                    var winResoults = StatisticsEngine.WinsEval(lastResults);


                    WriteLnToTerminal($"Sheriff wins: {winResoults.SherifWins:F2}%");
                    WriteLnToTerminal($"Bandits wins: {winResoults.BanditWins:F2}%");
                    WriteLnToTerminal($"Renegade wins: {winResoults.RenegadeWins:F2}%");

                    var verification = StatisticsEngine.VerificationStats(lastResults);
                    if (verification.AverageHandSize is double handSize)
                        WriteLnToTerminal($"Average hand size: {handSize:F2} ({verification.HandSamples:N0} living-player samples at turn start)");
                    WriteLnToTerminal($"Deputy BANG! plays targeting the sheriff: {verification.DeputyBangsAtSheriff} ({verification.GamesWithDeputy} games with a deputy)");
                    if (lastResults.Any(g => g.Verification.Enabled))
                    {
                        var audited = StatisticsEngine.VerificationStats(lastResults.Where(g => g.Verification.Enabled));
                        WriteLnToTerminal($"Games ended on the sheriff's death turn: {audited.EndedOnSheriffDeath}/{audited.SheriffDeaths} audited sheriff deaths");
                    }

                    var timespan = new TimeSpan(elapsedTicks);

                    WriteLnToTerminal($"Time elapsed {timespan.ToString(@"hh\:mm\:ss")}");

                    if (profileIngMog)
                    {
                        long tickSum = 0;

                        foreach (var p in lastGame!.Players)
                        {
                            if (p.Agent is AgentProfiller profiler)
                            {
                                tickSum += profiler.GetProfiledTicks();
                            }
                        }

                        var totalAgentTime = new TimeSpan(tickSum);

                        WriteLnToTerminal($"Agent Time elapsed {totalAgentTime.ToString(@"hh\:mm\:ss")}");

                        double agentPercentageOfWhole = tickSum / (double)elapsedTicks * 100;

                        WriteLnToTerminal($"Agent % of the time {agentPercentageOfWhole:F3}");
                    }

                    App.Current.Dispatcher.Invoke(new Action(() =>
                    {
                        StatisticInfo(lastResults, avgLen);
                        DoneActions();

                        WriteLnToTerminal("=-=-=-=-=-=-=-=-=-=-=-=-=");

                    }));
                }
                catch (Exception e)
                {
                    App.Current.Dispatcher.Invoke(new Action(() =>
                    {
                        DoneActions();
                        WriteLnToTerminal(e.ToString());

                        WriteLnToTerminal("=-=-=-=-=-=-=-=-=-=-=-=-=");

                    }));

                }


            });

            simThread.Start();
        }

        private void StatisticInfo(List<GameResoult> resoults, int AVGlen)
        {
            StatisticsPanel.Children.Clear();
            savableGraphs.Clear();
            AddSessionEloTable();
            AddVerificationPanel(resoults);
            AddBehaviorGraphs(resoults);

            StackPanel bangsCounts = new StackPanel()
            {
                Margin = new Thickness(5),
                Orientation = System.Windows.Controls.Orientation.Horizontal
            };

            var playerLabels = agentSettings.Select(s => s.GetLabel()).Where(s => s is not null).ToArray();

            var last = resoults[resoults.Count - 1];

            int maxBangCount = 0;

            for (int i = 0; i < last.PlayerToPlayerBang.GetLength(0); i++)
            {
                for (int j = 0; j < last.PlayerToPlayerBang.GetLength(0); j++)
                {
                    if (last.PlayerToPlayerBang[i, j] > maxBangCount)
                    {
                        maxBangCount = last.PlayerToPlayerBang[i, j];
                    }
                }
            }

            for (int i = 0; i < last.PlayerToPlayerBang.GetLength(0); i++)
            {
                List<int> bangCounts = [];
                List<string> names = [];

                for (int j = 0; j < last.PlayerToPlayerBang.GetLength(0); j++)
                {
                    if (i != j)
                    {
                        bangCounts.Add(last.PlayerToPlayerBang[i, j]);
                        names.Add($"P{j + 1} {playerLabels[j]}");
                    }
                }

                PlayerShotingGaraph bangGraph = new PlayerShotingGaraph($"PLAYER{i + 1} {playerLabels[i]} BANGS", bangCounts.ToArray(),
                    names.ToArray(), maxBangCount, $"PLAYER{i + 1} BANGS");

                savableGraphs.Add(bangGraph);

                bangsCounts.Children.Add(bangGraph);
            }

            StatisticsPanel.Children.Add(bangsCounts);

            StackPanel otherStats = new StackPanel()
            {
                Margin = new Thickness(5),
                Orientation = System.Windows.Controls.Orientation.Horizontal
            };


            var turnsLengths = StatisticsEngine.AverageTurns(resoults, AVGlen);

            var turnsGraph = new LineGraph("Average turns count", turnsLengths, "AVG turns");
            savableGraphs.Add(turnsGraph);

            otherStats.Children.Add(turnsGraph);


            var lifeGraphLabels = new List<string>();

            for (int i = 0; i < playerLabels.Length; i++)
            {
                lifeGraphLabels.Add($"P{i + 1} {playerLabels[i]}");
            }

            var lastLifesGraph = new MultiLineGraph("Last round life progress", StatisticsEngine.PlayersLifesProgress(last),
                lifeGraphLabels.ToArray(), "Lifes");

            savableGraphs.Add(lastLifesGraph);

            otherStats.Children.Add(lastLifesGraph);

            string[] roles =
            {
                "Sherif", "Bandit", "Renegade"
            };

            var winRatesAvg = StatisticsEngine.WinRatesAVGs(resoults, AVGlen);

            var winTareAVGGraph = new MultiLineGraph("Win rate AVG", winRatesAvg, roles, "WinRateAvgs");
            savableGraphs.Add(winTareAVGGraph);

            otherStats.Children.Add(winTareAVGGraph);

            WriteLnToTerminal($"Sheriff last AVG wins: {winRatesAvg[0][winRatesAvg[0].Length - 1]:F2}%");
            WriteLnToTerminal($"Bandits last AVG wins: {winRatesAvg[1][winRatesAvg[0].Length - 1]:F2}%");
            WriteLnToTerminal($"Renegade last AVG wins: {winRatesAvg[2][winRatesAvg[0].Length - 1]:F2}%");

            StatisticsPanel.Children.Add(otherStats);

            StackPanel rewardStats = new StackPanel()
            {
                Margin = new Thickness(5),
                Orientation = System.Windows.Controls.Orientation.Horizontal
            };

            var agents = lastGame!.Players.Select(p => p.Agent).ToArray();

            List<List<float>?> rewards = agents.Select(a => a.HasReward() ? a.GetRewards() : null).ToList();

            for (int i = 0; i < rewards.Count; i++)
            {
                if (rewards[i] != null && rewards[i]!.Count > 2)
                {
                    float[] avgs = StatisticsEngine.RewardsAVG(rewards[i]!, AVGlen);

                    var rewardGraph = new LineGraph($"PLAYER{i + 1} {playerLabels[i]!} AVG REWARDS", avgs, $"PLAYER{i + 1} AVG-R");
                    rewardStats.Children.Add(rewardGraph);
                    savableGraphs.Add(rewardGraph);
                }
            }


            StatisticsPanel.Children.Add(rewardStats);

            //TODO: last deck memory
        }

        private void AddVerificationPanel(List<GameResoult> results)
        {
            var content = new StackPanel { Margin = new Thickness(8) };
            StatisticsPanel.Children.Add(new GroupBox
            {
                Header = "Overenie pravidiel",
                Content = content,
                Margin = new Thickness(5)
            });
            int audited = results.Count(g => g.Verification.Enabled);
            content.Children.Add(new TextBlock
            {
                Text = audited == 0
                    ? "Kontroly boli vypnuté vo všetkých odohraných hrách."
                    : $"Hry s kontrolami: {audited:N0} z {results.Count:N0}.",
                Margin = new Thickness(0, 0, 0, 6)
            });
            if (audited == 0)
                return;

            var rules = new (RuleCheck Check, string Label)[]
            {
                (RuleCheck.OpeningHands, "Reset a úvodné rozdanie"),
                (RuleCheck.SheriffStarts, "Prvý ťah má šerif"),
                (RuleCheck.DeckIntegrity, "Každá karta je práve v jednej zóne"),
                (RuleCheck.AfterDynamite, "Nasledujúci hráč po smrti na dynamit"),
                (RuleCheck.AfterDuel, "Nasledujúci hráč po smrti v dueli"),
                (RuleCheck.BangTargets, "Ciele Bang"),
                (RuleCheck.BangTargetsAfterDeath, "Ciele Bang po vyradení hráča"),
                (RuleCheck.DuelTargets, "Ciele Duelu"),
                (RuleCheck.DuelEmptyHand, "Duel proti hráčovi s prázdnou rukou"),
                (RuleCheck.JailTargets, "Ciele Väzenia"),
                (RuleCheck.JailEmptyHand, "Väzenie proti hráčovi s prázdnou rukou"),
                (RuleCheck.DynamiteTargets, "Cieľ Dynamitu"),
                (RuleCheck.CatBalouTargets, "Ciele Cat Balou"),
                (RuleCheck.PanicTargets, "Ciele Paniky"),
                (RuleCheck.PanicTableOnly, "Panika proti hráčovi s kartami iba na stole"),
                (RuleCheck.AreaAttackTargets, "Gatling a Indiáni vynechajú hráča na ťahu"),
                (RuleCheck.SheriffDeath, "Koniec hry v ťahu smrti šerifa"),
                (RuleCheck.SheriffPenalty, "Šerif pri zabití pomocníka stratí karty"),
                (RuleCheck.BanditBounty, "Za zabitie banditu sa ťahajú tri karty")
            };
            content.Children.Add(BuildVerificationTable(results, rules));

            var ppo = new StackPanel { Margin = new Thickness(6) };
            long evalCases = results.Sum(g => g.Verification.Checks.TryGetValue(RuleCheck.PpoEvaluation, out var check)
                ? check.Cases : 0);
            string evalWrites = evalCases > 0
                ? $"{results.Sum(g => g.Verification.PpoEvaluationWrites):N0} ({evalCases:N0} kontrol)"
                : "neoverené";
            ppo.Children.Add(new TextBlock
            {
                Text = $"Zápisy do tréningového buffera počas evaluácie: {evalWrites}",
                Margin = new Thickness(0, 0, 0, 6)
            });
            ppo.Children.Add(BuildVerificationTable(results,
            [
                (RuleCheck.PpoEvaluation, "Evaluácia izoluje tréningový buffer"),
                (RuleCheck.PpoContinuingGae, "GAE uprostred hry používa hodnotu ďalšieho stavu"),
                (RuleCheck.PpoTerminalGae, "Cieľ GAE na konci hry je samotná odmena")
            ]));
            content.Children.Add(new GroupBox
            {
                Header = "PPO",
                Content = ppo,
                Margin = new Thickness(0, 8, 0, 0)
            });
        }

        private void AddBehaviorGraphs(List<GameResoult> results)
        {
            var stats = StatisticsEngine.VerificationStats(results);
            string mean = stats.AverageHandSize is double value ? value.ToString("F2") : "bez vzoriek";
            StatisticsPanel.Children.Add(new TextBlock
            {
                Text = $"Priemerná ruka: {mean} kariet ({stats.HandSamples:N0} vzoriek). "
                    + $"Pomocník zahral Bang na šerifa {stats.DeputyBangsAtSheriff:N0}× v sérii s {stats.GamesWithDeputy:N0} hrami s pomocníkom.",
                Margin = new Thickness(10, 5, 10, 0)
            });
            var handSizes = new LineGraph("Priemerný počet kariet na ruke podľa hry",
                results.Select(g => g.HandCardSamples > 0 ? (float)((double)g.HandCardTotal / g.HandCardSamples) : float.NaN).ToArray(),
                "Average hand size");
            var deputyBangs = new LineGraph("Bangy pomocníka na šerifa podľa hry",
                results.Select(g => (float)g.DeputyBangsAtSheriff).ToArray(), "Deputy BANGs at sheriff");
            savableGraphs.Add(handSizes);
            savableGraphs.Add(deputyBangs);
            var graphs = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            graphs.Children.Add(handSizes);
            graphs.Children.Add(deputyBangs);
            StatisticsPanel.Children.Add(graphs);
        }

        private sealed record VerificationRow(string Rule, string Cases, string Violations, string Status, string FirstFailure);

        private static DataGrid BuildVerificationTable(
            List<GameResoult> results, IEnumerable<(RuleCheck Check, string Label)> rules)
        {
            var rows = new List<VerificationRow>();
            foreach (var (check, label) in rules)
            {
                long cases = 0;
                long violations = 0;
                string? first = null;
                for (int i = 0; i < results.Count; i++)
                {
                    if (!results[i].Verification.Checks.TryGetValue(check, out var measurement))
                        continue;
                    cases += measurement.Cases;
                    violations += measurement.Violations;
                    if (first == null && measurement.Violations > 0)
                    {
                        string turnText = measurement.FirstFailureTurn is int turn ? $", ťah {turn}" : "";
                        first = $"Hra {i + 1}{turnText}: {measurement.FirstFailure}";
                    }
                }
                string status = cases == 0 ? "Neoverené" : violations == 0 ? "V poriadku" : "Porušenie";
                rows.Add(new VerificationRow(label, cases.ToString("N0"), violations.ToString("N0"), status, first ?? ""));
            }

            var grid = new DataGrid
            {
                ItemsSource = rows,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserSortColumns = false,
                IsReadOnly = true,
                HeadersVisibility = DataGridHeadersVisibility.Column
            };
            var wrap = new Style(typeof(TextBlock));
            wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            foreach (var (header, property, width) in new (string, string, int)[]
            {
                ("Kontrola", nameof(VerificationRow.Rule), 315),
                ("Prípady", nameof(VerificationRow.Cases), 85),
                ("Porušenia", nameof(VerificationRow.Violations), 85),
                ("Stav", nameof(VerificationRow.Status), 105),
                ("Prvé porušenie", nameof(VerificationRow.FirstFailure), 390)
            })
            {
                var column = new DataGridTextColumn { Header = header, Binding = new Binding(property), Width = width };
                column.ElementStyle = wrap;
                grid.Columns.Add(column);
            }
            return grid;
        }

        private void Save_termina_BT(object sender, RoutedEventArgs e)
        {

            StringBuilder stringBuilder = new StringBuilder();

            foreach (var line in terminal)
            {
                stringBuilder.AppendLine(line);
            }


            var dialog = new SaveFileDialog
            {
                Title = "Save Chart",
                Filter = "LOG file (*.log)|*.log",
                DefaultExt = ".log",
                AddExtension = true,
                FileName = "terminal.log"
            };

            if (dialog.ShowDialog() == true)
            {
                File.WriteAllText(dialog.FileName, stringBuilder.ToString());
            }
        }

        private void Save_All_Graphs(object sender, RoutedEventArgs e)
        {
            if (savableGraphs.Count > 0)
            {

                var dialog = new OpenFolderDialog();
                dialog.Title = "Select the output folder";

                if (dialog.ShowDialog()!.Value)
                {
                    string folderPath = dialog.FolderName;

                    savableGraphs.ForEach(s => { s.Save(folderPath); });
                }

            }
        }

        private void Clear_Terminal_BT(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Are you shore ?", "WARNING", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }


            terminalMutex.WaitOne();

            terminal.Clear();
            terminal.AddFirst($">");

            TerminalBlock.Text = terminal.First();

            terminalMutex.ReleaseMutex();
        }

        private void Expoert_data_BT(object sender, RoutedEventArgs e)
        {
            if (lastResults is not null && lastResults.Count() > 0)
            {
                var dialog = new SaveFileDialog
                {
                    Title = "Save Data",
                    Filter = "JSON file (*.json)|*.json",
                    DefaultExt = ".json",
                    AddExtension = true,
                    FileName = "data.json"
                };

                if (dialog.ShowDialog() != true)
                {
                    return;
                }

                var serializableRes = lastResults.Select(r => new GameResoultSerializable(r)).ToList();

                var last_json = JsonSerializer.Serialize(serializableRes, new JsonSerializerOptions
                {
                    WriteIndented = true
                });


                File.WriteAllText(dialog.FileName, last_json);

            }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = "",
                Filter = "JSON file (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = "simSettings.json"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            LoadDataFromFormular();

            settings.Players = GetPlayerSettings();

            var jtext = JsonSerializer.Serialize(settings, options: new()
            {
                WriteIndented = true
            });

            settings.Players = [];

            File.WriteAllText(dialog.FileName, jtext);
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "",
                Filter = "JSON file (*.json)|*.json",
                DefaultExt = ".json"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                var text = File.ReadAllText(dialog.FileName);
                var settingsLoaded = JsonSerializer.Deserialize<SimulatorSettings>(text);

                if (settingsLoaded is null || settingsLoaded.Players.Count() == 0)
                {
                    MessageBox.Show("Unable to deserialize file", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                settings = settingsLoaded;

                RoundsCountBox.Text = $"{settings.Rounds}";
                MemSizeBox.Text = $"{settings.MemSize}";
                MemLimitBox.Text = $"{settings.MemLimit}";
                RndSeedBox.Text = $"{settings.RndSeed}";
                AVGLenBox.Text = $"{settings.AvgLen}";
                RunVerificationCheck.IsChecked = settings.RunVerification;

                for (int i = 0; i < agentSettings.Count(); i++)
                {
                    agentSettings[i].LoadSettings(settings.Players[i]);
                }

                settings.Players = [];
            }
            catch
            {
                MessageBox.Show("Unable to load file", "WARNING", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}



