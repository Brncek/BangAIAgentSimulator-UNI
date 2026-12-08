using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace BangSimulatorGui;

public enum HelpTopicId
{
    None,
    GettingStarted, BatchSetup, PlayersAndAgents, AdvancedSettings, ResultsOverview, RuleChecks, RunLog, DashboardExport,
    RunDataBrowser, RunDataExport,
    InspectorControls, InspectorPlayers, InspectorCards, InspectorDecisions, InspectorHistory, InspectorNewGame,
    StatisticsCollection, StatisticsEditor, StatisticsSources, StatisticsFilters, StatisticsResults, StatisticsFiles
}

public partial class HelpWindow : Window
{
    public static readonly DependencyProperty TopicProperty = DependencyProperty.RegisterAttached(
        "Topic", typeof(HelpTopicId), typeof(HelpWindow),
        new FrameworkPropertyMetadata(HelpTopicId.None, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly RoutedUICommand OpenCommand = new("Help", nameof(OpenCommand), typeof(HelpWindow));

    static HelpWindow()
    {
        CommandManager.RegisterClassCommandBinding(typeof(Window), new CommandBinding(OpenCommand, OpenHelp, CanOpenHelp));
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OpenHelpOnF1));
    }

    public static HelpTopicId GetTopic(DependencyObject element) => (HelpTopicId)element.GetValue(TopicProperty);
    public static void SetTopic(DependencyObject element, HelpTopicId value) => element.SetValue(TopicProperty, value);

