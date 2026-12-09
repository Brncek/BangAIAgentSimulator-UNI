using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace BangSimulatorGui;

internal enum SqlChartType { Table, Line, Scatter, GroupedBars, StackedBars, Heatmap, Histogram }
internal sealed record SqlAxis(string Column = "", string Query = "", string Key = "");
internal sealed record SqlReport(string Name, string Query)
{
    public SqlChartType Chart { get; init; }
    public string Title { get; init; } = "";
    public string XTitle { get; init; } = "";
    public string YTitle { get; init; } = "";
    public string MainKey { get; init; } = "";
    public SqlAxis X { get; init; } = new();
    public SqlAxis Y { get; init; } = new();
    public SqlAxis Series { get; init; } = new();
}

internal sealed record SqlRows(string[] Columns, object?[][] Rows, bool Truncated)
{
    public int IndexOf(string label)
    {
        int index = Array.FindIndex(Columns, column => column.Equals(label, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new InvalidDataException($"The query has no column named '{label}'.");
        if (Array.FindIndex(Columns, index + 1, column => column.Equals(label, StringComparison.OrdinalIgnoreCase)) >= 0)
            throw new InvalidDataException($"Use a unique SQL alias for '{label}'.");
        return index;
    }

    public static string Display(object? value) =>
        value is byte[] bytes ? $"[{bytes.Length:N0} bytes]" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
}

internal sealed record SqlColumn(string Name, string Type, string Required);
internal sealed record SqlTable(string Name, string Description, bool RunScoped = true);
internal sealed record SqlQueryResult<T>(T? Data, string? Error = null);

internal static class SqlReportFile
{
    private sealed record Document(int Version, SqlReport[] Templates);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static string Write(IEnumerable<SqlReport> templates) =>
        JsonSerializer.Serialize(new Document(1, templates.ToArray()), Options);

    public static SqlReport[] Read(string json)
    {
        var document = JsonSerializer.Deserialize<Document>(json, Options);
        if (document?.Version != 1 || document.Templates == null)
            throw new InvalidDataException("This file is not a SQL template collection.");
        foreach (var template in document.Templates) Validate(template);
        return document.Templates;
    }

    public static void Validate(SqlReport? template)
    {
        if (template == null || string.IsNullOrWhiteSpace(template.Name) || string.IsNullOrWhiteSpace(template.Query) ||
            !Enum.IsDefined(template.Chart) || template.XTitle == null || template.YTitle == null || template.Title == null ||
            template.MainKey == null || !ValidAxis(template.X) || !ValidAxis(template.Y) || !ValidAxis(template.Series))
            throw new InvalidDataException("Each template needs a name, a main query and valid chart options.");

        static bool ValidAxis(SqlAxis? axis) => axis is { Column: not null, Query: not null, Key: not null };
    }

    public static List<SqlReport> Defaults() =>
    [
        new("Game lengths", """
            SELECT game_id, turns, winning_team
            FROM games WHERE run_id = @run_id
            ORDER BY game_id;
            """) { Chart = SqlChartType.Line, X = new("game_id"), Y = new("turns"), XTitle = "Game", YTitle = "Turns" },
        new("BANG! targeting heatmap", """
            SELECT attacker_id, target_id, SUM(bang_count) AS total
            FROM bang_counts WHERE run_id = @run_id
            GROUP BY attacker_id, target_id
            ORDER BY attacker_id, target_id;
            """) { Chart = SqlChartType.Heatmap, X = new("target_id"), Y = new("attacker_id"),
                Series = new("total"), XTitle = "Target", YTitle = "Attacker" },
        new("Played versus targeted at P1", """
            SELECT game_id, 'Played' AS series, bangs_played AS count
            FROM game_players WHERE run_id = @run_id AND player_id = 'P1'
            UNION ALL
            SELECT game_id, 'Targeted at P1', bangs_received
            FROM game_players WHERE run_id = @run_id AND player_id = 'P1'
            ORDER BY game_id, series;
            """) { Chart = SqlChartType.Line, X = new("game_id"), Y = new("count"), Series = new("series"),
                XTitle = "Game", YTitle = "BANG! cards" },
        new("Average hand size by game", """
            SELECT game_id, 1.0 * hand_card_total / NULLIF(hand_samples, 0) AS average_hand
            FROM games WHERE run_id = @run_id
            ORDER BY game_id;
            """) { Chart = SqlChartType.Scatter, X = new("game_id"), Y = new("average_hand"), XTitle = "Game", YTitle = "Cards" },
        new("Rule coverage", """
            SELECT rule, SUM(cases) AS checked, SUM(violations) AS violations
            FROM rule_checks WHERE run_id = @run_id
            GROUP BY rule ORDER BY violations DESC, checked DESC;
            """)
    ];
}

internal sealed class SqlStatisticsQuery(StatisticsStore store)
{
    public const int PreviewLimit = 20000;
    private static readonly SqlTable[] Descriptions =
    [
        new("runs", "Saved runs and their completed game counts."),
        new("run_segments", "One entry per Start batch or Continue, including seed, timing and rule options."),
        new("segment_players", "Agent types, roles and evaluation settings for each segment."),
        new("games", "Winners, turn counts, hand samples, Sheriff death and verification status."),
        new("game_players", "Seat, team outcome, health and BANG! totals for each player in a game."),
        new("life_samples", "One life point total per player and completed turn. Turn 0 is the opening state."),
        new("bang_counts", "One count per attacker and target in each game, including zero counts."),
        new("rule_checks", "Recorded cases, violations and first failure per check per game."),
        new("card_memory", "Retained card entries for each game, newest first."),
        new("agent_rewards", "Agent reward sequences. The reward index is local to each player."),
        new("run_log", "Recorded log messages ordered by segment and message index.")
    ];
    private readonly Lazy<SqlTable[]> tables = new(() => Discover(store));
    public IReadOnlyList<SqlTable> Tables => tables.Value;

    private static SqlTable[] Discover(StatisticsStore store)
    {
        using var connection = store.Open(readOnly: true);
        var names = StatisticsStore.Read(connection, """
            SELECT name FROM sqlite_schema WHERE type IN ('table','view')
            AND name NOT GLOB 'sqlite_*' AND name NOT GLOB '_*' AND name <> 'template_collection'
            ORDER BY name
            """, null, row => row.GetString(0)).ToArray();
        return names.Select(name =>
        {
            bool scoped = ReadColumns(connection, name).Any(column => column.Name.Equals("run_id", StringComparison.OrdinalIgnoreCase));
            string description = Descriptions.FirstOrDefault(table => table.Name == name)?.Description ?? "Statistical data in SQLite.";
            return new SqlTable(name, description, scoped);
        }).OrderBy(table =>
        {
            int position = Array.FindIndex(Descriptions, item => item.Name == table.Name);
            return position < 0 ? Descriptions.Length : position;
        }).ToArray();
    }

    public SqlColumn[] Columns(string table)
    {
        if (!IsDataTable(table)) throw new ArgumentException("Unknown statistical table.", nameof(table));
        using var connection = store.Open(readOnly: true);
        return ReadColumns(connection, table);
    }

    private static SqlColumn[] ReadColumns(SqliteConnection connection, string table) =>
        StatisticsStore.Read(connection, $"PRAGMA table_info({QuoteIdentifier(table)})", null,
            row => new SqlColumn(row.GetString(1), row.GetString(2), row.GetBoolean(3) ? "Yes" : "")).ToArray();

    public static string TableQuery(SqlTable table, bool useRun) =>
        $"SELECT * FROM {QuoteIdentifier(table.Name)}" + (useRun && table.RunScoped ? " WHERE run_id = @run_id" : "") + " LIMIT 100;";

    private static string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private bool IsDataTable(string name) => Tables.Any(table => table.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public SqlQueryResult<SqlRows> Query(string sql, long? run, CancellationToken token, int limit = PreviewLimit)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        string[] columns = [];
        var rows = new List<object?[]>();
        var result = ReadQuery(sql, run, timeout.Token, names => columns = names, rows.Add, limit);
        token.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested)
            return new(null, "The query exceeded 20 seconds. Try filtering by run or game range.");
        return result.Error is string error
            ? new(null, error)
            : new(new SqlRows(columns, rows.ToArray(), result.Data));
    }

    public SqlQueryResult<long> ExportCsv(string sql, long? run, string path, CancellationToken token)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".bang-sql-{Guid.NewGuid():N}.tmp");
        long count = 0;
        try
        {
            SqlQueryResult<bool> result;
            using (var writer = new StreamWriter(new FileStream(temporary, FileMode.CreateNew), new UTF8Encoding(true)))
            {
                result = ReadQuery(sql, run, token, columns => writer.WriteLine(string.Join(",", columns.Select(Csv))), row =>
                {
                    writer.WriteLine(string.Join(",", row.Select(value => Csv(SqlRows.Display(value)))));
                    count++;
                });
            }
            token.ThrowIfCancellationRequested();
            if (result.Error is string error) return new(0, error);
            File.Move(temporary, path, overwrite: true);
            return new(count);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Csv(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    private SqlQueryResult<bool> ReadQuery(string sql, long? run, CancellationToken token,
        Action<string[]> onColumns, Action<object?[]> onRow, int? limit = null)
    {
        if (token.IsCancellationRequested) return new(false, "The query was canceled.");
        if (sql.Contains('\0')) return new(false, "Remove the null character from the query.");

        using var connection = OpenQuery(token);
        var database = connection.Handle!;
        // Use SQLite's parser and result codes so invalid editor input does not throw.
        int rc = raw.sqlite3_prepare_v2(database, sql, out var prepared, out var tail);
        using var statement = prepared;
        if (rc != raw.SQLITE_OK) return Failure(rc);
        if (statement == null || statement.IsInvalid || raw.sqlite3_stmt_readonly(statement) == 0)
            return new(false, "Enter one read-only SELECT query.");

        if (!string.IsNullOrWhiteSpace(tail))
        {
            rc = raw.sqlite3_prepare_v2(database, tail, out var remainder);
            using var extraStatement = remainder;
            if (rc != raw.SQLITE_OK || extraStatement is { IsInvalid: false })
                return new(false, "Use one SELECT per query tab. Check the text after the first statement.");
        }

        int columns = raw.sqlite3_column_count(statement);
        if (columns == 0) return new(false, "Enter one read-only SELECT query.");
        for (int i = 1; i <= raw.sqlite3_bind_parameter_count(statement); i++)
        {
            string? name = raw.sqlite3_bind_parameter_name(statement, i).utf8_to_string();
            if (name != "@run_id")
                return new(false, $"Unsupported parameter '{name ?? "?"}'. Use @run_id for the selected run.");
            rc = run is long id ? raw.sqlite3_bind_int64(statement, i, id) : raw.sqlite3_bind_null(statement, i);
            if (rc != raw.SQLITE_OK) return Failure(rc);
        }

        onColumns(Enumerable.Range(0, columns).Select(i => raw.sqlite3_column_name(statement, i).utf8_to_string()).ToArray());
        long count = 0;
        while (!token.IsCancellationRequested)
        {
            rc = raw.sqlite3_step(statement);
            if (rc == raw.SQLITE_DONE) return new(false);
            if (rc != raw.SQLITE_ROW) return Failure(rc);
            if (count == limit) return new(true);
            onRow(ReadRow(statement, columns));
            count++;
        }
        return new(false, "The query was canceled.");

        SqlQueryResult<bool> Failure(int code) => new(false, (code & 0xFF) == raw.SQLITE_AUTH
            ? "Only read-only queries against statistical data are allowed."
            : raw.sqlite3_errmsg(database).utf8_to_string());
    }

    private SqliteConnection OpenQuery(CancellationToken token)
    {
        _ = Tables.Count;
        var connection = store.Open(readOnly: true);
        try
        {
            var handle = connection.Handle!;
            raw.sqlite3_progress_handler(handle, 1000, _ => token.IsCancellationRequested ? 1 : 0, null);
            int rc = raw.sqlite3_set_authorizer(handle, (strdelegate_authorizer)Authorize, null);
            if (rc != raw.SQLITE_OK) throw new InvalidOperationException("Could not initialize read-only SQL.");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private int Authorize(object _, int action, string? first, string? second, string? database, string? trigger) =>
        action switch
        {
            raw.SQLITE_SELECT or raw.SQLITE_RECURSIVE => raw.SQLITE_OK,
            // SQLite may omit the schema and column for a table-only read such as COUNT(*).
            raw.SQLITE_READ when first != null && IsDataTable(first) &&
                (database == "main" || database == null && string.IsNullOrEmpty(second)) => raw.SQLITE_OK,
            raw.SQLITE_FUNCTION when second?.ToLowerInvariant() is not ("load_extension" or "readfile" or "writefile") => raw.SQLITE_OK,
            _ => raw.SQLITE_DENY
        };

    private static object?[] ReadRow(sqlite3_stmt statement, int columns)
    {
        var row = new object?[columns];
        for (int i = 0; i < columns; i++)
            row[i] = raw.sqlite3_column_type(statement, i) switch
            {
                raw.SQLITE_INTEGER => raw.sqlite3_column_int64(statement, i),
                raw.SQLITE_FLOAT => raw.sqlite3_column_double(statement, i),
                raw.SQLITE_TEXT => Encoding.UTF8.GetString(raw.sqlite3_column_blob(statement, i)),
                raw.SQLITE_BLOB => raw.sqlite3_column_blob(statement, i).ToArray(),
                _ => null
            };
        return row;
    }
}
