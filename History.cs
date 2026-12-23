using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace DtekWidget;

/// <summary>
/// Local history in data\history:
///   days\yyyy-MM-dd.json  — the day's schedule for every followed line, with every change and when it was seen;
///   events.csv            — outages the site reported for the address (reason, start, end);
///   alerts.csv            — air-raid alerts per region (start, end), from a public feed polled every 2 minutes.
/// Weather is not stored: Open-Meteo returns past hours on request.
/// </summary>
public static class History
{
    public static string Dir => Path.Combine(Settings.DataDir, "history");
    private static string DaysDir => Path.Combine(Dir, "days");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed class LineDay
    {
        public string Label { get; set; } = "";
        public string Queue { get; set; } = "";
        public string[] Hours { get; set; } = new string[24];
        public List<Change> Changes { get; set; } = new();
    }

    public sealed class Change
    {
        public DateTime SeenAt { get; set; }
        public string[] Hours { get; set; } = new string[24];
    }

    public sealed class Day
    {
        public DateTime Date { get; set; }
        /// <summary>Key = queue (GPV43.1). The queue the site names for the address has Label "за адресою".</summary>
        public Dictionary<string, LineDay> Lines { get; set; } = new();
    }

    /// <summary>Stores today's and tomorrow's schedules of every followed line, noting changes.</summary>
    public static void Record(Snapshot snap, List<Line> lines)
    {
        try
        {
            Directory.CreateDirectory(DaysDir);
            var all = new List<(string Group, string Label, string Queue, List<HourSlots> Days)>
            {
                (snap.Group, "за адресою", snap.GroupName.Replace("Черга", "черга"), snap.Days)
            };
            all.AddRange(lines.Select(l => (l.Group, l.Label, l.QueueName, l.Data.Days)));
            foreach (var date in snap.Days.Select(d => d.Day).Distinct())
            {
                var day = Load(date) ?? new Day { Date = date };
                bool dirty = false;
                foreach (var (group, label, queue, days) in all)
                {
                    var slots = days.FirstOrDefault(d => d.Day == date);
                    if (slots == null) continue;
                    if (!day.Lines.TryGetValue(group, out var ld))
                    {
                        day.Lines[group] = ld = new LineDay { Label = label, Queue = queue, Hours = slots.Hours.ToArray() };
                        ld.Changes.Add(new Change { SeenAt = DateTime.Now, Hours = slots.Hours.ToArray() });
                        dirty = true;
                    }
                    else if (!ld.Hours.SequenceEqual(slots.Hours))
                    {
                        ld.Hours = slots.Hours.ToArray();
                        ld.Changes.Add(new Change { SeenAt = DateTime.Now, Hours = slots.Hours.ToArray() });
                        dirty = true;
                    }
                    if (ld.Label != label) { ld.Label = label; dirty = true; }
                }
                if (dirty) File.WriteAllText(DayPath(date), JsonSerializer.Serialize(day, Json));
            }
            if (snap.Emergency)
                AppendOnce(Path.Combine(Dir, "emergency.csv"), "date;first_seen;notice",
                    $"{DateTime.Today:yyyy-MM-dd};{DateTime.Now:HH:mm};{Csv(snap.Notice)}", $"{DateTime.Today:yyyy-MM-dd};");
            if (snap.OutageReason != null && snap.OutageStart != null)
                AppendOnce(Path.Combine(Dir, "events.csv"), "start;end;reason",
                    $"{snap.OutageStart:yyyy-MM-dd HH:mm};{snap.OutageEnd:yyyy-MM-dd HH:mm};{Csv(snap.OutageReason)}",
                    $"{snap.OutageStart:yyyy-MM-dd HH:mm};");
        }
        catch { }
    }

    private static string DayPath(DateTime d) => Path.Combine(DaysDir, d.ToString("yyyy-MM-dd") + ".json");

    public static Day? Load(DateTime date)
    {
        try { return File.Exists(DayPath(date)) ? JsonSerializer.Deserialize<Day>(File.ReadAllText(DayPath(date)), Json) : null; }
        catch { return null; }
    }

