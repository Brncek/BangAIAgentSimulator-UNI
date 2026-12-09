using System.Globalization;
using System.IO;
using System.Text;
using BangSimulatorLib.Game;

namespace BangSimulatorGui;

internal sealed record StatPlayer(int Id, PlayerRole Role, string Agent, bool RepresentsTeam, float[] Rewards)
{
    public string Name => $"P{Id + 1}";
}

internal sealed record StatisticsRun(IReadOnlyList<GameResoult> Games, StatPlayer[] Players);

internal readonly record struct StatRecord(int GameNumber, GameResoult? Game, int BlockSize)
{
    public StatPlayer? Player { get; init; }
    public StatPlayer? Target { get; init; }
    public int? Seat { get; init; }
    public int Index { get; init; }
    public double Amount { get; init; }
    public int TurnsAlive { get; init; }
    public int BangsFired { get; init; }
    public int BangsReceived { get; init; }
    public RuleCheck Check { get; init; }
    public RuleMeasurement? Rule { get; init; }
    public DeckMemory? Memory { get; init; }
    public StatSource Source { get; init; }
}

internal sealed record StatField(string Key, string Name, bool Numeric, Func<StatRecord, object?> Read,
    Func<StatRecord, double>? Weight = null);

internal readonly record struct StatKey(string Text, double? Number = null)
{
    public static StatKey From(object? value) => value switch
    {
        int i => new(i.ToString(CultureInfo.InvariantCulture), i),
        long i => new(i.ToString(CultureInfo.InvariantCulture), i),
        double d => new(d.ToString("G", CultureInfo.InvariantCulture), d),
        PlayerRole role => new(StatisticsTemplateData.RoleLabel(role)),
        _ => new(value?.ToString() ?? "No data")
    };
}

internal sealed record StatResultRow(StatKey Group, StatKey Series, double Value, long Samples,
    int Games, double Weight, string Evidence);

internal sealed record StatRowsPage(long Index, long TotalRows, StatField[] Columns, object?[][] Rows)
{
    public const int PageSize = 250;
    public long PageCount => Math.Max(1, (TotalRows + PageSize - 1) / PageSize);
}

internal static class StatisticsTemplateData
{
    private static StatField Num(string key, string name, Func<StatRecord, object?> read,
        Func<StatRecord, double>? weight = null) => new(key, name, true, read, weight);

    private static StatField Text(string key, string name, Func<StatRecord, object?> read) =>
        new(key, name, false, read);

    private static readonly StatField[] GameFields =
    [
        Num("game", "Game number", r => r.GameNumber),
        new("gameBlock", "Game block", false, r =>
        {
            long start = (r.GameNumber - 1L) / r.BlockSize * r.BlockSize + 1;
            return new StatKey($"{start}–{start + r.BlockSize - 1}", start);
        }),
        Text("winner", "Winning team", r => r.Game!.WinningRole),
        Num("turns", "Turn count", r => r.Game!.Turns),
        Num("handTotal", "Total cards in hand", r => r.Game!.HandCardTotal),
        Num("handSamples", "Hand samples", r => r.Game!.HandCardSamples),
        Num("handAverage", "Average cards in hand", r => r.Game!.HandCardSamples > 0
            ? r.Game.HandCardTotal / (double)r.Game.HandCardSamples : null, r => r.Game!.HandCardSamples),
        Num("hasDeputy", "Game with a Deputy (0/1)", r => r.Game!.HasDeputy ? 1 : 0),
        Num("deputyBangs", "Deputy BANG! plays targeting the Sheriff", r => r.Game!.HasDeputy ? r.Game.DeputyBangsAtSheriff : null),
        Num("sheriffDeath", "Sheriff death turn", r => r.Game!.SheriffDeathTurn),
        Num("endedOnDeath", "Game ended on the Sheriff's death turn (%)", r => r.Game!.SheriffDeathTurn is int death
            ? (death == r.Game.Turns ? 100 : 0) : null),
        Num("verified", "Verification enabled (0/1)", r => r.Game!.Verification.Enabled ? 1 : 0),
        Num("ppoWrites", "PPO buffer writes during evaluation", r =>
            r.Game!.Verification.Checks.ContainsKey(RuleCheck.PpoEvaluation) ? r.Game.Verification.PpoEvaluationWrites : null)
    ];

