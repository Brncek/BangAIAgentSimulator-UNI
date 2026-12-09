using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using BangSimulatorTraining;

namespace BangSimulatorGui;

internal static class TrainingReportExporter
{
    public static void Export(string folder, string destination, bool includeModels)
    {
        string source = Path.Combine(folder, "statistics", "summary.json");
        var session = JsonSerializer.Deserialize<TrainingSessionStatistics>(File.ReadAllText(source), PoolTrainingRequest.JsonOptions)
            ?? throw new InvalidDataException("Training statistics are unavailable.");
        string temporary = Path.Combine(Path.GetTempPath(), "bang-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            Directory.CreateDirectory(Path.Combine(temporary, "charts"));
            File.WriteAllText(Path.Combine(temporary, "statistics.json"), JsonSerializer.Serialize(session, PoolTrainingRequest.JsonOptions));
            foreach (string name in new[] { "pool.json", "overall-elo.csv", "training.log", "GameConfig.json" })
                if (File.Exists(Path.Combine(folder, name))) File.Copy(Path.Combine(folder, name), Path.Combine(temporary, name));
            foreach (string name in new[] { "GameConfig.json", "pyAgent.py", "pyAgentProcess.py", "Enums.py" })
                if (File.Exists(Path.Combine(folder, "statistics", name)))
                {
                    Directory.CreateDirectory(Path.Combine(temporary, "runtime-settings"));
                    File.Copy(Path.Combine(folder, "statistics", name), Path.Combine(temporary, "runtime-settings", name));
                }
            var html = new StringBuilder("<!doctype html><html lang='en'><meta charset='utf-8'><title>BANG training report</title><style>body{font:15px Segoe UI,sans-serif;background:#f0f0f0;color:#222;max-width:1180px;margin:30px auto;padding:20px}section{background:white;border:1px solid #ccc;padding:20px;margin:18px 0}img{width:100%;height:auto}.charts{display:grid;grid-template-columns:repeat(auto-fit,minmax(360px,1fr));gap:16px}pre{white-space:pre-wrap;overflow-wrap:anywhere}table{border-collapse:collapse}td,th{padding:9px;border:1px solid #ccc}h1,h2{color:#386641}</style><h1>BANG training report</h1>");
            html.Append($"<p>Snapshot: {session.UpdatedUtc:O}. Rolling window: {session.RollingWindow} completed games. Capped games are excluded from win rates and chart windows. Rule verification: {(session.RuleVerificationEnabled ? "enabled" : "disabled; no rule-check results collected")}.</p>");
            using var points = new StreamWriter(Path.Combine(temporary, "learning-curves.csv"));
            points.WriteLine("Agent,Game,LearnerWinRate,SheriffWinRate,BanditWinRate,RenegadeWinRate,AverageTurns,AverageHandSize,DeputyBangsAtSheriff,Elo");
            using var rewards = new StreamWriter(Path.Combine(temporary, "rewards.csv"));
            rewards.WriteLine("Agent,Sample,Reward");
            using var summary = new StreamWriter(Path.Combine(temporary, "agents.csv"));
            summary.WriteLine("Agent,Role,Attempts,Completed,Capped,Wins,Elo,WinRate,AverageTurns,AverageHandSize,DeputyBangsAtSheriff,SheriffDeaths,EndedOnSheriffDeath");
            int index = 0;
            foreach (var model in session.Models)
            {
                summary.WriteLine(string.Join(",", Quote(model.Name), Quote(model.Role), model.Attempts, model.Completed, model.Capped, model.Wins,
                    Number(model.Elo), Number(model.WinRate), Number(model.AverageTurns), Number(model.AverageHandSize), model.DeputyBangsAtSheriff, model.SheriffDeaths, model.EndedOnSheriffDeath));
                foreach (var point in model.Points)
                    points.WriteLine(string.Join(",", Quote(model.Name), point.Game, Number(point.LearnerWinRate), Number(point.SheriffWinRate), Number(point.BanditWinRate), Number(point.RenegadeWinRate), Number(point.AverageTurns), Number(point.AverageHandSize), Number(point.DeputyBangsAtSheriff), Number(point.Elo)));
                for (int i = 0; i < model.Rewards.Length; i++) rewards.WriteLine($"{Quote(model.Name)},{i + 1},{Number(model.Rewards[i])}");
                html.Append($"<section><h2>{WebUtility.HtmlEncode(model.Name)}</h2><p>{model.Role} · {model.Completed} completed games · {model.Capped} capped · win rate {Number(model.WinRate)}% · average turns {Number(model.AverageTurns)}</p><div class='charts'>");
                foreach (var chart in TrainingCharts.Create(session, model))
                {
                    string image = $"charts/agent-{index:000}-{chart.Key}.png";
                    var plot = new ScottPlot.Plot();
                    TrainingCharts.Draw(plot, chart);
                    plot.SavePng(Path.Combine(temporary, image), 1100, 650);
                    html.Append($"<figure><img src='{image}' alt='{WebUtility.HtmlEncode(chart.Title)}'></figure>");
                }
                html.Append("</div></section>");
                index++;
            }
            string raw = Path.Combine(folder, "statistics", "games.jsonl");
            if (File.Exists(raw))
            {
                var limits = session.Models.ToDictionary(model => model.Name, model => model.Attempts);
                using var input = new StreamReader(new FileStream(raw, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                using var output = new StreamWriter(Path.Combine(temporary, "games.jsonl"));
                using var csv = new StreamWriter(Path.Combine(temporary, "games.csv"));
                csv.WriteLine("Learner,Attempt,Capped,Winner,Turns,HandCardTotal,HandCardSamples,DeputyBangsAtSheriff,SheriffDeathTurn");
                while (input.ReadLine() is { } line)
                {
                    try
                    {
                        var game = JsonSerializer.Deserialize<TrainingGame>(line);
                        if (game is not null && limits.TryGetValue(game.Learner, out int limit) && game.Attempt <= limit)
                        {
                            output.WriteLine(line);
                            csv.WriteLine(string.Join(",", Quote(game.Learner), game.Attempt, game.Capped, game.Winner ?? "", game.Turns,
                                game.HandCardTotal, game.HandCardSamples, game.DeputyBangsAtSheriff, game.SheriffDeathTurn?.ToString() ?? ""));
                        }
                    }
                    catch (JsonException) { /* A live writer can leave one unfinished last line. */ }
                }
            }
            if (File.Exists(Path.Combine(temporary, "pool.json")))
            {
                string settings = File.ReadAllText(Path.Combine(temporary, "pool.json"));
                html.Append("<section><h2>Settings and model metadata</h2><pre>" + WebUtility.HtmlEncode(settings) + "</pre></section>");
                if (includeModels)
                {
                    using var metadata = JsonDocument.Parse(settings);
                    if (metadata.RootElement.TryGetProperty("Models", out var models))
                        foreach (var model in models.EnumerateArray())
                        {
                            string? name = model.GetProperty("Name").GetString();
                            if (model.GetProperty("State").GetString() != "Completed" || name is null || Path.GetFileName(name) != name) continue;
                            string checkpoint = Path.Combine(folder, name);
                            if (File.Exists(checkpoint))
                            {
                                using var input = File.OpenRead(checkpoint);
                                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
                                if (model.TryGetProperty("Sha256", out var expected) && expected.GetString() is { } recorded && !hash.Equals(recorded, StringComparison.OrdinalIgnoreCase))
                                    throw new IOException($"A saved checkpoint has changed: {name}");
                                File.Copy(checkpoint, Path.Combine(temporary, name));
                            }
                        }
                }
            }
            html.Append("<p>Charts describe training history, not an independent evaluation of the final policies. Last-game lives and attack matrices are included in statistics.json; games.jsonl contains completed-game summaries and capped attempts.</p></html>");
            if (includeModels)
            {
                int inputIndex = 0;
                foreach (var input in session.InputCheckpoints)
                {
                    if (!File.Exists(input.Key)) throw new FileNotFoundException("An input checkpoint is unavailable. Uncheck Include saved models to export statistics only.", input.Key);
                    using var stream = File.OpenRead(input.Key);
                    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                    if (!hash.Equals(input.Value, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"An input checkpoint has changed since training: {Path.GetFileName(input.Key)}");
                    Directory.CreateDirectory(Path.Combine(temporary, "input-models"));
                    File.Copy(input.Key, Path.Combine(temporary, "input-models", $"{++inputIndex:000}-{Path.GetFileName(input.Key)}"));
                }
            }
            File.WriteAllText(Path.Combine(temporary, "report.html"), html.ToString());
            points.Dispose(); rewards.Dispose(); summary.Dispose();
            SingleFileReport.Save(temporary, destination);
        }
        finally
        {
            // Both paths are freshly generated, fully qualified temporary paths owned by this export.
            DeleteTemporary(temporary);
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static string Number(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";

    internal static void DeleteTemporary(string folder)
    {
        string full = Path.GetFullPath(folder);
        string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        string name = Path.GetFileName(full);
        if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) ||
            !(name.StartsWith("bang-report-", StringComparison.Ordinal) || name.StartsWith("bang-ranking-", StringComparison.Ordinal)))
            throw new InvalidOperationException("Refusing to delete an unexpected temporary path.");
        if (Directory.Exists(full)) Directory.Delete(full, true);
    }
}