    public static List<Day> LoadAll() =>
        Directory.Exists(DaysDir)
            ? Directory.GetFiles(DaysDir, "*.json").Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? Load(d) : null)
                .Where(d => d != null).Select(d => d!).OrderByDescending(d => d.Date).ToList()
            : new List<Day>();

    /// <summary>Hours without power in a day's slots (half-hours count as 0.5).</summary>
    public static double OffHours(string[] hours)
    {
        double h = 0;
        for (int i = 0; i < 24; i++)
            for (int half = 0; half < 2; half++)
                if (Schedule.SlotState(hours[i] ?? "", half == 1) == PowerState.Off) h += 0.5;
        return h;
    }

    /// <summary>Days with Ukrenergo's emergency outages and the time the widget first saw them.</summary>
    public static Dictionary<DateTime, string> LoadEmergencies()
    {
        var res = new Dictionary<DateTime, string>();
        var p = Path.Combine(Dir, "emergency.csv");
        if (!File.Exists(p)) return res;
        foreach (var a in File.ReadLines(p).Skip(1).Select(l => l.Split(";")))
            if (a.Length >= 2 && DateTime.TryParse(a[0], out var d)) res[d.Date] = a[1];
        return res;
    }

    // ---------- alerts ----------

    public sealed record Alert(string Region, DateTime Start, DateTime? End);

    public static List<Alert> LoadAlerts()
    {
        var list = new List<Alert>();
        try
        {
            var ap = Path.Combine(Dir, "alerts_active.json");
            if (File.Exists(ap))
                foreach (var (region, start) in JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(ap)) ?? new())
                    list.Add(new Alert(region, start, null)); // still going on
        }
        catch { }
        var p = Path.Combine(Dir, "alerts.csv");
        if (!File.Exists(p)) return list;
        foreach (var line in File.ReadLines(p).Skip(1))
        {
            var a = line.Split(';');
            if (a.Length < 3 || !DateTime.TryParse(a[1], out var s)) continue;
            list.Add(new Alert(a[0], s, DateTime.TryParse(a[2], out var e) ? e : null));
        }
        return list;
    }

    internal static void AppendAlert(string region, DateTime start, DateTime end) =>
        Append(Path.Combine(Dir, "alerts.csv"), "region;start;end", $"{Csv(region)};{start:yyyy-MM-dd HH:mm};{end:yyyy-MM-dd HH:mm}");

    // ---------- weather ----------

    /// <summary>Hourly temperature for the last <paramref name="days"/> days (Open-Meteo, no key needed).</summary>
    public static async Task<Dictionary<DateTime, (double T, double Wind, double Precip)>> WeatherAsync(double lat, double lon, int days)
    {
        var res = new Dictionary<DateTime, (double, double, double)>();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        string url = string.Format(CultureInfo.InvariantCulture,
            "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&hourly=temperature_2m,wind_speed_10m,precipitation&past_days={2}&forecast_days=2&timezone=Europe%2FKyiv",
            lat, lon, Math.Clamp(days, 1, 92));
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        var h = doc.RootElement.GetProperty("hourly");
        var times = h.GetProperty("time").EnumerateArray().ToList();
        var t = h.GetProperty("temperature_2m").EnumerateArray().ToList();
        var w = h.GetProperty("wind_speed_10m").EnumerateArray().ToList();
        var p = h.GetProperty("precipitation").EnumerateArray().ToList();
        for (int i = 0; i < times.Count; i++)
            if (DateTime.TryParse(times[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                && t[i].ValueKind == JsonValueKind.Number)
                res[dt] = (t[i].GetDouble(), w[i].ValueKind == JsonValueKind.Number ? w[i].GetDouble() : 0,
                           p[i].ValueKind == JsonValueKind.Number ? p[i].GetDouble() : 0);
        return res;
    }

    // ---------- csv helpers ----------

    private static string Csv(string s) => s.Replace(";", ",").Replace("\n", " ");

    private static void Append(string path, string header, string line)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(path)) File.WriteAllText(path, header + "\n", new UTF8Encoding(true));
            File.AppendAllText(path, line + "\n");
        }
        catch { }
    }

    private static void AppendOnce(string path, string header, string line, string keyPrefix)
    {
        try
        {
            if (File.Exists(path) && File.ReadLines(path).Any(l => l.StartsWith(keyPrefix))) return;
            Append(path, header, line);
        }
        catch { }
    }
}

/// <summary>
/// Polls the public air-alert feed (ubilling.net.ua/aerialalerts, data from the official alert system)
/// every 2 minutes and writes each finished alert with its region, start and end to alerts.csv.
/// </summary>
public sealed class AlertWatcher
{
    private const string Url = "https://ubilling.net.ua/aerialalerts/";
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private Dictionary<string, DateTime> _active = new();
    private static string StatePath => Path.Combine(History.Dir, "alerts_active.json");

    /// <summary>Regions alerting right now, with start time.</summary>
    public IReadOnlyDictionary<string, DateTime> Active => _active;
    public event Action? Changed;

    public void Start()
    {
        try { if (File.Exists(StatePath)) _active = JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(StatePath)) ?? new(); }
        catch { }
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DtekWidget");
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(Url));
            var now = new Dictionary<string, DateTime>();
            var changedAt = new Dictionary<string, DateTime>();
            foreach (var r in doc.RootElement.GetProperty("states").EnumerateObject())
            {
                DateTime ch = r.Value.TryGetProperty("changed", out var c) && DateTime.TryParse(c.GetString(), out var d) ? d : DateTime.Now;
                changedAt[r.Name] = ch;
                if (r.Value.TryGetProperty("alertnow", out var a) && a.GetBoolean() && ch > DateTime.Now.AddDays(-3))
                    now[r.Name] = ch;
            }
            bool changed = false;
            foreach (var (region, start) in _active)
                if (!now.ContainsKey(region))
                {
                    History.AppendAlert(region, start, changedAt.TryGetValue(region, out var e) && e > start ? e : DateTime.Now);
                    changed = true;
                }
            foreach (var region in now.Keys) if (!_active.ContainsKey(region)) changed = true;
            _active = now;
            Directory.CreateDirectory(History.Dir);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(_active));
            if (changed) Changed?.Invoke();
        }
        catch { }
    }
}
