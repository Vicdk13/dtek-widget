using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace DtekWidget;

public sealed class HourSlots
{
    public DateTime Day;               // local midnight
    public string[] Hours = new string[24]; // yes / no / first / second / maybe / mfirst / msecond
}

public sealed class Snapshot
{
    public DateTime FetchedAt;
    public string Group = "";
    public string GroupName = "";
    public string? SiteUpdate;          // "11.12.2026 22:01" — schedule update time
    public List<HourSlots> Days = new();
    /// <summary>Second queue: the entrance / lift feed (no address status of its own).</summary>
    public Snapshot? Entrance;
    /// <summary>All queues the site lists for the house (a house fed by several cables has several).</summary>
    public List<string> HouseGroups = new();
    /// <summary>The site's banner ("За наказом НЕК Укренерго введені екстрені відключення… Графіки не діють").</summary>
    public string Notice = "";
    /// <summary>Emergency outages ordered by Ukrenergo: the hourly schedules do not apply.</summary>
    public bool Emergency => Notice.Contains("екстрен", StringComparison.OrdinalIgnoreCase);
    /// <summary>Every queue's slots (for picking the lift queue).</summary>
    public Dictionary<string, List<HourSlots>> All = new();
    public Dictionary<string, string> Names = new();
    // Current status from the address lookup (null = no outage reported for the address).
    public string? OutageReason;
    public DateTime? OutageStart;
    public DateTime? OutageEnd;
}

