using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BangSimulatorLib.Game;
using BangSimulatorLib.Statistics;

namespace BangSimulatorGui;

internal sealed record RunAgent(string Player, string Role, string Agent, bool? Evaluation,
    int? PythonAgentId, bool LoadsCheckpoint, bool SavesCheckpoints);

internal sealed record RunSegment(int Segment, int FirstGameNumber, int RequestedGames, int CompletedGames,
    int Seed, int MovingAverageWindow, int CardMemorySize, int CardMemoryLimit, bool VerifyRulesAndPpo,
    bool AutomaticBarrel, bool ProfileAgentTiming, RunAgent[] Players)
{
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset FinishedUtc { get; init; }
    public string Outcome { get; init; } = "";
    public double ElapsedSeconds { get; init; }
    public double? AgentSeconds { get; init; }
    public int? LastGameNumber => CompletedGames == 0 ? null : FirstGameNumber + CompletedGames - 1;
    public string GameRange => LastGameNumber is int last ? $"{FirstGameNumber}–{last}" : "—";
    public string? Error { get; init; }
}

internal sealed record RunLogMessage(int Segment, DateTimeOffset TimeUtc, string Message);
internal sealed record RunLogSnapshot(RunLogMessage[] Messages, int DroppedMessages);

internal sealed class BatchLog
{
    private const int Capacity = 1000;
    private readonly Queue<RunLogMessage> messages = new();
    private readonly object gate = new();
    private int? segment;
    private int dropped;

    public void Begin(int number, bool reset = false)
    {
        lock (gate)
        {
            if (reset)
            {
                messages.Clear();
                dropped = 0;
            }
            segment = number;
        }
    }

    public void Add(string text)
    {
        lock (gate)
        {
            if (segment is not int number) return;
            if (messages.Count == Capacity)
            {
                messages.Dequeue();
                dropped++;
            }
            messages.Enqueue(new(number, DateTimeOffset.UtcNow, text));
        }
    }

    public RunLogSnapshot End()
    {
        lock (gate)
        {
            segment = null;
            return new(messages.ToArray(), dropped);
        }
    }
}

internal sealed record RunRecord(GameResoult[] Games, RunSegment[] Segments, StatPlayer[] Rewards,
    int? RewardsCapturedThroughGame, RunLogSnapshot Log)
{
    public Func<int, GameResoult>? Detail { get; init; }
    public int[]? LifeSnapshotCounts { get; init; }
    public int[]? MemoryEntryCounts { get; init; }
}

internal sealed record Coverage(long Cases, long Violations, int? FirstGame, int? FirstTurn, string? FirstViolation)
{
    public string Status => Cases == 0 ? "Unverified" : Violations > 0 ? "Violation" : "Passed";
}

internal sealed record CheckCoverage(string Check, Coverage Result);
internal sealed record WinShare(string Team, int Wins, double? Percent);
internal sealed record MetricRange(int Minimum, double Median, double Mean, int Maximum);
internal sealed record RunTotals(int Games, WinShare[] Wins, MetricRange? Turns, long HandCardTotal, long HandSamples,
    double? MeanHandSize, int GamesWithDeputy, long DeputyBangsAtSheriff, int GamesWithDeputyBangsAtSheriff,
    int SheriffDeaths, int GamesEndedOnSheriffDeathTurn, int VerifiedGames, long LifeSnapshots,
    long RetainedCardEntries, long PpoEvaluationChecks, long? PpoEvaluationBufferWrites);
internal sealed record SegmentSummary(int Segment, RunTotals Totals);

internal sealed record GameRow(int Number, int Segment, string Winner, int Turns, int? SheriffDeathTurn,
    double? MeanHandSize, long Violations, bool VerificationEnabled);
internal sealed record GamePlayerRow(string Player, string Role, string Agent, int? Seat, bool Winner, int? StartingLife,
    int? FinalLife, int BangsPlayed, int BangsTargetedAtPlayer);
internal sealed record MemoryRow(int NewestFirstIndex, string Card, string CardType, string Rank, string Suit, string Color,
    string? Actor, string? Target, int RawTargetId);