    private static readonly StatField[] PlayerFields =
    [
        Text("player", "Player", r => r.Player?.Name),
        Text("role", "Player role", r => r.Player?.Role),
        Text("agent", "Agent type", r => r.Player?.Agent),
        Text("team", "Player team", r => r.Player is { } p ? Team(p.Role) : null),
        Num("seat", "Player seat", r => r.Seat)
    ];

    private static readonly StatField[] TargetFields =
    [
        Text("target", "Target player", r => r.Target?.Name),
        Text("targetRole", "Target role", r => r.Target?.Role),
        Text("targetAgent", "Target agent type", r => r.Target?.Agent)
    ];

    private static readonly IReadOnlyDictionary<StatSource, StatField[]> Catalog = new Dictionary<StatSource, StatField[]>
    {
        [StatSource.Games] = GameFields,
        [StatSource.Players] = [.. GameFields, .. PlayerFields,
            Num("won", "Player win rate (%)", r => r.Game!.WinningPlayers.Any(p => p.Id == r.Player!.Id) ? 100 : 0),
            Num("teamRepresentative", "One representative per team (0/1)", r => r.Player!.RepresentsTeam ? 1 : 0),
            Num("finalLife", "Final life points", r => r.Amount),
            Num("survived", "Survival rate (%)", r => r.Amount > 0 ? 100 : 0),
            Num("turnsAlive", "Turns alive", r => r.TurnsAlive),
            Num("bangsFired", "BANG! cards played", r => r.BangsFired),
            Num("bangsReceived", "BANG! cards targeting the player", r => r.BangsReceived)],
        [StatSource.Life] = [.. GameFields, .. PlayerFields,
            Num("life", "Life points", r => r.Amount),
            Num("lifePercent", "Life points remaining (%)", r => r.Amount * 100 / (r.Player!.Role == PlayerRole.Sheriff ? 5 : 4)),
            Num("turnIndex", "Completed turns (0 = opening)", r => r.Index)],
        [StatSource.Bangs] = [.. GameFields, .. PlayerFields, .. TargetFields,
            Num("bangs", "BANG! plays per player pair", r => r.Amount)],
        [StatSource.Rules] = [.. GameFields,
            Text("check", "Rule check", r => r.Check.ToString()),
            Num("checks", "Cases checked", r => r.Rule!.Cases),
            Num("violations", "Violations", r => r.Rule!.Violations),
            Num("violationRate", "Violation rate (%)", r => 100.0 * r.Rule!.Violations / r.Rule.Cases, r => r.Rule!.Cases),
            Num("failureTurn", "First violation turn", r => r.Rule!.FirstFailureTurn),
            Text("failure", "First violation details", r => r.Rule!.FirstFailure)],
        [StatSource.CardMemory] = [.. GameFields, .. PlayerFields, .. TargetFields,
            Text("card", "Card name", r => r.Memory!.plaied.DisplayName),
            Text("suit", "Card suit", r => r.Memory!.plaied.Suit.ToString()),
            Text("rank", "Card rank", r => r.Memory!.plaied.Value.ToString()),
            Text("color", "Card color", r => r.Memory!.plaied.Color.ToString()),
            Num("memoryIndex", "Memory index (1 = newest)", r => r.Index)],
        [StatSource.Rewards] = [.. PlayerFields.Where(f => f.Key != "seat"),
            Num("reward", "Reward", r => r.Amount),
            Num("rewardIndex", "Agent reward index", r => r.Index)]
    };

    public static IReadOnlyList<StatField> Fields(StatSource source) => Catalog[source];
    private static readonly StatField SourceField = Text("source", "Source", record => SourceName(record.Source));

    public static string SourceName(StatSource source) => source switch
    {
        StatSource.Games => "Games", StatSource.Players => "Players by game", StatSource.Life => "Life points by turn",
        StatSource.Bangs => "BANG! plays between players", StatSource.Rules => "Rule and PPO checks",
        StatSource.CardMemory => "Card memory", StatSource.Rewards => "Agent rewards", _ => source.ToString()
    };

