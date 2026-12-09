using System.Globalization;
using System.IO;
using ScottPlot;
using ScottPlot.TickGenerators;
using ScottPlot.WPF;

namespace BangSimulatorGui;

internal sealed record SqlChartData(SqlRows Main, SqlRows? X, SqlRows? Y, SqlRows? Series)
{
    public bool Truncated => new[] { Main, X, Y, Series }.Any(rows => rows?.Truncated == true);
}

internal static class SqlStatisticsCharts
{
    internal sealed record Point(object? X, object? Y, object? Series);

    public static Point[] Bind(SqlReport template, SqlChartData data)
    {
        var x = Axis(template.X, data.X, data.Main, template.MainKey, "X", fallback: index => index + 1);
        var y = Axis(template.Y, data.Y, data.Main, template.MainKey, "Y");
        var series = Axis(template.Series, data.Series, data.Main, template.MainKey, "Series", fallback: _ => "");
        return data.Main.Rows.Select((_, index) => new Point(x(index), y(index), series(index))).ToArray();
    }

    private static Func<int, object?> Axis(SqlAxis axis, SqlRows? separate, SqlRows main, string mainKey,
        string name, Func<int, object?>? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(axis.Column))
            return fallback ?? throw new InvalidDataException($"Choose a column for the {name} axis.");
        var source = separate ?? main;
        int valueIndex = source.IndexOf(axis.Column.Trim());
        if (separate == null) return i => source.Rows[i][valueIndex];
        if (string.IsNullOrWhiteSpace(axis.Key))
        {
            if (source.Rows.Length == 1) return _ => source.Rows[0][valueIndex];
            if (source.Rows.Length != main.Rows.Length || source.Truncated || main.Truncated)
                throw new InvalidDataException($"The {name} query needs a matching key or one result per main row in the same order.");
            return i => source.Rows[i][valueIndex];
        }
        if (string.IsNullOrWhiteSpace(mainKey))
            throw new InvalidDataException($"Select a main query key to match the {name} query.");
        if (source.Truncated)
            throw new InvalidDataException($"Limit the {name} query so every key fits in the preview.");
        int mainIndex = main.IndexOf(mainKey.Trim());
        int keyIndex = source.IndexOf(axis.Key.Trim());
        var matches = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var row in source.Rows)
        {
            if (row[keyIndex] == null) continue;
            string key = SqlRows.Display(row[keyIndex]);
            if (!matches.TryAdd(key, row[valueIndex]))
                throw new InvalidDataException($"The {name} query has duplicate key '{key}'. Return one value per key.");
        }
        return i => main.Rows[i][mainIndex] is { } key ? matches.GetValueOrDefault(SqlRows.Display(key)) : null;
    }

    public static WpfPlot Create(SqlReport template, SqlChartData data)
    {
        if (template.Chart == SqlChartType.Heatmap && string.IsNullOrWhiteSpace(template.Series.Column))
            throw new InvalidDataException("Choose the heatmap's numeric cell value under Series / value.");
        var points = Bind(template, data);
        var chart = new WpfPlot();
        var plot = chart.Plot;
        string xLabel = First(template.XTitle, template.X.Column, "Row number");
        string yLabel = First(template.YTitle, template.Y.Column, "Value");
        plot.Title(First(template.Title, template.Name));
        plot.XLabel(template.Chart == SqlChartType.Histogram ? First(template.XTitle, template.Y.Column, "Value") : xLabel);
        plot.YLabel(template.Chart == SqlChartType.Histogram ? First(template.YTitle, "Rows") : yLabel);
        if (template.Chart == SqlChartType.Heatmap)
            Heatmap(plot, points);
        else
            Cartesian(plot, points, template.Chart);
        plot.Axes.AutoScale();
        return chart;
    }

    private static string First(params string[] labels) => labels.First(label => !string.IsNullOrWhiteSpace(label));
    private static double? Number(object? value)
    {
        if (value is not (double or float or long or int or decimal)) return null;
        double result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return double.IsFinite(result) ? result : null;
    }

    private static void Heatmap(Plot plot, Point[] points)
    {
        var cells = points.Where(point => point.X != null && point.Y != null && Number(point.Series) != null).ToArray();
        if (cells.Length == 0) throw new InvalidDataException("A heatmap needs X and Y labels and numeric cell values.");
        var xs = cells.Select(cell => SqlRows.Display(cell.X)).Distinct().ToArray();
        var ys = cells.Select(cell => SqlRows.Display(cell.Y)).Distinct().ToArray();
        if (xs.Length > 80 || ys.Length > 80) throw new InvalidDataException("Use up to 80 categories on each heatmap axis.");
        var xIndex = Indices(xs);
        var yIndex = Indices(ys);
        var matrix = new double[ys.Length, xs.Length];
        for (int y = 0; y < ys.Length; y++)
            for (int x = 0; x < xs.Length; x++) matrix[y, x] = double.NaN;
        foreach (var cell in cells)
        {
            int x = xIndex[SqlRows.Display(cell.X)], y = yIndex[SqlRows.Display(cell.Y)];
            if (!double.IsNaN(matrix[y, x]))
                throw new InvalidDataException("The heatmap needs one value per X/Y pair. Use GROUP BY in SQL.");
            matrix[y, x] = Number(cell.Series)!.Value;
        }
        var heatmap = plot.Add.Heatmap(matrix);
        heatmap.Rectangle = new CoordinateRect(-.5, xs.Length - .5, -.5, ys.Length - .5);
        plot.Add.ColorBar(heatmap);
        Ticks(plot, xs);
        plot.Axes.Left.TickGenerator = new NumericManual(ys.Reverse().Select((label, index) => new Tick(index, label)).ToArray());
    }

    private static void Cartesian(Plot plot, Point[] points, SqlChartType style)
    {
        bool histogram = style == SqlChartType.Histogram;
        var usable = points.Where(point => (histogram || point.X != null) && Number(point.Y) != null).ToArray();
        if (usable.Length == 0) throw new InvalidDataException("Choose a numeric Y column and rows with axis values.");
        var groups = usable.GroupBy(point => SqlRows.Display(point.Series)).ToArray();
        if (groups.Length > 20) throw new InvalidDataException("Use up to 20 chart series. Filter or group the data in SQL.");
        var palette = new ScottPlot.Palettes.Category10();
        if (histogram)
        {
            double min = usable.Min(point => Number(point.Y)!.Value);
            double max = usable.Max(point => Number(point.Y)!.Value);
            if (min == max) { min -= .5; max += .5; }
            const int bins = 20;
            double width = (max - min) / bins;
            for (int index = 0; index < groups.Length; index++)
            {
                var heights = new int[bins];
                foreach (var point in groups[index])
                    heights[Math.Clamp((int)((Number(point.Y)!.Value - min) / width), 0, bins - 1)]++;
                plot.Add.Bars(heights.Select((height, bin) => new Bar { Position = min + width * (bin + .5),
                    Value = height, Size = width * .9, FillColor = palette.GetColor(index).WithAlpha(.65) }).ToArray())
                    .LegendText = groups[index].Key;
            }
        }
        else if (style is SqlChartType.GroupedBars or SqlChartType.StackedBars)
        {
            string[] labels = usable.Select(point => SqlRows.Display(point.X)).Distinct().ToArray();
            if (labels.Length > 80) throw new InvalidDataException("Use up to 80 categories for a bar chart.");
            var xIndex = Indices(labels);
            var positive = new double[labels.Length];
            var negative = new double[labels.Length];
            for (int index = 0; index < groups.Length; index++)
            {
                var drawn = new HashSet<int>();
                var bars = new List<Bar>();
                foreach (var point in groups[index])
                {
                    int x = xIndex[SqlRows.Display(point.X)];
                    if (!drawn.Add(x)) throw new InvalidDataException("Use GROUP BY to return one bar height per category and series.");
                    double value = Number(point.Y)!.Value;
                    bool stacked = style == SqlChartType.StackedBars;
                    double width = stacked ? .8 : .8 / groups.Length;
                    double baseline = stacked ? (value >= 0 ? positive[x] : negative[x]) : 0;
                    bars.Add(new Bar { Position = stacked ? x : x - .4 + (index + .5) * width, Size = width,
                        Value = baseline + value, ValueBase = baseline, FillColor = palette.GetColor(index) });
                    if (value >= 0) positive[x] += value;
                    else negative[x] += value;
                }
                plot.Add.Bars(bars).LegendText = groups[index].Key;
            }
            Ticks(plot, labels);
        }
        else
        {
            bool numeric = usable.All(point => Number(point.X) != null);
            var labels = numeric ? [] : usable.Select(point => SqlRows.Display(point.X)).Distinct().ToArray();
            if (labels.Length > 80) throw new InvalidDataException("Choose a numeric X axis or up to 80 categories.");
            var xIndex = Indices(labels);
            double X(Point point) => numeric ? Number(point.X)!.Value : xIndex[SqlRows.Display(point.X)];
            for (int index = 0; index < groups.Length; index++)
            {
                var series = groups[index].ToArray();
                var scatter = plot.Add.Scatter(series.Select(X).ToArray(), series.Select(point => Number(point.Y)!.Value).ToArray(),
                    palette.GetColor(index));
                scatter.LegendText = groups[index].Key;
                scatter.LineWidth = style == SqlChartType.Scatter ? 0 : 1.5f;
                scatter.MarkerSize = style == SqlChartType.Scatter ? (series.Length > 2000 ? 2 : 5) : (series.Length > 200 ? 0 : 4);
            }
            if (!numeric) Ticks(plot, labels);
        }
        if (groups.Any(group => group.Key.Length > 0)) plot.ShowLegend();
    }

    private static Dictionary<string, int> Indices(string[] labels) =>
        labels.Select((label, index) => (label, index)).ToDictionary(item => item.label, item => item.index);

    private static void Ticks(Plot plot, string[] labels)
    {
        plot.Axes.Bottom.TickGenerator = new NumericManual(labels.Select((label, index) => new Tick(index, label)).ToArray());
        if (labels.Length > 6) plot.Axes.Bottom.TickLabelStyle.Rotation = -45;
    }
}