internal sealed record LifeSample(int TurnsCompleted, int[] LifePointsByPlayer);
internal sealed record RewardRow(string Player, string Role, string Agent, int Samples, double? Mean);
internal sealed record RewardSeries(string Player, float?[] Rewards);
internal sealed record PlayerComparison(string Player, string Role, string Agent, int Games, int Wins, int Survived,
    double? WinRatePercent, double? SurvivalRatePercent, long BangsPlayed, long BangsTargetedAtPlayer,
    int[] GamesBySeat);

internal sealed class RunDataReport
{
    private const int LlmGameLimit = 8;
    private const int LlmLifeLimit = 64;
    private const int LlmMemoryLimit = 35;
    private const int LlmLogLimit = 80;
    private const int LlmLogMessageLength = 1000;
    private readonly RunRecord record;
    private readonly RunAgent[] roster;
    private readonly object detailGate = new();
    private (int Number, GameResoult Game)? detail;

    public RunDataReport(RunRecord record)
    {
        this.record = record;
        roster = record.Segments.First().Players;
        Games = record.Segments.SelectMany(segment => Enumerable.Range(segment.FirstGameNumber, segment.CompletedGames)
            .Select(number => BuildGameRow(number, segment.Segment, record.Games[number - 1]))).ToArray();
        Checks = Enum.GetValues<RuleCheck>().Select(check => new CheckCoverage(check.ToString(), TotalCoverage(check))).ToArray();
        Totals = BuildTotals(record.Games, 0);
        SegmentSummaries = record.Segments.Select(segment => new SegmentSummary(segment.Segment,
            BuildTotals(new ArraySegment<GameResoult>(record.Games, segment.FirstGameNumber - 1, segment.CompletedGames),
                segment.FirstGameNumber - 1))).ToArray();
        Comparisons = roster.Select((player, index) => ComparePlayer(player, index)).ToArray();
        Rewards = roster.Select(player =>
        {
            var history = RewardsFor(player.Player);
            var finite = history.Where(float.IsFinite).Select(value => (double?)value);
            return new RewardRow(player.Player, player.Role, player.Agent, history.Length,
                finite.Average());
        }).ToArray();
    }

    public GameRow[] Games { get; }
    public RunSegment[] Segments => record.Segments;
    public RunLogSnapshot Log => record.Log;
    public RunTotals Totals { get; }
    public SegmentSummary[] SegmentSummaries { get; }
    public CheckCoverage[] Checks { get; }
    public PlayerComparison[] Comparisons { get; }
    public RewardRow[] Rewards { get; }
    public int? RewardsCapturedThroughGame => record.RewardsCapturedThroughGame;
    public string[] PlayerOrder => roster.Select(player => player.Player).ToArray();

    public static string PlayerCode(int id) => $"P{id + 1}";
    public static string RoleName(PlayerRole role) => role == PlayerRole.Bandit ? "Outlaw" : role.ToString();

    public GameResoult RawGame(int number)
    {
        if (record.Detail == null) return record.Games[number - 1];
        lock (detailGate)
        {
            if (detail is { } cached && cached.Number == number) return cached.Game;
            var game = record.Detail(number);
            detail = (number, game);
            return game;
        }
    }

    public float[] RewardsFor(string player) =>
        record.Rewards.FirstOrDefault(agent => PlayerCode(agent.Id) == player)?.Rewards ?? [];

    public GamePlayerRow[] PlayersFor(int gameNumber)
    {
        var game = RawGame(gameNumber);
        return roster.Select((player, index) =>
        {
            int seat = Array.IndexOf(game.SeatOrder, index);
            return new GamePlayerRow(player.Player, player.Role, player.Agent, seat < 0 ? null : seat + 1,
                game.WinningPlayers.Any(winner => winner.Id == index), game.LivesData.FirstOrDefault()?.ElementAtOrDefault(index),
                game.LivesData.LastOrDefault()?.ElementAtOrDefault(index), SumBangs(game, index, outbound: true),
                SumBangs(game, index, outbound: false));
        }).ToArray();
    }

    public IEnumerable<LifeSample> LifeFor(int gameNumber, bool limited = false)
    {
        var game = RawGame(gameNumber);
        var indices = limited ? SampleLife(game) : Enumerable.Range(0, game.LivesData.Count);
        return indices.Select(index => new LifeSample(index, game.LivesData[index]));
    }

