using System.Text.Json;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using AndroidX.Core.App;
using AndroidX.Core.Content;

namespace DtekAndroid;

[Activity(Label = "@string/app_name", MainLauncher = true, Theme = "@android:style/Theme.Material.NoActionBar",
    ScreenOrientation = ScreenOrientation.Portrait, LaunchMode = LaunchMode.SingleTop)]
public class MainActivity : Activity
{
    private Prefs _prefs = null!;
    private DtekWeb? _web;
    private Snapshot? _snap;
    private string? _error;
    private float _d;

    private TextView _dot = null!, _title = null!, _group = null!, _next = null!, _lift = null!, _footer = null!;
    private LinearLayout _days = null!;
    private readonly Android.OS.Handler _tick = new(Android.OS.Looper.MainLooper!);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _prefs = new Prefs(this);
        // Address can be passed in the launch intent (handy for setting up from a PC over adb).
        if (Intent?.GetStringExtra("street") is { Length: > 0 } st && Intent.GetStringExtra("house") is { Length: > 0 } hs)
        {
            _prefs.Street = st;
            _prefs.House = hs;
            _prefs.Entrance = Intent.GetStringExtra("entrance") ?? _prefs.Entrance;
            Store.Clear();
        }
        _d = Resources!.DisplayMetrics!.Density;
        Window!.SetStatusBarColor(Colors.Bg);
        Window.SetNavigationBarColor(Colors.Bg);
        BuildUi();
        Refresher.EnsureChannel(this);
        if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Tiramisu &&
            ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            ActivityCompat.RequestPermissions(this, new[] { Android.Manifest.Permission.PostNotifications }, 1);
        Refresher.SchedulePeriodic(this);

