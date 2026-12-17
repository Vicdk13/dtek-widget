using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DtekWidget;

/// <summary>
/// Address picker (street and house straight from the DTEK site) and the entrance / lift queue:
/// neighbours' queues are suggested, and "the lift works / doesn't work now" answers rule out queues.
/// </summary>
public sealed class SettingsWindow : Window
{
    private static readonly SolidColorBrush Bg = Brush(0x15, 0x1A, 0x21);
    private static readonly SolidColorBrush Panel = Brush(0x1D, 0x23, 0x2C);
    private static readonly SolidColorBrush Line = Brush(0x2A, 0x32, 0x3D);
    private static readonly SolidColorBrush Muted = Brush(0x8B, 0x95, 0xA3);
    private static readonly SolidColorBrush Text = Brush(0xE8, 0xEC, 0xF1);
    private static readonly SolidColorBrush Accent = Brush(0x3D, 0xDC, 0x97);

    private readonly Settings _settings;
    private readonly Fetcher _fetcher;
    private readonly Func<Snapshot?> _snap;

    private readonly TextBox _streetBox = new();
    private readonly ListBox _streetList = new() { Height = 150 };
    private readonly ComboBox _house = new() { IsEnabled = false };
    private readonly TextBlock _houseInfo = new() { Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _liftOn = new() { Content = "Показувати світло в під'їзді й ліфт", Foreground = Text, Margin = new Thickness(0, 4, 0, 8) };
    private readonly ComboBox _liftGroup = new();
    private readonly TextBlock _liftInfo = new() { Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    private readonly StackPanel _extraRows = new();
    private readonly List<(ComboBox Queue, TextBox Label, FrameworkElement Row)> _extra = new();
    private Dictionary<string, List<string>> _houseGroups = new();
    private string[] _streets = Array.Empty<string>();
    private List<(string House, string Group)> _houses = new();
    private string _street = "";
    private string? _ownGroup;

    public event Action? Saved;

    public SettingsWindow(Settings settings, Fetcher fetcher, Func<Snapshot?> snap)
    {
        _settings = settings;
        _fetcher = fetcher;
        _snap = snap;
        _street = settings.Street;

        Title = "ДТЕК — адреса і налаштування";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Foreground = Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        var root = new StackPanel { Margin = new Thickness(20) };

        root.Children.Add(Header("Адреса"));
        root.Children.Add(Hint("Вулиця (почни вводити українською)"));
        _streetBox.Text = settings.Street;
        Style(_streetBox);
        root.Children.Add(_streetBox);
        _streetList.Background = Panel;
        _streetList.Foreground = Text;
        _streetList.BorderBrush = Line;
        _streetList.Margin = new Thickness(0, 4, 0, 0);
        _streetList.Visibility = Visibility.Collapsed;
        root.Children.Add(_streetList);

        root.Children.Add(Hint("Будинок"));
        root.Children.Add(_house);
        root.Children.Add(_houseInfo);

        root.Children.Add(Header("Під'їзд і ліфт", 20));
        root.Children.Add(new TextBlock
        {
            Text = "Буває, що світло в під'їзді й ліфт живляться від іншої черги, ніж квартири. Сайт ДТЕК цього не показує, " +
                   "тому чергу треба вибрати. Найчастіше це черга сусідніх будинків. Якщо не знаєш, " +
                   "кілька разів у різний час натисни, працює ліфт чи ні, і зайві черги відпадуть.",
            Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        });
        _liftOn.IsChecked = !string.IsNullOrEmpty(settings.EntranceGroup);
        root.Children.Add(_liftOn);
        root.Children.Add(_liftGroup);
        var obs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var works = Button("Ліфт зараз працює");
        var notWorks = Button("Ліфт зараз не працює");
        var reset = Button("Скинути");
        works.Click += (_, _) => Observe(true);
        notWorks.Click += (_, _) => Observe(false);
        reset.Click += (_, _) => { _settings.LiftCandidates = null; _settings.Save(); FillLiftGroups(); };
        obs.Children.Add(works);
        obs.Children.Add(notWorks);
        obs.Children.Add(reset);
        root.Children.Add(obs);
        root.Children.Add(_liftInfo);

        root.Children.Add(Header("Інші лінії будинку", 20));
        root.Children.Add(new TextBlock
        {
            Text = "Будинок може живитися кількома кабелями з різними чергами (у «Київ Цифровому» це «складна схема " +
                   "підключення, лінія 1, 2, 3»). Сайт ДТЕК іноді показує лише одну. Додай інші черги, кожна матиме свою смугу і попередження.",
            Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(_extraRows);
        var extraButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var addLine = Button("+ Додати чергу");
        addLine.Click += (_, _) => AddExtraRow("", "");
        var addNeighbours = Button("Додати черги сусідніх корпусів");
        addNeighbours.Click += (_, _) => AddNeighbourLines();
        extraButtons.Children.Add(addLine);
        extraButtons.Children.Add(addNeighbours);
        root.Children.Add(extraButtons);

        var bottom = new DockPanel { Margin = new Thickness(0, 22, 0, 0), LastChildFill = true };
        var save = Button("Зберегти");
        save.Background = Accent;
        save.Foreground = Brushes.Black;
        save.Margin = new Thickness(10, 0, 0, 0);
        save.Click += (_, _) => Save();
        DockPanel.SetDock(save, Dock.Right);
        bottom.Children.Add(save);
        bottom.Children.Add(_status);
        root.Children.Add(bottom);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        MaxHeight = SystemParameters.WorkArea.Height - 40;

        _streetBox.TextChanged += (_, _) => FilterStreets();
        _streetBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _streetList.Items.Count > 0) { _streetList.SelectedIndex = 0; _streetList.Focus(); }
            if (e.Key == Key.Enter && _streetList.Items.Count > 0) PickStreet((string)_streetList.Items[0]);
        };
        _streetList.MouseUp += (_, _) => { if (_streetList.SelectedItem is string s) PickStreet(s); };
        _streetList.KeyDown += (_, e) => { if (e.Key == Key.Enter && _streetList.SelectedItem is string s) PickStreet(s); };
        _house.SelectionChanged += (_, _) => OnHouse();
        _liftOn.Checked += (_, _) => _liftGroup.IsEnabled = true;
        _liftOn.Unchecked += (_, _) => _liftGroup.IsEnabled = false;
        _liftGroup.IsEnabled = _liftOn.IsChecked == true;
        _liftGroup.SelectionChanged += (_, _) => ShowLiftInfo();

        Loaded += async (_, _) => await LoadAsync();
    }

    private void AddExtraRow(string group, string label)
    {
        var queue = new ComboBox { Width = 170, Margin = new Thickness(0, 0, 8, 0) };
        var snap = _snap();
        var all = snap?.Names.Keys.OrderBy(GroupSortKey).ToList() ?? new List<string>();
        if (group != "" && !all.Contains(group)) all.Insert(0, group);
        foreach (var g in all)
            queue.Items.Add(new ComboBoxItem { Content = GroupName(g), Tag = g, Foreground = Brushes.Black });
        queue.SelectedIndex = group == "" ? -1 : all.IndexOf(group);
        var text = new TextBox { Text = label, Width = 150, Margin = new Thickness(0, 0, 8, 0) };
        Style(text);
        text.ToolTip = "Підпис, наприклад «лінія 1» або «ліфт»";
        var remove = Button("✕");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(queue);
        row.Children.Add(text);
        row.Children.Add(remove);
        var entry = (queue, text, (FrameworkElement)row);
        remove.Click += (_, _) => { _extraRows.Children.Remove(row); _extra.Remove(entry); };
        _extra.Add(entry);
        _extraRows.Children.Add(row);
    }

    /// <summary>Queues of nearby buildings of the same complex that are not yet followed.</summary>
    private void AddNeighbourLines()
    {
        int i0 = _house.SelectedIndex;
        if (i0 < 0) { _status.Text = "Спершу обери будинок"; return; }
        int own = HouseSortKey(_houses[i0].House).Item1;
        var have = new HashSet<string>(_extra.Select(x => (x.Queue.SelectedItem as ComboBoxItem)?.Tag as string ?? ""));
        if (_ownGroup != null) have.Add(_ownGroup);
        if (_liftOn.IsChecked == true && _liftGroup.SelectedItem is ComboBoxItem { Tag: string lg }) have.Add(lg);
        var found = _houses.Where(h => HouseSortKey(h.House).Item1 == own)
            .SelectMany(h => _houseGroups.TryGetValue(h.House, out var gs) ? gs : new List<string>())
            .Distinct().Where(g => !have.Contains(g)).ToList();
        foreach (var g in found) AddExtraRow(g, "лінія комплексу");
        _status.Text = found.Count == 0 ? "Нових черг у сусідніх корпусах немає" : $"Додано: {string.Join(", ", found.Select(GroupName))}";
    }

    private async Task LoadAsync()
    {
        _status.Text = "Завантажую список вулиць з сайту ДТЕК…";
        try
        {
            var r = await _fetcher.QueryAsync("DisconSchedule.streets");
            _streets = r.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s != "").ToArray();
            _status.Text = "";
            if (!string.IsNullOrEmpty(_street)) await LoadHousesAsync(_street, _settings.House);
            else FilterStreets();
        }
        catch (Exception ex) { _status.Text = "Не вдалося завантажити: " + ex.Message; }
        FillLiftGroups();
        if (_extra.Count == 0)
            foreach (var e in _settings.ExtraLines ?? new()) AddExtraRow(e.Group, e.Label);
    }

    private void FilterStreets()
    {
        string q = _streetBox.Text.Trim().ToLowerInvariant();
        if (q.Length < 2 || q == _street.ToLowerInvariant()) { _streetList.Visibility = Visibility.Collapsed; return; }
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = _streets.Where(s => words.All(w => s.ToLowerInvariant().Contains(w)))
                            .OrderBy(s => s.ToLowerInvariant().IndexOf(words[0], StringComparison.Ordinal))
                            .Take(50).ToList();
        _streetList.ItemsSource = found;
        _streetList.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void PickStreet(string street)
    {
        _street = street;
        _streetBox.Text = street;
        _streetList.Visibility = Visibility.Collapsed;
        await LoadHousesAsync(street, null);
    }

    private async Task LoadHousesAsync(string street, string? select)
    {
        _status.Text = "Завантажую будинки…";
        _house.IsEnabled = false;
        try
        {
            var r = await _fetcher.QueryAsync(
                $"ajax('getHomeNum', [['street', {JsonSerializer.Serialize(street)}], ['updateFact', DisconSchedule.fact.update || '']])" +
                ".then(j => Object.entries(j.data || {}).map(([k, v]) => [k, (v.sub_type_reason || []).filter(x => /^GPV/.test(x)).join(',')]))");
            var raw = r.EnumerateArray().Select(a => (a[0].GetString() ?? "", (a[1].GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList())).ToList();
            _houseGroups = raw.GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
            _houses = raw.Select(x => (x.Item1, x.Item2.FirstOrDefault() ?? ""))
                       .OrderBy(h => HouseSortKey(h.Item1)).ToList();
            _house.ItemsSource = _houses.Select(h => h.House).ToList();
            _house.IsEnabled = true;
            _status.Text = _houses.Count == 0 ? "Для цієї вулиці будинків не знайдено" : "";
            if (select != null)
            {
                int i = _houses.FindIndex(h => Norm(h.House) == Norm(select));
                if (i >= 0) _house.SelectedIndex = i;
            }
        }
        catch (Exception ex) { _status.Text = "Не вдалося завантажити будинки: " + ex.Message; }
        FillLiftGroups();
    }

    private static string Norm(string s) =>
        s.ToUpperInvariant().Replace(" ", "").Replace('A', 'А').Replace('B', 'В').Replace('E', 'Е');

    private static (int, string) HouseSortKey(string h)
    {
        var digits = new string(h.TakeWhile(char.IsDigit).ToArray());
        return (int.TryParse(digits, out var n) ? n : int.MaxValue, h);
    }

    private string GroupName(string g)
    {
        var snap = _snap();
        return snap != null && snap.Names.TryGetValue(g, out var n) ? n : g.Replace("GPV", "Черга ");
    }

    private void OnHouse()
    {
        if (_house.SelectedIndex < 0) { _houseInfo.Text = ""; return; }
        var h = _houses[_house.SelectedIndex];
        _ownGroup = string.IsNullOrEmpty(h.Group) ? null : h.Group;
        _houseInfo.Text = _ownGroup != null ? $"Квартири: {GroupName(_ownGroup)}" : "Черга для цього будинку на сайті не вказана";
        FillLiftGroups();
    }

    /// <summary>Neighbours' queues first (with the houses), then every other queue.</summary>
    private void FillLiftGroups()
    {
        string? keep = (_liftGroup.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.EntranceGroup;
        var snap = _snap();
        var all = snap?.Names.Keys.ToList() ?? new List<string>();
        var allowed = _settings.LiftCandidates is { Count: > 0 } c ? new HashSet<string>(c) : null;

        // Neighbours = houses with a nearby number (a street can be kilometres long).
        int ownNum = _house.SelectedIndex >= 0 ? HouseSortKey(_houses[_house.SelectedIndex].House).Item1 : -1;
        int Dist(string h) => ownNum < 0 ? 0 : Math.Abs(HouseSortKey(h).Item1 - ownNum);
        var neighbours = _houses.Where(h => ownNum < 0 || Dist(h.House) <= 12)
            .SelectMany(h => (_houseGroups.TryGetValue(h.House, out var gs) ? gs : new List<string> { h.Group }).Select(g => (h.House, Group: g)))
            .Where(h => h.Group != "" && h.Group != _ownGroup)
            .GroupBy(h => h.Group)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(x => Dist(x.House)))
            .ToList();

        _liftGroup.Items.Clear();
        foreach (var g in neighbours)
        {
            if (allowed != null && !allowed.Contains(g.Key)) continue;
            var near = g.OrderBy(x => Dist(x.House)).Select(x => x.House).ToList();
            var sample = string.Join(", ", near.Take(4)) + (near.Count > 4 ? "…" : "");
            _liftGroup.Items.Add(new ComboBoxItem { Content = $"{GroupName(g.Key)} — сусіди: {sample}", Tag = g.Key });
        }
        foreach (var g in all.OrderBy(GroupSortKey))
        {
            if (neighbours.Any(n => n.Key == g)) continue;
            if (allowed != null && !allowed.Contains(g)) continue;
            string own = g == _ownGroup ? " (як у квартирах)" : "";
            _liftGroup.Items.Add(new ComboBoxItem { Content = GroupName(g) + own, Tag = g });
        }
        foreach (ComboBoxItem it in _liftGroup.Items) it.Foreground = Brushes.Black;

        int idx = -1;
        for (int i = 0; i < _liftGroup.Items.Count; i++)
            if ((string)((ComboBoxItem)_liftGroup.Items[i]).Tag == keep) idx = i;
        _liftGroup.SelectedIndex = idx >= 0 ? idx : (_liftGroup.Items.Count > 0 ? 0 : -1);
        ShowLiftInfo();
    }

    private static (double, string) GroupSortKey(string g) =>
        (double.TryParse(g.Replace("GPV", ""), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 999, g);

    private void ShowLiftInfo()
    {
        var parts = new List<string>();
        if (_settings.LiftCandidates is { Count: > 0 } c)
            parts.Add(c.Count == 1
                ? $"Після твоїх відповідей підходить лише {GroupName(c[0])}."
                : $"Після твоїх відповідей підходять {c.Count} черг (відповідей: {_settings.LiftObservations}).");
        var snap = _snap();
        if (_liftGroup.SelectedItem is ComboBoxItem { Tag: string g } && snap != null && snap.All.TryGetValue(g, out var days))
        {
            var s = new Snapshot { Days = days };
            parts.Add($"Сьогодні без світла: {Schedule.OffWindows(s, DateTime.Today)}");
        }
        _liftInfo.Text = string.Join("\n", parts);
    }

    /// <summary>Keeps only the queues whose current state matches what the user sees.</summary>
    private void Observe(bool works)
    {
        var snap = _snap();
        if (snap == null || snap.All.Count == 0) { _liftInfo.Text = "Ще немає графіка, спробуй за хвилину"; return; }
        var now = DateTime.Now;
        var pool = _settings.LiftCandidates is { Count: > 0 } c ? c : snap.All.Keys.ToList();
        var left = pool.Where(g =>
        {
            if (!snap.All.TryGetValue(g, out var d)) return false;
            var st = Schedule.StateAt(new Snapshot { Days = d }, now);
            return st == PowerState.Maybe || st == PowerState.Unknown || (st == PowerState.On) == works;
        }).ToList();
        if (left.Count == 0)
        {
            _liftInfo.Text = "Жодна черга не підходить до всіх відповідей. Можливо, ліфт на окремому живленні. Натисни «Скинути».";
            return;
        }
        _settings.LiftCandidates = left;
        _settings.LiftObservations++;
        _settings.Save();
        _liftOn.IsChecked = true;
        FillLiftGroups();
    }

    private void Save()
    {
        if (_house.SelectedIndex < 0 || string.IsNullOrEmpty(_street))
        {
            _status.Text = "Обери вулицю і будинок";
            return;
        }
        var h = _houses[_house.SelectedIndex];
        bool addressChanged = _settings.Street != _street || Norm(_settings.House) != Norm(h.House);
        _settings.Street = _street;
        _settings.House = h.House;
        if (!string.IsNullOrEmpty(h.Group)) _settings.Group = h.Group;
        _settings.ExtraLines = _extra
            .Where(x => x.Queue.SelectedItem is ComboBoxItem { Tag: string })
            .Select(x => new ExtraLine { Group = (string)((ComboBoxItem)x.Queue.SelectedItem).Tag, Label = x.Label.Text.Trim() })
            .GroupBy(x => x.Group).Select(g => g.First()).ToList();
        _settings.EntranceGroup = _liftOn.IsChecked == true && _liftGroup.SelectedItem is ComboBoxItem { Tag: string g } ? g : "";
        if (addressChanged) { _settings.LiftCandidates = null; _settings.LiftObservations = 0; }
        _settings.Save();
        Saved?.Invoke();
        Close();
    }

    private static TextBlock Header(string s, double top = 0) =>
        new() { Text = s, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Text, Margin = new Thickness(0, top, 0, 8) };

    private static TextBlock Hint(string s) =>
        new() { Text = s, FontSize = 12, Foreground = Muted, Margin = new Thickness(0, 8, 0, 4) };

    private static void Style(TextBox t)
    {
        t.Background = Panel;
        t.Foreground = Text;
        t.CaretBrush = Text;
        t.BorderBrush = Line;
        t.Padding = new Thickness(6, 5, 6, 5);
    }

    private static Button Button(string s) => new()
    {
        Content = s,
        Padding = new Thickness(12, 6, 12, 6),
        Margin = new Thickness(0, 0, 8, 0),
        Background = Panel,
        Foreground = Text,
        BorderBrush = Line,
        Cursor = Cursors.Hand
    };

    private static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
