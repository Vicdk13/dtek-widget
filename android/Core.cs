using System.Globalization;
using System.Text.Json;

namespace DtekAndroid;

// Same data model and schedule rules as the Windows widget.

public sealed class HourSlots
{
    public DateTime Day;
    public string[] Hours = new string[24];
}

public sealed class Snapshot
{
    public DateTime FetchedAt;
    public string Group = "";
    public string GroupName = "";
    public string? SiteUpdate;
    public List<HourSlots> Days = new();
    public string? OutageReason;
    public DateTime? OutageStart;
    public DateTime? OutageEnd;
    public Snapshot? Entrance;
    public Dictionary<string, List<HourSlots>> All = new();
    public Dictionary<string, string> Names = new();

    public static Snapshot? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) return null;
        var snap = new Snapshot
        {
            FetchedAt = DateTime.Now,
            Group = root.GetProperty("group").GetString() ?? "",
            GroupName = root.GetProperty("groupName").GetString() ?? "",
            SiteUpdate = root.GetProperty("update").GetString(),
        };
        ReadDays(root.GetProperty("days"), snap.Days);
        if (root.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.Object)
            foreach (var day in all.EnumerateObject())
            {
                var date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(day.Name)).LocalDateTime.Date;
                foreach (var g in day.Value.EnumerateObject())
                {
                    var s = new HourSlots { Day = date };
                    for (int i = 0; i < 24; i++)
                        s.Hours[i] = g.Value.TryGetProperty((i + 1).ToString(), out var v) ? v.GetString() ?? "" : "";
                    if (!snap.All.TryGetValue(g.Name, out var list)) snap.All[g.Name] = list = new();
                    list.Add(s);
                }
            }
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

    private static void ReadDays(JsonElement obj, List<HourSlots> into)
    {
        if (obj.ValueKind != JsonValueKind.Object) return;
        foreach (var day in obj.EnumerateObject())
        {
            var s = new HourSlots { Day = DateTimeOffset.FromUnixTimeSeconds(long.Parse(day.Name)).LocalDateTime.Date };
            for (int i = 0; i < 24; i++)
                s.Hours[i] = day.Value.TryGetProperty((i + 1).ToString(), out var v) ? v.GetString() ?? "" : "";
            into.Add(s);
        }
        into.Sort((a, b) => a.Day.CompareTo(b.Day));
    }

    private static DateTime? ParseSiteTime(string? s) =>
        DateTime.TryParseExact(s, "HH:mm dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

public enum PowerState { Unknown, On, Off, Maybe }

public static class Schedule
{
    public static PowerState SlotState(string v, bool secondHalf) => v switch
    {
        "yes" => PowerState.On,
        "no" => PowerState.Off,
        "first" => secondHalf ? PowerState.On : PowerState.Off,
        "second" => secondHalf ? PowerState.Off : PowerState.On,
        "maybe" => PowerState.Maybe,
        "mfirst" => secondHalf ? PowerState.On : PowerState.Maybe,
        "msecond" => secondHalf ? PowerState.Maybe : PowerState.On,
        _ => PowerState.Unknown
    };

    public static PowerState StateAt(Snapshot? snap, DateTime t)
    {
        var day = snap?.Days.FirstOrDefault(d => d.Day == t.Date);
        return day == null ? PowerState.Unknown : SlotState(day.Hours[t.Hour], t.Minute >= 30);
    }

    public static bool SiteOutageNow(Snapshot? snap, DateTime now) =>
        snap?.OutageEnd is { } end && now < end && (snap.OutageStart is not { } st || now >= st);

    public static DateTime? NextChange(Snapshot? snap, DateTime from, PowerState cur)
    {
        var t = new DateTime(from.Year, from.Month, from.Day, from.Hour, from.Minute >= 30 ? 30 : 0, 0).AddMinutes(30);
        for (int i = 0; i < 96; i++, t = t.AddMinutes(30))
        {
            var s = StateAt(snap, t);
            if (s == PowerState.Unknown) return null;
            if (s != cur) return t;
        }
        return null;
    }

    public static string OffWindows(Snapshot snap, DateTime day)
    {
        var d = snap.Days.FirstOrDefault(x => x.Day == day.Date);
        if (d == null) return "";
        var parts = new List<string>();
        int? start = null;
        for (int i = 0; i <= 48; i++)
        {
            bool off = i < 48 && SlotState(d.Hours[i / 2], i % 2 == 1) == PowerState.Off;
            if (off && start == null) start = i;
            if (!off && start != null) { parts.Add($"{Clock(start.Value)}–{Clock(i)}"); start = null; }
        }
        return parts.Count == 0 ? "без відключень" : string.Join(", ", parts);
    }

    private static string Clock(int half) => $"{half / 2:00}:{(half % 2) * 30:00}";

    public static string? DaySignature(Snapshot snap, DateTime day) =>
        snap.Days.FirstOrDefault(x => x.Day == day.Date) is { } d ? string.Join(",", d.Hours) : null;

    /// <summary>"о 01:30" / "завтра о 01:30" / "о 24:00".</summary>
    public static string At(DateTime t, DateTime now)
    {
        if (t.TimeOfDay == TimeSpan.Zero && t.Date == now.Date.AddDays(1)) return "о 24:00";
        string day = t.Date == now.Date ? "" : t.Date == now.Date.AddDays(1) ? "завтра " : t.ToString("dd.MM ");
        return $"{day}о {t:HH:mm}";
    }

    public static string In(DateTime t, DateTime now)
    {
        int mins = (int)Math.Ceiling((t - now).TotalMinutes);
        return mins < 1 ? "зараз"
            : mins < 60 ? $"через {mins} хв"
            : mins % 60 == 0 ? $"через {mins / 60} год"
            : $"через {mins / 60} год {mins % 60:00} хв";
    }
}

/// <summary>What to show right now: shared by the screen, the home-screen widget and notifications.</summary>
public sealed class Status
{
    public PowerState State;
    public string Title = "", Next = "", Lift = "";
    public DateTime? Change;                 // next change of the flat's power
    public PowerState LiftState;
    public DateTime? LiftChange;
    public bool SiteOff;

    public static Status Compute(Snapshot snap, DateTime now)
    {
        var st = new Status();
        st.SiteOff = Schedule.SiteOutageNow(snap, now);
        st.State = st.SiteOff ? PowerState.Off : Schedule.StateAt(snap, now);
        switch (st.State)
        {
            case PowerState.Off:
                st.Title = "Світла немає";
                st.Change = st.SiteOff ? snap.OutageEnd : Schedule.NextChange(snap, now, PowerState.Off);
                st.Next = st.Change.HasValue ? $"Увімкнення {Schedule.At(st.Change.Value, now)} · {Schedule.In(st.Change.Value, now)}" : "Час увімкнення невідомий";
                if (st.SiteOff && snap.OutageReason != null && !snap.OutageReason.Contains("Стабілізаційне"))
                    st.Next += "\n" + snap.OutageReason;
                break;
            case PowerState.On:
                st.Title = "Світло є";
                st.Change = Schedule.NextChange(snap, now, PowerState.On);
                st.Next = st.Change.HasValue ? $"Вимкнення {Schedule.At(st.Change.Value, now)} · {Schedule.In(st.Change.Value, now)}" : "Вимкнень за графіком більше немає";
                break;
            case PowerState.Maybe:
                st.Title = "Можливе вимкнення";
                st.Change = Schedule.NextChange(snap, now, PowerState.Maybe);
                st.Next = st.Change.HasValue ? $"До {Schedule.At(st.Change.Value, now)}" : "";
                break;
            default:
                st.Title = "Графіка немає";
                st.Next = "На сьогодні графік не опубліковано";
                break;
        }
        if (snap.Entrance is { } ent && ent.Days.Count > 0)
        {
            st.LiftState = Schedule.StateAt(ent, now);
            st.LiftChange = Schedule.NextChange(ent, now, st.LiftState);
            string when = st.LiftChange.HasValue ? Schedule.At(st.LiftChange.Value, now) : "";
            st.Lift = st.LiftState switch
            {
                PowerState.On => "Під'їзд/ліфт: світло є" + (st.LiftChange.HasValue ? $" · вимк. {when}" : ""),
                PowerState.Off => "Під'їзд/ліфт: немає" + (st.LiftChange.HasValue ? $" · увімк. {when}" : ""),
                PowerState.Maybe => "Під'їзд/ліфт: можливе вимкнення",
                _ => "Під'їзд/ліфт: графіка немає"
            };
        }
        return st;
    }
}

/// <summary>JavaScript run inside the DTEK page. Results go to window.__post(string).</summary>
public static class Scripts
{
    private const string Ajax = """
          const ajax = async (method, data) => {
            const fd = new URLSearchParams(); fd.append('method', method);
            (data || []).forEach(([n, v], i) => { fd.append(`data[${i}][name]`, n); fd.append(`data[${i}][value]`, v); });
            const r = await fetch(document.querySelector('meta[name="ajaxUrl"]').content, { method: 'POST', body: fd,
              headers: { 'X-CSRF-Token': document.querySelector('meta[name="csrf-token"]')?.content || '',
                         'X-Requested-With': 'XMLHttpRequest', 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' } });
            return r.json();
          };
          const ready = () => typeof DisconSchedule !== 'undefined' && DisconSchedule.fact && DisconSchedule.fact.data
                              && document.querySelector('meta[name="ajaxUrl"]');
    """;

    public static string Main(string street, string house, string group, string extra) => $$"""
        (async () => {
          const post = o => window.__post(JSON.stringify(o));
          {{Ajax}}
          for (let i = 0; i < 60 && !ready(); i++) await new Promise(r => setTimeout(r, 500));
          if (!ready()) return;
          try {
            const street = {{JsonSerializer.Serialize(street)}}, house = {{JsonSerializer.Serialize(house)}};
            if (!street || !house) { post({ ok: false, error: 'no-address' }); return; }
            let group = {{JsonSerializer.Serialize(group)}}, h = null;
            try {
              const j = await ajax('getHomeNum', [['street', street], ['updateFact', DisconSchedule.fact.update || '']]);
              const norm = s => s.toUpperCase().replace(/\s/g, '').replace(/A/g, 'А').replace(/B/g, 'В').replace(/E/g, 'Е');
              const key = j && j.data ? Object.keys(j.data).find(k => norm(k) === norm(house)) : null;
              if (key) h = j.data[key];
            } catch (e) { }
            const reason = h && Array.isArray(h.sub_type_reason) ? h.sub_type_reason.find(x => /^GPV/.test(x)) : null;
            if (reason) group = reason;
            const f = DisconSchedule.fact, days = {}, names = DisconSchedule.preset.sch_names || {};
            for (const ts of Object.keys(f.data)) if (f.data[ts][group]) days[ts] = f.data[ts][group];
            const extra = {{JsonSerializer.Serialize(extra)}}, extraDays = {};
            if (extra) for (const ts of Object.keys(f.data)) if (f.data[ts][extra]) extraDays[ts] = f.data[ts][extra];
            post({ ok: true, group, groupName: names[group] || group, update: f.update, days,
                   extra, extraName: names[extra] || extra, extraDays, all: f.data, names,
                   outage: h && h.sub_type ? { reason: h.sub_type, start: h.start_date, end: h.end_date } : null });
          } catch (e) { post({ ok: false, error: String(e) }); }
        })();
        """;

    public static string Query(int rid, string expr) => $$"""
        (async () => {
          const post = o => window.__post(JSON.stringify(o));
          {{Ajax}}
          for (let i = 0; i < 60 && !ready(); i++) await new Promise(r => setTimeout(r, 500));
          try { const r = await ({{expr}}); post({ rid: {{rid}}, r }); }
          catch (e) { post({ rid: {{rid}}, error: String(e) }); }
        })();
        """;
}
