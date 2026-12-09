using System.Collections;
using System.Globalization;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Game;
using Microsoft.Data.Sqlite;

namespace BangSimulatorGui;

internal sealed partial class StatisticsStore
{
    private sealed record GameHeader(int Number, GameResoult Game, bool Verified, long PpoWrites, int Lives, int Memory);
    internal sealed record DashboardData(List<GameResoult> Games, RunSegment[] Segments, StatPlayer[] Players, GameResoult? Last);

    public DashboardData Dashboard(long runId)
    {
        using var connection = Open(readOnly: true);
        var segments = ReadSegments(connection, runId);
        var players = ReadRewards(connection, runId, segments[0].Players);
        var roster = MakeRoster(segments[0].Players);
        var headers = ReadGames(connection, runId, roster);
        var last = headers.Length == 0 ? null : ReadGame(connection, runId, headers[^1].Number, roster);
        return new DashboardData(headers.Select(header => header.Game).ToList(), segments, players, last);
    }

    public StatisticsRun VisualRun(long runId)
    {
        using var connection = Open(readOnly: true);
        var first = ReadSegments(connection, runId)[0];
        int count = Read(connection, "SELECT game_count FROM runs WHERE run_id=$run", runId, row => row.GetInt32(0)).Single();
        return new StatisticsRun(new StoredGames(this, runId, count, MakeRoster(first.Players)), ReadRewards(connection, runId, first.Players));
    }

    public RunRecord Snapshot(long runId)
    {
        using var connection = Open(readOnly: true);
        var segments = ReadSegments(connection, runId);
        var roster = MakeRoster(segments[0].Players);
        var headers = ReadGames(connection, runId, roster, forExport: true);
        var metadata = Read(connection, "SELECT rewards_captured_through_game,dropped_log_messages FROM runs WHERE run_id=$run",
            runId, row => (Int(row, 0), row.GetInt32(1))).Single();
        var log = Read(connection, """
            SELECT segment_id,timestamp_utc,message FROM run_log
            WHERE run_id=$run ORDER BY segment_id,message_index
            """, runId, row => new RunLogMessage(row.GetInt32(0), Date(row, 1), row.GetString(2))).ToArray();
        return new RunRecord(headers.Select(header => header.Game).ToArray(), segments,
            ReadRewards(connection, runId, segments[0].Players), metadata.Item1, new RunLogSnapshot(log, metadata.Item2))
        {
            Detail = number =>
            {
                using var detail = Open(readOnly: true);
                return ReadGame(detail, runId, number, roster);
            },
            LifeSnapshotCounts = headers.Select(header => header.Lives).ToArray(),
            MemoryEntryCounts = headers.Select(header => header.Memory).ToArray()
        };
    }

