using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScottPlot;
using ScottPlot.TickGenerators;
using ScottPlot.WPF;
using BangSimulatorLib.Game;

namespace BangSimulatorGui;

public partial class StatisticsTemplatesWindow : Window
{
    private sealed record Choice<T>(T Key, string Name);
    private sealed record Draft(StatTemplate Template, string BlockSize);
    private sealed record DraftPreview(StatTemplate Template, StatResultRow[] Rows);
    private readonly List<StatTemplate> templates;
    private readonly StatisticsRun? run;
    private readonly List<StatFilter> filters = [];
    private readonly Dictionary<int, StatResultRow[]> results = [];
    private readonly Dictionary<StatTemplate, Draft> drafts = new(ReferenceEqualityComparer.Instance);
    private readonly CancellationTokenSource cancellation = new();
    private int selected = -1;
    private bool updating;
    private bool busy;
    private bool edited;
    private bool closed;
    private DraftPreview? preview;

    private static readonly Choice<StatSource>[] Sources =
    [
        new(StatSource.Games, "Games"), new(StatSource.Players, "Players by game"),
        new(StatSource.Life, "Life points by turn"), new(StatSource.Bangs, "BANG! plays between players"),
        new(StatSource.Rules, "Rule and PPO checks"), new(StatSource.CardMemory, "Card memory"),
        new(StatSource.Rewards, "Agent rewards")
    ];

    private static readonly Choice<StatOperation>[] Operations =
    [
        new(StatOperation.Count, "Row count"), new(StatOperation.Sum, "Sum"),
        new(StatOperation.Average, "Mean"), new(StatOperation.WeightedAverage, "Weighted mean"),
        new(StatOperation.Minimum, "Minimum"), new(StatOperation.Maximum, "Maximum"),
        new(StatOperation.Median, "Median"), new(StatOperation.StandardDeviation, "Standard deviation"),
        new(StatOperation.NonZeroPercent, "Nonzero share (%)")
    ];

    private static readonly Choice<StatComparison>[] Comparisons =
    [
        new(StatComparison.Equal, "Equals"), new(StatComparison.NotEqual, "Does not equal"),
        new(StatComparison.Contains, "Contains"), new(StatComparison.AtLeast, "At least"),
        new(StatComparison.AtMost, "At most"), new(StatComparison.Present, "Has a value"),
        new(StatComparison.Missing, "Is missing")
    ];

