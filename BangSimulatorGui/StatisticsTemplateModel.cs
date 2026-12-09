using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BangSimulatorGui;

internal enum StatSource { Games, Players, Life, Bangs, Rules, CardMemory, Rewards }
internal enum StatMode { Summary, Rows }
internal enum StatOperation { Count, Sum, Average, WeightedAverage, Minimum, Maximum, Median, StandardDeviation, NonZeroPercent }
internal enum StatView { Table, Line, Bars, Heatmap }
internal enum StatComparison { Equal, NotEqual, Contains, AtLeast, AtMost, Present, Missing }

internal sealed record StatFilter(string Field, StatComparison Comparison, string Value);

internal sealed record StatTemplate
{
    public string Name { get; init; } = "Game length";
    public StatMode Mode { get; init; }
    public StatSource Source { get; init; } = StatSource.Games;
    public StatSource[] AdditionalSources { get; init; } = [];
    public int? FirstGame { get; init; }
    public int? LastGame { get; init; }
    public string[]? Columns { get; init; }
    public string Metric { get; init; } = "turns";
    public StatOperation Operation { get; init; } = StatOperation.Average;
    public string GroupBy { get; init; } = "";
    public string SeriesBy { get; init; } = "";
    public int GamesPerBlock { get; init; } = 100;
    public StatView View { get; init; } = StatView.Table;
    public StatFilter[] Filters { get; init; } = [];
}

internal sealed record StatDocument(int Version, StatTemplate[] Templates);

internal static class StatisticsTemplateFile
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static string Write(IEnumerable<StatTemplate> templates) =>
        JsonSerializer.Serialize(new StatDocument(2, templates.ToArray()), Options);

    public static StatTemplate[] Read(string json)
    {
        var document = JsonSerializer.Deserialize<StatDocument>(json, Options);
        if (document?.Version is not (1 or 2) || document.Templates == null)
            throw new InvalidDataException("This file does not contain a supported statistics template collection.");

        foreach (var template in document.Templates)
            StatisticsTemplateData.Validate(template);

        return document.Templates;
    }

    public static List<StatTemplate> Defaults() =>
    [
        new()
        {
            Name = "Average hand size", Metric = "handAverage", Operation = StatOperation.WeightedAverage,
            GroupBy = "gameBlock", View = StatView.Line
        },
        new()
        {
            Name = "Win rate by team", Source = StatSource.Players, Metric = "won",
            GroupBy = "team", Operation = StatOperation.Average, View = StatView.Bars,
            Filters = [new("teamRepresentative", StatComparison.Equal, "1")]
        },
        new()
        {
            Name = "Games where a Deputy targeted the Sheriff", Metric = "deputyBangs",
            Operation = StatOperation.NonZeroPercent, Filters = [new("hasDeputy", StatComparison.Equal, "1")]
        },
        new()
        {
            Name = "Who targeted whom", Source = StatSource.Bangs, Metric = "bangs",
            Operation = StatOperation.Sum, GroupBy = "target", SeriesBy = "player", View = StatView.Heatmap
        },
        new()
        {
            Name = "Game end on the Sheriff's death turn", Metric = "endedOnDeath", Operation = StatOperation.Average
        },
        new()
        {
            Name = "PPO evaluation checks", Source = StatSource.Rules, Metric = "violations",
            Operation = StatOperation.Sum, GroupBy = "check",
            Filters = [new("check", StatComparison.Equal, "PpoEvaluation")]
        },
        new()
        {
            Name = "PPO buffer writes during evaluation", Metric = "ppoWrites", Operation = StatOperation.Sum,
            GroupBy = "gameBlock", View = StatView.Bars
        },
        new()
        {
            Name = "Life points over time by role", Source = StatSource.Life, Metric = "lifePercent",
            GroupBy = "turnIndex", SeriesBy = "role", View = StatView.Line
        },
        new()
        {
            Name = "All player rows", Mode = StatMode.Rows, Source = StatSource.Players
        }
    ];
}