    private static IEnumerable<StatSource> SelectedSources(StatTemplate template) =>
        new[] { template.Source }.Concat(template.AdditionalSources).Distinct();

    public static IReadOnlyList<StatField> QueryFields(StatTemplate template) => template.Mode == StatMode.Summary
        ? Fields(template.Source)
        : new[] { SourceField }.Concat(SelectedSources(template).SelectMany(Fields)).DistinctBy(field => field.Key).ToArray();

    public static string[] DefaultColumns(StatTemplate template)
    {
        string[] columns = SelectedSources(template).SelectMany(source => source switch
        {
            StatSource.Games => new[] { "game", "winner", "turns", "sheriffDeath", "handAverage", "handSamples", "verified" },
            StatSource.Players => new[] { "game", "player", "role", "agent", "seat", "finalLife", "won", "bangsFired", "bangsReceived" },
            StatSource.Life => new[] { "game", "turnIndex", "player", "role", "life", "lifePercent" },
            StatSource.Bangs => new[] { "game", "player", "target", "bangs" },
            StatSource.Rules => new[] { "game", "check", "checks", "violations", "failureTurn", "failure" },
            StatSource.CardMemory => new[] { "game", "memoryIndex", "card", "player", "target", "suit", "rank" },
            _ => new[] { "player", "role", "agent", "rewardIndex", "reward" }
        }).Distinct().ToArray();
        return template.AdditionalSources.Length == 0 ? columns : ["source", .. columns];
    }

    public static PlayerRole Team(PlayerRole role) => role == PlayerRole.Deputy ? PlayerRole.Sheriff : role;

    public static string RoleLabel(PlayerRole role) => role == PlayerRole.Bandit ? "Outlaw" : role.ToString();

    // Version 1 collections may contain the original Slovak role labels in filters.
    private static string LegacyRoleLabel(PlayerRole role) => role switch
    {
        PlayerRole.Sheriff => "Šerif", PlayerRole.Deputy => "Pomocník",
        PlayerRole.Bandit => "Bandita", PlayerRole.Renegade => "Odpadlík", _ => role.ToString()
    };

    public static void Validate(StatTemplate? template)
    {
        if (template == null || string.IsNullOrWhiteSpace(template.Name) || template.Filters == null ||
            !Catalog.ContainsKey(template.Source) || template.AdditionalSources == null ||
            template.AdditionalSources.Any(source => !Catalog.ContainsKey(source)) ||
            !Enum.IsDefined(template.Mode) || !Enum.IsDefined(template.Operation) ||
            !Enum.IsDefined(template.View) || template.GamesPerBlock < 1)
            throw new InvalidDataException("A template needs a name, a valid data source, and a positive block size.");
        if (template.FirstGame is < 1 || template.LastGame is < 1 || template.FirstGame > template.LastGame)
            throw new InvalidDataException("Enter a positive game range with the first game before or equal to the last.");

        var fields = QueryFields(template);
        if (template.Mode == StatMode.Summary)
        {
            var metric = fields.FirstOrDefault(f => f.Key == template.Metric && f.Numeric);
            if (template.Operation != StatOperation.Count && metric == null)
                throw new InvalidDataException($"Choose a numeric field for '{template.Name}'.");
            if (template.Operation == StatOperation.WeightedAverage && metric?.Weight == null)
                throw new InvalidDataException($"The metric in '{template.Name}' has no sample weights.");
            if (!ValidGroup(template.GroupBy) || !ValidGroup(template.SeriesBy) ||
                template.GroupBy != "" && template.GroupBy == template.SeriesBy ||
                template.View == StatView.Heatmap && (template.GroupBy == "" || template.SeriesBy == ""))
                throw new InvalidDataException($"Check the grouping for '{template.Name}'. A heatmap needs two distinct axes.");
        }
        else if (template.Columns is { } columns &&
                 (columns.Length == 0 || columns.Distinct().Count() != columns.Length ||
                  columns.Any(column => !fields.Any(field => field.Key == column))))
            throw new InvalidDataException("Choose at least one available, distinct output column.");

        foreach (var filter in template.Filters)
            ValidateFilter(fields, filter);

        bool ValidGroup(string key) => key == "" || fields.Any(f => f.Key == key);
    }

