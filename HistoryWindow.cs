using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DtekWidget;

/// <summary>
/// Day-by-day history: hours without power on every line, schedule changes, temperature and wind,
/// air-raid alerts in Kyiv and across Ukraine. Exportable to CSV for Excel.
/// </summary>
public sealed class HistoryWindow : Window
{
    private static readonly SolidColorBrush Bg = Brush(0x15, 0x1A, 0x21);
    private static readonly SolidColorBrush Panel = Brush(0x1D, 0x23, 0x2C);
    private static readonly SolidColorBrush Muted = Brush(0x8B, 0x95, 0xA3);
    private static readonly SolidColorBrush Text = Brush(0xE8, 0xEC, 0xF1);
    private static readonly SolidColorBrush Off = Brush(0xFF, 0x6B, 0x6B);

    private readonly Settings _settings;
    private readonly DataGrid _grid = new();
    private readonly TextBlock _details = new() { Foreground = Text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private List<Row> _rows = new();
    private List<string> _lineOrder = new();

    public sealed class Row
    {
        public DateTime Date { get; set; }
        public string DateText => Date.ToString("ddd dd.MM", new CultureInfo("uk-UA"));
        public Dictionary<string, double> OffHours { get; } = new();
        public int Changes { get; set; }
        public string Emergency { get; set; } = "";
        public double? TMin { get; set; }
        public double? TAvg { get; set; }
        public double? TMax { get; set; }
        public double? WindMax { get; set; }
        public double? Precip { get; set; }
        public int KyivAlerts { get; set; }
        public double KyivAlertHours { get; set; }
        public int RegionsAlerted { get; set; }
        public double UkraineAlertHours { get; set; }
        public string Details { get; set; } = "";
    }

    public HistoryWindow(Settings settings)
    {
        _settings = settings;
        Title = "ДТЕК — історія відключень";
        Width = 1180;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Foreground = Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        _grid.AutoGenerateColumns = false;
        _grid.IsReadOnly = true;
        _grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        _grid.Background = Panel;
        _grid.RowBackground = Panel;
        _grid.AlternatingRowBackground = Brush(0x22, 0x29, 0x33);
        _grid.Foreground = Text;
        _grid.BorderThickness = new Thickness(0);
        _grid.HorizontalGridLinesBrush = Brush(0x2A, 0x32, 0x3D);
        _grid.ColumnHeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader))
        {
            Setters =
            {
                new Setter(BackgroundProperty, Bg), new Setter(ForegroundProperty, Muted),
                new Setter(PaddingProperty, new Thickness(8, 6, 8, 6)), new Setter(BorderThicknessProperty, new Thickness(0))
            }
        };
        _grid.SelectionChanged += (_, _) => _details.Text = (_grid.SelectedItem as Row)?.Details ?? "";