    internal StatisticsTemplatesWindow(List<StatTemplate> templates, StatisticsRun? run)
    {
        this.templates = templates;
        this.run = run;
        updating = true;
        InitializeComponent();
        SetChoices(SourceBox, Sources, StatSource.Games);
        SetChoices(OperationBox, Operations, StatOperation.Average);
        SetChoices(ComparisonBox, Comparisons, StatComparison.Equal);
        SetChoices(ViewBox, new Choice<StatView>[]
        {
            new(StatView.Table, "Table"), new(StatView.Line, "Line chart"),
            new(StatView.Bars, "Bar chart"), new(StatView.Heatmap, "Heatmap")
        }, StatView.Table);
        RunLabel.Text = run == null ? "No completed batch" :
            $"Latest batch · {run.Games.Length:N0} games · {run.Players.Length} players";
        Status.Text = run == null ? "You can edit templates now. Run a batch to render them." :
            "Select a template to render it using the latest batch.";
        ShowSelection(templates.Count == 0 ? -1 : 0);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        cancellation.Cancel();
        if (!busy) cancellation.Dispose();
        base.OnClosed(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (HasUnsavedDrafts())
            e.Cancel = MessageBox.Show(this, "Close the window and discard unsaved template changes?",
                "Statistics templates", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK;
        base.OnClosing(e);
    }

    private static void SetChoices<T>(ComboBox box, IEnumerable<Choice<T>> choices, T selectedValue)
    {
        box.DisplayMemberPath = "Name";
        box.SelectedValuePath = "Key";
        box.ItemsSource = choices;
        box.SelectedValue = selectedValue;
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
    }

    private void ShowSelection(int index)
    {
        updating = true;
        preview = null;
        TemplateList.ItemsSource = templates.ToArray();
        TemplateList.SelectedIndex = index;
        selected = index;
        if (index >= 0)
        {
            var saved = templates[index];
            if (!drafts.Remove(saved, out var draft)) draft = SavedDraft(saved);
            var template = draft.Template;
            NameBox.Text = template.Name;
            SourceBox.SelectedValue = template.Source;
            OperationBox.SelectedValue = template.Operation;
            ViewBox.SelectedValue = template.View;
            BlockBox.Text = draft.BlockSize;
            filters.Clear();
            filters.AddRange(template.Filters);
            PopulateSource(template.Source, template.Metric, template.GroupBy, template.SeriesBy);
        }
        updating = false;
        RefreshControls();
        ShowResult();
    }

    private void RefreshControls()
    {
        bool hasSelection = selected >= 0;
        bool hasDraft = HasCurrentDraft();
        Editor.IsEnabled = hasSelection && !busy;
        TemplateList.IsEnabled = !busy;
        DuplicateButton.IsEnabled = RemoveButton.IsEnabled = hasSelection && !busy;
        RenderButton.IsEnabled = hasSelection && run != null && !busy;
        RenderAllButton.IsEnabled = templates.Count > 0 && run != null && !busy;
        SaveTemplateButton.IsEnabled = RevertTemplateButton.IsEnabled = hasDraft && !busy;
        DraftStatus.Visibility = hasDraft ? Visibility.Visible : Visibility.Hidden;
        MetricBox.IsEnabled = OperationBox.SelectedValue is not StatOperation.Count;
        BlockPanel.Visibility = GroupBox.SelectedValue as string == "gameBlock" || SeriesBox.SelectedValue as string == "gameBlock"
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PopulateSource(StatSource source, string metric, string group, string series)
    {
        var fields = StatisticsTemplateData.Fields(source);
        var choices = fields.Select(f => new Choice<string>(f.Key, f.Name)).ToArray();
        Choice<string>[] groups = [new("", "No grouping"), .. choices];
        SetChoices(MetricBox, fields.Where(f => f.Numeric).Select(f => new Choice<string>(f.Key, f.Name)), metric);
        if (metric.Length == 0 && OperationBox.SelectedValue is StatOperation.Count) MetricBox.SelectedIndex = -1;
        SetChoices(GroupBox, groups, group);
        SetChoices(SeriesBox, groups, series);
        SetChoices(FilterFieldBox, choices, "");
        SourceDetail.Text = source switch
        {
            StatSource.Games => "One row per completed game.",
            StatSource.Players => "One row per player per game. Player IDs stay the same when seats change.",
            StatSource.Life => "One life total per player per completed turn, including the opening state.",
            StatSource.Bangs => "One row per attacker and target pair per game, including zero counts.",
            StatSource.Rules => "One row per rule with cases actually checked in a game.",
            StatSource.CardMemory => "Cards retained at the end of each game, subject to the configured memory limit.",
            StatSource.Rewards => "Each agent's rewards in the order they were recorded.",
            _ => ""
        };
        RefreshFilters();
        UpdateFilterValues();
    }

    private void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updating || SourceBox.SelectedValue is not StatSource source) return;
        var fields = StatisticsTemplateData.Fields(source);
        filters.RemoveAll(filter => !fields.Any(field => field.Key == filter.Field));
        updating = true;
        PopulateSource(source, MetricBox.SelectedValue as string ?? "", GroupBox.SelectedValue as string ?? "",
            SeriesBox.SelectedValue as string ?? "");
        updating = false;
        DraftChanged();
    }

    private void Editor_Changed(object sender, RoutedEventArgs e) => DraftChanged();

    private void DraftChanged()
    {
        if (updating) return;
        if (preview != null)
        {
            preview = null;
            ShowResult();
        }
        RefreshControls();
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) UpdateFilterValues();
    }

    private void UpdateFilterValues()
    {
        string value = FilterValueBox.Text;
        FilterValueBox.ItemsSource = (FilterFieldBox.SelectedValue as string) switch
        {
            "check" => Enum.GetNames<RuleCheck>(),
            "player" or "target" => run?.Players.Select(player => player.Name).ToArray(),
            "agent" or "targetAgent" => run?.Players.Select(player => player.Agent).Distinct().ToArray(),
            "role" or "targetRole" => Enum.GetValues<PlayerRole>().Select(StatisticsTemplateData.RoleLabel).ToArray(),
            "winner" or "team" => Enum.GetValues<PlayerRole>().Where(role => role != PlayerRole.Deputy)
                .Select(StatisticsTemplateData.RoleLabel).ToArray(),
            "card" => Enum.GetValues<CardBangType>().Select(type => new Card(type, default, default).DisplayName).Order().ToArray(),
            "hasDeputy" or "verified" or "teamRepresentative" => new[] { "0", "1" },
            _ => null
        };
        FilterValueBox.Text = value;
        FilterValueBox.IsEnabled = ComparisonBox.SelectedValue is not (StatComparison.Present or StatComparison.Missing);
    }