    private static RunSegment[] ReadSegments(SqliteConnection connection, long run)
    {
        var players = Read(connection, """
            SELECT segment_id,player_id,role,agent_type,evaluation,python_agent_id,loads_checkpoint,saves_checkpoints
            FROM segment_players WHERE run_id=$run ORDER BY segment_id,player_id
            """, run, row => (Segment: row.GetInt32(0), Player: new RunAgent(row.GetString(1), row.GetString(2), row.GetString(3),
                row.IsDBNull(4) ? null : row.GetBoolean(4), Int(row, 5), row.GetBoolean(6), row.GetBoolean(7))))
            .ToLookup(item => item.Segment, item => item.Player);
        return Read(connection, """
            SELECT segment_id,first_game_number,requested_games,completed_games,seed,moving_average_window,card_memory_size,card_memory_limit,
                verify_rules,automatic_barrel,profile_agent_timing,started_utc,finished_utc,outcome,elapsed_seconds,agent_seconds,error
            FROM run_segments WHERE run_id=$run ORDER BY segment_id
            """, run, row => new RunSegment(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2), row.GetInt32(3),
                row.GetInt32(4), row.GetInt32(5), row.GetInt32(6), row.GetInt32(7), row.GetBoolean(8), row.GetBoolean(9),
                row.GetBoolean(10), players[row.GetInt32(0)].ToArray())
            {
                StartedUtc = Date(row, 11), FinishedUtc = Date(row, 12), Outcome = row.GetString(13), ElapsedSeconds = row.GetDouble(14),
                AgentSeconds = row.IsDBNull(15) ? null : row.GetDouble(15), Error = Text(row, 16)
            }).ToArray();
    }

    private static StatPlayer[] ReadRewards(SqliteConnection connection, long run, RunAgent[] roster)
    {
        var rewards = Read(connection, """
            SELECT player_id,reward FROM agent_rewards WHERE run_id=$run ORDER BY player_id,reward_index
            """, run, row => (row.GetString(0), row.IsDBNull(1) ? float.NaN : row.GetFloat(1))).ToLookup(item => item.Item1, item => item.Item2);
        var teams = new HashSet<PlayerRole>();
        return roster.Select(player => new StatPlayer(Id(player.Player), Role(player.Role), player.Agent,
            teams.Add(StatisticsTemplateData.Team(Role(player.Role))), rewards[player.Player].ToArray())).ToArray();
    }

    private static Player[] MakeRoster(RunAgent[] players) => players.Select(player =>
        new Player(Role(player.Role), new RandomAgent()) { Id = Id(player.Player) }).ToArray();

    private static GameHeader[] ReadGames(SqliteConnection connection, long run, Player[] roster, int? number = null, bool forExport = false)
    {
        string scope = number == null ? " WHERE run_id=$run" : " WHERE run_id=$run AND game_id=$game";
        var headers = Read(connection, """
            SELECT game_id,winning_team,turns,sheriff_death_turn,has_deputy,deputy_bangs_at_sheriff,hand_card_total,hand_samples,
                verification_enabled,coalesce(ppo_evaluation_writes,0),life_snapshot_count,card_memory_count FROM games
            """ + scope + " ORDER BY game_id", run, row => new GameHeader(row.GetInt32(0), new GameResoult
            {
                WinningRole = Role(row.GetString(1)), Turns = row.GetInt32(2), SheriffDeathTurn = Int(row, 3),
                HasDeputy = row.GetBoolean(4), DeputyBangsAtSheriff = row.GetInt32(5),
                HandCardTotal = row.GetInt64(6), HandCardSamples = row.GetInt64(7)
            }, row.GetBoolean(8), row.GetInt64(9), row.GetInt32(10), row.GetInt32(11)), number).ToArray();
        int start = number ?? 1;
        var checks = Read(connection, """
            SELECT game_id,rule,cases,violations,first_failure_turn,first_failure FROM rule_checks
            """ + scope, run, row => (row.GetInt32(0), (Enum.Parse<RuleCheck>(row.GetString(1)), row.GetInt64(2),
                row.GetInt64(3), Int(row, 4), Text(row, 5))), number).ToLookup(item => item.Item1, item => item.Item2);
        foreach (var header in headers)
            header.Game.Verification = RuleVerification.Restore(header.Verified, header.PpoWrites, checks[header.Number]);

        if (number == null && !forExport) return headers;
        var playerRows = Read(connection, "SELECT game_id,player_id,seat,won,starting_life,final_life FROM game_players" + scope,
            run, row => (Game: row.GetInt32(0), Player: Id(row.GetString(1)), Seat: Int(row, 2), Won: row.GetBoolean(3),
                Start: Int(row, 4), End: Int(row, 5)), number).GroupBy(row => row.Game);
        foreach (var group in playerRows)
        {
            var game = headers[group.Key - start].Game;
            game.SeatOrder = group.Where(row => row.Seat.HasValue).OrderBy(row => row.Seat).Select(row => row.Player).ToArray();
            game.WinningPlayers = group.Where(row => row.Won).Select(row => roster[row.Player]).ToArray();
            if (number == null)
                game.LivesData = [group.OrderBy(row => row.Player).Select(row => row.Start ?? 0).ToArray(),
                    group.OrderBy(row => row.Player).Select(row => row.End ?? 0).ToArray()];
            game.PlayerToPlayerBang = new int[roster.Length, roster.Length];
        }
        foreach (var (game, actor, target, count) in Read(connection, """
            SELECT game_id,attacker_id,target_id,bang_count FROM bang_counts
            """ + scope, run, row => (row.GetInt32(0), Id(row.GetString(1)), Id(row.GetString(2)), row.GetInt32(3)), number))
            headers[game - start].Game.PlayerToPlayerBang[actor, target] = count;
        return headers;
    }

    private static GameResoult ReadGame(SqliteConnection connection, long run, int number, Player[] roster)
    {
        var game = ReadGames(connection, run, roster, number).Single().Game;
        game.LivesData = Read(connection, """
            SELECT turns_completed,life FROM life_samples WHERE run_id=$run AND game_id=$game ORDER BY turns_completed,player_id
            """, run, row => (Turn: row.GetInt32(0), Life: row.GetInt32(1)), number)
            .GroupBy(item => item.Turn).Select(group => group.Select(item => item.Life).ToArray()).ToList();
        game.LastRoundmemory = Read(connection, """
            SELECT card_type,rank,suit,actor_id,raw_target_id FROM card_memory
            WHERE run_id=$run AND game_id=$game ORDER BY newest_first_index
            """, run, row => new DeckMemory(new Card(Enum.Parse<CardBangType>(row.GetString(0)),
                Enum.Parse<CardValue>(row.GetString(1)), Enum.Parse<CardSuit>(row.GetString(2))),
                row.IsDBNull(3) ? -1 : Id(row.GetString(3)), row.GetInt32(4)), number).ToArray();
        return game;
    }

    private sealed class StoredGames(StatisticsStore store, long run, int count, Player[] roster) : IReadOnlyList<GameResoult>
    {
        public int Count => count;
        public GameResoult this[int index]
        {
            get
            {
                using var connection = store.Open(readOnly: true);
                return ReadGame(connection, run, index + 1, roster);
            }
        }
        public IEnumerator<GameResoult> GetEnumerator()
        {
            using var connection = store.Open(readOnly: true);
            for (int i = 1; i <= count; i++) yield return ReadGame(connection, run, i, roster);
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static IEnumerable<T> Read<T>(SqliteConnection connection, string sql, long? run, Func<SqliteDataReader, T> convert, int? game = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (run.HasValue) command.Parameters.AddWithValue("$run", run.Value);
        if (game.HasValue) command.Parameters.AddWithValue("$game", game.Value);
        using var reader = command.ExecuteReader();
        while (reader.Read()) yield return convert(reader);
    }

    private static int? Int(SqliteDataReader row, int field) => row.IsDBNull(field) ? null : row.GetInt32(field);
    private static string? Text(SqliteDataReader row, int field) => row.IsDBNull(field) ? null : row.GetString(field);
    private static DateTimeOffset Date(SqliteDataReader row, int field) => DateTimeOffset.Parse(row.GetString(field), CultureInfo.InvariantCulture);
    private static int Id(string player) => int.Parse(player.AsSpan(1), CultureInfo.InvariantCulture) - 1;
    private static PlayerRole Role(string role) => role == "Outlaw" ? PlayerRole.Bandit : Enum.Parse<PlayerRole>(role);
}
