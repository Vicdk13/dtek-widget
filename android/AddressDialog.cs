using System.Text.Json;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace DtekAndroid;

/// <summary>Street and house from the DTEK site; the entrance / lift queue with neighbours first
/// and "lift works / doesn't work now" answers that rule out queues.</summary>
public sealed class AddressDialog
{
    private readonly Activity _a;
    private readonly Prefs _p;
    private readonly DtekWeb _web;
    private readonly Func<Snapshot?> _snap;
    private readonly Action _saved;
    private readonly float _d;

    private AutoCompleteTextView _street = null!;
    private Spinner _house = null!, _liftGroup = null!;
    private CheckBox _liftOn = null!;
    private TextView _houseInfo = null!, _liftInfo = null!, _status = null!;
    private List<(string House, string Group)> _houses = new();
    private List<string> _liftTags = new();
    private string _streetName;
    private string? _ownGroup;
    private AlertDialog? _dlg;
    private TextView _extrasView = null!;
    private List<ExtraLine> _extras = new();
    private Dictionary<string, List<string>> _houseGroups = new();
    private Snapshot? _local;
    private Snapshot? Snap() => _snap() is { All.Count: > 0 } s ? s : _local;

    public AddressDialog(Activity a, Prefs p, DtekWeb web, Func<Snapshot?> snap, Action saved)
    {
        _a = a; _p = p; _web = web; _snap = snap; _saved = saved;
        _d = a.Resources!.DisplayMetrics!.Density;
        _streetName = p.Street;
    }

    private int Dp(float v) => (int)(v * _d);

    private TextView Text(string s, float size = 14, Color? c = null)
    {
        var t = new TextView(_a) { Text = s, TextSize = size };
        t.SetTextColor(c ?? Colors.Text);
        t.SetPadding(0, Dp(10), 0, Dp(4));
        return t;
    }

    public void Show()
    {
        var scroll = new ScrollView(_a);
        var root = new LinearLayout(_a) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(20), Dp(8), Dp(20), Dp(8));
        scroll.AddView(root);

        root.AddView(Text("Вулиця (почни вводити українською)", 13, Colors.Muted));
        _street = new AutoCompleteTextView(_a) { Threshold = 2, Text = _p.Street };
        _street.SetTextColor(Colors.Text);
        _street.ItemClick += (_, e) => { HideKeyboard(); _streetName = (string)_street.Adapter!.GetItem(e.Position)!.ToString(); _ = LoadHouses(_streetName, null); };
        root.AddView(_street);

        root.AddView(Text("Будинок", 13, Colors.Muted));
        _house = new Spinner(_a);
        _house.ItemSelected += (_, _) => OnHouse();
        root.AddView(_house);
        _houseInfo = Text("", 13, Colors.Muted);
        root.AddView(_houseInfo);