    private HelpWindow(HelpTopicId topic)
    {
        InitializeComponent();
        var view = new ListCollectionView(Topics);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HelpTopic.Area)));
        TopicsList.ItemsSource = view;
        TopicsList.SelectedItem = Topics.First(item => item.Id == topic);
    }

    private static void CanOpenHelp(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = sender is Window owner && GetTopic(owner) != HelpTopicId.None;
        e.Handled = true;
    }

    private static void OpenHelp(object sender, ExecutedRoutedEventArgs e)
    {
        if (sender is not Window owner || GetTopic(owner) == HelpTopicId.None) return;
        e.Handled = true;
        var topic = e.Parameter is HelpTopicId selected && selected != HelpTopicId.None ? selected : GetTopic(owner);
        ShowHelp(owner, topic);
    }

    private static void OpenHelpOnF1(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F1 || e.IsRepeat || sender is not Window owner || GetTopic(owner) == HelpTopicId.None) return;
        e.Handled = true;
        var topic = e.OriginalSource is DependencyObject source ? GetTopic(source) : HelpTopicId.None;
        ShowHelp(owner, topic == HelpTopicId.None ? GetTopic(owner) : topic);
    }

    private static void ShowHelp(Window owner, HelpTopicId topic) =>
        new HelpWindow(topic) { Owner = owner }.ShowDialog();

    private void Help_Loaded(object sender, RoutedEventArgs e)
    {
        TopicsList.ScrollIntoView(TopicsList.SelectedItem);
        TopicsList.Focus();
    }

    private void Topics_Changed(object sender, SelectionChangedEventArgs e) => ArticleScroll?.ScrollToTop();

    private sealed record HelpSection(string Heading, string Body);
    private sealed record HelpTopic(HelpTopicId Id, string Area, string Title, params HelpSection[] Sections);

    private const string Dashboard = "Dashboard";
    private const string Inspector = "Game Inspector";
    private const string Statistics = "Statistics templates";

    private static readonly HelpTopic[] Topics =
    [
        new(HelpTopicId.GettingStarted, Dashboard, "Getting started",
            new("Run your first batch", "Use the preselected player setup, set Games per run to 100 and click Start batch. When it finishes, open Overview for win rates and Rule checks to see which rules were exercised."),
            new("Watch one game", "Click Open game inspector to see the opening deal. Step through decisions to see which cards are offered and how agents respond."),
            new("Build a report", "Open Statistics templates after a batch and click Calculate all to run the examples. Select a template to open its table or chart.")),
        new(HelpTopicId.BatchSetup, Dashboard, "Batch controls and settings",
            new("Set the run size", "Games per run controls how many games Start batch runs or Continue adds. The progress bar shows completed games and the current target."),
            new("Choose a seed and an average window", "Enter a seed such as 42 to repeat the simulator's random sequence with the same setup. Use −1 for a fresh seed. A moving average window of 100 smooths the charts across up to 100 games or recorded rewards."),
            new("Stop, continue or start over", "Stop lets the current game finish. Continue keeps the active agents and adds games to the batch. New setup clears the dashboard and unlocks the player roster for a new run.")),
        new(HelpTopicId.PlayersAndAgents, Dashboard, "Players and agent types",
            new("Choose roles", "Select one Sheriff and one Renegade. Use two Outlaws for four or five players, and three Outlaws for six or seven. Add one Deputy for five or six players, or two Deputies for seven. The setup menu calls Outlaws Bandits. Choose NONE to leave a slot empty."),
            new("Choose how players decide", "Random picks among available actions. Scripted and TurboScripted use built-in rules. Python uses the PPO agent and NetDQN uses the .NET DQN agent."),
            new("Evaluate or train a learning agent", "Set Load path to reuse a checkpoint. Turn on Evaluation to run the policy without training. For training, turn Evaluation off and set Save path if you want the agent to save checkpoints."),
            new("Open the Python console", "Leave Py agent ID at its default for the bundled PPO agent. Turn on Py terminal to open a console for the Python process."),
            new("Find the same player after a shuffle", "Each game shuffles seats while the role and agent stay with the player. Use the player ID, such as P2, when comparing results across games.")),
        new(HelpTopicId.AdvancedSettings, Dashboard, "Verification, Barrel and memory",
            new("Verify rules during play", "Turn on Verify game rules and PPO before starting or continuing a batch. The Rule checks tab shows how often each condition was checked and reports any violations it observed."),
            new("Choose how Barrel is used", "With Use Barrel automatically enabled, the engine attempts the Barrel check for an applicable attack. When disabled, the agent can choose Barrel among the offered responses."),
            new("Configure card memory", "Agent memory size controls how many recent card entries are retained. Use 0 for an empty memory. Agent memory limit reserves slots in the encoded state and must be at least as large as the memory size. For a loaded model, match the memory limit used during training."),
            new("Measure agent time", "Enable Profile agent timing before starting a new batch to include the time spent choosing actions in the Run log.")),
        new(HelpTopicId.ResultsOverview, Dashboard, "Results overview",
            new("Read the batch summary", "The four cards at the top show games played and the win rate for the Sheriff team, Outlaws and Renegade. Deputy wins are included in the Sheriff team."),
            new("Read each chart's scope", "The hand-size chart uses living players' hands sampled at the beginning of each turn. The Deputy chart counts BANG! cards aimed at the Sheriff per game. Charts labelled last round use the final game of the batch."),
            new("Compare more groups", "Use Statistics templates for comparisons by player ID, role, agent type or seat, or to aggregate across several games.")),
        new(HelpTopicId.RuleChecks, Dashboard, "Rule checks and PPO",
            new("Read the counts", "Cases (Prípady) counts situations that were checked. Violations (Porušenia) counts failures among those cases. A status of Neoverené means the batch supplied no cases for that rule."),
            new("Investigate a violation", "Read the first violation column for the game, turn and diagnostic detail. For example, the Sheriff death check compares the death turn with the turn when the game ended."),
            new("Check PPO evaluation", "Run a Python PPO agent with Evaluation and verification enabled. Read the number of evaluation checks and training buffer writes. The GAE rows check continuing and terminal transitions during training, so they can be unverified in evaluation-only batches.")),
        new(HelpTopicId.RunLog, Dashboard, "Run log",
            new("Find what happened during a run", "Open Run log to read game summaries, elapsed time and messages from agents. If a batch fails, start with the newest error. Python agent startup and checkpoint messages can also appear here."),
            new("Keep or clear log text", "Save log writes the displayed messages to a text file. Clear log clears the messages shown in this tab.")),
        new(HelpTopicId.DashboardExport, Dashboard, "Setup, results and chart files",
            new("Reuse a run configuration", "Export setup saves the game settings and player roster to a JSON file. Import setup loads those settings into an editable dashboard setup."),
            new("Browse the recorded data", "After a run, click Browse run data in Results to inspect and export the available game data. Use Save charts to export the graphs, or Save on an individual graph."),
            new("Reuse a report definition", "Open Statistics templates and use Save all to JSON to export a collection of saved template definitions. Open that collection in the Statistics templates window.")),
        new(HelpTopicId.RunDataBrowser, Dashboard, "Browse the recorded data",
            new("Read across the batch", "Summary shows outcomes, game lengths and player comparisons. Run setup keeps the settings for each start or continue segment. Rule checks shows cases and violations across the batch."),
            new("Inspect a game", "In Games, choose a row or enter a game number. Open the detail tabs to see its seats, life snapshots, BANG! counts, retained card memory and checks. The card memory tab shows the most recent entry first."),
            new("Inspect agent data and logs", "Agent rewards shows the values in the order each agent recorded them. Run log shows the captured terminal messages in chronological order.")),
        new(HelpTopicId.RunDataExport, Dashboard, "Full JSON and LLM report",
            new("Export all recorded results", "Export full JSON includes every completed game, its available records, the run settings and batch summaries."),
            new("Prepare a report for an LLM", "Select a game in the browser to include it in the report. Export for LLM includes the full batch summary, rule coverage and a small set of game examples. The report explains what each field measures and where the evidence is limited."),
            new("Include relevant terminal output", "Use Include run log in exports to add the captured messages. The LLM report includes the most recent messages and marks any omitted data.")),
        new(HelpTopicId.InspectorControls, Inspector, "Step through a game",
            new("Inspect the opening deal", "The inspector starts paused with the cards dealt to each player. The Sheriff takes the first turn."),
            new("Choose a step size", "Next decision (Space) advances one agent decision, such as a card play, defence or discard. Next turn (Right Arrow) runs through the remaining decisions until the following turn or the game ends."),
            new("Run and pause", "Click Run to play continuously and Pause to stop at the next decision. Pause before opening Help if you want the inspector to stay on the same board."),
            new("Example", "Click Next decision to see the Sheriff's first options after drawing. Keep stepping after a BANG! to inspect the defending player's available response.")),
        new(HelpTopicId.InspectorPlayers, Inspector, "Players, seats and agent types",
            new("Read the roster", "Each entry shows the player ID, role, agent type and current life points. Seat is the player's position in this game. Choosing marks the agent whose decision is pending."),
            new("Follow or select a player", "Follow decision player shows the agent currently choosing. Click another player to keep their cards visible while you step. Turn Follow decision player back on to follow the action again.")),
        new(HelpTopicId.InspectorCards, Inspector, "Hands, cards in play and piles",
            new("Inspect a player's cards", "Select a player on the left. Hand shows that player's private cards. In play shows the cards on the table owned by that player. Each card label shows its name, rank and suit."),
            new("Check the draw and discard piles", "The right panel shows the number of cards in each pile and the top discard when one exists."),
            new("Example", "Select a player and look under In play to check who owns a Barrel, a weapon or another blue card.")),
        new(HelpTopicId.InspectorDecisions, Inspector, "Available actions and targets",
            new("Read the current decision", "The heading names the responding player and the decision type. The detail identifies whose turn it is and, when applicable, the card and player that prompted the response."),
            new("Read action targets", "Available actions lists choices the engine offers to the agent. An arrow points to the player IDs that may be targeted. The configured agent chooses when you advance."),
            new("Example", "During a Duel, look for a BANG! or the choice to decline the response before stepping.")),
        new(HelpTopicId.InspectorHistory, Inspector, "Decision history",
            new("Read a history entry", "Read the decision number, player ID, decision type, chosen action and target where applicable. The inspector keeps the latest decisions in the list."),
            new("Trace a response", "Find the attacking card, then look at the following decisions for a response or a declined defence. Use the player IDs to match history entries to the roster.")),
        new(HelpTopicId.InspectorNewGame, Inspector, "Winners and a new game",
            new("Read the final board", "At the end, the right panel names the winning team and its players. Winners are also highlighted in the roster. Select any player to inspect their final cards."),
            new("Replay with the same agents", "Click New game to keep the roles and agents, shuffle seats and pause at a fresh opening deal."),
            new("Return to the batch", "When opened after a batch, the inspector borrows its agents in evaluation mode. Closing the inspector restores the configured batch modes. Inspection games are separate from the batch statistics.")),
        new(HelpTopicId.StatisticsCollection, Statistics, "Create and organize templates",
            new("Start from an example", "Select a built-in template and click Render template after a batch. Use Duplicate to create a copy you can customize. Use New to start with a game-length template."),
            new("Test a change", "Edit the copy and click Render template to preview the draft. Save changes applies the draft to the collection. Revert changes restores the saved version, including filters."),
            new("Switch between templates", "Drafts stay available while the window is open. Calculate all uses the saved templates. Select one from the collection to see its results after calculation.")),
        new(HelpTopicId.StatisticsEditor, Statistics, "Metrics, grouping and calculations",
            new("Choose what to measure", "Pick a data source, then choose a metric and calculation. For example, choose Games, Turn count and Mean to measure average game length. Row count counts the records that pass the filters."),
            new("Choose how to split the result", "Group by defines table groups or the horizontal chart axis. Split by creates separate chart series or heatmap rows. Use Game block with Games per block to compare periods such as 100 games at a time."),
            new("Choose the right average", "Mean gives each matching row an equal weight. Weighted mean uses the sample count when the metric provides it. For Average cards in hand, weighted mean gives each sampled hand equal weight.")),
        new(HelpTopicId.StatisticsSources, Statistics, "Choose a data source",
            new("Games and players", "Games has one row per completed game and includes its result, turn count and hand samples. Players by game has one row per player per game, with their role, agent, seat, final life points and win status."),
            new("Life, attacks and rule checks", "Life points by turn includes the opening state and a sample after each turn. BANG! plays between players has one row per attacker and target pair per game, including zero counts. Rule and PPO checks includes rows for checks with recorded cases."),
            new("Card memory and rewards", "Card memory shows the entries retained at the end of each game, based on the configured memory size. Agent rewards uses each agent's recorded reward sequence and labels it by reward index.")),
        new(HelpTopicId.StatisticsFilters, Statistics, "Filter records",
            new("Add a condition", "Choose a field, condition and value, then click Add filter. Every added filter must match. Select a filter in the list and click Remove filter to undo that condition in the draft."),
            new("Example range", "To include games 101 through 200, add Game number At least 101 and Game number At most 200."),
            new("Example role and missing data", "For attacks by Deputies against the Sheriff, use BANG! plays between players and add Player role Equals Deputy plus Target role Equals Sheriff. Use Has a value or Is missing for fields that can be absent, such as Sheriff death turn.")),
        new(HelpTopicId.StatisticsResults, Statistics, "Tables, charts and heatmaps",
            new("Choose and render a view", "Choose Table, Line chart, Bar chart or Heatmap and click Render template. The Table tab is also available for charts. Calculate all precomputes the saved collection."),
            new("Read the table", "Rows counts the matching records used in the calculation. Games counts the distinct games behind those records where game numbers are available. Sample weight shows the total weight for a weighted mean."),
            new("Example heatmap", "Choose BANG! plays between players and Sum. Group by Target player, split by Player and choose Heatmap. Read each cell as the number of BANG! cards played by the row's player against the column's target."),
            new("When the chart is too dense", "Use the Table tab to see the full result, then narrow the chart with a filter or larger game blocks.")),
        new(HelpTopicId.StatisticsFiles, Statistics, "Save and load template JSON",
            new("Save the collection", "Click Save changes on each draft you want to keep. Save all to JSON writes the saved definitions for the whole collection to one file."),
            new("Load and render", "Click Load JSON and choose a saved collection. Loading replaces the current collection. If a batch has already finished in this simulator session, click Calculate all or Render template to use those results."),
            new("Reuse the same report later", "Keep the JSON file as a reusable report definition. In a new simulator session, run a batch and then apply the collection to its results. For a copy of the game data itself, use Browse run data on the dashboard."))
    ];
}
