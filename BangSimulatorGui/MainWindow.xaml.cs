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
using BangSimulatorLib.Agent;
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
                agentSettings.Add( agentMenu );
                PlayersSettings.Children.Add(agentMenu);
            
                var separator =  new Separator();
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

        private void InspectGame_Click(object sender, RoutedEventArgs e)
        {
            if (!LoadDataFromFormular()) return;
            if (inWait && lastGame is GameEngine batch)
            {
                InspectBatchAgents(batch);
                return;
            }

            List<Player?> players = [];
            if (!LoadPlayers(ref players, true)) return;

            try
            {
                ShowInspector(new GameEngine(players.Select(player => player!).ToArray()));
            }
            finally
            {
                foreach (var agent in players.Select(player => player?.Agent).OfType<IDisposable>())
                {
                    try { agent.Dispose(); }
                    catch (Exception ex) { WriteLnToTerminal(ex.Message); }
                }
            }
        }

        private void InspectBatchAgents(GameEngine batch)
        {
            var agents = batch.Players.Select(player => player.Agent is AgentProfiller profiler
                ? profiler.InnerAgent : player.Agent).ToArray();
            var playerSettings = GetPlayerSettings().Where(player => player.Role != AgentRole.NONE).ToArray();
            try
            {
                foreach (IAgent agent in agents)
                    agent.SetEval(true);

                var players = batch.Players.Select((player, index) => new Player(player.Role, agents[index])).ToArray();
                ShowInspector(new GameEngine(players));
            }
            catch (Exception ex)
            {
                WriteLnToTerminal($"Could not open the game inspector: {ex.Message}");
                ResultsTabs.SelectedIndex = 2;
            }
            finally
            {
                for (int i = 0; i < agents.Length; i++)
                {
                    try { agents[i].SetEval(playerSettings[i].EvalMode); }
                    catch (Exception ex) { WriteLnToTerminal($"Could not restore agent {i + 1}'s mode: {ex.Message}"); }
                }
            }
        }

        private void ShowInspector(GameEngine engine)
        {
            engine.AutomaticBarrel = settings.AutomaticBarrel;
            engine.RunVerification = false;
            new GameInspectorWindow(engine) { Owner = this }.ShowDialog();
        }

        private void Start_Click(object sender, RoutedEventArgs e)
        {
            List<Player?> players = [];

            if (!LoadDataFromFormular() || !LoadPlayers(ref players, false)) { return; }

            Start_BT.Visibility = Visibility.Collapsed;
            Stop_BT.Visibility = Visibility.Visible;
            Continue_BT.Visibility = Visibility.Visible;
            Continue_BT.IsEnabled = false;
            agentSettings.ForEach(a => a.DisableEdit(false,false) );

            SetProgress(0, settings.Rounds);

            lastGame = new GameEngine(players.ToArray()!);
            lastResults = [];

            var agentsSetInfo = GetPlayerSettings().Where(s => s.Role != AgentRole.NONE).ToArray();

            for (int i = 0; i < players.Count; i++)
            {
                players[i]!.Agent.SetAutoSavePath(agentsSetInfo[i].SavePath);
            }

            RunGames(settings.Rounds, settings.AvgLen);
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

            for (int i  = 0; i < agents.Count(); i++)
            {
                agents[i].SetEval(agentsSetInfo[i].EvalMode);
                agents[i].SetAutoSavePath(agentsSetInfo[i].SavePath);
            }

            SetProgress(lastResults.Count, settings.Rounds + lastResults.Count);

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
            RunStatus.Text = "Stopping after game…";
        }

        private void DoneActions()
        {
            inWait = true;

            Stop_BT.IsEnabled = true;
            Stop_BT.Content = "New setup";
            Continue_BT.IsEnabled = true;
            RunVerificationCheck.IsEnabled = true;
            AutomaticBarrelCheck.IsEnabled = true;
            InspectGameButton.IsEnabled = true;
            ExportResultsButton.IsEnabled = lastResults.Count > 0;
            SaveChartsButton.IsEnabled = savableGraphs.Count > 0;
            RunStatus.Text = lastResults.Count == 0 ? "Run stopped" : "Run finished";

            agentSettings.ForEach(a => a.DisableEdit(false, true));
        }

        private void Reset()
        {
            lastResults = [];
            lastGame = null;

            stopSim = false;
            inWait = false;

            Stop_BT.IsEnabled = true;
            Continue_BT.IsEnabled = true;
            
            Start_BT.Visibility = Visibility.Visible;

            Continue_BT.Visibility = Visibility.Collapsed;
            Stop_BT.Visibility = Visibility.Collapsed;
            ImportSettingsButton.IsEnabled = true;
            ExportResultsButton.IsEnabled = false;
            SaveChartsButton.IsEnabled = false;
            StatisticsPanel.Children.Clear();
            VerificationPanel.Children.Clear();
            savableGraphs.Clear();
            ResultsPlaceholder.Visibility = Visibility.Visible;
            ChecksPlaceholder.Visibility = Visibility.Visible;
            GamesPlayed.Text = "0";
            SheriffWins.Text = OutlawWins.Text = RenegadeWins.Text = "—";
            RunStatus.Text = "Ready";
            SetProgress(0, 0);

            agentSettings.ForEach(a => a.DisableEdit(true, true));
        }

        private void SetProgress(int done, int total)
        {
            var val = 0.0;

            if (done >  0)
            {
                val = done / (double)total * 100;
            }

            App.Current.Dispatcher.Invoke(new Action(() =>
            {
                ProgressText.Text = $"{done:N0} / {total:N0} games";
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

            foreach (var line  in terminal)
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
            settings.AutomaticBarrel = AutomaticBarrelCheck.IsChecked == true;

            return true;
        }

        private bool LoadPlayers(ref List<Player?> players, bool stepping)
        {
            var roles = GetPlayerSettings().Where(setting => setting.Role != AgentRole.NONE)
                .Select(setting => (PlayerRole)setting.Role);
            if (GameEngine.SetupIssue(roles) is string issue)
            {
                MessageBox.Show(issue, "Player setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (!stepping)
                profileIngMog = ProfileSimulatorCheck.IsChecked == true;

            Action<string> terminalPrint = (s) =>
            {
                WriteLnToTerminal(s);
            };

            try
            {
                foreach (var menu in agentSettings)
                {
                    if (menu.GetSelectedPlayer(!stepping && profileIngMog, stepping, terminalPrint) is Player player)
                        players.Add(player);
                }
            }
            catch (Exception e)
            {
                WriteLnToTerminal(e.ToString());
                foreach (var player in players)
                    if (player?.Agent is IDisposable disposable) disposable.Dispose();
                ResultsTabs.SelectedIndex = 2;
                return false;
            }

            if (GameEngine.SetupIssue(players.Select(player => player!.Role)) is string loadIssue)
            {
                MessageBox.Show(loadIssue, "Player setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            return true;
        }

        private List<SimulatorSettingsPlayer> GetPlayerSettings()
        {
            return agentSettings.Select(a => a.GetSettings()).ToList();
        }

        private void RunGames(int roundsCount, int avgLen)
        {
            stopSim = false;
            var game = lastGame!;
            game.RunVerification = settings.RunVerification;
            game.AutomaticBarrel = settings.AutomaticBarrel;
            RunVerificationCheck.IsEnabled = false;
            AutomaticBarrelCheck.IsEnabled = false;
            InspectGameButton.IsEnabled = false;
            ImportSettingsButton.IsEnabled = false;
            ExportResultsButton.IsEnabled = false;
            SaveChartsButton.IsEnabled = false;
            Stop_BT.Content = "Stop";
            RunStatus.Text = "Running";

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
                            lastResults.Add(game.Play());

                            SetProgress(i + 1 + runnedBeforeCount, roundsCount + runnedBeforeCount);

                            stopSimMutex.WaitOne();
                            if (stopSim)
                            {
                                i = roundsCount;
                            }
                            stopSimMutex.ReleaseMutex();

                        }

                        stopWatch.Stop();
                    }
                    catch (Exception e)
                    {
                        WriteLnToTerminal(e.ToString());

                        App.Current.Dispatcher.Invoke(new Action(() =>
                        {
                            DoneActions();
                            RunStatus.Text = "Run failed";
                            ResultsTabs.SelectedIndex = 2;
                            WriteLnToTerminal("=-=-=-=-=-=-=-=-=-=-=-=-=");
                        }));

                        return;
                    }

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
                        RunStatus.Text = "Results unavailable";
                        ResultsTabs.SelectedIndex = 2;
                        WriteLnToTerminal(e.ToString());

                        WriteLnToTerminal("=-=-=-=-=-=-=-=-=-=-=-=-=");

                    }));
                    
                }
                

            });

            simThread.IsBackground = true;
            simThread.Start();
        }

        private void StatisticInfo(List<GameResoult> resoults, int AVGlen)
        {
            StatisticsPanel.Children.Clear();
            VerificationPanel.Children.Clear();
            savableGraphs.Clear();
            ResultsPlaceholder.Visibility = Visibility.Collapsed;
            ChecksPlaceholder.Visibility = Visibility.Collapsed;
            var wins = StatisticsEngine.WinsEval(resoults);
            GamesPlayed.Text = resoults.Count.ToString("N0");
            SheriffWins.Text = $"{wins.SherifWins:F1}%";
            OutlawWins.Text = $"{wins.BanditWins:F1}%";
            RenegadeWins.Text = $"{wins.RenegadeWins:F1}%";
            AddVerificationPanel(resoults);
            AddBehaviorGraphs(resoults);

            WrapPanel bangsCounts = new WrapPanel()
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

            WrapPanel otherStats = new WrapPanel()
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
                lifeGraphLabels.Add($"P{i+1} {playerLabels[i]}");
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

            WriteLnToTerminal($"Sheriff last AVG wins: {winRatesAvg[0][winRatesAvg[0].Length -1]:F2}%");
            WriteLnToTerminal($"Bandits last AVG wins: {winRatesAvg[1][winRatesAvg[0].Length - 1]:F2}%");
            WriteLnToTerminal($"Renegade last AVG wins: {winRatesAvg[2][winRatesAvg[0].Length - 1]:F2}%");

            StatisticsPanel.Children.Add(otherStats);

            WrapPanel rewardStats = new WrapPanel()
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
                    
                    var rewardGraph = new LineGraph($"PLAYER{ i + 1 } {playerLabels[i]!} AVG REWARDS", avgs, $"PLAYER{i + 1} AVG-R");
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
            VerificationPanel.Children.Add(new GroupBox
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
                (RuleCheck.DeckComposition, "Zloženie balíčka (80 kariet)"),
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
                (RuleCheck.PanicWithScope, "Ciele Paniky s ďalekohľadom"),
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
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 5, 10, 0)
            });
            var handSizes = new LineGraph("Priemerný počet kariet na ruke podľa hry",
                results.Select(g => g.HandCardSamples > 0 ? (float)((double)g.HandCardTotal / g.HandCardSamples) : float.NaN).ToArray(),
                "Average hand size", width: 430, height: 245);
            var deputyBangs = new LineGraph("Bangy pomocníka na šerifa podľa hry",
                results.Select(g => (float)g.DeputyBangsAtSheriff).ToArray(), "Deputy BANGs at sheriff", width: 430, height: 245);
            savableGraphs.Add(handSizes);
            savableGraphs.Add(deputyBangs);
            var graphs = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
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
                AutomaticBarrelCheck.IsChecked = settings.AutomaticBarrel;

                for(int i = 0; i < agentSettings.Count(); i++)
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

    