        var top = new DockPanel { Margin = new Thickness(16, 12, 16, 8) };
        var export = Btn("Експорт у CSV (Excel)");
        export.Click += (_, _) => Export();
        var folder = Btn("Відкрити папку");
        folder.Click += (_, _) => { Directory.CreateDirectory(History.Dir); Process.Start(new ProcessStartInfo(History.Dir) { UseShellExecute = true }); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(export);
        buttons.Children.Add(folder);
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        top.Children.Add(new TextBlock
        {
            Text = "Години без світла за графіком ДТЕК на кожній лінії, погода (Open-Meteo) і повітряні тривоги. " +
                   "Тривоги записуються, лише поки працює віджет.",
            Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        });

        var detailsBox = new Border
        {
            Background = Panel, Padding = new Thickness(12), Margin = new Thickness(16, 8, 16, 0), MinHeight = 90,
            Child = new ScrollViewer { Content = _details, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        _details.Text = "Обери день, щоб побачити зміни графіка й тривоги.";

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var bottom = new StackPanel();
        bottom.Children.Add(detailsBox);
        _status.Margin = new Thickness(16, 6, 16, 10);
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        _grid.Margin = new Thickness(16, 0, 16, 0);
        root.Children.Add(_grid);
        Content = root;

        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _status.Text = "Завантажую…";
        var days = History.LoadAll();
        var alerts = History.LoadAlerts();
        var emergencies = History.LoadEmergencies();
        Dictionary<DateTime, (double T, double Wind, double Precip)> weather = new();
        int span = days.Count == 0 ? 7 : Math.Max(1, (int)(DateTime.Today - days.Min(d => d.Date)).TotalDays + 1);
        try { weather = await History.WeatherAsync(_settings.Latitude, _settings.Longitude, Math.Min(92, span)); }
        catch (Exception ex) { _status.Text = "Погода недоступна: " + ex.Message; }

        // Column per line, in order of first appearance (flat first).
        _lineOrder = days.SelectMany(d => d.Lines.Select(kv => (kv.Key, kv.Value.Label)))
            .OrderBy(x => x.Label is "квартира" or "за адресою" ? 0 : 1).Select(x => x.Key).Distinct().ToList();
        var labels = days.SelectMany(d => d.Lines).GroupBy(kv => kv.Key)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Value.Changes.LastOrDefault()?.SeenAt).First().Value);

        var allDates = days.Select(d => d.Date)
            .Concat(alerts.Select(a => a.Start.Date)).Concat(emergencies.Keys).Where(d => d <= DateTime.Today.AddDays(1)).Distinct().OrderByDescending(d => d);
        _rows = new List<Row>();
        foreach (var date in allDates)
        {
            var row = new Row { Date = date };
            var sb = new StringBuilder();
            sb.AppendLine(date.ToString("dddd, dd MMMM yyyy", new CultureInfo("uk-UA")));
            if (emergencies.TryGetValue(date, out var since))
            {
                row.Emergency = "так";
                sb.AppendLine($"Екстрені відключення (графіки не діяли), помічено о {since}. Години без світла нижче — за графіком, фактично могло бути інакше.");
            }
            var day = days.FirstOrDefault(d => d.Date == date);
            if (day != null)
                foreach (var (group, ld) in day.Lines)
                {
                    row.OffHours[Key(group)] = History.OffHours(ld.Hours);
                    row.Changes += Math.Max(0, ld.Changes.Count - 1);
                    string name = $"{ld.Label} ({ld.Queue})";
                    sb.AppendLine($"{name}: без світла {Fmt(row.OffHours[Key(group)])} год — {Schedule.OffWindows(new Snapshot { Days = { new HourSlots { Day = date, Hours = ld.Hours } } }, date)}");
                    foreach (var ch in ld.Changes.Skip(1))
                        sb.AppendLine($"   зміна графіка о {ch.SeenAt:dd.MM HH:mm}: {Schedule.OffWindows(new Snapshot { Days = { new HourSlots { Day = date, Hours = ch.Hours } } }, date)}");
                }

            var w = weather.Where(kv => kv.Key.Date == date).Select(kv => kv.Value).ToList();
            if (w.Count > 0)
            {
                row.TMin = w.Min(x => x.T); row.TMax = w.Max(x => x.T); row.TAvg = Math.Round(w.Average(x => x.T), 1);
                row.WindMax = w.Max(x => x.Wind); row.Precip = Math.Round(w.Sum(x => x.Precip), 1);
            }

            var dayStart = date; var dayEnd = date.AddDays(1);
            double Overlap(History.Alert a) =>
                Math.Max(0, ((a.End ?? DateTime.Now) < dayEnd ? (a.End ?? DateTime.Now) : dayEnd)
                    .Subtract(a.Start > dayStart ? a.Start : dayStart).TotalHours);
            var todays = alerts.Where(a => a.Start < dayEnd && (a.End ?? DateTime.Now) > dayStart).ToList();
            var kyiv = todays.Where(a => a.Region == "м. Київ").ToList();
            row.KyivAlerts = kyiv.Count;
            row.KyivAlertHours = Math.Round(kyiv.Sum(Overlap), 1);
            row.RegionsAlerted = todays.Select(a => a.Region).Distinct().Count();
            row.UkraineAlertHours = Math.Round(todays.Sum(Overlap), 1);
            if (kyiv.Count > 0)
                sb.AppendLine("Тривоги в Києві: " + string.Join(", ", kyiv.Select(a => $"{a.Start:HH:mm}–{a.End:HH:mm}")));
            if (todays.Count > 0)
                sb.AppendLine("Тривоги по областях: " + string.Join(", ", todays.GroupBy(a => a.Region)
                    .Select(g => $"{g.Key.Replace(" область", "")} {Fmt(g.Sum(Overlap))} год")));
            row.Details = sb.ToString().TrimEnd();
            _rows.Add(row);
        }

        _grid.Columns.Clear();
        _grid.Columns.Add(Col("Дата", "DateText"));
        foreach (var g in _lineOrder)
        {
            var ld = labels[g];
            _grid.Columns.Add(Col($"{ld.Label}\n{ld.Queue}, год", $"OffHours[{Key(g)}]", "0.#"));
        }
        _grid.Columns.Add(Col("Змін\nграфіка", "Changes"));
        _grid.Columns.Add(Col("Екстрені", "Emergency"));
        _grid.Columns.Add(Col("t° мін", "TMin", "0.#"));
        _grid.Columns.Add(Col("t° сер", "TAvg", "0.#"));
        _grid.Columns.Add(Col("t° макс", "TMax", "0.#"));
        _grid.Columns.Add(Col("Вітер\nмакс, км/год", "WindMax", "0"));
        _grid.Columns.Add(Col("Опади,\nмм", "Precip", "0.#"));
        _grid.Columns.Add(Col("Тривог\nу Києві", "KyivAlerts"));
        _grid.Columns.Add(Col("Тривоги\nКиїв, год", "KyivAlertHours", "0.#"));
        _grid.Columns.Add(Col("Областей\nз тривогою", "RegionsAlerted"));
        _grid.Columns.Add(Col("Тривоги по\nУкраїні, обл·год", "UkraineAlertHours", "0.#"));
        _grid.ItemsSource = _rows;
        if (_status.Text == "Завантажую…")
            _status.Text = _rows.Count == 0 ? "Історія почне збиратися з цього моменту." : $"Днів в історії: {_rows.Count}. Файли: {History.Dir}";
    }