        root.AddView(Text("Під'їзд і ліфт", 16));
        root.AddView(Text("Буває, що під'їзд і ліфт живляться від іншої черги, ніж квартири. Сайт ДТЕК цього не показує. " +
                          "Найчастіше це черга сусідніх будинків. Якщо не знаєш, кілька разів у різний час " +
                          "натисни, працює ліфт чи ні, і зайві черги відпадуть.", 12, Colors.Muted));
        _liftOn = new CheckBox(_a) { Text = "Показувати під'їзд і ліфт", Checked = _p.Entrance != "" };
        _liftOn.SetTextColor(Colors.Text);
        root.AddView(_liftOn);
        _liftGroup = new Spinner(_a);
        _liftGroup.ItemSelected += (_, _) => ShowLiftInfo();
        root.AddView(_liftGroup);
        var row = new LinearLayout(_a) { Orientation = Orientation.Horizontal };
        var works = new Button(_a) { Text = "Працює" };
        var not = new Button(_a) { Text = "Не працює" };
        var reset = new Button(_a) { Text = "Скинути" };
        foreach (var b in new[] { works, not, reset }) { b.SetAllCaps(false); row.AddView(b, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1)); }
        works.Click += (_, _) => Observe(true);
        not.Click += (_, _) => Observe(false);
        reset.Click += (_, _) => { _p.LiftCandidates = null; _p.LiftObservations = 0; FillLift(); };
        root.AddView(Text("Ліфт зараз:", 13, Colors.Muted));
        root.AddView(row);
        _liftInfo = Text("", 13, Colors.Muted);
        root.AddView(_liftInfo);

        root.AddView(Text("Інші лінії будинку", 16));
        root.AddView(Text("Будинок може живитися кількома кабелями з різними чергами (у «Київ Цифровому» це «складна схема " +
                          "підключення, лінія 1, 2, 3»). Сайт ДТЕК іноді показує лише одну. Додай інші черги.", 12, Colors.Muted));
        _extrasView = Text("", 14);
        root.AddView(_extrasView);
        var row2 = new LinearLayout(_a) { Orientation = Orientation.Horizontal };
        var add = new Button(_a) { Text = "+ Черга" };
        var near = new Button(_a) { Text = "Сусідні корпуси" };
        var clear = new Button(_a) { Text = "Очистити" };
        foreach (var b in new[] { add, near, clear }) { b.SetAllCaps(false); row2.AddView(b, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1)); }
        add.Click += (_, _) => PickExtra();
        near.Click += (_, _) => AddNeighbours();
        clear.Click += (_, _) => { _extras.Clear(); ShowExtras(); };
        root.AddView(row2);
        _extras = _p.ExtraLines;
        ShowExtras();
        _status = Text("", 13, Colors.Maybe);
        root.AddView(_status);

        _dlg = new AlertDialog.Builder(_a, Android.Resource.Style.ThemeMaterialDialog)
            .SetTitle("Адреса й ліфт")!
            .SetView(scroll)!
            .SetPositiveButton("Зберегти", (IDialogInterfaceOnClickListener?)null)!
            .SetNegativeButton("Скасувати", (s, e) => { })!
            .Create()!;
        _dlg.ShowEvent += (_, _) => _dlg.GetButton((int)DialogButtonType.Positive)!.Click += (_, _) => Save();
        _dlg.Window?.SetSoftInputMode(SoftInput.AdjustResize);
        _dlg.Show();
        _ = Load();
    }

    private void ShowExtras() =>
        _extrasView.Text = _extras.Count == 0 ? "—" : string.Join("\n", _extras.Select(e => $"• {e.Label} — {GroupName(e.Group)}"));

    /// <summary>Choose a queue from the list, then give it a label.</summary>
    private void PickExtra()
    {
        var snap = Snap();
        var all = snap?.Names.Keys.OrderBy(x => double.TryParse(x.Replace("GPV", ""), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 999).ToList() ?? new List<string>();
        if (all.Count == 0) { _status.Text = "Ще немає списку черг, спробуй за хвилину"; return; }
        new AlertDialog.Builder(_a, Android.Resource.Style.ThemeMaterialDialog)
            .SetTitle("Черга")!
            .SetItems(all.Select(GroupName).ToArray(), (s, e) =>
            {
                var g = all[e.Which];
                var input = new EditText(_a) { Text = $"лінія {_extras.Count + 1}" };
                new AlertDialog.Builder(_a, Android.Resource.Style.ThemeMaterialDialog)
                    .SetTitle("Підпис (наприклад «лінія 1»)")!
                    .SetView(input)!
                    .SetPositiveButton("OK", (s2, e2) =>
                    {
                        _extras.RemoveAll(x => x.Group == g);
                        _extras.Add(new ExtraLine { Group = g, Label = input.Text ?? "" });
                        ShowExtras();
                    })!
                    .Show();
            })!
            .Show();
    }

    private void AddNeighbours()
    {
        int i0 = _house.SelectedItemPosition;
        if (i0 < 0 || i0 >= _houses.Count) { _status.Text = "Спершу обери будинок"; return; }
        int own = Num(_houses[i0].House);
        var have = new HashSet<string>(_extras.Select(e => e.Group));
        if (_ownGroup != null) have.Add(_ownGroup);
        int li = _liftGroup.SelectedItemPosition;
        if (_liftOn.Checked && li >= 0 && li < _liftTags.Count) have.Add(_liftTags[li]);
        var found = _houses.Where(h => Num(h.House) == own)
            .SelectMany(h => _houseGroups.TryGetValue(h.House, out var gs) ? gs : new List<string>())
            .Distinct().Where(g => !have.Contains(g)).ToList();
        foreach (var g in found) _extras.Add(new ExtraLine { Group = g, Label = "лінія комплексу" });
        ShowExtras();
        _status.Text = found.Count == 0 ? "Нових черг у сусідніх корпусах немає" : "Додано: " + string.Join(", ", found.Select(GroupName));
    }

    private void HideKeyboard()
    {
        var imm = (Android.Views.InputMethods.InputMethodManager?)_a.GetSystemService(Context.InputMethodService);
        imm?.HideSoftInputFromWindow(_street.WindowToken, 0);
        _street.ClearFocus();
    }

    private async Task Load()
    {
        _status.Text = "Завантажую вулиці з сайту ДТЕК…";
        try
        {
            var r = await _web.QueryAsync("DisconSchedule.streets");
            var streets = r.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s != "").ToArray();
            _street.Adapter = new ContainsAdapter(_a, streets);
            if (Snap() == null)
            {
                // No schedule yet (first start): take all queues straight from the page.
                var all = await _web.QueryAsync("({ ok: true, group: '', groupName: '', update: DisconSchedule.fact.update, days: {}, all: DisconSchedule.fact.data, names: DisconSchedule.preset.sch_names || {} })");
                _local = Snapshot.Parse(all.GetRawText());
            }
            _status.Text = "";
            if (_p.Street != "") await LoadHouses(_p.Street, _p.House);
        }
        catch (Exception ex) { _status.Text = "Не вдалося завантажити: " + ex.Message; }
        FillLift();
    }

    private async Task LoadHouses(string street, string? select)
    {
        _status.Text = "Завантажую будинки…";
        try
        {
            var r = await _web.QueryAsync(
                $"ajax('getHomeNum', [['street', {JsonSerializer.Serialize(street)}], ['updateFact', DisconSchedule.fact.update || '']])" +
                ".then(j => Object.entries(j.data || {}).map(([k, v]) => [k, (v.sub_type_reason || []).filter(x => /^GPV/.test(x)).join(',')]))");
            var raw = r.EnumerateArray().Select(a => (a[0].GetString() ?? "", (a[1].GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList())).ToList();
            _houseGroups = raw.GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
            _houses = raw.Select(a => (a.Item1, a.Item2.FirstOrDefault() ?? ""))
                .OrderBy(h => Num(h.Item1)).ThenBy(h => h.Item1).ToList();
            _house.Adapter = new ArrayAdapter<string>(_a, Android.Resource.Layout.SimpleSpinnerDropDownItem, _houses.Select(h => h.House).ToList());
            _status.Text = _houses.Count == 0 ? "Для цієї вулиці будинків не знайдено" : "";
            if (select != null)
            {
                int i = _houses.FindIndex(h => Norm(h.House) == Norm(select));
                if (i >= 0) _house.SetSelection(i);
            }
        }
        catch (Exception ex) { _status.Text = "Не вдалося завантажити будинки: " + ex.Message; }
    }

    private static int Num(string h) => int.TryParse(new string(h.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : int.MaxValue;
    private static string Norm(string s) => s.ToUpperInvariant().Replace(" ", "").Replace('A', 'А').Replace('B', 'В').Replace('E', 'Е');

    private string GroupName(string g) => Snap() is { } s && s.Names.TryGetValue(g, out var n) ? n : g.Replace("GPV", "Черга ");

    private void OnHouse()
    {
        int i = _house.SelectedItemPosition;
        if (i < 0 || i >= _houses.Count) return;
        _ownGroup = _houses[i].Group == "" ? null : _houses[i].Group;
        _houseInfo.Text = _ownGroup != null ? $"Квартири: {GroupName(_ownGroup)}" : "Черга для цього будинку не вказана";
        FillLift();
    }

    private void FillLift()
    {
        string keep = _liftGroup.SelectedItemPosition >= 0 && _liftGroup.SelectedItemPosition < _liftTags.Count
            ? _liftTags[_liftGroup.SelectedItemPosition] : _p.Entrance;
        var snap = Snap();
        var all = snap?.Names.Keys.ToList() ?? new List<string>();
        var allowed = _p.LiftCandidates is { Count: > 0 } c ? new HashSet<string>(c) : null;
        int i0 = _house.SelectedItemPosition;
        int own = i0 >= 0 && i0 < _houses.Count ? Num(_houses[i0].House) : -1;
        int Dist(string h) => own < 0 ? 0 : Math.Abs(Num(h) - own);

        var neighbours = _houses.Where(h => h.Group != "" && h.Group != _ownGroup && (own < 0 || Dist(h.House) <= 12))
            .GroupBy(h => h.Group).OrderByDescending(g => g.Count()).ThenBy(g => g.Min(x => Dist(x.House))).ToList();
        var labels = new List<string>();
        _liftTags = new List<string>();
        foreach (var g in neighbours)
        {
            if (allowed != null && !allowed.Contains(g.Key)) continue;
            var near = g.OrderBy(x => Dist(x.House)).Select(x => x.House).ToList();
            labels.Add($"{GroupName(g.Key)} — сусіди: {string.Join(", ", near.Take(3))}{(near.Count > 3 ? "…" : "")}");
            _liftTags.Add(g.Key);
        }
        foreach (var g in all.OrderBy(x => double.TryParse(x.Replace("GPV", ""), System.Globalization.NumberStyles.Float,
                     System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 999))
        {
            if (_liftTags.Contains(g) || (allowed != null && !allowed.Contains(g))) continue;
            labels.Add(GroupName(g) + (g == _ownGroup ? " (як у квартирах)" : ""));
            _liftTags.Add(g);
        }
        _liftGroup.Adapter = new ArrayAdapter<string>(_a, Android.Resource.Layout.SimpleSpinnerDropDownItem, labels);
        int idx = _liftTags.IndexOf(keep);
        if (idx >= 0) _liftGroup.SetSelection(idx);
        ShowLiftInfo();
    }

    private void ShowLiftInfo()
    {
        var parts = new List<string>();
        if (_p.LiftCandidates is { Count: > 0 } c)
            parts.Add(c.Count == 1 ? $"Після твоїх відповідей підходить лише {GroupName(c[0])}."
                                   : $"Після твоїх відповідей підходять {c.Count} черг (відповідей: {_p.LiftObservations}).");
        int i = _liftGroup.SelectedItemPosition;
        if (i >= 0 && i < _liftTags.Count && Snap() is { } s && s.All.TryGetValue(_liftTags[i], out var days))
            parts.Add("Сьогодні без світла: " + Schedule.OffWindows(new Snapshot { Days = days }, DateTime.Today));
        _liftInfo.Text = string.Join("\n", parts);
    }

    private void Observe(bool works)
    {
        var snap = Snap();
        if (snap == null || snap.All.Count == 0) { _liftInfo.Text = "Ще немає графіка, спробуй за хвилину"; return; }
        var now = DateTime.Now;
        var pool = _p.LiftCandidates is { Count: > 0 } c ? c : snap.All.Keys.ToList();
        var left = pool.Where(g => snap.All.TryGetValue(g, out var d) &&
            Schedule.StateAt(new Snapshot { Days = d }, now) is var st &&
            (st == PowerState.Maybe || st == PowerState.Unknown || (st == PowerState.On) == works)).ToList();
        if (left.Count == 0)
        {
            _liftInfo.Text = "Жодна черга не підходить до всіх відповідей. Можливо, ліфт на окремому живленні. Натисни «Скинути».";
            return;
        }
        _p.LiftCandidates = left;
        _p.LiftObservations++;
        _liftOn.Checked = true;
        FillLift();
    }

    private void Save()
    {
        int i = _house.SelectedItemPosition;
        if (_streetName == "" || i < 0 || i >= _houses.Count) { _status.Text = "Обери вулицю і будинок"; return; }
        var h = _houses[i];
        bool changed = _p.Street != _streetName || Norm(_p.House) != Norm(h.House);
        _p.Street = _streetName;
        _p.House = h.House;
        if (h.Group != "") _p.Group = h.Group;
        int li = _liftGroup.SelectedItemPosition;
        _p.Entrance = _liftOn.Checked && li >= 0 && li < _liftTags.Count ? _liftTags[li] : "";
        _p.ExtraLines = _extras;
        if (changed) { _p.LiftCandidates = null; _p.LiftObservations = 0; Store.Clear(); }
        _dlg?.Dismiss();
        _saved();
    }

    /// <summary>Street suggestions that contain every typed word (not just the beginning).</summary>
    private sealed class ContainsAdapter : BaseAdapter<string>, IFilterable
    {
        private readonly Context _c;
        private readonly string[] _all;
        private List<string> _shown = new();
        public ContainsAdapter(Context c, string[] all) { _c = c; _all = all; }
        public override int Count => _shown.Count;
        public override string this[int position] => _shown[position];
        public override long GetItemId(int position) => position;
        public override Java.Lang.Object? GetItem(int position) => new Java.Lang.String(_shown[position]);
        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var v = convertView as TextView ??
                    (TextView)LayoutInflater.From(_c)!.Inflate(Android.Resource.Layout.SimpleDropDownItem1Line, parent, false)!;
            v.Text = _shown[position];
            return v;
        }
        public Filter Filter => new F(this);

        private sealed class F : Filter
        {
            private readonly ContainsAdapter _o;
            private List<string> _pending = new();
            public F(ContainsAdapter o) => _o = o;
            protected override FilterResults PerformFiltering(Java.Lang.ICharSequence? constraint)
            {
                var words = (constraint?.ToString() ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                _pending = words.Length == 0 ? new List<string>() :
                    _o._all.Where(s => words.All(w => s.ToLowerInvariant().Contains(w))).Take(50).ToList();
                return new FilterResults { Count = _pending.Count };
            }
            protected override void PublishResults(Java.Lang.ICharSequence? constraint, FilterResults? results)
            {
                _o._shown = _pending;
                _o.NotifyDataSetChanged();
            }
        }
    }
}
