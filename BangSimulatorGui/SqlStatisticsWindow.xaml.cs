using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using ScottPlot.WPF;

namespace BangSimulatorGui;

public partial class SqlStatisticsWindow : Window
{
    private sealed record ChartChoice(SqlChartType Type, string Name);
    private sealed record ResultChoice(string Name, SqlRows Data);
    private sealed record QueryFailure(int Tab, string Message);
    private sealed record QueryPreview(SqlChartData? Data, QueryFailure? Failure = null);
    private readonly StatisticsStore store;
    private readonly SqlStatisticsQuery sql;
    private readonly Action<Window, long?> openVisual;
    private readonly List<SqlReport> templates;
    private readonly Dictionary<int, SqlReport> drafts = [];
    private readonly CancellationTokenSource cancellation = new();
    private int selected = -1;
    private bool updating = true, busy, closed;
    private (string Query, long? Run)? exportSource;
    private SqlReport? renderedTemplate;

    internal SqlStatisticsWindow(StatisticsStore store, long? run, Action<Window, long?> openVisual)
    {
        this.store = store;
        this.openVisual = openVisual;
        sql = new SqlStatisticsQuery(store);
        templates = store.ReadTemplates() is string content ? SqlReportFile.Read(content).ToList() : SqlReportFile.Defaults();
        InitializeComponent();
        ChartTypeBox.ItemsSource = new ChartChoice[]
        {
            new(SqlChartType.Table, "Table only"), new(SqlChartType.Line, "Line"), new(SqlChartType.Scatter, "Scatter"),
            new(SqlChartType.GroupedBars, "Grouped bars"), new(SqlChartType.StackedBars, "Stacked bars"),
            new(SqlChartType.Heatmap, "Heatmap"), new(SqlChartType.Histogram, "Histogram")
        };
        ChartTypeBox.DisplayMemberPath = "Name";
        ChartTypeBox.SelectedValuePath = "Type";
        foreach (var box in new[] { XColumnBox, YColumnBox, SeriesColumnBox, XKeyBox, YKeyBox, SeriesKeyBox, MainKeyBox })
            box.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(Editor_Changed));
        var runs = store.Runs();
        RunBox.ItemsSource = runs;
        RunBox.SelectedValue = run;
        if (RunBox.SelectedIndex < 0 && runs.Length > 0) RunBox.SelectedIndex = 0;
        TableList.ItemsSource = sql.Tables;
        TableList.SelectedItem = sql.Tables.FirstOrDefault(table => table.Name == "games");
        ShowTemplate(templates.Count > 0 ? 0 : -1);
        StatusText.Text = runs.Length == 0 ? "Run a batch to populate the database. You can edit SQL templates now."
            : "Run a query to see its results. Open Data tables to inspect the available fields.";
    }

    private long? SelectedRun => RunBox.SelectedValue is long run ? run : null;

    private SqlReport Current() => new(NameBox.Text, MainSql.Text)
    {
        Chart = ChartTypeBox.SelectedValue is SqlChartType chart ? chart : SqlChartType.Table,
        Title = ChartTitleBox.Text, XTitle = XTitleBox.Text, YTitle = YTitleBox.Text, MainKey = MainKeyBox.Text,
        X = new(XColumnBox.Text, XSql.Text, XKeyBox.Text),
        Y = new(YColumnBox.Text, YSql.Text, YKeyBox.Text),
        Series = new(SeriesColumnBox.Text, SeriesSql.Text, SeriesKeyBox.Text)
    };

    private bool HasDraft => selected >= 0 && Current() != templates[selected];

    private void KeepDraft()
    {
        if (selected < 0) return;
        var current = Current();
        if (current == templates[selected]) drafts.Remove(selected);
        else drafts[selected] = current;
    }

    private void ShowTemplate(int index)
    {
        updating = true;
        selected = index;
        TemplateList.ItemsSource = templates.ToArray();
        TemplateList.SelectedIndex = index;
        if (index >= 0)
        {
            var template = drafts.GetValueOrDefault(index) ?? templates[index];
            NameBox.Text = template.Name;
            MainSql.Text = template.Query;
            ChartTypeBox.SelectedValue = template.Chart;
            ChartTitleBox.Text = template.Title;
            XTitleBox.Text = template.XTitle;
            YTitleBox.Text = template.YTitle;
            MainKeyBox.Text = template.MainKey;
            XColumnBox.Text = template.X.Column;
            XSql.Text = template.X.Query;
            XKeyBox.Text = template.X.Key;
            YColumnBox.Text = template.Y.Column;
            YSql.Text = template.Y.Query;
            YKeyBox.Text = template.Y.Key;
            SeriesColumnBox.Text = template.Series.Column;
            SeriesSql.Text = template.Series.Query;
            SeriesKeyBox.Text = template.Series.Key;
            FillColumns(null);
        }
        ClearResult();
        updating = false;
        RefreshControls();
    }

    private void RefreshControls()
    {
        Editor.IsEnabled = selected >= 0 && !busy;
        TemplateList.IsEnabled = RunBox.IsEnabled = TableList.IsEnabled = !busy;
        RunButton.IsEnabled = selected >= 0 && !busy;
        SaveButton.IsEnabled = RevertButton.IsEnabled = HasDraft && !busy;
        DraftLabel.Text = HasDraft ? "Unsaved changes" : "";
        CsvButton.IsEnabled = exportSource.HasValue && !busy;
        PngButton.IsEnabled = ChartHost.Content is WpfPlot && !busy;
    }

    private void ClearResult()
    {
        exportSource = null;
        renderedTemplate = null;
        ResultSourceBox.ItemsSource = null;
        ResultGrid.ItemsSource = null;
        ResultGrid.Columns.Clear();
        ChartHost.Content = null;
        ChartTab.IsEnabled = false;
        ResultsTabs.SelectedItem = TableTab;
    }

    private void Editor_Changed(object sender, RoutedEventArgs e)
    {
        if (updating) return;
        if (renderedTemplate != null && Current() != renderedTemplate)
            StatusText.Text = "Run the query to apply your changes to the preview.";
        RefreshControls();
    }

    private void Template_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updating) return;
        KeepDraft();
        ShowTemplate(TemplateList.SelectedIndex);
    }

    private void Run_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updating) return;
        ClearResult();
        StatusText.Text = "Run the query against the selected run.";
        RefreshControls();
    }

    private void Schema_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TableList.SelectedItem is not SqlTable table) return;
        TableDescription.Text = table.Description;
        try { ColumnGrid.ItemsSource = sql.Columns(table.Name); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void UseTable_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0 || TableList.SelectedItem is not SqlTable table) return;
        MainSql.Text = SqlStatisticsQuery.TableQuery(table, SelectedRun.HasValue);
        EditorTabs.SelectedIndex = QueryTabs.SelectedIndex = 0;
        MainSql.Focus();
    }

    private async void PreviewTable_Click(object sender, RoutedEventArgs e)
    {
        if (busy || TableList.SelectedItem is not SqlTable table) return;
        long? run = SelectedRun;
        string query = SqlStatisticsQuery.TableQuery(table, run.HasValue);
        await Execute("Reading the table…", () => sql.Query(query, run, cancellation.Token), result =>
        {
            if (result.Data is not SqlRows data)
            {
                StatusText.Text = $"Could not read {table.Name}. {result.Error}";
                return;
            }
            ClearResult();
            ShowTables([new(table.Name, data)]);
            StatusText.Text = $"{table.Name} · preview of {data.Rows.Length:N0} rows.";
        });
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0) return;
        var template = Current();
        long? run = SelectedRun;
        await Execute("Running SQL…", () => RunQueries(template, run), preview =>
        {
            if (preview.Data is not SqlChartData data)
            {
                ShowQueryFailure(preview.Failure!, ResultSourceBox.Items.Count > 0 ? "Showing the previous results." : "");
                return;
            }
            ClearResult();
            exportSource = (template.Query, run);
            renderedTemplate = template;
            var tables = new List<ResultChoice> { new("Main query", data.Main) };
            if (data.X != null) tables.Add(new("X query", data.X));
            if (data.Y != null) tables.Add(new("Y query", data.Y));
            if (data.Series != null) tables.Add(new("Series / value query", data.Series));
            ShowTables(tables);
            updating = true;
            FillColumns(data);
            updating = false;
            string status = $"{data.Main.Rows.Length:N0} main rows" +
                (data.Truncated ? " · Preview limited to 20,000 rows per query. CSV exports the full main query." : ".");
            if (preview.Failure is QueryFailure failure)
            {
                ShowQueryFailure(failure, status);
                return;
            }
            StatusText.Text = status;
            if (template.Chart == SqlChartType.Table || data.Main.Rows.Length == 0) return;
            ChartTab.IsEnabled = true;
            try
            {
                ChartHost.Content = SqlStatisticsCharts.Create(template, data);
                ResultsTabs.SelectedItem = ChartTab;
            }
            catch (Exception ex)
            {
                ChartHost.Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14) };
                StatusText.Text = $"{status} {ex.Message}";
            }
        });
    }

    private QueryPreview RunQueries(SqlReport template, long? run)
    {
        var main = sql.Query(template.Query, run, cancellation.Token);
        if (main.Data is not SqlRows rows) return new(null, new(0, main.Error!));
        if (template.Chart == SqlChartType.Table) return new(new SqlChartData(rows, null, null, null));

        SqlAxis[] bindings = [template.X, template.Y, template.Series];
        var axes = new SqlRows?[bindings.Length];
        QueryFailure? failure = null;
        for (int i = 0; i < bindings.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(bindings[i].Query)) continue;
            var axis = sql.Query(bindings[i].Query, run, cancellation.Token);
            if (axis.Error is string error)
            {
                failure = new(i + 1, error);
                break;
            }
            axes[i] = axis.Data;
        }
        return new(new SqlChartData(rows, axes[0], axes[1], axes[2]), failure);
    }

    private void ShowQueryFailure(QueryFailure failure, string detail)
    {
        EditorTabs.SelectedIndex = 0;
        QueryTabs.SelectedIndex = failure.Tab;
        string tab = failure.Tab == 0 ? "Main query" : ((TabItem)QueryTabs.Items[failure.Tab]).Header.ToString()!;
        StatusText.Text = $"{tab} failed. {failure.Message} {detail}".TrimEnd();
    }

    private void FillColumns(SqlChartData? data)
    {
        Suggest(MainKeyBox, data?.Main);
        Suggest(XColumnBox, data?.X ?? data?.Main);
        Suggest(YColumnBox, data?.Y ?? data?.Main);
        Suggest(SeriesColumnBox, data?.Series ?? data?.Main);
        Suggest(XKeyBox, data?.X);
        Suggest(YKeyBox, data?.Y);
        Suggest(SeriesKeyBox, data?.Series);

        static void Suggest(ComboBox box, SqlRows? result)
        {
            string current = box.Text;
            box.ItemsSource = result == null ? null : new[] { "" }.Concat(result.Columns.Distinct()).ToArray();
            box.Text = current;
        }
    }

    private void ShowTables(IEnumerable<ResultChoice> tables)
    {
        ResultSourceBox.ItemsSource = tables.ToArray();
        ResultSourceBox.SelectedIndex = 0;
    }

    private void ResultSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ResultSourceBox.SelectedItem is not ResultChoice result) return;
        ResultGrid.Columns.Clear();
        for (int i = 0; i < result.Data.Columns.Length; i++)
            ResultGrid.Columns.Add(new DataGridTextColumn
            {
                Header = result.Data.Columns[i], Binding = new Binding($"[{i}]") { TargetNullValue = "—", FallbackValue = "—" },
                MinWidth = 72, MaxWidth = 360, Width = DataGridLength.Auto
            });
        ResultGrid.ItemsSource = result.Data.Rows;
    }

    private void New_Click(object sender, RoutedEventArgs e) =>
        Add(new SqlReport($"New SQL template {templates.Count + 1}", "SELECT * FROM games WHERE run_id = @run_id LIMIT 100;"));

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (selected >= 0) Add(templates[selected] with { Name = templates[selected].Name + " (copy)" });
    }

    private void Add(SqlReport template)
    {
        if (busy) return;
        KeepDraft();
        if (!Persist(templates.Append(template))) return;
        templates.Add(template);
        ShowTemplate(templates.Count - 1);
        EditorTabs.SelectedIndex = QueryTabs.SelectedIndex = 0;
        NameBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0) return;
        var template = Current();
        template = template with { Name = template.Name.Trim() };
        try { SqlReportFile.Validate(template); }
        catch (InvalidDataException ex) { StatusText.Text = ex.Message; return; }
        if (!Persist(templates.Select((item, index) => index == selected ? template : item))) return;
        templates[selected] = template;
        drafts.Remove(selected);
        updating = true;
        TemplateList.ItemsSource = templates.ToArray();
        TemplateList.SelectedIndex = selected;
        NameBox.Text = template.Name;
        updating = false;
        RefreshControls();
        StatusText.Text = "Template saved in the local library.";
    }

    private bool Persist(IEnumerable<SqlReport> library)
    {
        try { store.WriteTemplates(SqlReportFile.Write(library)); return true; }
        catch (Exception ex) { StatusText.Text = ex.Message; return false; }
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0) return;
        drafts.Remove(selected);
        ShowTemplate(selected);
        StatusText.Text = "Restored saved template settings.";
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (busy || selected < 0 || MessageBox.Show(this, $"Remove '{templates[selected].Name}' from the template library?",
            "Remove template", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!Persist(templates.Where((_, index) => index != selected))) return;
        templates.RemoveAt(selected);
        var otherDrafts = drafts.Where(item => item.Key != selected).ToArray();
        drafts.Clear();
        foreach (var (index, draft) in otherDrafts) drafts[index > selected ? index - 1 : index] = draft;
        ShowTemplate(Math.Min(selected, templates.Count - 1));
    }

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var dialog = new OpenFileDialog { Filter = "JSON files (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var loaded = SqlReportFile.Read(File.ReadAllText(dialog.FileName));
            if (MessageBox.Show(this, "Replace the saved SQL template library with this file?", "Load SQL templates",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes || !Persist(loaded)) return;
            templates.Clear();
            templates.AddRange(loaded);
            drafts.Clear();
            ShowTemplate(templates.Count > 0 ? 0 : -1);
            StatusText.Text = $"Loaded {templates.Count:N0} SQL templates.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void SaveFile_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var dialog = new SaveFileDialog { Filter = "JSON files (*.json)|*.json", FileName = "sql-statistics-templates.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, SqlReportFile.Write(templates));
            StatusText.Text = $"Exported {templates.Count:N0} saved templates.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Visual_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        try { openVisual(this, SelectedRun); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Csv_Click(object sender, RoutedEventArgs e)
    {
        if (busy || exportSource is not { } source) return;
        var dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", FileName = "query-results.csv" };
        if (dialog.ShowDialog(this) != true) return;
        await Execute("Exporting main query rows…", () => sql.ExportCsv(source.Query, source.Run, dialog.FileName, cancellation.Token),
            result => StatusText.Text = result.Error is string error
                ? $"CSV export failed. {error}"
                : $"Exported {result.Data:N0} rows.");
    }

    private void Png_Click(object sender, RoutedEventArgs e)
    {
        if (ChartHost.Content is not WpfPlot chart) return;
        var dialog = new SaveFileDialog { Filter = "PNG files (*.png)|*.png", FileName = "statistics-chart.png" };
        if (dialog.ShowDialog(this) != true) return;
        try { chart.Plot.SavePng(dialog.FileName, 1400, 900); StatusText.Text = "Saved chart."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task Execute<T>(string message, Func<T> operation, Action<T> complete)
    {
        busy = true;
        RefreshControls();
        StatusText.Text = message;
        try
        {
            T result = await Task.Run(operation);
            if (!closed) complete(result);
        }
        catch (Exception ex)
        {
            if (!closed) StatusText.Text = ex.Message;
        }
        finally
        {
            busy = false;
            if (closed) cancellation.Dispose();
            else RefreshControls();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (HasDraft || drafts.Any(item => item.Key != selected))
            e.Cancel = MessageBox.Show(this, "Close the window and discard unsaved SQL template changes?", "Statistics templates",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        cancellation.Cancel();
        if (!busy) cancellation.Dispose();
        base.OnClosed(e);
    }
}