    public static void ValidateFilter(IReadOnlyList<StatField> fields, StatFilter? filter)
    {
        var field = filter == null ? null : fields.FirstOrDefault(f => f.Key == filter.Field);
        if (field == null || filter!.Value == null || !Enum.IsDefined(filter.Comparison) ||
            filter.Comparison is StatComparison.AtLeast or StatComparison.AtMost && (!field.Numeric || !TryNumber(filter.Value, out _)) ||
            field.Numeric && filter.Comparison is StatComparison.Equal or StatComparison.NotEqual && !TryNumber(filter.Value, out _) ||
            filter.Comparison is not (StatComparison.Present or StatComparison.Missing) && string.IsNullOrWhiteSpace(filter.Value))
            throw new InvalidDataException("Choose a field and enter a value that matches the filter condition.");
    }

    public static StatResultRow[] Evaluate(StatisticsRun run, StatTemplate template, CancellationToken cancellationToken)
    {
        Validate(template);
        var fields = Fields(template.Source).ToDictionary(f => f.Key);
        var metric = template.Operation == StatOperation.Count ? null : fields[template.Metric];
        var group = fields.GetValueOrDefault(template.GroupBy);
        var series = fields.GetValueOrDefault(template.SeriesBy);
        var predicates = template.Filters.Select(f => Filter(fields[f.Field], f)).ToArray();
        var buckets = new Dictionary<(StatKey Group, StatKey Series), Aggregate>();
        foreach (var record in Records(run, template, template.Source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Matches(record, predicates)) continue;
            object? value = metric == null ? 1 : metric.Read(record);
            if (value == null) continue;

            var key = (Key(group, record, "Total"), Key(series, record, ""));
            if (!buckets.TryGetValue(key, out var bucket))
                buckets.Add(key, bucket = new Aggregate(template.Operation, template.Metric == "endedOnDeath"));
            double weight = metric?.Weight?.Invoke(record) ?? 1;
            bucket.Add(Convert.ToDouble(value, CultureInfo.InvariantCulture), weight, record);
        }
        return buckets.Select(kv => kv.Value.Result(kv.Key.Group, kv.Key.Series))
            .OrderBy(row => row.Group.Number).ThenBy(row => row.Group.Text)
            .ThenBy(row => row.Series.Number).ThenBy(row => row.Series.Text).ToArray();
    }

    private static StatField[] RowColumns(StatTemplate template)
    {
        var fields = QueryFields(template).ToDictionary(field => field.Key);
        return (template.Columns ?? DefaultColumns(template)).Select(key => fields[key]).ToArray();
    }

    private static IEnumerable<object?[]> RowValues(StatisticsRun run, StatTemplate template, StatField[] columns,
        long start, long? limit, CancellationToken token)
    {
        var fieldTypes = QueryFields(template).ToDictionary(field => field.Key);
        long matched = 0;
        foreach (var source in SelectedSources(template))
        {
            var available = Catalog[source].Append(SourceField).Select(field => field.Key).ToHashSet();
            var readers = columns.Select(column => available.Contains(column.Key) ? column.Read : null).ToArray();
            var predicates = template.Filters.Select(filter =>
            {
                var field = fieldTypes[filter.Field];
                return Filter(available.Contains(field.Key) ? field : field with { Read = _ => null }, filter);
            }).ToArray();
            foreach (var record in Records(run, template, source))
            {
                token.ThrowIfCancellationRequested();
                if (!Matches(record, predicates)) continue;
                if (matched++ < start) continue;
                if (limit is long count && matched > start + count) yield break;
                if (readers.Length == 0)
                {
                    yield return [];
                    continue;
                }
                yield return readers.Select(reader => reader?.Invoke(record) switch
                {
                    PlayerRole role => RoleLabel(role),
                    StatKey key => key.Text,
                    var value => value
                }).ToArray();
            }
        }
    }

