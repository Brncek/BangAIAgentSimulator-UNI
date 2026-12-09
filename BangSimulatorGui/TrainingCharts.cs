using BangSimulatorTraining;
using ScottPlot;

namespace BangSimulatorGui;

internal sealed record ChartSeries(string Name, double[] X, double[] Y);
internal sealed record TrainingChart(string Key, string Title, string XLabel, ChartSeries[] Series, string[]? BarLabels = null);

internal static class TrainingCharts
{
    public static List<TrainingChart> Create(TrainingSessionStatistics session, AgentTrainingStatistics model)
    {
        var points = model.Points;
        double[] x = points.Select(point => (double)point.Game).ToArray();
        ChartSeries Series(string name, Func<TrainingPoint, double> select) => new(name, x, points.Select(select).ToArray());
        var elo = session.Ratings.Where(point => point.Values.ContainsKey(model.Name)).ToArray();
        var charts = new List<TrainingChart>
        {
            new("win-rate", "Win rate · last 100 completed games (%)", "Agent game", [
                Series("Learner", point => point.LearnerWinRate), Series("Sheriff team", point => point.SheriffWinRate),
                Series("Bandits", point => point.BanditWinRate), Series("Renegade", point => point.RenegadeWinRate)]),
            new("elo", "Overall Elo · entire session", "All completed games", [new("Elo", elo.Select(point => (double)point.Game).ToArray(), elo.Select(point => point.Values[model.Name]).ToArray())]),
            new("turns", "Average turns · last 100 games", "Agent game", [Series("Turns", point => point.AverageTurns)]),
            new("rewards", "Actual learner reward · rolling mean (100)", "Reward sample", [new("Reward", Enumerable.Range(1, model.Rewards.Length).Select(i => (double)i).ToArray(), MovingAverage(model.Rewards))]),
            new("hand-size", "Average hand size · last 100 games", "Agent game", [new("Cards", points.Where(point => point.AverageHandSize is not null).Select(point => (double)point.Game).ToArray(), points.Where(point => point.AverageHandSize is not null).Select(point => point.AverageHandSize!.Value).ToArray())]),
            new("deputy-attacks", "Deputy BANGs at Sheriff · rolling average", "Agent game", [Series("BANGs per game", point => point.DeputyBangsAtSheriff)])
        };
        if (model.LastGame is { } last)
        {
            string Label(int i) => $"P{i + 1} {last.Roles.ElementAtOrDefault(i) ?? ""}";
            int players = last.Players.Length;
            charts.Add(new("last-lives", "Lives · last completed game", "Turn snapshot", Enumerable.Range(0, players).Select(i =>
                new ChartSeries(Label(i), Enumerable.Range(0, last.Lives.Length).Select(n => (double)n).ToArray(),
                    last.Lives.Select(lives => (double)lives.ElementAtOrDefault(i)).ToArray())).ToArray()));
            for (int i = 0; i < last.Bangs.Length; i++)
            {
                int shooter = i;
                var targets = Enumerable.Range(0, last.Bangs[i].Length).Where(target => target != shooter).ToArray();
                charts.Add(new($"last-bangs-{i + 1}", $"{Label(i)} · BANG targets in last game", "Target", [
                    new("BANGs", Enumerable.Range(0, targets.Length).Select(n => (double)n).ToArray(), targets.Select(target => (double)last.Bangs[shooter][target]).ToArray())],
                    targets.Select(Label).ToArray()));
            }
        }
        return charts;
    }

    public static void Draw(Plot plot, TrainingChart chart)
    {
        plot.Clear();
        plot.Title(chart.Title);
        plot.XLabel(chart.XLabel);
        if (chart.BarLabels is { } labels && chart.Series.Length > 0)
        {
            var data = chart.Series[0];
            plot.Add.Bars(data.Y.Select((value, i) => new Bar { Position = i, Value = value }).ToList());
            plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(labels.Select((label, i) => new Tick(i, label)).ToArray());
        }
        else
        {
            foreach (var series in chart.Series.Where(series => series.X.Length > 0))
            {
                var line = plot.Add.Scatter(series.X, series.Y);
                line.LegendText = series.Name;
                line.MarkerSize = series.X.Length == 1 ? 3 : 0;
            }
            if (chart.Series.Length > 1) plot.ShowLegend();
        }
    }

    private static double[] MovingAverage(float[] rewards)
    {
        var result = new double[rewards.Length];
        double sum = 0;
        for (int i = 0; i < rewards.Length; i++)
        {
            sum += rewards[i];
            if (i >= 100) sum -= rewards[i - 100];
            result[i] = sum / Math.Min(i + 1, 100);
        }
        return result;
    }
}
