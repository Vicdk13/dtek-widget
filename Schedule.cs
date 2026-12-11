namespace DtekWidget;

public enum PowerState { Unknown, On, Off, Maybe }

/// <summary>Reads a snapshot's hourly slots as half-hour on/off states.</summary>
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
        if (day == null) return PowerState.Unknown;
        return SlotState(day.Hours[t.Hour], t.Minute >= 30);
    }

    public static bool SiteOutageNow(Snapshot? snap, DateTime now) =>
        snap?.OutageEnd is { } end && now < end && (snap.OutageStart is not { } st || now >= st);

    /// <summary>First half-hour boundary after <paramref name="from"/> where the state differs from <paramref name="cur"/>.</summary>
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

    /// <summary>"07:00–10:30, 16:00–21:00" — outage windows of one day.</summary>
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
            if (!off && start != null)
            {
                parts.Add($"{Clock(start.Value)}–{Clock(i)}");
                start = null;
            }
        }
        return parts.Count == 0 ? "без відключень" : string.Join(", ", parts);
    }

    private static string Clock(int halfSlot) => $"{halfSlot / 2:00}:{(halfSlot % 2) * 30:00}";

    /// <summary>Signature of a day's slots, to notice when the schedule is changed.</summary>
    public static string? DaySignature(Snapshot snap, DateTime day) =>
        snap.Days.FirstOrDefault(x => x.Day == day.Date) is { } d ? string.Join(",", d.Hours) : null;
}