    public IEnumerable<MemoryRow> MemoryFor(int gameNumber, bool limited = false)
    {
        var entries = RawGame(gameNumber).LastRoundmemory;
        return entries.Take(limited ? LlmMemoryLimit : entries.Length).Select((entry, index) => new MemoryRow(index + 1,
            entry.plaied.DisplayName, entry.plaied.Type.ToString(), entry.plaied.Value.ToString(), entry.plaied.Suit.ToString(), entry.plaied.Color.ToString(),
            entry.pId < 0 ? null : PlayerCode(entry.pId), entry.targetId < 0 ? null : PlayerCode(entry.targetId), entry.targetId));
    }

    public CheckCoverage[] ChecksFor(int gameNumber) => RawGame(gameNumber).Verification.Checks
        .OrderBy(item => item.Key)
        .Select(item => new CheckCoverage(item.Key.ToString(), new Coverage(item.Value.Cases, item.Value.Violations,
            item.Value.FirstFailure == null ? null : gameNumber, item.Value.FirstFailureTurn, item.Value.FirstFailure))).ToArray();

    private static double? Percent(long numerator, long count) => count == 0 ? null : 100.0 * numerator / count;
    private static double? HandAverage(GameResoult game) => game.HandCardSamples == 0
        ? null : game.HandCardTotal / (double)game.HandCardSamples;

    private static GameRow BuildGameRow(int number, int segment, GameResoult game) =>
        new(number, segment, RoleName(game.WinningRole), game.Turns, game.SheriffDeathTurn, HandAverage(game),
            game.Verification.Checks.Values.Sum(check => check.Violations), game.Verification.Enabled);

    private RunTotals BuildTotals(IReadOnlyList<GameResoult> games, int offset)
    {
        var behavior = StatisticsEngine.VerificationStats(games);
        int[] turns = games.Select(game => game.Turns).Order().ToArray();
        int count = turns.Length;
        var outcome = new[] { PlayerRole.Sheriff, PlayerRole.Bandit, PlayerRole.Renegade }.Select(role =>
        {
            int wins = games.Count(game => game.WinningRole == role);
            return new WinShare(RoleName(role), wins, Percent(wins, count));
        }).ToArray();
        long ppoChecks = games.Sum(game => game.Verification.Checks.TryGetValue(RuleCheck.PpoEvaluation, out var item) ? item.Cases : 0);
        return new(count, outcome,
            count == 0 ? null : new(turns[0], ((double)turns[(count - 1) / 2] + turns[count / 2]) / 2,
                turns.Average(), turns[^1]),
            games.Sum(game => game.HandCardTotal), behavior.HandSamples, behavior.AverageHandSize,
            behavior.GamesWithDeputy, behavior.DeputyBangsAtSheriff,
            games.Count(game => game.HasDeputy && game.DeputyBangsAtSheriff > 0),
            behavior.SheriffDeaths, behavior.EndedOnSheriffDeath, games.Count(game => game.Verification.Enabled),
            record.LifeSnapshotCounts?.Skip(offset).Take(count).Sum(value => (long)value) ?? games.Sum(game => (long)game.LivesData.Count),
            record.MemoryEntryCounts?.Skip(offset).Take(count).Sum(value => (long)value) ?? games.Sum(game => (long)game.LastRoundmemory.Length),
            ppoChecks, ppoChecks == 0 ? null : games.Sum(game => game.Verification.PpoEvaluationWrites));
    }

    private Coverage TotalCoverage(RuleCheck check)
    {
        long cases = 0;
        long violations = 0;
        int? firstGame = null, firstTurn = null;
        string? failure = null;
        for (int i = 0; i < record.Games.Length; i++)
        {
            if (!record.Games[i].Verification.Checks.TryGetValue(check, out var item)) continue;
            cases += item.Cases;
            violations += item.Violations;
            if (firstGame == null && item.Violations > 0)
            {
                firstGame = i + 1;
                firstTurn = item.FirstFailureTurn;
                failure = item.FirstFailure;
            }
        }
        return new(cases, violations, firstGame, firstTurn, failure);
    }

