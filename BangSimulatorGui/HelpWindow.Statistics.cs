namespace BangSimulatorGui;

public partial class HelpWindow
{
    private const string StatisticsGuide = "Statistics";
    private const string VisualGuide = "Visual statistics";
    private const string SqlGuide = "SQL statistics";

    private static HelpTopic[] StatisticsTopics() =>
    [
        new(HelpTopicId.StatisticsGuide, StatisticsGuide, "Start with statistics",
            new("Open a saved run", """
                Run a batch, then click Statistics templates on the dashboard. The SQL editor opens first. Choose a completed run from Run on the left. The simulator saves completed games to SQLite at the end of a batch, so saved runs are available after restarting. Continue adds games to the current run.
                """),
            new("Choose an editor", """
                Click Visual templates for a guided workflow with data sources, filters, summaries, row tables and charts. It opens for the run currently selected in the SQL editor. To switch runs, close it, choose another Run in the SQL editor and reopen it.

                Use the SQL editor for joins, custom calculations, multiple measures in one chart, or chart bindings from separate queries. Start with Game lengths or BANG! targeting heatmap and click Run query. Both editors let you duplicate a template and try changes before saving.
                """),
            new("Pick the unit you want to measure", """
                A game, a player in a game and a turn snapshot are different units. For example, count rows in Games to count completed games. Count rows in Players by game to count player appearances. When grouping by player, use Player or player_id to track the same agent across shuffled seats. Use Player seat or seat to study table position.
                """),
            new("Keep the right file", """
                Template JSON saves report definitions. Use CSV for query results or visual row lists, Save chart for an SQL chart PNG, and Browse run data on the dashboard for the recorded game data. Clear run data deletes saved runs and leaves the template collections available for future runs.
                """)),
        new(HelpTopicId.StatisticsCollection, VisualGuide, "Build and save a visual template",
            new("Start from an existing report", """
                Select a template and click Run preview to see its current result. Duplicate makes a copy of the saved settings. New starts a simple template. Give your copy a name that says what it measures.
                """),
            new("Work through the three tabs", """
                1. Data chooses the source, Summarize or List rows (UNION ALL), and an optional game range.
                2. Filters narrows the rows that go into the report.
                3. Output sets the calculation and chart, or the columns to show in a row list.
                4. Click Run preview to test the draft on the current run.
                """),
            new("Save, revert or calculate the whole collection", """
                Save changes commits the current draft. Revert changes restores the last saved settings, including filters. You can switch templates and return to their drafts while the editor is open. Calculate all uses the saved definitions. Select an entry to see its result.
                """)),
        new(HelpTopicId.StatisticsSources, VisualGuide, "Choose a data source",
            new("Games and players", """
                Games contains one row per completed game with the winner, turn count, Sheriff death turn and hand samples. Players by game contains one row per player per game, with role, agent type, seat, final life, turns alive, win status and BANG! totals.
                """),
            new("Turns, attacks and verification", """
                Life points by turn includes the opening state at Completed turns = 0 and a snapshot after each turn. BANG! plays between players has one row per attacker/target pair per game and includes zero counts. Rule and PPO checks has a row for each rule with recorded cases in a game.
                """),
            new("Card memory and recorded rewards", """
                Card memory lists the entries retained at the end of each game, with Memory index 1 being the newest. Agent rewards uses each agent's own reward index across the saved run. Reward rows have no game number, so turn off Limit to a game range to include them.
                """),
            new("Append records across games and sources", """
                Under Data choose List rows (UNION ALL) and Players by game. Leave Limit to a game range off to include the whole run. Under Also append rows from, select Card memory to add retained card records to the same table. In Output select Source, Game number, Player and any other fields you need. Source identifies each row's origin, fields unavailable for that row stay blank, and repeated records are kept.
                """)),
        new(HelpTopicId.StatisticsFilters, VisualGuide, "Filter the rows",
            new("Add and remove conditions", """
                In Filters, choose Field, Condition and Value, then click Add filter. All conditions must match. Select a filter and click Remove selected to undo that condition in the draft. For an OR condition across different values, use the SQL editor.
                """),
            new("Common filters", """
                To include games 101–200, enable Limit to a game range under Data and set From to 101 and To to 200. For players who lasted at least 20 turns, choose Turns alive, At least and 20. To restrict a player report to Outlaws, choose Player role, Equals and Outlaw.
                """),
            new("Keep zero and missing data distinct", """
                Use Has a value or Is missing for a field such as Sheriff death turn. A Sheriff who survived has a missing death turn. A BANG! count of zero is a recorded value. For Deputy attacks on the Sheriff, use BANG! plays between players and add Player role Equals Deputy and Target role Equals Sheriff.
                """)),
        new(HelpTopicId.StatisticsEditor, VisualGuide, "Calculations, grouping and series",
            new("Choose what to calculate", """
                Row count counts records passing the filters. Sum adds values. Mean, Minimum, Maximum, Median and Standard deviation summarize the numeric values. Nonzero share (%) measures the percentage of usable values that are different from zero. Numeric calculations skip rows with a missing metric.
                """),
            new("Choose the right average", """
                Mean gives each usable row equal weight. For Average cards in hand on the Games source, that gives each game equal weight. Weighted mean uses Hand samples to give each sampled hand equal weight. Weighted mean is available for metrics with a sample weight, such as Average cards in hand and Violation rate (%).
                """),
            new("Choose what a point or bar represents", """
                Group by determines the table groups and the horizontal chart axis. Separate series by creates one line or set of bars per distinct value, or one row per value in a heatmap. Leave either setting blank when you do not need that split. Choose Game block and set Games per block to 100 for groups 1–100, 101–200 and so on.
                """)),
        new(HelpTopicId.VisualStatisticsExamples, VisualGuide, "Worked visual examples",
            new("Several lines for Outlaw survival", """
                1. In Data choose Summarize and Players by game.
                2. In Filters add Player role Equals Outlaw.
                3. In Output set Calculate to Mean, Metric to Turns alive and Show as to Line chart.
                4. Set Group by to Game number and Separate series by to Player, then click Run preview.
                Each Outlaw player gets a line. To smooth the chart, use Game block instead of Game number. The SQL example Line chart with an extra series adds a line for total game length.
                """),
            new("Average hand size by game block", """
                Choose Summarize and Games. Under Output set Calculate to Weighted mean, Metric to Average cards in hand, Show as to Line chart, Group by to Game block and Games per block to 100. Leave Separate series by blank. Run preview and use the Table tab to check the number of hand samples behind each point.
                """),
            new("Heatmap of who targeted whom", """
                Choose Summarize and BANG! plays between players. Set Calculate to Sum, Metric to BANG! plays per player pair, Show as to Heatmap, Group by to Target player and Separate series by to Player. Click Run preview. The row is the attacker and the column is the target. Each cell shows the total number of BANG! plays for that pair.
                """),
            new("Check whether games ended when the Sheriff died", """
                Choose Summarize and Games. Add Sheriff death turn Has a value to focus on games where the Sheriff died. Choose Mean, Game ended on the Sheriff's death turn (%) and Table. The Value is the percentage among those games. Use Rule and PPO checks to inspect cases, violations and the first failure where verification was enabled.
                """)),
        new(HelpTopicId.StatisticsResults, VisualGuide, "Read and export visual results",
            new("Read a summary table", """
                Value is the calculation for the group and series. Rows counts the records that contributed usable values. Games counts the distinct game numbers represented, where available. Sample weight is the total weight for a weighted mean.
                """),
            new("Choose an appropriate chart", """
                Use a Line chart for a progression such as game number or completed turns. Use a Bar chart for comparisons such as roles or agent types. Heatmap needs both Group by and Separate series by. If there are too many categories, limit the game range, filter the series or use larger game blocks. The Table tab still shows the results.
                """),
            new("Browse or export the raw rows", """
                In List rows mode, choose Columns to show under Output, then click Run preview. Use Previous, Next or the page number and Go to navigate. Export rows as CSV writes all matching rows with the selected columns across all pages.
                """)),
        new(HelpTopicId.StatisticsFiles, VisualGuide, "Visual template JSON",
            new("Keep your work", """
                Click Save changes for each draft you want to include. Save all to JSON writes the saved visual definitions into one file. Load JSON replaces the current visual collection. Export it first if you want to keep a copy.
                """),
            new("Rerun a loaded collection", """
                Choose a saved run in the SQL window before opening Visual templates. Load the visual JSON, then use Calculate all or Run preview to calculate against that run. Open visual collections in Visual templates and SQL collections in the SQL editor.
                """)),
        new(HelpTopicId.SqlStatistics, SqlGuide, "Write and run a query",
            new("Start with a table", """
                Choose a Run, select or duplicate a template, and open Queries → Main. Paste the query below, choose Table only in Chart bindings, then click Run query. It shows the first 25 games in the selected run. Change the limit or add conditions and run it again.
                """, """
                SELECT game_id, turns, winning_team
                FROM games
                WHERE run_id = @run_id
                ORDER BY game_id
                LIMIT 25;
                """),
            new("Use the selected run or query across runs", """
                The app binds @run_id to the run selected on the left. Use WHERE run_id = @run_id in each part of a query that should use that run. To query several runs, omit that filter or specify IDs and return run_id along with game_id. Game numbers start again in each run, so join game-level tables on both run_id and game_id.
                """),
            new("One read-only statement per tab", """
                Use SELECT, including WITH expressions, joins, UNION ALL, aggregations and window functions. Use single quotes for text values, and use AS to give computed columns clear, unique names. Run query previews your draft. Select Save changes when you want to keep the SQL and chart bindings.
                """)),
        new(HelpTopicId.SqlDataTables, SqlGuide, "Explore the data tables",
            new("Check names and sample values", """
                Open Data tables on the left. Select a table to see its columns and SQLite types. Preview table shows sample rows. Use in query replaces the Main editor text with a starting SELECT. To confirm a role or result label, preview the relevant field or run the query below.
                """, """
                SELECT DISTINCT role
                FROM game_players
                WHERE run_id = @run_id
                ORDER BY role;
                """),
            new("Run and game tables", """
                runs lists saved runs. run_segments describes each Start batch or Continue segment. segment_players carries the configured agents and evaluation settings. games gives one row per completed game. game_players gives one row per player per game, including player_id, role, seat, won, turns_alive, bangs_played and bangs_received.
                """),
            new("Detailed records", """
                life_samples stores opening and turn snapshots. bang_counts stores counts for attacker/target pairs. rule_checks stores recorded cases, violations and first failure details. card_memory stores the retained entries per game. agent_rewards stores each agent's reward sequence across the run. run_log stores captured messages by segment.
                """),
            new("Join at the level you need", """
                Match games and game_players on run_id and game_id. When joining two player-level tables, include the appropriate player ID as well. A join from games to game_players repeats the game row once per player. Aggregate games directly when you need one contribution per game.
                """, """
                SELECT gp.game_id, gp.player_id, gp.turns_alive,
                       g.turns AS total_game_turns
                FROM game_players AS gp
                JOIN games AS g USING (run_id, game_id)
                WHERE gp.run_id = @run_id AND gp.role = 'Outlaw'
                ORDER BY gp.game_id, gp.player_id;
                """)),
        new(HelpTopicId.SqlChartBindings, SqlGuide, "Bind results to a chart",
            new("Bind a simple chart", """
                Start with one Main query that returns every column your chart needs. In Chart bindings, select Chart style and choose the SQL column or alias for X, Y and Series / value. Run query fills the column suggestions. Set Chart title, X axis title and Y axis title to make the units clear. For a standard chart, an empty X uses the row number and an empty Series / value gives a single series.
                """),
            new("Line and Scatter", """
                Line connects points in the order returned within each series. Use ORDER BY on the X column to plot a progression. Scatter shows the points individually. Bind Y to a numeric value and Series / value to a label such as player_id to get one line or set of points per player. Try Game lengths for a line or Average hand size by game for a scatter plot.
                """),
            new("Grouped Bars and Stacked Bars", """
                Bind X to a category, Y to a numeric height and optionally Series / value to a category such as outcome. Grouped Bars places the series side by side. Stacked Bars shows their contributions to a total. Use GROUP BY to return one row per X and series pair.
                """),
            new("Heatmap and Histogram", """
                For Heatmap, X and Y are category labels and Series / value is the numeric cell value. Use GROUP BY to return one row per X/Y pair. For Histogram, set Y to the numeric sample column. The horizontal axis shows value intervals and the vertical axis counts rows in each interval. Leave X blank.
                """),
            new("Check chart limits", """
                The SQL editor shows up to 20,000 rows per query. Charts support up to 20 series, up to 80 categories on a bar or categorical X axis, and up to 80 labels per heatmap axis. Use a numeric X axis for a longer progression. Filter or aggregate dense results and use the Results table to check the returned rows.
                """)),
        new(HelpTopicId.SqlStatisticsExamples, SqlGuide, "Worked SQL examples",
            new("Line chart with an extra series", """
                Paste this into Main. Set Line, X = game_id, Y = turn_count and Series / value = series. Each Outlaw gets a line for turns alive. The second SELECT adds one Total game turns line, with one value per game. To see the player lines alone, remove UNION ALL and the second SELECT while keeping ORDER BY.
                """, """
                SELECT game_id, player_id AS series, turns_alive AS turn_count
                FROM game_players
                WHERE run_id = @run_id AND role = 'Outlaw'

                UNION ALL

                SELECT game_id, 'Total game turns' AS series, turns AS turn_count
                FROM games
                WHERE run_id = @run_id

                ORDER BY game_id, series;
                """),
            new("Heatmap of BANG! attacks", """
                Set Heatmap, X = target_id, Y = attacker_id and Series / value = total. Title the axes Target and Attacker. The query combines all games in the selected run into one cell per player pair.
                """, """
                SELECT target_id, attacker_id, SUM(bang_count) AS total
                FROM bang_counts
                WHERE run_id = @run_id
                GROUP BY target_id, attacker_id
                ORDER BY target_id, attacker_id;
                """),
            new("Bars for wins and losses by player", """
                Set Grouped Bars or Stacked Bars, X = player_id, Y = appearances and Series / value = outcome. The grouped view compares wins with losses side by side. In the stacked view, the full height is the player's number of appearances.
                """, """
                SELECT player_id,
                       CASE WHEN won = 1 THEN 'Win' ELSE 'Loss' END AS outcome,
                       COUNT(*) AS appearances
                FROM game_players
                WHERE run_id = @run_id
                GROUP BY player_id, outcome
                ORDER BY player_id, outcome;
                """),
            new("Histogram of game length", """
                Set Histogram and Y = turns. Clear X and Series / value to see one distribution across the whole run. Set X axis title to Turns per game and Y axis title to Games.
                """, """
                SELECT turns
                FROM games
                WHERE run_id = @run_id;
                """),
            new("Table of rule verification coverage", """
                Choose Table only. Read cases alongside violations so a rule that was exercised many times can be distinguished from one with limited evidence. A rule with zero recorded cases may be absent from the table. To inspect an individual violation, preview rule_checks and look at first_failure and first_failure_turn.
                """, """
                SELECT rule, SUM(cases) AS checked, SUM(violations) AS failed,
                       ROUND(100.0 * SUM(violations) / NULLIF(SUM(cases), 0), 2)
                           AS failure_percent
                FROM rule_checks
                WHERE run_id = @run_id
                GROUP BY rule
                ORDER BY failed DESC, checked DESC;
                """)),
        new(HelpTopicId.SqlSeparateQueries, SqlGuide, "Use separate axis queries",
            new("Use Main to define the points", """
                The Main query provides one row per intended point. Put a SELECT in X query, Y query or Series / value query only when that binding needs its own result. Choose the value Column from that query. The Results selector lets you inspect the returned tables individually.
                """),
            new("Example, Main query", """
                Paste this into Main to define one row per game. Under Chart bindings choose Line, set X to game_id and set Main query key to game_id. Keep the X query empty so X uses Main.
                """, """
                SELECT game_id
                FROM games
                WHERE run_id = @run_id
                ORDER BY game_id;
                """),
            new("Example, Y query", """
                Paste this into Y query. Set the Y Column to average_hand and its Separate query key to game_id. Clear any series binding and run the report. The Y query returns rows backwards on purpose. Matching by game_id still assigns every value to its game. For a report across multiple runs use a key that combines run_id and game_id in both queries.
                """, """
                SELECT game_id, 1.0 * hand_card_total / NULLIF(hand_samples, 0)
                                AS average_hand
                FROM games
                WHERE run_id = @run_id
                ORDER BY game_id DESC;
                """),
            new("Choose the matching method", """
                Match by key when the result order can differ. The separate query needs one row per key. A missing match gives an empty axis value. With no separate query key, a one-row result supplies the same value to every point. Otherwise return the same number of rows as Main in exactly the same order and use ORDER BY in both queries. Keep both previews within the row limit for row-by-row matching.
                """)),
        new(HelpTopicId.SqlStatisticsResults, SqlGuide, "Results, exports and errors",
            new("Inspect the data behind a chart", """
                Open Results and use the selector to switch between Main and any separate query results. Export CSV reruns the Main query used by the preview and writes all its rows. Save chart saves the rendered graph as a PNG. To export the exact X, Y and series columns together, return them in Main using joins or a WITH expression.
                """),
            new("If SQL fails", """
                Read the message in the footer and correct the SQL in the tab that opens. A failed Main query keeps your previous results visible. A failed axis query keeps the new Main rows available. The editor keeps the draft so you can run it again. If a preview exceeds 20 seconds, try a narrower game range or use an aggregate over fewer rows.
                """),
            new("If there are no rows or the chart is empty", """
                Confirm the selected run and inspect sample rows in Data tables. Try the query with fewer filters. For a chart, check that the bound aliases appear in Results and that the numeric value is a number. For separate queries, verify the keys match and the separate query returns one row per key. If a heatmap or bar chart reports duplicates, group by the axis categories and calculate one value for each group.
                """)),
        new(HelpTopicId.SqlStatisticsFiles, SqlGuide, "SQL template JSON",
            new("Save or undo edits", """
                Save changes writes the current name, SQL and chart bindings to the local SQL template library. Revert restores the saved version. Use Duplicate before experimenting if you want to keep the original alongside your changes.
                """),
            new("Move or restore a collection", """
                Save changes on each draft you want to keep, then click Save all to JSON to export the saved SQL collection. Load JSON replaces that collection after confirmation. Pick an existing run, select a loaded report and click Run query. The query can use saved data from an earlier simulator session.
                """))
    ];
}