    private static DataGridTextColumn Col(string header, string path, string? fmt = null) => new()
    {
        Header = header,
        Binding = new System.Windows.Data.Binding(path) { StringFormat = fmt == null ? null : "{0:" + fmt + "}" },
        ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.PaddingProperty, new Thickness(8, 4, 8, 4)) } }
    };

    private static string Key(string group) => group.Replace(".", "_");

    private static string Fmt(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    private void Export()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"dtek-history-{DateTime.Today:yyyy-MM-dd}.csv",
            Filter = "CSV (Excel)|*.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog(this) != true) return;
        var sb = new StringBuilder();
        var head = new List<string> { "Дата" };
        head.AddRange(_lineOrder.Select(g => $"Без світла {g.Replace("GPV", "")}, год"));
        head.AddRange(new[] { "Змін графіка", "Екстрені", "t мін", "t сер", "t макс", "Вітер макс км/год", "Опади мм",
                              "Тривог у Києві", "Тривоги Київ год", "Областей з тривогою", "Тривоги Україна обл-год" });
        sb.AppendLine(string.Join(";", head));
        string N(double? v) => v?.ToString("0.#", new CultureInfo("uk-UA")) ?? "";
        foreach (var r in _rows.OrderBy(r => r.Date))
        {
            var cells = new List<string> { r.Date.ToString("yyyy-MM-dd") };
            cells.AddRange(_lineOrder.Select(g => r.OffHours.TryGetValue(Key(g), out var h) ? N(h) : ""));
            cells.AddRange(new[] { r.Changes.ToString(), r.Emergency, N(r.TMin), N(r.TAvg), N(r.TMax), N(r.WindMax), N(r.Precip),
                                   r.KyivAlerts.ToString(), N(r.KyivAlertHours), r.RegionsAlerted.ToString(), N(r.UkraineAlertHours) });
            sb.AppendLine(string.Join(";", cells));
        }
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        _status.Text = "Збережено: " + dlg.FileName;
    }

    private static Button Btn(string s) => new()
    {
        Content = s, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0),
        Background = Panel, Foreground = Text, BorderBrush = Brush(0x2A, 0x32, 0x3D)
    };

    private static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
