using System.IO;
using Microsoft.Toolkit.Uwp.Notifications;

namespace DtekWidget;

/// <summary>
/// Windows notifications: 30 minutes before a scheduled cut, when the site reports an
/// emergency outage for the address, when tomorrow's schedule appears and when a schedule changes.
/// Each event is announced once (remembered in data\notified.txt, so a restart does not repeat it).
/// </summary>
public sealed class Notifier
{
    public int WarnMinutes { get; set; } = 30;
    private readonly HashSet<string> _sent;
    private static string FilePath => Path.Combine(Settings.DataDir, "notified.txt");

    public Notifier()
    {
        try { _sent = File.Exists(FilePath) ? new HashSet<string>(File.ReadAllLines(FilePath)) : new(); }
        catch { _sent = new(); }
    }

    public void Tick(Snapshot snap, DateTime now, PowerState state, DateTime? change, bool siteOff)
    {
        if (state == PowerState.On && change is { } off)
        {
            double mins = (off - now).TotalMinutes;
            if (mins > 0 && mins <= WarnMinutes)
            {
                var back = Schedule.NextChange(snap, off, PowerState.Off);
                string until = back.HasValue ? $" до {Clock(back.Value, off)}" : "";
                Send($"off@{off:yyyyMMddHHmm}",
                    $"Через {(int)Math.Ceiling(mins)} хв вимкнуть світло",
                    $"Відключення о {off:HH:mm}{until} · {snap.GroupName}");
            }
        }

        if (siteOff && snap.OutageReason is { } reason && !reason.Contains("Стабілізаційне"))
        {
            string until = snap.OutageEnd.HasValue ? $"Орієнтовно до {snap.OutageEnd:HH:mm dd.MM}" : "Час відновлення невідомий";
            Send($"site@{snap.OutageStart:yyyyMMddHHmm}@{reason}", "Відключення за вашою адресою", $"{reason}\n{until}");
        }
    }

    /// <summary>Warning before an extra line (another cable, the lift…) goes off.</summary>
    public void TickLine(Line line, DateTime now, PowerState state, DateTime? change)
    {
        if (state != PowerState.On || change is not { } off) return;
        double mins = (off - now).TotalMinutes;
        if (mins <= 0 || mins > WarnMinutes) return;
        var back = Schedule.NextChange(line.Data, off, PowerState.Off);
        string until = back.HasValue ? $" до {Clock(back.Value, off)}" : "";
        string what = line.Label == "під'їзд/ліфт" ? "ліфт" : line.Title;
        Send($"line@{line.Group}@{off:yyyyMMddHHmm}",
            $"Через {(int)Math.Ceiling(mins)} хв вимкнеться {what}",
            $"{char.ToUpper(line.Title[0])}{line.Title[1..]}: без світла з {off:HH:mm}{until}");
    }
    /// <summary>Once a day: Ukrenergo ordered emergency outages, schedules do not apply.</summary>
    public void Emergency(string notice) =>
        Send($"emergency@{DateTime.Today:yyyyMMdd}", "Екстрені відключення світла",
            "За наказом НЕК Укренерго введено екстрені відключення. Графіки зараз не діють.");

    /// <summary>Compares a fresh answer with the previous one.</summary>
    public void OnNewData(Snapshot? prev, Snapshot next)
    {
        if (prev == null) return;
        var today = DateTime.Today;
        foreach (var (day, name) in new[] { (today, "сьогодні"), (today.AddDays(1), "завтра") })
        {
            string? a = Schedule.DaySignature(prev, day), b = Schedule.DaySignature(next, day);
            if (b == null || a == b) continue;
            string key = $"sched@{day:yyyyMMdd}@{b}";
            string windows = Schedule.OffWindows(next, day);
            if (a == null)
                Send(key, $"Опубліковано графік на {name}", $"{day:dd.MM}: {windows}");
            else
                Send(key, $"Графік на {name} змінився", $"Відключення: {windows}");
        }
    }

    private static string Clock(DateTime t, DateTime from) =>
        t.TimeOfDay == TimeSpan.Zero && t.Date == from.Date.AddDays(1) ? "24:00" : t.ToString("HH:mm");

    private void Send(string key, string title, string body)
    {
        if (!_sent.Add(key)) return;
        try
        {
            Directory.CreateDirectory(Settings.DataDir);
            // keep the file short
            var lines = _sent.Count > 300 ? _sent.Skip(_sent.Count - 200).ToList() : _sent.ToList();
            File.WriteAllLines(FilePath, lines);
        }
        catch { }
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(body)
                .AddAttributionText("ДТЕК Київські електромережі")
                .Show();
        }
        catch { }
    }
}