    private void RefreshFilters()
    {
        if (SourceBox.SelectedValue is not StatSource source) return;
        FilterList.ItemsSource = filters.Select(filter =>
        {
            string field = StatisticsTemplateData.Fields(source).First(f => f.Key == filter.Field).Name;
            string comparison = Comparisons.First(c => c.Key == filter.Comparison).Name.ToLowerInvariant();
            return $"{field} · {comparison} {filter.Value}".TrimEnd();
        }).ToArray();
    }

    private void AddFilter_Click(object sender, RoutedEventArgs e)
    {
        if (FilterFieldBox.SelectedValue is not string field || SourceBox.SelectedValue is not StatSource source ||
            ComparisonBox.SelectedValue is not StatComparison comparison) return;

        string value = comparison is StatComparison.Present or StatComparison.Missing ? "" : FilterValueBox.Text.Trim();
        var filter = new StatFilter(field, comparison, value);
        try
        {
            StatisticsTemplateData.Validate(new StatTemplate { Source = source, Operation = StatOperation.Count, Filters = [filter] });
            filters.Add(filter);
            FilterValueBox.Text = "";
            RefreshFilters();
            DraftChanged();
            Status.Text = "Filter added. A row must match every filter.";
        }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
    }

    private void RemoveFilter_Click(object sender, RoutedEventArgs e)
    {
        if (FilterList.SelectedIndex < 0) return;
        filters.RemoveAt(FilterList.SelectedIndex);
        RefreshFilters();
        DraftChanged();
    }

    private static Draft SavedDraft(StatTemplate template) => new(template, template.GamesPerBlock.ToString());

    private Draft CurrentDraft()
    {
        var saved = templates[selected];
        var draft = saved with
        {
            Name = NameBox.Text,
            Source = (StatSource)SourceBox.SelectedValue,
            Metric = MetricBox.SelectedValue as string ?? "",
            Operation = (StatOperation)OperationBox.SelectedValue,
            GroupBy = GroupBox.SelectedValue as string ?? "",
            SeriesBy = SeriesBox.SelectedValue as string ?? "",
            View = (StatView)ViewBox.SelectedValue,
            Filters = saved.Filters.SequenceEqual(filters) ? saved.Filters : filters.ToArray()
        };
        return new(draft, BlockBox.Text);
    }

    private bool HasCurrentDraft() => selected >= 0 && CurrentDraft() != SavedDraft(templates[selected]);
    private bool HasUnsavedDrafts() => drafts.Count > 0 || HasCurrentDraft();

    private void KeepDraft()
    {
        if (selected < 0) return;
        var saved = templates[selected];
        var draft = CurrentDraft();
        if (draft != SavedDraft(saved)) drafts[saved] = draft;
    }

    private bool TryGetTemplate(Draft draft, out StatTemplate template)
    {
        template = draft.Template;
        try
        {
            if (!int.TryParse(draft.BlockSize, out int blockSize) || blockSize < 1)
            {
                if (BlockPanel.Visibility == Visibility.Visible) throw new InvalidDataException("Games per block must be a positive whole number.");
                blockSize = draft.Template.GamesPerBlock;
            }
            template = draft.Template with { Name = draft.Template.Name.Trim(), GamesPerBlock = blockSize };
            StatisticsTemplateData.Validate(template);
            return true;
        }
        catch (InvalidDataException ex) { Status.Text = ex.Message; return false; }
    }

