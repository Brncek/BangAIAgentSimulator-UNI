using System.Globalization;
using System.IO;
using BangSimulatorLib.Game;
using Microsoft.Data.Sqlite;

namespace BangSimulatorGui;

internal sealed record StoredRun(long Id, string StartedUtc, int GameCount)
{
    public string Label => $"Run {Id} · {GameCount:N0} games · {DateTimeOffset.Parse(StartedUtc, CultureInfo.InvariantCulture).ToLocalTime():g}";
}

internal sealed partial class StatisticsStore
{
    public StatisticsStore(string path) => Path = System.IO.Path.GetFullPath(path);
    public string Path { get; }
    public static StatisticsStore Local() => new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BangSimulator", "statistics.sqlite3"));

    public void Initialize()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        command.ExecuteNonQuery();
        command.CommandText = Schema;
        command.ExecuteNonQuery();
    }

    internal SqliteConnection Open(bool readOnly = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true, Pooling = false
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    public StoredRun[] Runs()
    {
        using var connection = Open(readOnly: true);
        return Read(connection, "SELECT run_id,started_utc,game_count FROM runs ORDER BY run_id DESC", null,
            row => new StoredRun(row.GetInt64(0), row.GetString(1), row.GetInt32(2))).ToArray();
    }

    public void ClearRuns()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM runs";
        command.ExecuteNonQuery();
    }

    public string? ReadTemplates()
    {
        using var connection = Open(readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT content FROM template_collection WHERE id=1";
        return (string?)command.ExecuteScalar();
    }

    public void WriteTemplates(string json)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO template_collection VALUES(1,$content) ON CONFLICT(id) DO UPDATE SET content=excluded.content";
        command.Parameters.AddWithValue("$content", json);
        command.ExecuteNonQuery();
    }

    public Batch Begin(long? runId, RunSegment segment) => new(this, runId, segment);

    internal sealed class Batch : IDisposable
    {
        private readonly SqliteConnection connection;
        private readonly SqliteTransaction tx;
        private readonly Dictionary<string, SqliteCommand> commands = [];
        private readonly RunSegment segment;
        public long RunId { get; }

        public Batch(StatisticsStore store, long? runId, RunSegment segment)
        {
            this.segment = segment;
            connection = store.Open();
            try
            {
                tx = connection.BeginTransaction();
                if (runId == null)
                {
                    Execute("INSERT INTO runs (started_utc) VALUES ($0)", Stamp(segment.StartedUtc));
                    using var command = connection.CreateCommand();
                    command.Transaction = tx;
                    command.CommandText = "SELECT last_insert_rowid()";
                    runId = (long)command.ExecuteScalar()!;
                }
                RunId = runId.Value;
                Execute("""
                    INSERT INTO run_segments (run_id,segment_id,first_game_number,requested_games,seed,moving_average_window,
                    card_memory_size,card_memory_limit,verify_rules,automatic_barrel,profile_agent_timing,started_utc)
                    VALUES ($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
                    """, RunId, segment.Segment, segment.FirstGameNumber, segment.RequestedGames, segment.Seed, segment.MovingAverageWindow,
                    segment.CardMemorySize, segment.CardMemoryLimit, segment.VerifyRulesAndPpo, segment.AutomaticBarrel,
                    segment.ProfileAgentTiming, Stamp(segment.StartedUtc));
                foreach (var player in segment.Players)
                    Insert("segment_players", RunId, segment.Segment, player.Player, player.Role, player.Agent, player.Evaluation,
                        player.PythonAgentId, player.LoadsCheckpoint, player.SavesCheckpoints);
            }
            catch { connection.Dispose(); throw; }
        }

        public void AddGame(int number, GameResoult game)
        {
            var verification = game.Verification;
            Insert("games", RunId, number, segment.Segment, RunDataReport.RoleName(game.WinningRole), game.Turns, game.SheriffDeathTurn,
                game.HasDeputy, game.DeputyBangsAtSheriff, game.HandCardTotal, game.HandCardSamples,
                verification.Enabled, verification.Checks.ContainsKey(RuleCheck.PpoEvaluation) ? verification.PpoEvaluationWrites : null,
                game.LivesData.Count, game.LastRoundmemory.Length);
            var matrix = game.PlayerToPlayerBang;
            for (int id = 0; id < segment.Players.Length; id++)
            {
                var player = segment.Players[id];
                int seat = Array.IndexOf(game.SeatOrder, id);
                int fired = 0, received = 0;
                for (int target = 0; target < matrix.GetLength(1); target++)
                {
                    fired += matrix[id, target];
                    received += matrix[target, id];
                    if (target != id || matrix[id, target] != 0)
                        Insert("bang_counts", RunId, number, player.Player, RunDataReport.PlayerCode(target), matrix[id, target]);
                }
                Insert("game_players", RunId, number, player.Player, player.Role, player.Agent, seat < 0 ? null : seat + 1,
                    game.WinningPlayers.Any(winner => winner.Id == id), game.LivesData.FirstOrDefault()?.ElementAtOrDefault(id),
                    game.LivesData.LastOrDefault()?.ElementAtOrDefault(id), game.LivesData.Take(game.Turns).Count(sample => sample[id] > 0),
                    fired, received);
            }
            for (int turn = 0; turn < game.LivesData.Count; turn++)
                for (int id = 0; id < game.LivesData[turn].Length; id++)
                    Insert("life_samples", RunId, number, turn, RunDataReport.PlayerCode(id), game.LivesData[turn][id]);
            foreach (var (check, measurement) in verification.Checks)
                Insert("rule_checks", RunId, number, check.ToString(), measurement.Cases, measurement.Violations,
                    measurement.FirstFailureTurn, measurement.FirstFailure);
            for (int index = 0; index < game.LastRoundmemory.Length; index++)
            {
                var entry = game.LastRoundmemory[index];
                Insert("card_memory", RunId, number, index + 1, entry.plaied.DisplayName, entry.plaied.Type.ToString(),
                    entry.plaied.Value.ToString(), entry.plaied.Suit.ToString(), entry.plaied.Color.ToString(),
                    Player(entry.pId), Player(entry.targetId), entry.targetId);
            }

            static string? Player(int id) => id >= 0 ? RunDataReport.PlayerCode(id) : null;
        }

        public void Commit(RunSegment completed, IReadOnlyDictionary<string, float[]> rewards, RunLogSnapshot log)
        {
            int total = completed.FirstGameNumber - 1 + completed.CompletedGames;
            foreach (var (player, values) in rewards)
            {
                Execute("DELETE FROM agent_rewards WHERE run_id=$0 AND player_id=$1", RunId, player);
                for (int i = 0; i < values.Length; i++)
                    Insert("agent_rewards", RunId, player, i + 1, float.IsFinite(values[i]) ? values[i] : null);
            }
            Execute("""
                UPDATE run_segments SET completed_games=$2,finished_utc=$3,outcome=$4,elapsed_seconds=$5,agent_seconds=$6,error=$7
                WHERE run_id=$0 AND segment_id=$1
                """, RunId, completed.Segment, completed.CompletedGames, Stamp(completed.FinishedUtc), completed.Outcome,
                completed.ElapsedSeconds, completed.AgentSeconds, completed.Error);
            Execute("""
                UPDATE runs SET game_count=$1, updated_utc=$2,
                rewards_captured_through_game=coalesce($3,rewards_captured_through_game),
                dropped_log_messages=dropped_log_messages+$4 WHERE run_id=$0
                """, RunId, total, Stamp(completed.FinishedUtc), rewards.Count == 0 ? null : total, log.DroppedMessages);
            for (int i = 0; i < log.Messages.Length; i++)
            {
                var entry = log.Messages[i];
                Insert("run_log", RunId, completed.Segment, i + 1, Stamp(entry.TimeUtc), entry.Message);
            }
            tx.Commit();
        }

        private static string Stamp(DateTimeOffset date) => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        private void Insert(string table, params object?[] values) => BindCached(table, values,
            () => $"INSERT INTO {table} VALUES ({string.Join(",", Enumerable.Range(0, values.Length).Select(i => "$" + i))})");
        private void Execute(string sql, params object?[] values) => BindCached(sql, values, () => sql);

        private void BindCached(string key, object?[] values, Func<string> sql)
        {
            if (!commands.TryGetValue(key, out var command))
            {
                command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = sql();
                for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + i, DBNull.Value);
                command.Prepare();
                commands.Add(key, command);
            }
            for (int i = 0; i < values.Length; i++) command.Parameters[i].Value = values[i] ?? DBNull.Value;
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            foreach (var command in commands.Values) command.Dispose();
            tx.Dispose();
            connection.Dispose();
        }
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS runs (
            run_id INTEGER PRIMARY KEY AUTOINCREMENT, started_utc TEXT NOT NULL, updated_utc TEXT,
            game_count INTEGER NOT NULL DEFAULT 0, rewards_captured_through_game INTEGER, dropped_log_messages INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS run_segments (
            run_id INTEGER NOT NULL REFERENCES runs ON DELETE CASCADE, segment_id INTEGER NOT NULL,
            first_game_number INTEGER NOT NULL, requested_games INTEGER NOT NULL, completed_games INTEGER NOT NULL DEFAULT 0,
            seed INTEGER NOT NULL, moving_average_window INTEGER NOT NULL, card_memory_size INTEGER NOT NULL, card_memory_limit INTEGER NOT NULL,
            verify_rules INTEGER NOT NULL, automatic_barrel INTEGER NOT NULL, profile_agent_timing INTEGER NOT NULL,
            started_utc TEXT NOT NULL, finished_utc TEXT, outcome TEXT, elapsed_seconds REAL, agent_seconds REAL, error TEXT,
            PRIMARY KEY(run_id,segment_id)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS segment_players (
            run_id INTEGER NOT NULL, segment_id INTEGER NOT NULL, player_id TEXT NOT NULL, role TEXT NOT NULL,
            agent_type TEXT NOT NULL, evaluation INTEGER, python_agent_id INTEGER, loads_checkpoint INTEGER NOT NULL, saves_checkpoints INTEGER NOT NULL,
            PRIMARY KEY(run_id,segment_id,player_id), FOREIGN KEY(run_id,segment_id) REFERENCES run_segments ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS games (
            run_id INTEGER NOT NULL, game_id INTEGER NOT NULL, segment_id INTEGER NOT NULL,
            winning_team TEXT NOT NULL, turns INTEGER NOT NULL, sheriff_death_turn INTEGER, has_deputy INTEGER NOT NULL,
            deputy_bangs_at_sheriff INTEGER NOT NULL, hand_card_total INTEGER NOT NULL, hand_samples INTEGER NOT NULL,
            verification_enabled INTEGER NOT NULL, ppo_evaluation_writes INTEGER, life_snapshot_count INTEGER NOT NULL,
            card_memory_count INTEGER NOT NULL, PRIMARY KEY(run_id,game_id),
            FOREIGN KEY(run_id,segment_id) REFERENCES run_segments ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS game_players (
            run_id INTEGER NOT NULL, game_id INTEGER NOT NULL, player_id TEXT NOT NULL, role TEXT NOT NULL, agent_type TEXT NOT NULL,
            seat INTEGER, won INTEGER NOT NULL, starting_life INTEGER, final_life INTEGER, turns_alive INTEGER NOT NULL,
            bangs_played INTEGER NOT NULL, bangs_received INTEGER NOT NULL,
            PRIMARY KEY(run_id,game_id,player_id), FOREIGN KEY(run_id,game_id) REFERENCES games ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS life_samples (
            run_id INTEGER NOT NULL, game_id INTEGER NOT NULL, turns_completed INTEGER NOT NULL,
            player_id TEXT NOT NULL, life INTEGER NOT NULL,
            PRIMARY KEY(run_id,game_id,turns_completed,player_id), FOREIGN KEY(run_id,game_id) REFERENCES games ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS bang_counts (
            run_id INTEGER NOT NULL, game_id INTEGER NOT NULL, attacker_id TEXT NOT NULL, target_id TEXT NOT NULL, bang_count INTEGER NOT NULL,
            PRIMARY KEY(run_id,game_id,attacker_id,target_id), FOREIGN KEY(run_id,game_id) REFERENCES games ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS rule_checks (
            run_id INTEGER NOT NULL, game_id INTEGER NOT NULL, rule TEXT NOT NULL, cases INTEGER NOT NULL, violations INTEGER NOT NULL,
            first_failure_turn INTEGER, first_failure TEXT,
            PRIMARY KEY(run_id,game_id,rule), FOREIGN KEY(run_id,game_id) REFERENCES games ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS card_memory (
            run_id INTEGER NOT NULL, game_id INTEGER NOT NULL, newest_first_index INTEGER NOT NULL,
            card TEXT NOT NULL, card_type TEXT NOT NULL, rank TEXT NOT NULL, suit TEXT NOT NULL, color TEXT NOT NULL,
            actor_id TEXT, target_id TEXT, raw_target_id INTEGER NOT NULL,
            PRIMARY KEY(run_id,game_id,newest_first_index), FOREIGN KEY(run_id,game_id) REFERENCES games ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS agent_rewards (
            run_id INTEGER NOT NULL REFERENCES runs ON DELETE CASCADE, player_id TEXT NOT NULL, reward_index INTEGER NOT NULL, reward REAL,
            PRIMARY KEY(run_id,player_id,reward_index)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS run_log (
            run_id INTEGER NOT NULL, segment_id INTEGER NOT NULL, message_index INTEGER NOT NULL, timestamp_utc TEXT NOT NULL, message TEXT NOT NULL,
            PRIMARY KEY(run_id,segment_id,message_index), FOREIGN KEY(run_id,segment_id) REFERENCES run_segments ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS template_collection (id INTEGER PRIMARY KEY CHECK(id=1), content TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS games_segment ON games(run_id,segment_id);
        CREATE INDEX IF NOT EXISTS game_players_player ON game_players(run_id,player_id,game_id);
        """;
}
