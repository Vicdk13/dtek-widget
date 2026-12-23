using System.Text.Json;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Webkit;

namespace DtekAndroid;

/// <summary>Address and lift settings (SharedPreferences).</summary>
public sealed class Prefs
{
    private readonly ISharedPreferences _p;
    public Prefs(Context c) => _p = c.GetSharedPreferences("dtek", FileCreationMode.Private)!;

    public string Street { get => _p.GetString("street", "")!; set => Put("street", value); }
    public string House { get => _p.GetString("house", "")!; set => Put("house", value); }
    public string Group { get => _p.GetString("group", "")!; set => Put("group", value); }
    public string Entrance { get => _p.GetString("entrance", "")!; set => Put("entrance", value); }
    public List<string>? LiftCandidates
    {
        get { var s = _p.GetString("liftCandidates", ""); return string.IsNullOrEmpty(s) ? null : s.Split(',').ToList(); }
        set => Put("liftCandidates", value == null ? "" : string.Join(",", value));
    }
    public int LiftObservations { get => _p.GetInt("liftObs", 0); set => _p.Edit()!.PutInt("liftObs", value)!.Apply(); }
    public bool HasAddress => Street != "" && House != "";
    public List<ExtraLine> ExtraLines
    {
        get => (_p.GetString("extraLines", "") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Split('\t')).Where(a => a.Length == 2).Select(a => new ExtraLine { Group = a[0], Label = a[1] }).ToList();
        set => Put("extraLines", string.Join("\n", value.Select(e => e.Group + "\t" + e.Label.Replace("\t", " ").Replace("\n", " "))));
    }

    /// <summary>Adds the extra lines this user follows to a snapshot.</summary>
    public List<string> HouseGroupsSeen
    {
        get => (_p.GetString("houseSeen", "") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        set => Put("houseSeen", string.Join(",", value.Distinct()));
    }

    public Snapshot Attach(Snapshot s) { Line.Attach(s, Entrance, ExtraLines, HouseGroupsSeen); return s; }

    private void Put(string k, string v) => _p.Edit()!.PutString(k, v)!.Apply();
}

/// <summary>Last good answer and the list of notifications already shown.</summary>
public static class Store
{
    private static string Dir => Application.Context.FilesDir!.AbsolutePath;
    private static string LastPath => Path.Combine(Dir, "last.json");
    private static string SentPath => Path.Combine(Dir, "notified.txt");

    public static Snapshot? LoadLast()
    {
        try
        {
            if (!File.Exists(LastPath)) return null;
            var s = Snapshot.Parse(File.ReadAllText(LastPath));
            if (s != null) { s.FetchedAt = File.GetLastWriteTime(LastPath); new Prefs(Application.Context).Attach(s); }
            return s;
        }
        catch { return null; }
    }

    public static void Clear() { try { File.Delete(LastPath); } catch { } }

    public static void SaveLast(string json) { try { File.WriteAllText(LastPath, json); } catch { } }

    public static bool MarkSent(string key)
    {
        lock (typeof(Store))
        {
            var set = File.Exists(SentPath) ? File.ReadAllLines(SentPath).ToList() : new List<string>();
            if (set.Contains(key)) return false;
            set.Add(key);
            if (set.Count > 300) set = set.Skip(set.Count - 200).ToList();
            File.WriteAllLines(SentPath, set);
            return true;
        }
    }
}

/// <summary>
/// Loads the DTEK page in an off-screen WebView (gets through the site's bot check like a normal browser)
/// and runs scripts in it. Must be used on the main thread.
/// </summary>
public sealed class DtekWeb : Java.Lang.Object
{
    private const string PageUrl = "https://www.dtek-kem.com.ua/ua/shutdowns";
    private readonly WebView _web;
    private TaskCompletionSource<string>? _main;
    private string? _mainScript;
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _queries = new();
    private int _rid;
    private bool _loaded;

    public DtekWeb(Context ctx)
    {
        _web = new WebView(ctx);
        _web.Settings.JavaScriptEnabled = true;
        _web.Settings.DomStorageEnabled = true;
        _web.Settings.BlockNetworkImage = true;
        _web.AddJavascriptInterface(new Bridge(this), "__bridge");
        _web.SetWebViewClient(new Client(this));
        _web.Layout(0, 0, 1280, 800);
    }

    /// <summary>Loads the page and returns the JSON answer for the address.</summary>
    public async Task<string> FetchAsync(Prefs p, int timeoutSec = 90)
    {
        _main = new TaskCompletionSource<string>();
        _mainScript = Scripts.Main(p.Street, p.House, p.Group, p.Entrance);
        _loaded = false;
        _web.LoadUrl(PageUrl);
        var done = await Task.WhenAny(_main.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec)));
        if (done != _main.Task) throw new TimeoutException("сайт ДТЕК не відповів");
        return await _main.Task;
    }

    /// <summary>Runs an expression in the loaded page (loads it first if needed).</summary>
    public async Task<JsonElement> QueryAsync(string expr, int timeoutSec = 60)
    {
        if (!_loaded)
        {
            var tcs = new TaskCompletionSource<string>();
            _main = tcs;
            _mainScript = "(async () => { for (let i = 0; i < 60 && typeof DisconSchedule === 'undefined'; i++) await new Promise(r => setTimeout(r, 500)); if (typeof DisconSchedule !== 'undefined') window.__post('{\"loaded\":true}'); })();";
            _web.LoadUrl(PageUrl);
            await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec)));
        }
        int rid = ++_rid;
        var q = new TaskCompletionSource<JsonElement>();
        _queries[rid] = q;
        _web.EvaluateJavascript(Scripts.Query(rid, expr), null);
        var d = await Task.WhenAny(q.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSec)));
        _queries.Remove(rid);
        if (d != q.Task) throw new TimeoutException("сайт ДТЕК не відповів");
        return await q.Task;
    }

    public void Destroy() { try { _web.Destroy(); } catch { } }

    private void OnPageFinished()
    {
        const string shim = "window.__post = s => __bridge.post(s);";
        _web.EvaluateJavascript(shim + (_mainScript ?? ""), null);
    }

    private void OnMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("rid", out var rid))
            {
                if (_queries.TryGetValue(rid.GetInt32(), out var t))
                {
                    if (root.TryGetProperty("error", out var e)) t.TrySetException(new Exception(e.GetString()));
                    else t.TrySetResult(root.GetProperty("r").Clone());
                }
                return;
            }
            _loaded = true;
            _main?.TrySetResult(json);
        }
        catch (Exception ex) { _main?.TrySetException(ex); }
    }

    private sealed class Bridge : Java.Lang.Object
    {
        private readonly DtekWeb _owner;
        public Bridge(DtekWeb o) => _owner = o;

        [JavascriptInterface]
        [Java.Interop.Export("post")]
        public void Post(string json) => new Handler(Looper.MainLooper!).Post(() => _owner.OnMessage(json));
    }

    private sealed class Client : WebViewClient
    {
        private readonly DtekWeb _owner;
        public Client(DtekWeb o) => _owner = o;
        public override void OnPageFinished(WebView? view, string? url) => _owner.OnPageFinished();
    }
}
