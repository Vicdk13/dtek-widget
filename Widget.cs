using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using State = DtekWidget.PowerState;

namespace DtekWidget;

/// <summary>
/// Frameless desktop widget: power status for the address now, when it changes next,
/// and the hourly schedule for today and tomorrow. Drag to move, double-click opens the site,
/// right-click for the menu.
/// </summary>
public sealed class Widget : Window
{
    private static readonly SolidColorBrush On = Brush(0x3D, 0xDC, 0x97);
    private static readonly SolidColorBrush OnCell = Brush(0x3D, 0xDC, 0x97, 0x40);
    private static readonly SolidColorBrush Off = Brush(0xFF, 0x6B, 0x6B);
    private static readonly SolidColorBrush OffCell = Brush(0xFF, 0x6B, 0x6B, 0xD8);
    private static readonly SolidColorBrush Maybe = Brush(0xF2, 0xB8, 0x4B);
    private static readonly SolidColorBrush MaybeCell = Brush(0xF2, 0xB8, 0x4B, 0xA0);
    private static readonly SolidColorBrush NoData = Brush(0x24, 0x2B, 0x35);
    private static readonly SolidColorBrush Muted = Brush(0x8B, 0x95, 0xA3);
    private static readonly SolidColorBrush Text = Brush(0xE8, 0xEC, 0xF1);

    private const double Cell = 10, Gap = 1, CellH = 14, LiftH = 6;
    private const double StripW = 24 * (Cell + Gap) - Gap;

    private readonly Settings _settings;
    private readonly Fetcher _fetcher;
    private readonly Notifier _notifier = new();
    public TaskbarBadge? Badge { get; set; }
    private Snapshot? _snap;
    private List<Line> _lines = new();
    private string? _error;