    private void Template_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updating) return;
        int next = TemplateList.SelectedIndex;
        KeepDraft();
        ShowSelection(next);
    }

    private void SaveTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0 || !TryGetTemplate(CurrentDraft(), out var template)) return;
        var saved = templates[selected];
        if (template != saved)
        {
            templates[selected] = template;
            if (preview != null) results[selected] = preview.Rows;
            else results.Remove(selected);
            edited = true;
        }
        ShowSelection(selected);
        Status.Text = "Template changes saved.";
    }

    private void RevertTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0) return;
        ShowSelection(selected);
        Status.Text = "Restored the saved template.";
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        KeepDraft();
        templates.Add(new StatTemplate { Name = $"New statistic {templates.Count + 1}" });
        edited = true;
        ShowSelection(templates.Count - 1);
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0) return;
        KeepDraft();
        var template = templates[selected];
        templates.Add(template with { Name = $"{template.Name} (copy)" });
        edited = true;
        ShowSelection(templates.Count - 1);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0) return;
        templates.RemoveAt(selected);
        results.Clear();
        edited = true;
        ShowSelection(Math.Min(selected, templates.Count - 1));
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", DefaultExt = ".json",
            AddExtension = true, FileName = "statistics-templates.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, StatisticsTemplateFile.Write(templates));
            edited = false;
            Status.Text = $"Saved {templates.Count:N0} templates · {Path.GetFileName(dialog.FileName)}" +
                (HasUnsavedDrafts() ? " · Use Save changes to include drafts in the export." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var loaded = StatisticsTemplateFile.Read(File.ReadAllText(dialog.FileName));
            if ((edited || HasUnsavedDrafts()) && MessageBox.Show(this, "Loading this file will replace your unsaved templates and edits.",
                "Load collection", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            templates.Clear();
            templates.AddRange(loaded);
            results.Clear();
            drafts.Clear();
            edited = false;
            ShowSelection(templates.Count == 0 ? -1 : 0);
            Status.Text = $"Loaded {templates.Count:N0} templates" +
                (run == null ? " · Ready to render after your next batch." : " · Ready to render using the latest batch.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Status.Text = $"Could not load templates. {ex.Message}";
        }
    }

    private async void Render_Click(object sender, RoutedEventArgs e) => await Render(all: false);
    private async void RenderAll_Click(object sender, RoutedEventArgs e) => await Render(all: true);

    private async Task Render(bool all)
    {
        if (busy || run == null || !all && selected < 0) return;
        StatTemplate? draft = null;
        if (!all)
        {
            var current = CurrentDraft();
            if (current != SavedDraft(templates[selected]) && !TryGetTemplate(current, out draft)) return;
        }
        (StatTemplate template, int index)[] jobs = all
            ? templates.Select((template, index) => (template, index)).ToArray()
            : [(draft ?? templates[selected], selected)];
        busy = true;
        RefreshControls();
        Status.Text = $"Calculating {jobs.Length:N0} templates…";
        try
        {
            var computed = await Task.Run(() => jobs.Select(job =>
                (job.index, Rows: StatisticsTemplateData.Evaluate(run, job.template, cancellation.Token))).ToArray());
            if (closed) return;
            preview = draft == null ? null : new DraftPreview(draft, computed[0].Rows);
            if (preview == null)
                foreach (var item in computed) results[item.index] = item.Rows;
            ShowResult();
            Status.Text = all ? $"Calculated {computed.Length:N0} saved templates. Select one to view its results." :
                computed[0].Rows.Length == 0 ? "There are no samples for this metric and these filters." :
                $"Result rows: {computed[0].Rows.Length:N0}.";
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex)
        {
            if (!closed) Status.Text = $"Calculation failed. {ex.Message}";
        }
        finally
        {
            busy = false;
            if (closed) cancellation.Dispose();
            else RefreshControls();
        }
    }

    private void ShowResult()
    {
        ResultGrid.ItemsSource = null;
        ChartHost.Content = null;
        ChartTab.IsEnabled = false;
        PreviewTabs.SelectedItem = TableTab;
        var rows = preview?.Rows ?? results.GetValueOrDefault(selected);
        if (rows == null)
        {
            ResultHeading.Text = selected < 0 ? "Select or create a template" : "Template results";
            return;
        }
        var template = preview?.Template ?? templates[selected];
        string title = preview == null ? template.Name : $"{template.Name} · Draft preview";
        ResultHeading.Text = rows.Length > 0 ? title : $"{title} · " +
            (template.Source == StatSource.Rules || template.Metric == "ppoWrites" ? "no verified cases for this selection" : "no samples");
        var fields = StatisticsTemplateData.Fields(template.Source);
        GroupColumn.Header = fields.FirstOrDefault(f => f.Key == template.GroupBy)?.Name ?? "Group";
        SeriesColumn.Header = fields.FirstOrDefault(f => f.Key == template.SeriesBy)?.Name ?? "Series";
        SeriesColumn.Visibility = Visible(template.SeriesBy.Length > 0);
        GamesColumn.Visibility = Visible(template.Source != StatSource.Rewards);
        WeightColumn.Visibility = Visible(template.Operation == StatOperation.WeightedAverage);
        EvidenceColumn.Visibility = Visible(rows.Any(row => row.Evidence.Length > 0));
        ResultGrid.ItemsSource = rows;
        if (rows.Length == 0 || template.View == StatView.Table) return;
        ChartTab.IsEnabled = true;
        ChartHost.Content = CreateChart(template, rows, (string)GroupColumn.Header, (string)SeriesColumn.Header);
        PreviewTabs.SelectedItem = ChartTab;
    }

    private static Visibility Visible(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private static FrameworkElement CreateChart(StatTemplate template, StatResultRow[] rows, string groupName, string seriesName)
    {
        var groups = rows.Select(row => row.Group).Distinct().ToArray();
        var series = rows.Select(row => row.Series).Distinct().OrderBy(key => key.Number).ThenBy(key => key.Text).ToArray();
        bool numericLine = template.View == StatView.Line && groups.All(group => group.Number != null);
        if (template.View == StatView.Heatmap && (groups.Length > 40 || series.Length > 40) ||
            template.View != StatView.Heatmap && (series.Length > 20 || !numericLine && groups.Length > 60))
            return new TextBlock { Text = "This chart has too many categories. The table shows all results. Use filters or larger game blocks to display a chart.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14) };

        var chart = new WpfPlot();
        var plot = chart.Plot;
        var xByGroup = groups.Select((key, index) => (key, index)).ToDictionary(pair => pair.key, pair => pair.index);
        var yBySeries = series.Select((key, index) => (key, index)).ToDictionary(pair => pair.key, pair => pair.index);
        var categoryTicks = new NumericManual(groups.Select((key, i) => new Tick(i, key.Text)).ToArray());
        var colors = new ScottPlot.Palettes.Category10();
        string metric = StatisticsTemplateData.Fields(template.Source).FirstOrDefault(f => f.Key == template.Metric)?.Name ?? "";
        string measure = template.Operation == StatOperation.Count ? "Row count" :
            $"{Operations.First(o => o.Key == template.Operation).Name} · {metric}";
        plot.XLabel(template.GroupBy.Length == 0 ? "" : numericLine && template.GroupBy == "gameBlock" ? "First game in block" : groupName);
        if (template.View == StatView.Heatmap)
        {
            var matrix = new double[series.Length, groups.Length];
            for (int y = 0; y < series.Length; y++)
                for (int x = 0; x < groups.Length; x++)
                    matrix[y, x] = double.NaN;
            foreach (var row in rows) matrix[yBySeries[row.Series], xByGroup[row.Group]] = row.Value;
            var heatmap = plot.Add.Heatmap(matrix);
            heatmap.Rectangle = new CoordinateRect(-0.5, groups.Length - 0.5, -0.5, series.Length - 0.5);
            plot.Add.ColorBar(heatmap);
            plot.Title(measure);
            plot.YLabel(seriesName);
            plot.Axes.Left.TickGenerator = new NumericManual(series.Select((key, i) => new Tick(series.Length - 1 - i, key.Text)).Reverse().ToArray());
        }
        else
        {
            plot.YLabel(measure);
            foreach (var values in rows.GroupBy(row => row.Series))
            {
                int index = yBySeries[values.Key];
                var color = colors.GetColor(index);
                if (template.View == StatView.Bars)
                {
                    double width = .8 / series.Length;
                    var bars = plot.Add.Bars(values.Select(row => new Bar { Position = xByGroup[row.Group] - .4 + (index + .5) * width,
                        Size = width, Value = row.Value, FillColor = color }).ToArray());
                    bars.LegendText = values.Key.Text;
                }
                else
                {
                    var byGroup = values.ToDictionary(row => row.Group, row => row.Value);
                    var line = plot.Add.Scatter(groups.Select(key => numericLine ? key.Number!.Value : xByGroup[key]).ToArray(),
                        groups.Select(key => byGroup.GetValueOrDefault(key, double.NaN)).ToArray(), color);
                    line.LegendText = values.Key.Text;
                    line.MarkerSize = groups.Length > 100 ? 0 : 4;
                }
            }
            if (template.SeriesBy.Length > 0) plot.ShowLegend();
        }
        if (!numericLine)
        {
            plot.Axes.Bottom.TickGenerator = categoryTicks;
            if (groups.Length > 5) plot.Axes.Bottom.TickLabelStyle.Rotation = -45;
        }
        plot.Axes.AutoScale();
        return chart;
    }
}