    private PlayerComparison ComparePlayer(RunAgent player, int index)
    {
        int wins = 0, survived = 0;
        long played = 0, targeted = 0;
        int[] seats = new int[roster.Length];
        foreach (var game in record.Games)
        {
            if (game.WinningPlayers.Any(winner => winner.Id == index)) wins++;
            if (game.LivesData.LastOrDefault()?.ElementAtOrDefault(index) > 0) survived++;
            played += SumBangs(game, index, outbound: true);
            targeted += SumBangs(game, index, outbound: false);
            int seat = Array.IndexOf(game.SeatOrder, index);
            if (seat >= 0) seats[seat]++;
        }
        int games = record.Games.Length;
        return new(player.Player, player.Role, player.Agent, games, wins, survived,
            Percent(wins, games), Percent(survived, games), played, targeted, seats);
    }

    private static int SumBangs(GameResoult game, int index, bool outbound)
    {
        var matrix = game.PlayerToPlayerBang;
        if (index >= matrix.GetLength(outbound ? 0 : 1)) return 0;
        int sum = 0;
        for (int i = 0; i < matrix.GetLength(outbound ? 1 : 0); i++)
            sum += outbound ? matrix[index, i] : matrix[i, index];
        return sum;
    }

    private static IEnumerable<int> SampleLife(GameResoult game)
    {
        int count = game.LivesData.Count;
        if (count <= LlmLifeLimit) return Enumerable.Range(0, count);
        int last = count - 1;
        var turns = new SortedSet<int> { 0, last };
        if (game.SheriffDeathTurn is int death)
            for (int i = Math.Max(0, death - 1); i <= Math.Min(last, death + 1); i++) turns.Add(i);
        int distributed = LlmLifeLimit - turns.Count;
        for (int i = 1; i <= distributed; i++)
            turns.Add((int)((long)last * i / (distributed + 1)));
        return turns;
    }

    private Dictionary<int, List<string>> EvidenceGames(int? selected)
    {
        Dictionary<int, List<string>> evidence = [];
        if (selected is int focus && focus >= 1 && focus <= Games.Length) Add(focus, "Selected in the browser");
        foreach (var check in Checks.Where(check => check.Result.FirstGame != null)
                     .OrderByDescending(check => check.Result.Violations))
            Add(check.Result.FirstGame!.Value, $"First {check.Check} violation");
        foreach (var group in Games.GroupBy(game => game.Winner))
            Add(group.First().Number, $"Example {group.Key} win");
        if (Games.Length > 0)
        {
            Add(Games.MinBy(game => game.Turns)!.Number, "Shortest game");
            Add(Games.MaxBy(game => game.Turns)!.Number, "Longest game");
            Add(Games[^1].Number, "Last completed game");
        }
        return evidence;

        void Add(int number, string reason)
        {
            if (evidence.TryGetValue(number, out var reasons)) reasons.Add(reason);
            else if (evidence.Count < LlmGameLimit) evidence.Add(number, [reason]);
        }
    }

    private object GameExport(GameRow row, bool limited, List<string>? reasons = null)
    {
        int number = row.Number;
        var game = RawGame(number);
        var matrix = game.PlayerToPlayerBang;
        var memory = MemoryFor(number, limited).ToArray();
        var life = LifeFor(number, limited).ToArray();
        return new
        {
            gameNumber = number, row.Segment, selectionReasons = reasons, winningTeam = row.Winner,
            winningPlayers = game.WinningPlayers.Select(player => PlayerCode(player.Id)),
            turns = game.Turns, game.SheriffDeathTurn, game.HasDeputy, game.DeputyBangsAtSheriff,
            seatsClockwise = game.SeatOrder.Select(PlayerCode),
            handSize = new { totalCards = game.HandCardTotal, samples = game.HandCardSamples, mean = HandAverage(game) },
            players = PlayersFor(number),
            lifeTimeline = new { totalSamples = game.LivesData.Count, includedSamples = life.Length, samples = life },
            bangCountsByAttackerAndTarget = Enumerable.Range(0, matrix.GetLength(0)).Select(source =>
                Enumerable.Range(0, matrix.GetLength(1)).Select(target => matrix[source, target]).ToArray()).ToArray(),
            cardMemory = new { totalEntries = game.LastRoundmemory.Length, includedEntries = memory.Length, newestFirst = memory },
            verification = new
            {
                enabled = game.Verification.Enabled,
                ppoEvaluationBufferWrites = game.Verification.Checks.ContainsKey(RuleCheck.PpoEvaluation)
                    ? (long?)game.Verification.PpoEvaluationWrites : null,
                checks = ChecksFor(number)
            }
        };
    }

