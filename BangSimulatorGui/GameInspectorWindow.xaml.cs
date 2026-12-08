using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BangSimulatorGui.Other;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;
using BangSimulatorLib.Statistics;

namespace BangSimulatorGui;

public partial class GameInspectorWindow : Window
{
    private enum AdvanceMode { Decision, Turn, Run }

    private readonly GameEngine engine;
    private readonly Dictionary<int, string> agentTypes;
    private readonly CancellationTokenSource cancellation = new();
    private readonly SemaphoreSlim advance = new(0, 1);
    private readonly object gate = new();
    private readonly ObservableCollection<string> history = [];
    private readonly Queue<string> pendingHistory = [];
    private readonly Dictionary<CardBangType, ImageSource> cardImages = [];
    private Task? worker;
    private int gameNumber;
    private AdvanceMode mode;
    private int resumeTurn;
    private bool waiting;
    private bool finished;
    private bool closing;
    private bool canClose;
    private long lastRender;
    private int lastLoggedDecision;
    private GameStepSnapshot? frame;
    private int? selectedPlayerId;
    private bool refreshingPlayers;

    public GameInspectorWindow(GameEngine engine)
    {
        this.engine = engine;
        agentTypes = engine.Players.ToDictionary(player => player.Id, player => AgentTypeName(player.Agent));
        InitializeComponent();
        HistoryList.ItemsSource = history;
    }

    private void Inspector_Loaded(object sender, RoutedEventArgs e)
    {
        if (worker == null) StartGame();
    }

    private void StartGame()
    {
        gameNumber++;
        mode = AdvanceMode.Decision;
        lastRender = 0;
        lastLoggedDecision = 0;
        waiting = false;
        finished = false;
        frame = null;
        history.Clear();
        pendingHistory.Clear();
        PlayersList.Items.Clear();
        HandCards.Children.Clear();
        TableCards.Children.Clear();
        ActionList.ItemsSource = null;
        PlayerHeading.Text = "Opening deal";
        PlayerDetails.Text = "";
        HandHeading.Text = "Hand";
        TableHeading.Text = "In play";
        EmptyHand.Visibility = EmptyTable.Visibility = Visibility.Collapsed;
        DecisionHeading.Text = "Opening deal";
        DecisionDetail.Text = "Cards will appear when the game pauses.";
        DeckStatus.Text = "";
        SessionStatus.Text = $"Game {gameNumber} · Dealing cards…";
        SetControls(paused: false);
        worker = Task.Run(RunGame);
    }