        _snap = Store.LoadLast();
        Render();
        _web = new DtekWeb(this);
        if (!_prefs.HasAddress) ShowAddressDialog();
        else _ = RefreshAsync();
        Tick();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (_snap != null && (DateTime.Now - _snap.FetchedAt).TotalMinutes > 10 && _prefs.HasAddress) _ = RefreshAsync();
    }

    protected override void OnDestroy()
    {
        _tick.RemoveCallbacksAndMessages(null);
        _web?.Destroy();
        base.OnDestroy();
    }

    private void Tick()
    {
        _tick.PostDelayed(() => { Render(); Tick(); }, 30_000);
    }

    private async Task RefreshAsync()
    {
        _footer.Text = "Оновлюю…";
        try
        {
            var s = await Refresher.RunAsync(this, _web);
            if (s != null) { _snap = s; _error = null; }
        }
        catch (Exception ex) { _error = ex.Message; }
        Render();
    }

    // ---------- UI ----------

    private int Dp(float v) => (int)(v * _d);

    private TextView Label(float size, Color color, bool bold = false)
    {
        var t = new TextView(this) { TextSize = size };
        t.SetTextColor(color);
        if (bold) t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        return t;
    }

    private Button Btn(string text)
    {
        var b = new Button(this) { Text = text, TextSize = 14 };
        b.SetAllCaps(false);
        b.SetTextColor(Colors.Text);
        b.Background = Rounded(Colors.Panel, 12);
        b.SetPadding(Dp(16), Dp(10), Dp(16), Dp(10));
        return b;
    }

    private GradientDrawable Rounded(Color c, float r)
    {
        var g = new GradientDrawable();
        g.SetColor(c);
        g.SetCornerRadius(r * _d);
        return g;
    }

    private void BuildUi()
    {
        var scroll = new ScrollView(this);
        scroll.SetBackgroundColor(Colors.Bg);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(20), Dp(28), Dp(20), Dp(20));
        scroll.AddView(root);

        var card = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = Rounded(Colors.Panel, 18) };
        card.SetPadding(Dp(18), Dp(16), Dp(18), Dp(16));
        root.AddView(card);

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        _dot = Label(18, Colors.Muted); _dot.Text = "● ";
        _title = Label(24, Colors.Text, true);
        _group = Label(13, Colors.Muted);
        head.AddView(_dot);
        head.AddView(_title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        head.AddView(_group);
        card.AddView(head);
        _next = Label(15, Colors.Muted); _next.SetPadding(Dp(26), Dp(2), 0, 0);
        _lift = Label(15, Colors.Muted); _lift.SetPadding(Dp(26), Dp(4), 0, 0);
        card.AddView(_next);
        card.AddView(_lift);
        _days = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _days.SetPadding(0, Dp(12), 0, 0);
        card.AddView(_days);
        _footer = Label(12, Colors.Muted); _footer.SetPadding(0, Dp(10), 0, 0);
        card.AddView(_footer);

        var buttons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        buttons.SetPadding(0, Dp(16), 0, 0);
        var addr = Btn("Адреса й ліфт");
        addr.Click += (_, _) => ShowAddressDialog();
        var refresh = Btn("Оновити");
        refresh.Click += (_, _) => _ = RefreshAsync();
        var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Dp(10) };
        buttons.AddView(addr, lp);
        buttons.AddView(refresh, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        root.AddView(buttons);

        var hint = Label(12, Colors.Muted);
        hint.Text = "Додай віджет «ДТЕК графік» на головний екран. Сповіщення приходять за 30 хв до відключення " +
                    "і коли графік змінюється. Дані з сайту dtek-kem.com.ua, застосунок неофіційний.";
        hint.SetPadding(0, Dp(16), 0, 0);
        root.AddView(hint);

        SetContentView(scroll);
    }

    private void Render()
    {
        var now = DateTime.Now;
        _days.RemoveAllViews();
        if (_snap == null)
        {
            _title.Text = _prefs.HasAddress ? "Завантаження…" : "Обери адресу";
            _dot.SetTextColor(Colors.Muted);
            _next.Text = _error ?? (_prefs.HasAddress ? "Отримую графік з сайту ДТЕК" : "Натисни «Адреса й ліфт»");
            _lift.Visibility = ViewStates.Gone;
            _group.Text = "";
            _footer.Text = "";
            return;
        }
        var st = Status.Compute(_snap, now);
        _title.Text = st.Title;
        _dot.SetTextColor(Colors.For(st.State));
        _next.Text = st.Next;
        _lift.Text = st.Lift;
        _lift.Visibility = st.Lift == "" ? ViewStates.Gone : ViewStates.Visible;
        _group.Text = _snap.GroupName.Replace("Черга", "черга");

        int width = Resources!.DisplayMetrics!.WidthPixels - Dp(76);
        foreach (var (day, label) in new[] { (now.Date, "Сьогодні"), (now.Date.AddDays(1), "Завтра") })
        {
            var t = Label(13, Colors.Text);
            t.Text = $"{label}  {day:dd.MM}";
            t.SetPadding(0, Dp(8), 0, Dp(4));
            _days.AddView(t);
            if (Schedule.DaySignature(_snap, day) == null)
            {
                var n = Label(13, Colors.Muted); n.Text = "Графік ще не опубліковано";
                _days.AddView(n);
                continue;
            }
            var img = new ImageView(this);
            img.SetImageBitmap(Strip.Render(_snap, day, width, _d, true));
            _days.AddView(img);
            var w = Label(12, Colors.Muted);
            w.Text = "Без світла: " + Schedule.OffWindows(_snap, day);
            _days.AddView(w);
        }
        string f = $"оновлено {_snap.FetchedAt:HH:mm}";
        if (_snap.Lines.Count > 0)
            f = (_snap.Emergency ? "Графіки зараз не діють · " : "") + "Смуги: за адресою (" + _snap.GroupName.Replace("Черга", "черга") + "), " + string.Join(", ", _snap.Lines.Select(l => l.Title)) + "\n" + f;
        if (_error != null) f += $"\nне вдалося оновити: {_error}";
        _footer.Text = f;
    }

    // ---------- address & lift ----------

    private void ShowAddressDialog() => new AddressDialog(this, _prefs, _web!, () => _snap, () =>
    {
        _snap = null;
        Render();
        _ = RefreshAsync();
    }).Show();
}