    public static StatRowsPage ReadRowsPage(StatisticsRun run, StatTemplate template, long page, long? knownTotal,
        CancellationToken token)
    {
        Validate(template);
        var columns = RowColumns(template);
        long start = page * StatRowsPage.PageSize;
        var rows = new List<object?[]>(StatRowsPage.PageSize);
        long total = knownTotal ?? 0;
        if (knownTotal == null)
        {
            // Count the entire query while projecting values for this page only.
            foreach (var row in RowValues(run, template, [], 0, null, token))
                total++;
        }
        rows.AddRange(RowValues(run, template, columns, start, StatRowsPage.PageSize, token));
        return new(page, total, columns, rows.ToArray());
    }

    public static void WriteRowsCsv(StatisticsRun run, StatTemplate template, string path, CancellationToken token)
    {
        Validate(template);
        var columns = RowColumns(template);
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".bang-rows-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                writer.WriteLine(string.Join(",", columns.Select(column => Quote(column.Name))));
                foreach (var row in RowValues(run, template, columns, 0, null, token))
                    writer.WriteLine(string.Join(",", row.Select(value => Quote(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""))));
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static bool Matches(StatRecord record, Func<StatRecord, bool>[] predicates)
    {
        foreach (var predicate in predicates)
            if (!predicate(record)) return false;
        return true;
    }

    private static StatKey Key(StatField? field, StatRecord record, string fallback)
    {
        if (field == null) return new StatKey(fallback);
        var value = field.Read(record);
        return value is StatKey key ? key : StatKey.From(value);
    }

    private static Func<StatRecord, bool> Filter(StatField field, StatFilter filter)
    {
        var expected = filter.Value.Trim();
        TryNumber(expected, out var number);
        return record =>
        {
            object? value = field.Read(record);
            if (filter.Comparison == StatComparison.Present) return value != null;
            if (filter.Comparison == StatComparison.Missing) return value == null;
            if (value == null) return false;
            string text = value is StatKey key ? key.Text : StatKey.From(value).Text;
            string? legacyLabel = value is PlayerRole role ? LegacyRoleLabel(role) : null;
            return filter.Comparison switch
            {
                StatComparison.Equal => field.Numeric ? Convert.ToDouble(value) == number : MatchesText(),
                StatComparison.NotEqual => field.Numeric ? Convert.ToDouble(value) != number : !MatchesText(),
                StatComparison.Contains => text.Contains(expected, StringComparison.OrdinalIgnoreCase) ||
                    legacyLabel?.Contains(expected, StringComparison.OrdinalIgnoreCase) == true,
                StatComparison.AtLeast => Convert.ToDouble(value) >= number,
                StatComparison.AtMost => Convert.ToDouble(value) <= number,
                _ => false
            };

            bool MatchesText() => text.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
                legacyLabel?.Equals(expected, StringComparison.OrdinalIgnoreCase) == true;
        };
    }

    private static bool TryNumber(string value, out double result) =>
        (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) ||
         double.TryParse(value, NumberStyles.Float, CultureInfo.GetCultureInfo("sk-SK"), out result)) && double.IsFinite(result);