    private void RunGame()
    {
        try
        {
            // Inspection games use the live policy without adding rewards to the batch history.
            engine.Play(Observe, cancellation.Token, reportAgentOutcome: false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (closing) return;
                finished = true;
                SetControls(paused: false);
                SessionStatus.Text = $"Game {gameNumber} · Stopped";
                DecisionHeading.Text = "Unable to continue the game";
                DecisionDetail.Text = ex.Message;
            });
        }
    }

    private void Observe(GameStepSnapshot snapshot)
    {
        cancellation.Token.ThrowIfCancellationRequested();
        bool pause;
        string[]? historyBatch = null;
        lock (gate)
        {
            int resolved = snapshot.Kind == GameStepKind.Decision ? snapshot.DecisionNumber - 1 : snapshot.DecisionNumber;
            if (snapshot.PreviousMove is GameMoveSnapshot move && resolved > lastLoggedDecision)
            {
                if (pendingHistory.Count >= 150) pendingHistory.Dequeue();
                pendingHistory.Enqueue($"#{resolved}   {DescribeMove(move)}");
                lastLoggedDecision = resolved;
            }

            pause = snapshot.Kind != GameStepKind.Finished &&
                (mode == AdvanceMode.Decision || mode == AdvanceMode.Turn && snapshot.Turn > resumeTurn);
            if (pause)
                waiting = true;

            long now = Environment.TickCount64;
            if (pause || snapshot.Kind == GameStepKind.Finished || now - lastRender >= 110)
            {
                historyBatch = pendingHistory.ToArray();
                pendingHistory.Clear();
                lastRender = now;
            }
        }
        if (historyBatch != null)
            Dispatcher.BeginInvoke(() => ShowFrame(snapshot, pause, historyBatch));
        if (pause)
            advance.Wait(cancellation.Token);
    }

    private void ShowFrame(GameStepSnapshot snapshot, bool paused, IEnumerable<string> historyBatch)
    {
        if (closing) return;
        frame = snapshot;
        finished = snapshot.Kind == GameStepKind.Finished;
        SetControls(paused);
        string status = snapshot.Kind switch
        {
            GameStepKind.Opening => "Paused · Opening deal",
            GameStepKind.Finished => $"Finished · {snapshot.Turn} turns · {snapshot.DecisionNumber} decisions",
            _ => $"{(paused ? "Paused" : "Running")} · Turn {snapshot.Turn} · Decision {snapshot.DecisionNumber}"
        };
        SessionStatus.Text = $"Game {gameNumber} · {status}";
        DecisionHeading.Text = snapshot.Kind switch
        {
            GameStepKind.Opening => "Opening deal",
            GameStepKind.Finished => WinnerHeading(snapshot),
            _ => $"P{snapshot.DecisionPlayerId + 1} · {PhaseName(snapshot.Phase!.Value)}"
        };
        DecisionDetail.Text = snapshot.Kind switch
        {
            GameStepKind.Opening => $"P{snapshot.TurnPlayerId + 1} is the Sheriff and goes first.",
            GameStepKind.Finished => string.Join(", ", snapshot.Players.Where(p => snapshot.WinningPlayerIds.Contains(p.Id))
                .OrderBy(p => p.Id).Select(p => $"P{p.Id + 1} ({RoleName(p.Role)})")),
            _ when snapshot.Trigger != null => $"Turn: P{snapshot.TurnPlayerId + 1} · {snapshot.Trigger.DisplayName}" +
                (snapshot.SourceId < 0 ? "" : $" · P{snapshot.SourceId + 1}"),
            _ => $"Turn: P{snapshot.TurnPlayerId + 1}"
        };
        DeckStatus.Text = $"Draw pile: {snapshot.DrawCount}   ·   Discard: {snapshot.DiscardCount}" +
            (snapshot.TopDiscard == null ? "" : $"\nOn top: {CardLabel(snapshot.TopDiscard)}");
        ActionList.ItemsSource = snapshot.Actions.Count == 0
            ? new[] { "No pending decision" }
            : snapshot.Actions.Select(action => DescribeChoice(action, snapshot.Phase)).ToArray();

        foreach (var entry in historyBatch)
        {
            if (history.Count >= 150) history.RemoveAt(0);
            history.Add(entry);
        }
        if (history.Count > 0) HistoryList.ScrollIntoView(history[^1]);
        RefreshPlayers();
    }

    private void RefreshPlayers()
    {
        if (frame == null) return;
        if (FollowPlayerCheck.IsChecked == true || selectedPlayerId == null)
            selectedPlayerId = frame.DecisionPlayerId >= 0 ? frame.DecisionPlayerId : frame.TurnPlayerId;

        refreshingPlayers = true;
        try
        {
            PlayersList.Items.Clear();
            for (int seat = 0; seat < frame.Players.Count; seat++)
            {
                var player = frame.Players[seat];
                bool deciding = player.Id == frame.DecisionPlayerId;
                bool won = frame.WinningPlayerIds.Contains(player.Id);
                var title = new TextBlock
                {
                    Text = $"P{player.Id + 1} · {RoleName(player.Role)}",
                    FontWeight = FontWeights.SemiBold
                };
                string state = won ? "Winner" : deciding ? "Choosing" : player.Id == frame.TurnPlayerId && !finished ? "On turn" : "";
                string life = player.LifePoints <= 0
                    ? (deciding ? "Saving last life" : "Eliminated")
                    : $"Seat {seat + 1} · {player.LifePoints}/{player.MaxLifePoints} life";
                var subtitle = new TextBlock
                {
                    Text = $"{agentTypes[player.Id]}\n{life}" + (state.Length > 0 ? $" · {state}" : ""),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11,
                    Foreground = (Brush)FindResource("Muted")
                };
                var labels = new StackPanel();
                labels.Children.Add(title);
                labels.Children.Add(subtitle);
                var item = new ListBoxItem
                {
                    Tag = player.Id,
                    Content = new Border
                    {
                        Child = labels,
                        Background = (Brush)FindResource(deciding || won ? "AccentLight" : "Canvas"),
                        CornerRadius = new CornerRadius(6),
                        Margin = new Thickness(0, 2, 0, 2),
                        Padding = new Thickness(8, 7, 6, 7)
                    }
                };
                PlayersList.Items.Add(item);
                if (player.Id == selectedPlayerId) PlayersList.SelectedItem = item;
            }
        }
        finally
        {
            refreshingPlayers = false;
        }
        RenderPlayer();
    }

    private void RenderPlayer()
    {
        var player = frame?.Players.FirstOrDefault(candidate => candidate.Id == selectedPlayerId);
        if (player == null) return;
        PlayerHeading.Text = $"P{player.Id + 1} · {RoleName(player.Role)}";
        string life = player.LifePoints > 0 ? $"{player.LifePoints} of {player.MaxLifePoints} life"
            : frame?.DecisionPlayerId == player.Id && frame.Phase == DecisionKind.SaveLife ? "Saving last life" : "Eliminated";
        PlayerDetails.Text = $"{agentTypes[player.Id]} · {life}";
        HandHeading.Text = $"Hand ({player.Hand.Count})";
        TableHeading.Text = $"In play ({player.TableCards.Count})";
        RenderCards(HandCards, EmptyHand, player.Hand);
        RenderCards(TableCards, EmptyTable, player.TableCards);
    }

    private void RenderCards(Panel panel, TextBlock empty, IReadOnlyList<Card> cards)
    {
        panel.Children.Clear();
        empty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var card in cards)
        {
            if (!cardImages.TryGetValue(card.Type, out var source))
            {
                var uri = new Uri($"pack://application:,,,/BangSimulatorGui;component/{CardTypeToPng.GetCardPng(card.Type)}");
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = uri;
                bitmap.DecodePixelWidth = 160;
                bitmap.EndInit();
                bitmap.Freeze();
                source = bitmap;
                cardImages.Add(card.Type, source);
            }
            var face = new StackPanel();
            face.Children.Add(new Image { Source = source, Height = 108, Stretch = Stretch.Uniform });
            face.Children.Add(new TextBlock
            {
                Text = card.DisplayName,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });
            face.Children.Add(new TextBlock
            {
                Text = RankAndSuit(card), FontSize = 12, TextAlignment = TextAlignment.Center,
                Foreground = card.Suit is CardSuit.Hearts or CardSuit.Diamonds ? Brushes.Firebrick : (Brush)FindResource("Ink")
            });
            var tile = new Border
            {
                Width = 88, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("Stroke"), Background = (Brush)FindResource("Canvas"),
                Child = face, Padding = new Thickness(4), Margin = new Thickness(0, 0, 8, 8), ToolTip = CardLabel(card)
            };
            System.Windows.Automation.AutomationProperties.SetName(tile, CardLabel(card));
            panel.Children.Add(tile);
        }
    }

    private void PlayersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingPlayers || PlayersList.SelectedItem is not ListBoxItem { Tag: int id }) return;
        selectedPlayerId = id;
        FollowPlayerCheck.IsChecked = false;
        RenderPlayer();
    }

    private void FollowPlayer_Checked(object sender, RoutedEventArgs e)
    {
        if (frame != null) RefreshPlayers();
    }

    private void SetControls(bool paused)
    {
        bool showOutcome = !closing && frame?.Kind == GameStepKind.Finished;
        NextDecisionButton.IsEnabled = NextTurnButton.IsEnabled = paused && !finished && !closing;
        RunButton.IsEnabled = frame != null && !finished && !closing;
        RunButton.Content = paused ? "Run" : "Pause";
        RunButton.Visibility = NextDecisionButton.Visibility = NextTurnButton.Visibility =
            showOutcome ? Visibility.Collapsed : Visibility.Visible;
        NextGameButton.Visibility = showOutcome ? Visibility.Visible : Visibility.Collapsed;
        NextGameButton.IsEnabled = showOutcome;
        ActionsHeading.Visibility = ActionList.Visibility = showOutcome ? Visibility.Collapsed : Visibility.Visible;
        ActionsRow.Height = showOutcome ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    }

    private void Resume(AdvanceMode next)
    {
        lock (gate)
        {
            if (!waiting || finished || closing || frame == null) return;
            waiting = false;
            resumeTurn = frame.Turn;
            mode = next;
            advance.Release();
        }
        SetControls(paused: false);
        SessionStatus.Text = $"Game {gameNumber} · Running";
    }

    private void NextDecision_Click(object sender, RoutedEventArgs e) => Resume(AdvanceMode.Decision);
    private void NextTurn_Click(object sender, RoutedEventArgs e) => Resume(AdvanceMode.Turn);

    private async void NextGame_Click(object sender, RoutedEventArgs e)
    {
        if (worker == null || !NextGameButton.IsEnabled) return;
        NextGameButton.IsEnabled = false;
        await worker;
        if (!closing) StartGame();
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        if (NextDecisionButton.IsEnabled)
        {
            Resume(AdvanceMode.Run);
            return;
        }
        lock (gate) mode = AdvanceMode.Decision;
        SessionStatus.Text = $"Game {gameNumber} · Pausing at the next decision…";
        RunButton.IsEnabled = false;
    }

    private void Inspector_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && NextDecisionButton.IsEnabled && Keyboard.FocusedElement is not ButtonBase)
        {
            e.Handled = true;
            Resume(AdvanceMode.Decision);
        }
        else if (e.Key == Key.Right && NextTurnButton.IsEnabled)
        {
            e.Handled = true;
            Resume(AdvanceMode.Turn);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Inspector_Closing(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        if (worker is { IsCompleted: false })
        {
            e.Cancel = true;
            if (closing) return;
            closing = true;
            SetControls(paused: false);
            SessionStatus.Text = "Stopping…";
            cancellation.Cancel();
            await worker;
            canClose = true;
            advance.Dispose();
            cancellation.Dispose();
            Close();
            return;
        }
        closing = true;
        canClose = true;
        advance.Dispose();
        cancellation.Dispose();
    }

    private static string DescribeChoice(GameActionSnapshot action, DecisionKind? phase)
    {
        string card = action.Card == null ? NoCardLabel(phase) : CardLabel(action.Card);
        string[] targets = action.Targets.Where(id => id >= 0).Select(id => $"P{id + 1}").ToArray();
        return targets.Length > 0 ? $"{card} → {string.Join(", ", targets)}" : card;
    }

    private static string DescribeMove(GameMoveSnapshot move)
    {
        string card = move.Card == null ? NoCardLabel(move.Phase) : CardLabel(move.Card);
        string target = move.Target >= 0 ? $" → P{move.Target + 1}" : "";
        return $"P{move.PlayerId + 1} · {PhaseName(move.Phase)} · {card}{target}";
    }

    private static string NoCardLabel(DecisionKind? phase) => phase switch
    {
        DecisionKind.CardPick => "Take a random card from hand",
        DecisionKind.Defend => "Decline the response",
        DecisionKind.SaveLife => "Decline rescue",
        _ => "Finish playing cards"
    };

    private static string PhaseName(DecisionKind phase) => phase switch
    {
        DecisionKind.Turn => "Play a card",
        DecisionKind.Defend => "Respond",
        DecisionKind.SaveLife => "Save last life",
        DecisionKind.StorePick => "Pick from the General Store",
        DecisionKind.Discard => "Discard excess cards",
        DecisionKind.CardPick => "Choose a card",
        _ => phase.ToString()
    };

    private static string RoleName(PlayerRole role) => role == PlayerRole.Bandit ? "Outlaw" : role.ToString();

    private static string AgentTypeName(IAgent agent) => agent switch
    {
        AgentProfiller profiler => AgentTypeName(profiler.InnerAgent),
        PythonAgent => "Python (PPO)",
        DQNAgentNet => "NetDQN",
        TurboScriptedAgent => "TurboScripted",
        ScriptedAgent => "Scripted",
        RandomAgent => "Random",
        OllamaAgent => "Ollama",
        _ => agent.GetType().Name
    };

    private static string WinnerHeading(GameStepSnapshot snapshot) => snapshot.WinningRole switch
    {
        PlayerRole.Sheriff when snapshot.WinningPlayerIds.Count > 1 => "Sheriff team wins",
        PlayerRole.Sheriff => "Sheriff wins",
        PlayerRole.Bandit => "Outlaws win",
        PlayerRole.Renegade => "Renegade wins",
        _ => "Game finished"
    };
    private static string CardLabel(Card card) => $"{card.DisplayName} {RankAndSuit(card)}";

    private static string RankAndSuit(Card card)
    {
        string rank = card.Value switch
        {
            CardValue.Ace => "A", CardValue.King => "K", CardValue.Queen => "Q", CardValue.Jack => "J",
            _ => ((int)card.Value + 2).ToString()
        };
        string suit = card.Suit switch
        {
            CardSuit.Hearts => "♥", CardSuit.Diamonds => "♦", CardSuit.Clubs => "♣", _ => "♠"
        };
        return rank + suit;
    }
}