    private readonly Ellipse _dot = new() { Width = 9, Height = 9, Fill = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) };
    private readonly TextBlock _status = new() { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Text, Text = "Завантаження…" };
    private readonly TextBlock _group = new() { FontSize = 11, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _next = new() { FontSize = 12, Foreground = Muted, Margin = new Thickness(17, 2, 0, 10), TextWrapping = TextWrapping.Wrap, MaxWidth = StripW - 17 };
    private readonly TextBlock _lift = new() { FontSize = 12, Foreground = Muted, Margin = new Thickness(17, -6, 0, 10), TextWrapping = TextWrapping.Wrap, MaxWidth = StripW - 17 };
    private readonly StackPanel _days = new();
    private readonly TextBlock _footer = new() { FontSize = 10.5, Foreground = Muted, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = StripW };

    // Fades while another app window is in front.
    private const double DimOpacity = 0.35;
    private readonly DispatcherTimer _focusTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _dimmed;
    private IntPtr _ownHwnd;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

    public Widget(Settings settings)
    {
        _settings = settings;
        _fetcher = new Fetcher(settings);

        Title = "ДТЕК — графік відключень";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = settings.Topmost;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_dot, Dock.Left);
        DockPanel.SetDock(_group, Dock.Right);
        head.Children.Add(_dot);
        head.Children.Add(_group);
        head.Children.Add(_status);

        var stack = new StackPanel { Width = StripW };
        stack.Children.Add(head);
        stack.Children.Add(_next);
        stack.Children.Add(_lift);
        stack.Children.Add(_days);
        stack.Children.Add(_footer);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x15, 0x1A, 0x21)),
            BorderBrush = Brush(0x24, 0x2B, 0x35),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 16, 12),
            Child = stack
        };

        BuildMenu();

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { OpenSite(); return; }
            try { DragMove(); } catch { }
            _settings.Left = Left;
            _settings.Top = Top;
            _settings.Save();
        };

        WindowStartupLocation = WindowStartupLocation.Manual;
        double left = settings.Left, top = settings.Top;
        if (double.IsNaN(left) || double.IsNaN(top) || !IsOnScreen(left, top))
        {
            var wa = SystemParameters.WorkArea;
            left = wa.Right - StripW - 60;
            top = wa.Top + 40;
        }
        Left = left;
        Top = top;

        _fetcher.Updated += s => { _notifier.OnNewData(_snap, s); History.Record(s, Line.Build(s, _settings)); _snap = s; _error = null; Render(); DataUpdated?.Invoke(); };
        _fetcher.Failed += err =>
        {
            if (err == "no-address")
            {
                _snap = null;
                _error = "Обери адресу: правий клік → «Адреса й ліфт…»";
                Render();
                if (!_askedAddress) { _askedAddress = true; OpenSettings(); }
                return;
            }
            _error = err;
            Render();
        };
        _snap = _fetcher.LoadCached();
        Render();

        SourceInitialized += async (_, _) =>
        {
            _ownHwnd = new WindowInteropHelper(this).Handle;
            try { await _fetcher.StartAsync(_ownHwnd); }
            catch (Exception ex) { _error = "WebView2: " + ex.Message; Render(); }
        };
        _focusTimer.Tick += (_, _) => RefreshDimming();
        _clock.Tick += (_, _) => Render();
        Loaded += (_, _) => { _focusTimer.Start(); _clock.Start(); };
        MouseEnter += (_, _) => FadeTo(1.0);
        MouseLeave += (_, _) =>
        {
            _dimmed = AppWindowInFront();
            FadeTo(_dimmed ? DimOpacity : 1.0);
        };
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume)
                Dispatcher.BeginInvoke(() => _fetcher.Refresh(), DispatcherPriority.Background);
        };
    }

    /// <summary>Debug helper: renders the widget into a PNG (DtekWidget.exe --snapshot file.png).</summary>
    public void SaveSnapshot(string path) => SaveSnapshot(this, path);

    public static void SaveSnapshot(Window w, string path)
    {
        var el = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(el.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(el.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(el);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }

    public event Action? DataUpdated;

    private MenuItem? _showItem;
    private bool _askedAddress;
    private SettingsWindow? _settingsWindow;

    public void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(_settings, _fetcher, () => _snap);
        _settingsWindow.Saved += () =>
        {
            _snap = null;
            _error = null;
            Render();
            _fetcher.Refresh();
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>Shows or hides the big schedule card (the taskbar label stays).</summary>
    public void SetShown(bool show)
    {
        if (show) { Show(); FadeTo(1.0); } else Hide();
        _settings.ShowWidget = show;
        _settings.Save();
        if (_showItem != null) _showItem.IsChecked = show;
    }

    private void BuildMenu()
    {
        var menu = new ContextMenu();
        var refresh = new MenuItem { Header = "Оновити зараз" };
        refresh.Click += (_, _) => { _error = null; _footer.Text = "Оновлюю…"; _fetcher.Refresh(); };
        var history = new MenuItem { Header = "Історія відключень…" };
        history.Click += (_, _) => { var hw = new HistoryWindow(_settings); hw.Show(); hw.Activate(); };
        var address = new MenuItem { Header = "Адреса й ліфт…" };
        address.Click += (_, _) => OpenSettings();
        var site = new MenuItem { Header = "Відкрити сайт ДТЕК" };
        site.Click += (_, _) => OpenSite();
        var top = new MenuItem { Header = "Поверх усіх вікон", IsCheckable = true, IsChecked = _settings.Topmost };
        top.Click += (_, _) =>
        {
            _settings.Topmost = top.IsChecked;
            _settings.Save();
            Topmost = top.IsChecked;
            if (!Topmost) FadeTo(1.0);
        };
        _showItem = new MenuItem { Header = "Показувати графік", IsCheckable = true, IsChecked = _settings.ShowWidget };
        _showItem.Click += (_, _) => SetShown(_showItem.IsChecked);
        var close = new MenuItem { Header = "Вийти (вимкнути віджет)" };
        close.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(history);
        menu.Items.Add(address);
        menu.Items.Add(refresh);
        menu.Items.Add(site);
        menu.Items.Add(_showItem);
        menu.Items.Add(top);
        menu.Items.Add(new Separator());
        menu.Items.Add(close);
        ContextMenu = menu;
    }

    private static void OpenSite()
    {
        try { Process.Start(new ProcessStartInfo("https://www.dtek-kem.com.ua/ua/shutdowns") { UseShellExecute = true }); } catch { }
    }

    // ---------- schedule logic ----------

    private static State SlotState(string v, bool secondHalf) => Schedule.SlotState(v, secondHalf);
    private State StateAt(DateTime t) => Schedule.StateAt(_snap, t);
    private bool SiteOutageNow(DateTime now) => Schedule.SiteOutageNow(_snap, now);
    private DateTime? NextChange(DateTime from, State cur) => Schedule.NextChange(_snap, from, cur);

    private void Render()
    {
        var now = DateTime.Now;

        if (_snap == null)
        {
            Badge?.Update(Muted, "ДТЕК", _error == null ? "завантаження…" : "немає даних", _error ?? "Отримую графік");
            _status.Text = _error == null ? "Завантаження…" : "Немає даних";
            _dot.Fill = Muted;
            _next.Text = _error ?? "Отримую графік з сайту ДТЕК";
            _group.Text = "";
            _days.Children.Clear();
            _footer.Text = "";
            return;
        }

        var own = (_settings.ExtraLines ?? new()).FirstOrDefault(e => e.Group == _snap.Group);
        _group.Text = (own != null && own.Label != "" ? own.Label + " · " : "") + _snap.GroupName.Replace("Черга", "черга");

        var sched = StateAt(now);
        bool siteOff = SiteOutageNow(now);
        var state = siteOff ? State.Off : sched;
        string b1 = "", b2 = "";
        DateTime? change = null;

        switch (state)
        {
            case State.Off:
                _status.Text = "Світла немає";
                _dot.Fill = Off;
                // The site's own estimate wins while it reports an outage for the address.
                DateTime? back = siteOff ? _snap.OutageEnd : NextChange(now, State.Off);
                _next.Text = back.HasValue ? $"Увімкнення {When(back.Value, now)}" : "Час увімкнення невідомий";
                b1 = "Світла немає"; b2 = back.HasValue ? $"до {ShortWhen(back.Value, now)}" : ""; change = back;
                if (siteOff && _snap.OutageReason != null && !_snap.OutageReason.Contains("Стабілізаційне"))
                    _next.Text += $"\n{_snap.OutageReason}";
                break;
            case State.On:
                _status.Text = "Світло є";
                _dot.Fill = On;
                var off = NextChange(now, State.On);
                _next.Text = off.HasValue ? $"Вимкнення {When(off.Value, now)}" : "Вимкнень за графіком більше немає";
                b1 = "Світло є"; b2 = off.HasValue ? $"вимк. {ShortWhen(off.Value, now)}" : "без вимкнень"; change = off;
                break;
            case State.Maybe:
                _status.Text = "Можливе вимкнення";
                _dot.Fill = Maybe;
                var mc = NextChange(now, State.Maybe);
                _next.Text = mc.HasValue ? $"До {When(mc.Value, now)}" : "";
                b1 = "Можливе вимкн."; b2 = mc.HasValue ? $"до {ShortWhen(mc.Value, now)}" : "";
                break;
            default:
                _status.Text = "Графіка немає";
                _dot.Fill = Muted;
                _next.Text = "На сьогодні графік не опубліковано";
                b1 = "ДТЕК"; b2 = "графіка немає";
                break;
        }

        // Ukrenergo's emergency outages: the hourly schedules do not apply, so do not promise times from them.
        bool emergency = _snap.Emergency;
        if (emergency)
        {
            _status.Text = "Екстрені відключення";
            _dot.Fill = siteOff ? Off : Maybe;
            _next.Text = "Графіки зараз не діють (наказ Укренерго)." +
                (siteOff ? $"\nЗа даними ДТЕК світла немає" + (_snap.OutageEnd.HasValue ? $", орієнтовно до {ShortWhen(_snap.OutageEnd.Value, now)}" : "") : "");
            b1 = "Екстрені відкл."; b2 = siteOff ? "світла немає" : "графік не діє";
            change = null;
            _notifier.Emergency(_snap.Notice);
        }

        string tomorrow = Schedule.DaySignature(_snap, now.Date.AddDays(1)) == null
            ? "графік ще не опубліковано" : Schedule.OffWindows(_snap, now.Date.AddDays(1));
        Badge?.Update(_dot.Fill, b1, b2,
            $"{_status.Text}. {_next.Text}\nСьогодні: {Schedule.OffWindows(_snap, now.Date)}\nЗавтра: {tomorrow}");
        if (!emergency) _notifier.Tick(_snap, now, state, change, siteOff);

        // Other cables of the house, the entrance / lift and the user's own queues.
        _lines = Line.Build(_snap, _settings);
        var lineTexts = new List<string>();
        foreach (var ln in _lines)
        {
            var ls = Schedule.StateAt(ln.Data, now);
            var lc = Schedule.NextChange(ln.Data, now, ls);
            string when = lc.HasValue ? At(lc.Value, now) : "";
            string name = ln.Short;
            lineTexts.Add(ls switch
            {
                State.On => $"{name}: є" + (lc.HasValue ? $" · вимк. {when}" : ""),
                State.Off => $"{name}: немає" + (lc.HasValue ? $" · увімк. {when}" : ""),
                State.Maybe => $"{name}: можливе вимкнення",
                _ => $"{name}: графіка немає"
            });
            if (!emergency) _notifier.TickLine(ln, now, ls, lc);
        }
        if (emergency && lineTexts.Count > 0) lineTexts.Insert(0, "За графіком (зараз не діє):");
        _lift.Text = string.Join("\n", lineTexts);
        _lift.Visibility = lineTexts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (lineTexts.Count > 0) Badge?.Update(_dot.Fill, b1, b2,
            $"{_status.Text}. {_next.Text}\nСьогодні: {Schedule.OffWindows(_snap, now.Date)}\nЗавтра: {tomorrow}\n" + string.Join("\n", lineTexts));
        _days.Children.Clear();
        var today = now.Date;
        AddDay(today, "Сьогодні", now);
        AddDay(today.AddDays(1), "Завтра", null);

        string upd = $"оновлено {_snap.FetchedAt:HH:mm}";
        if (!string.IsNullOrEmpty(_snap.SiteUpdate)) upd += $"  ·  графік від {ShortSiteTime(_snap.SiteUpdate)}";
        if (_lines.Count > 0)
            upd = (emergency ? "графіки нижче зараз не діють · " : "") + "смуги: за адресою (" + _snap.GroupName.Replace("Черга", "черга") + "), " +
                  string.Join(", ", _lines.Select(l => l.Title)) + "\n" + upd;
        if (_error != null) upd += $"\nне вдалося оновити: {_error}";
        else if ((now - _snap.FetchedAt).TotalMinutes > Math.Max(30, _settings.RefreshMinutes * 3)) upd += "\nдані можуть бути застарілі";
        _footer.Text = upd;
        _footer.Foreground = _error != null ? Maybe : Muted;
    }

    private static string ShortSiteTime(string s)
    {
        // "11.12.2026 22:01" → "22:01" if today, else "11.12 22:01"
        if (DateTime.TryParseExact(s, "dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            return d.Date == DateTime.Today ? d.ToString("HH:mm") : d.ToString("dd.MM HH:mm");
        return s;
    }

    /// <summary>"о 01:30" / "завтра о 01:30" / "о 24:00".</summary>
    private static string At(DateTime t, DateTime now)
    {
        if (t.TimeOfDay == TimeSpan.Zero && t.Date == now.Date.AddDays(1)) return "о 24:00";
        string day = t.Date == now.Date ? "" : t.Date == now.Date.AddDays(1) ? "завтра " : t.ToString("dd.MM ");
        return $"{day}о {t:HH:mm}";
    }

    private static string ShortWhen(DateTime t, DateTime now)
    {
        if (t.TimeOfDay == TimeSpan.Zero && t.Date == now.Date.AddDays(1)) return "24:00";
        return (t.Date == now.Date ? "" : t.Date == now.Date.AddDays(1) ? "завтра " : t.ToString("dd.MM ")) + t.ToString("HH:mm");
    }

    private static string When(DateTime t, DateTime now)
    {
        int mins = (int)Math.Ceiling((t - now).TotalMinutes);
        string rel = mins < 1 ? "зараз"
            : mins < 60 ? $"через {mins} хв"
            : mins % 60 == 0 ? $"через {mins / 60} год"
            : $"через {mins / 60} год {mins % 60:00} хв";
        string clock = t.TimeOfDay == TimeSpan.Zero && t.Date == now.Date.AddDays(1) ? "24:00" : t.ToString("HH:mm");
        string day = t.Date == now.Date || clock == "24:00" ? "" : t.Date == now.Date.AddDays(1) ? "завтра " : t.ToString("dd.MM ");
        return $"о {day}{clock} · {rel}";
    }

    private static readonly string[] DayNames = { "нд", "пн", "вт", "ср", "чт", "пт", "сб" };

    private void AddDay(DateTime date, string label, DateTime? now)
    {
        var day = _snap!.Days.FirstOrDefault(d => d.Day == date);

        var title = new TextBlock { FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 4, 0, 4) };
        title.Inlines.Add(new System.Windows.Documents.Run(label) { Foreground = Text });
        title.Inlines.Add(new System.Windows.Documents.Run($"  {DayNames[(int)date.DayOfWeek]}, {date:dd.MM}"));
        _days.Children.Add(title);

        if (day == null)
        {
            _days.Children.Add(new TextBlock
            {
                Text = "Графік ще не опубліковано", FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 0, 0, 6)
            });
            return;
        }

        var lineDays = _lines.Select(l => (l, d: l.Data.Days.FirstOrDefault(x => x.Day == date))).Where(x => x.d != null).ToList();
        double labelsY = CellH + 1 + lineDays.Count * (LiftH + 2);
        var canvas = new Canvas { Width = StripW, Height = labelsY + 13 };
        for (int h = 0; h < 24; h++)
        {
            double x = h * (Cell + Gap);
            for (int half = 0; half < 2; half++)
            {
                var st = SlotState(day.Hours[h], half == 1);
                var r = new Rectangle
                {
                    Width = Cell / 2, Height = CellH,
                    Fill = st switch { State.On => OnCell, State.Off => OffCell, State.Maybe => MaybeCell, _ => NoData },
                    RadiusX = 0, RadiusY = 0
                };
                Canvas.SetLeft(r, x + half * Cell / 2);
                canvas.Children.Add(r);
                for (int li = 0; li < lineDays.Count; li++)
                {
                    var ls = SlotState(lineDays[li].d!.Hours[h], half == 1);
                    var lr = new Rectangle
                    {
                        Width = Cell / 2, Height = LiftH,
                        Fill = ls switch { State.On => OnCell, State.Off => OffCell, State.Maybe => MaybeCell, _ => NoData }
                    };
                    Canvas.SetLeft(lr, x + half * Cell / 2);
                    Canvas.SetTop(lr, CellH + 2 + li * (LiftH + 2));
                    canvas.Children.Add(lr);
                }
            }
            if (h % 6 == 0)
            {
                var t = new TextBlock { Text = h.ToString("00"), FontSize = 9, Foreground = Muted };
                Canvas.SetLeft(t, x);
                Canvas.SetTop(t, labelsY);
                canvas.Children.Add(t);
            }
            var tip = $"{h:00}:00–{(h + 1) % 24:00}:00  квартира: {Describe(day.Hours[h])}";
            foreach (var (l, d) in lineDays) tip += $"\n{l.Title}: {Describe(d!.Hours[h])}";
            var hit = new Rectangle { Width = Cell, Height = labelsY, Fill = Brushes.Transparent, ToolTip = tip };
            Canvas.SetLeft(hit, x);
            canvas.Children.Add(hit);
        }
        var end = new TextBlock { Text = "24", FontSize = 9, Foreground = Muted };
        Canvas.SetLeft(end, StripW - 10);
        Canvas.SetTop(end, labelsY);
        canvas.Children.Add(end);

        if (now.HasValue)
        {
            double pos = now.Value.TimeOfDay.TotalHours * (Cell + Gap);
            var marker = new Rectangle { Width = 2, Height = labelsY + 2, Fill = Text, RadiusX = 1, RadiusY = 1 };
            Canvas.SetLeft(marker, Math.Min(pos - 1, StripW - 2));
            Canvas.SetTop(marker, -2);
            canvas.Children.Add(marker);
        }
        _days.Children.Add(canvas);
    }

    private static string Describe(string v) => v switch
    {
        "yes" => "світло є",
        "no" => "світла немає",
        "first" => "немає перші 30 хв",
        "second" => "немає другі 30 хв",
        "maybe" => "можливе відключення",
        "mfirst" => "можливо немає перші 30 хв",
        "msecond" => "можливо немає другі 30 хв",
        _ => "немає даних"
    };

    // ---------- window behaviour ----------

    private void RefreshDimming()
    {
        if (IsMouseOver || !Topmost) return;
        bool dim = AppWindowInFront();
        if (dim == _dimmed) return;
        _dimmed = dim;
        FadeTo(dim ? DimOpacity : 1.0);
    }

    private bool AppWindowInFront()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _ownHwnd || IsIconic(fg)) return false;
        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);
        string cls = sb.ToString();
        return cls is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "NotifyIconOverflowWindow" or "Windows.UI.Core.CoreWindow" or "TopLevelWindowForOverflowXamlIsland"
            or "XamlExplorerHostIslandWindow");
    }

    private void FadeTo(double target)
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static bool IsOnScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 50 &&
        top >= SystemParameters.VirtualScreenTop - 50 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;

    private static SolidColorBrush Brush(byte r, byte g, byte b, byte a = 0xFF)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