/// <summary>
/// Loads dtek-kem.com.ua/ua/shutdowns in a hidden WebView2 (a real browser engine gets through
/// the site's bot protection), then reads the schedule object and asks the site's own ajax
/// endpoint about the address, exactly like the page does.
/// </summary>
public sealed class Fetcher
{
    private const string PageUrl = "https://www.dtek-kem.com.ua/ua/shutdowns";
    private readonly Settings _settings;
    private readonly DispatcherTimer _timer = new();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromSeconds(90) };
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _web;
    private bool _busy;

    public event Action<Snapshot>? Updated;
    public event Action<string>? Failed;

    public Fetcher(Settings settings)
    {
        _settings = settings;
        _timer.Interval = TimeSpan.FromMinutes(Math.Max(3, settings.RefreshMinutes));
        _timer.Tick += (_, _) => Refresh();
        _watchdog.Tick += (_, _) => { _watchdog.Stop(); _busy = false; Failed?.Invoke("сайт не відповів"); };
    }

    public async Task StartAsync(IntPtr hostHwnd)
    {
        var env = await CoreWebView2Environment.CreateAsync(null,
            System.IO.Path.Combine(Settings.DataDir, "webview"));
        _controller = await env.CreateCoreWebView2ControllerAsync(hostHwnd);
        _controller.IsVisible = false;
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, 1280, 800);
        _web = _controller.CoreWebView2;
        _web.IsMuted = true;
        _web.Settings.AreDefaultScriptDialogsEnabled = false;
        _web.NavigationCompleted += async (_, e) =>
        {
            Trace($"nav done ok={e.IsSuccess} status={e.HttpStatusCode} err={e.WebErrorStatus} url={_web.Source}");
            if (!e.IsSuccess) return; // watchdog reports it
            try { await _web.ExecuteScriptAsync(BuildScript()); } catch { }
        };
        _web.WebMessageReceived += (_, e) => OnMessage(e.TryGetWebMessageAsString());
        _timer.Start();
        Refresh();
    }

    public void Refresh()
    {
        if (_web == null) return;
        _busy = true;
        _watchdog.Stop();
        _watchdog.Start();
        _web.Navigate(PageUrl);
    }

    private string BuildScript()
    {
        string street = JsonSerializer.Serialize(_settings.Street);
        string house = JsonSerializer.Serialize(_settings.House);
        string group = JsonSerializer.Serialize(_settings.Group);
        string extra = JsonSerializer.Serialize(_settings.EntranceGroup ?? "");
        return $$"""
        (async () => {
          const post = o => chrome.webview.postMessage(JSON.stringify(o));
          const ready = () => typeof DisconSchedule !== 'undefined' && DisconSchedule.fact && DisconSchedule.fact.data
                              && document.querySelector('meta[name="ajaxUrl"]');
          for (let i = 0; i < 60 && !ready(); i++) await new Promise(r => setTimeout(r, 500));
          if (!ready()) return; // probably the bot check page: it reloads itself, we run again then
          try {
            const street = {{street}}, house = {{house}};
            if (!street || !house) { post({ ok: false, error: 'no-address' }); return; }
            let group = {{group}}, h = null, key = null;
            try {
              const csrf = document.querySelector('meta[name="csrf-token"]')?.content || '';
              const fd = new URLSearchParams();
              fd.append('method', 'getHomeNum');
              fd.append('data[0][name]', 'street'); fd.append('data[0][value]', street);
              fd.append('data[1][name]', 'updateFact'); fd.append('data[1][value]', DisconSchedule.fact.update || '');
              const r = await fetch(document.querySelector('meta[name="ajaxUrl"]').content, {
                method: 'POST', body: fd,
                headers: { 'X-CSRF-Token': csrf, 'X-Requested-With': 'XMLHttpRequest',
                           'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' } });
              const j = await r.json();
              const norm = s => s.toUpperCase().replace(/\s/g, '').replace(/A/g, 'А').replace(/B/g, 'В').replace(/E/g, 'Е');
              if (j && j.data) {
                key = Object.keys(j.data).find(k => norm(k) === norm(house)) || null;
                if (key) h = j.data[key];
              }
            } catch (e) { }
            const houseGroups = h && Array.isArray(h.sub_type_reason) ? h.sub_type_reason.filter(x => /^GPV/.test(x)) : [];
            const reason = houseGroups.includes(group) ? group : houseGroups[0];
            if (reason) group = reason;
            const f = DisconSchedule.fact, days = {};
            for (const ts of Object.keys(f.data)) if (f.data[ts][group]) days[ts] = f.data[ts][group];
            const extra = {{extra}}, extraDays = {};
            if (extra) for (const ts of Object.keys(f.data)) if (f.data[ts][extra]) extraDays[ts] = f.data[ts][extra];
            post({ ok: true, group, groupName: (DisconSchedule.preset.sch_names || {})[group] || group,
                   update: f.update, days, houseKey: key,
                   extra, extraName: (DisconSchedule.preset.sch_names || {})[extra] || extra, extraDays,
                   all: f.data, names: DisconSchedule.preset.sch_names || {}, houseGroups,
                   notice: (document.querySelector('.m-attention__container')?.innerText || '').replace(/\s+/g, ' ').trim(),
                   outage: h && h.sub_type ? { reason: h.sub_type, start: h.start_date, end: h.end_date } : null });
          } catch (e) { post({ ok: false, error: String(e) }); }
        })();
        """;
    }

    private static string CachePath => System.IO.Path.Combine(Settings.DataDir, "last.json");

    /// <summary>Last good answer, so the widget shows a schedule at once (and offline).</summary>
    public Snapshot? LoadCached()
    {
        try
        {
            if (!System.IO.File.Exists(CachePath)) return null;
            var snap = Parse(System.IO.File.ReadAllText(CachePath));
            if (snap != null) snap.FetchedAt = System.IO.File.GetLastWriteTime(CachePath);
            return snap;
        }
        catch { return null; }
    }

    private static void Trace(string s)
    {
        try
        {
            var p = System.IO.Path.Combine(Settings.DataDir, "fetch.log");
            if (System.IO.File.Exists(p) && new System.IO.FileInfo(p).Length > 200_000) System.IO.File.Delete(p);
        }
        catch { }
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.DataDir, "fetch.log"), $"{DateTime.Now:HH:mm:ss} {s}\n"); } catch { }
    }

    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _queries = new();
    private int _rid;

    /// <summary>
    /// Runs <paramref name="jsExpr"/> (may return a promise) in the loaded DTEK page once its data is ready.
    /// Helper available inside: ajax(method, [[name,value],...]) posts to the site's endpoint.
    /// </summary>
    public async Task<JsonElement> QueryAsync(string jsExpr, int timeoutSec = 60)
    {
        if (_web == null) throw new InvalidOperationException("браузер ще не запущено");
        int rid = ++_rid;
        var tcs = new TaskCompletionSource<JsonElement>();
        _queries[rid] = tcs;
        string script = $$"""
        (async () => {
          const post = o => chrome.webview.postMessage(JSON.stringify(o));
          const ready = () => typeof DisconSchedule !== 'undefined' && DisconSchedule.fact && document.querySelector('meta[name="ajaxUrl"]');
          for (let i = 0; i < 60 && !ready(); i++) await new Promise(r => setTimeout(r, 500));
          const ajax = async (method, data) => {
            const fd = new URLSearchParams(); fd.append('method', method);
            (data || []).forEach(([n, v], i) => { fd.append(`data[${i}][name]`, n); fd.append(`data[${i}][value]`, v); });
            const r = await fetch(document.querySelector('meta[name="ajaxUrl"]').content, { method: 'POST', body: fd,
              headers: { 'X-CSRF-Token': document.querySelector('meta[name="csrf-token"]')?.content || '',
                         'X-Requested-With': 'XMLHttpRequest', 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' } });
            return r.json();
          };
          try { const r = await ({{jsExpr}}); post({ rid: {{rid}}, r }); }
          catch (e) { post({ rid: {{rid}}, error: String(e) }); }
        })();
        """;
        await _web.ExecuteScriptAsync(script);
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec)));
        _queries.Remove(rid);
        if (done != tcs.Task) throw new TimeoutException("сайт ДТЕК не відповів");
        return await tcs.Task;
    }

    private void OnMessage(string json)
    {
        try
        {
            using var q = JsonDocument.Parse(json);
            if (q.RootElement.TryGetProperty("rid", out var ridEl))
            {
                if (_queries.TryGetValue(ridEl.GetInt32(), out var t))
                {
                    if (q.RootElement.TryGetProperty("error", out var qe)) t.TrySetException(new Exception(qe.GetString()));
                    else t.TrySetResult(q.RootElement.GetProperty("r").Clone());
                }
                return;
            }
        }
        catch { }
        Trace("msg " + (json.Length > 200 ? json[..200] : json));
        _watchdog.Stop();
        _busy = false;
        try
        {
            var snap = Parse(json);
            if (snap == null)
            {
                using var d = JsonDocument.Parse(json);
                Failed?.Invoke(d.RootElement.TryGetProperty("error", out var er) ? er.GetString() ?? "помилка" : "помилка");
                return;
            }
            try { System.IO.Directory.CreateDirectory(Settings.DataDir); System.IO.File.WriteAllText(CachePath, json); } catch { }
            bool save = false;
            if (snap.Group != _settings.Group && snap.Group.StartsWith("GPV")) { _settings.Group = snap.Group; save = true; }
            // The site sometimes switches the house between its cables; remember every queue it has named.
            foreach (var g in snap.HouseGroups)
                if (!_settings.HouseGroupsSeen.Contains(g)) { _settings.HouseGroupsSeen.Add(g); save = true; }
            if (save) _settings.Save();
            Updated?.Invoke(snap);
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex.Message);
        }
    }

    private static void ReadDays(JsonElement obj, List<HourSlots> into)
    {
        if (obj.ValueKind != JsonValueKind.Object) return;
        foreach (var day in obj.EnumerateObject())
        {
            var slots = new HourSlots { Day = DateTimeOffset.FromUnixTimeSeconds(long.Parse(day.Name)).LocalDateTime.Date };
            for (int i = 0; i < 24; i++)
                slots.Hours[i] = day.Value.TryGetProperty((i + 1).ToString(), out var v) ? v.GetString() ?? "" : "";
            into.Add(slots);
        }
        into.Sort((a, b) => a.Day.CompareTo(b.Day));
    }

    private static Snapshot? Parse(string json)
    {
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.GetProperty("ok").GetBoolean()) return null;

            var snap = new Snapshot
            {
                FetchedAt = DateTime.Now,
                Group = root.GetProperty("group").GetString() ?? "",
                GroupName = root.GetProperty("groupName").GetString() ?? "",
                SiteUpdate = root.GetProperty("update").GetString(),
            };
            ReadDays(root.GetProperty("days"), snap.Days);
            if (root.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.Object)
            {
                foreach (var day in all.EnumerateObject())
                {
                    var date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(day.Name)).LocalDateTime.Date;
                    foreach (var g in day.Value.EnumerateObject())
                    {
                        var slots = new HourSlots { Day = date };
                        for (int i = 0; i < 24; i++)
                            slots.Hours[i] = g.Value.TryGetProperty((i + 1).ToString(), out var v) ? v.GetString() ?? "" : "";
                        if (!snap.All.TryGetValue(g.Name, out var list)) snap.All[g.Name] = list = new();
                        list.Add(slots);
                    }
                }
            }
            if (root.TryGetProperty("houseGroups", out var hg) && hg.ValueKind == JsonValueKind.Array)
                snap.HouseGroups = hg.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != "").ToList();
            if (snap.HouseGroups.Count == 0 && snap.Group != "") snap.HouseGroups.Add(snap.Group);
            if (root.TryGetProperty("notice", out var nt)) snap.Notice = nt.GetString() ?? "";
            if (root.TryGetProperty("names", out var names) && names.ValueKind == JsonValueKind.Object)
                foreach (var n in names.EnumerateObject()) snap.Names[n.Name] = n.Value.GetString() ?? n.Name;
            if (root.TryGetProperty("extra", out var ex) && !string.IsNullOrEmpty(ex.GetString())
                && root.TryGetProperty("extraDays", out var exd))
            {
                snap.Entrance = new Snapshot
                {
                    FetchedAt = snap.FetchedAt,
                    Group = ex.GetString()!,
                    GroupName = root.TryGetProperty("extraName", out var en) ? en.GetString() ?? "" : ""
                };
                ReadDays(exd, snap.Entrance.Days);
            }

            if (root.TryGetProperty("outage", out var o) && o.ValueKind == JsonValueKind.Object)
            {
                snap.OutageReason = o.GetProperty("reason").GetString();
                snap.OutageStart = ParseSiteTime(o.GetProperty("start").GetString());
                snap.OutageEnd = ParseSiteTime(o.GetProperty("end").GetString());
            }
            return snap;
        }
    }

    // "18:42 11.12.2026"
    private static DateTime? ParseSiteTime(string? s) =>
        DateTime.TryParseExact(s, "HH:mm dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;
}