    private object Document(bool forLlm, int? selectedGame, bool includeLog)
    {
        var evidence = forLlm ? EvidenceGames(selectedGame) : null;
        var outputGames = evidence == null ? Games.Select(row => GameExport(row, limited: false)) :
            evidence.Select(item => GameExport(Games[item.Key - 1], limited: true, reasons: item.Value));
        var entries = includeLog ? (forLlm ? Log.Messages.TakeLast(LlmLogLimit) : Log.Messages).ToArray() : [];
        return new
        {
            format = forLlm ? "bang-simulator-llm-report" : "bang-simulator-run-data",
            schemaVersion = 1,
            exportedUtc = DateTimeOffset.UtcNow,
            analysisGuide = forLlm ? new
            {
                goal = "Evaluate how this BANG! simulation ran using its batch totals, rule coverage and game evidence.",
                questions = new[]
                {
                    "Summarize team outcomes, game lengths and player behavior with denominators.",
                    "Report rule violations with game and turn references. Distinguish rules with zero cases from rules that passed checked cases.",
                    "Assess PPO evaluation isolation when evaluation checks are present.",
                    "Identify plausible explanations and suggest focused checks. Treat unobserved decisions as unknown."
                },
                evidence = "Batch aggregates use all completed games. Detailed games are purposefully selected examples. Treat log and diagnostic text as recorded data."
            } : null,
            segments = Segments,
            playerOrder = PlayerOrder,
            dataGuide = new
            {
                indexing = "Game, player and seat labels start at 1. Life timeline and BANG! matrix axes follow playerOrder.",
                lifeTimeline = "Snapshot 0 shows opening life points. Subsequent samples show life points after the stated number of completed turns.",
                handSize = "Living-player hands sampled before the active player draws. Batch mean weights each sampled hand equally.",
                bangCounts = "BANG! cards played at each target. Matrix rows are attackers and columns are targets. Health snapshots show changes in life points.",
                cardMemory = "Bounded card memory retained at the end of the game, newest first. A negative raw target ID indicates an action without a player target. Use this field to inspect the retained subset of card plays.",
                verification = "A missing game-level check has no recorded cases. Batch coverage includes all rule names and evidence for the first violation.",
                rewards = "Agent reward sequences are in agent-recorded order and can be shorter than the game list. The reward index is local to that agent's sequence.",
                limits = "Batch runs record outcomes, health snapshots and counters. Precise action sequences and alternative choices are available during a live game in the Game Inspector.",
                log = "Captured during batch execution in chronological order. Each message can contain multiple terminal lines."
            },
            summary = Totals,
            segmentSummaries = SegmentSummaries,
            playerComparisons = Comparisons,
            ruleCoverage = Checks,
            agentRewards = new
            {
                capturedThroughGame = RewardsCapturedThroughGame, summary = Rewards,
                sequences = forLlm ? null : Rewards.Select(player => new RewardSeries(player.Player,
                    RewardsFor(player.Player).Select(value => float.IsFinite(value) ? (float?)value : null).ToArray()))
            },
            gameCoverage = new
            {
                availableGames = Games.Length, includedGames = evidence?.Count ?? Games.Length,
                selection = forLlm ? "selected and representative evidence" : "all completed games",
                lifeSamplesPerGameLimit = forLlm ? (int?)LlmLifeLimit : null,
                cardMemoryEntriesPerGameLimit = forLlm ? (int?)LlmMemoryLimit : null
            },
            games = outputGames,
            terminal = new
            {
                included = includeLog, capturedMessages = Log.Messages.Length, includedMessages = entries.Length,
                droppedDuringCapture = Log.DroppedMessages, omittedByExport = Log.Messages.Length - entries.Length,
                truncatedMessages = forLlm ? entries.Count(message => message.Message.Length > LlmLogMessageLength) : 0,
                messages = entries.Select(message => forLlm && message.Message.Length > LlmLogMessageLength
                    ? message with { Message = message.Message[..LlmLogMessageLength] + "…" } : message)
            }
        };
    }

    public async Task WriteAsync(string path, bool forLlm, int? selectedGame, bool includeLog, CancellationToken token)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = !forLlm,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".bang-export-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await JsonSerializer.SerializeAsync(stream, Document(forLlm, selectedGame, includeLog), options, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