    private static IEnumerable<StatRecord> Records(StatisticsRun run, StatTemplate template, StatSource source)
    {
        int blockSize = template.GamesPerBlock;
        if (source == StatSource.Rewards)
        {
            if (template.FirstGame != null || template.LastGame != null) yield break;
            foreach (var player in run.Players)
                for (int i = 0; i < player.Rewards.Length; i++)
                    yield return new StatRecord(0, null, blockSize) { Source = source, Player = player, Index = i + 1, Amount = player.Rewards[i] };
            yield break;
        }

        int end = Math.Min(template.LastGame ?? run.Games.Count, run.Games.Count);
        for (int i = (template.FirstGame ?? 1) - 1; i < end; i++)
        {
            var game = run.Games[i];
            var record = new StatRecord(i + 1, game, blockSize) { Source = source };
            if (source == StatSource.Games)
            {
                yield return record;
                continue;
            }
            if (source == StatSource.Rules)
            {
                foreach (var check in game.Verification.Checks)
                    yield return record with { Check = check.Key, Rule = check.Value };
                continue;
            }
            if (source == StatSource.CardMemory)
            {
                for (int index = 0; index < game.LastRoundmemory.Length; index++)
                {
                    var memory = game.LastRoundmemory[index];
                    var player = run.Players.ElementAtOrDefault(memory.pId);
                    yield return record with { Memory = memory, Player = player, Seat = Seat(game, player),
                        Target = run.Players.ElementAtOrDefault(memory.targetId), Index = index + 1 };
                }
                continue;
            }

            int[,] bangs = game.PlayerToPlayerBang;
            foreach (var player in run.Players)
            {
                var row = record with { Player = player, Seat = Seat(game, player) };
                switch (source)
                {
                    case StatSource.Players:
                        if (game.LivesData.Count == 0) break;
                        yield return row with
                        {
                            Amount = game.LivesData[^1][player.Id],
                            TurnsAlive = game.LivesData.Take(game.Turns).Count(sample => sample[player.Id] > 0),
                            BangsFired = run.Players.Sum(target => bangs[player.Id, target.Id]),
                            BangsReceived = run.Players.Sum(attacker => bangs[attacker.Id, player.Id])
                        };
                        break;
                    case StatSource.Life:
                        for (int sample = 0; sample < game.LivesData.Count; sample++)
                            yield return row with { Index = sample, Amount = game.LivesData[sample][player.Id] };
                        break;
                    case StatSource.Bangs:
                        foreach (var target in run.Players.Where(p => p.Id != player.Id))
                            yield return row with { Target = target, Amount = bangs[player.Id, target.Id] };
                        break;
                }
            }
        }
    }

    private static int? Seat(GameResoult game, StatPlayer? player)
    {
        int index = player == null ? -1 : Array.IndexOf(game.SeatOrder, player.Id);
        return index < 0 ? null : index + 1;
    }

    private sealed class Aggregate(StatOperation operation, bool verifySheriffDeath)
    {
        private readonly List<double>? values = operation == StatOperation.Median ? [] : null;
        private long samples, nonZero;
        private int games, lastGame;
        private double sum, totalWeight, weightedSum, mean, m2;
        private double minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;
        private string evidence = "";

        public void Add(double value, double weight, StatRecord record)
        {
            samples++;
            if (record.GameNumber != 0 && record.GameNumber != lastGame)
            {
                games++;
                lastGame = record.GameNumber;
            }
            totalWeight += weight;
            sum += value;
            weightedSum += value * weight;
            if (value != 0) nonZero++;
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
            double delta = value - mean;
            mean += delta / samples;
            m2 += delta * (value - mean);
            values?.Add(value);

            if (evidence.Length == 0 && record.Rule is { FirstFailure: string failure } rule)
                evidence = $"Game {record.GameNumber}" + (rule.FirstFailureTurn is int turn ? $", turn {turn}" : "") + $" · {failure}";
            if (evidence.Length == 0 && verifySheriffDeath && record.Game?.SheriffDeathTurn is int death && death != record.Game.Turns)
                evidence = $"Game {record.GameNumber} · The Sheriff died on turn {death}. The game ended on turn {record.Game.Turns}.";
        }

        public StatResultRow Result(StatKey group, StatKey series)
        {
            double value = operation switch
            {
                StatOperation.Count => samples, StatOperation.Sum => sum,
                StatOperation.Average => sum / samples,
                StatOperation.WeightedAverage => weightedSum / totalWeight,
                StatOperation.Minimum => minimum, StatOperation.Maximum => maximum,
                StatOperation.Median => Median(),
                StatOperation.StandardDeviation => Math.Sqrt(Math.Max(0, m2 / samples)),
                StatOperation.NonZeroPercent => 100.0 * nonZero / samples,
                _ => throw new InvalidOperationException()
            };
            return new(group, series, value, samples, games, totalWeight, evidence);
        }

        private double Median()
        {
            values!.Sort();
            return (values[values.Count / 2] + values[(values.Count - 1) / 2]) / 2;
        }
    }
}
