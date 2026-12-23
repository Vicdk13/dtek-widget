using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Work;

namespace DtekAndroid;

/// <summary>
/// One refresh: fetch → cache → notifications about new/changed schedules → alarms for
/// "30 minutes before" warnings → home-screen widget update.
/// </summary>
public static class Refresher
{
    public const string Channel = "dtek";
    public const int WarnMinutes = 30;

    public static void EnsureChannel(Context c)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
        var nm = (NotificationManager)c.GetSystemService(Context.NotificationService)!;
        nm.CreateNotificationChannel(new NotificationChannel(Channel, "Відключення світла", NotificationImportance.High)
        {
            Description = "Попередження перед відключенням і зміни графіка"
        });
    }

    /// <summary>Must run on the main thread (WebView).</summary>
    public static async Task<Snapshot?> RunAsync(Context ctx, DtekWeb? web = null)
    {
        var prefs = new Prefs(ctx);
        if (!prefs.HasAddress) return null;
        bool own = web == null;
        web ??= new DtekWeb(ctx.ApplicationContext!);
        try
        {
            var json = await web.FetchAsync(prefs);
            var snap = Snapshot.Parse(json);
            if (snap == null) return null;
            prefs.Attach(snap);
            var prev = Store.LoadLast();
            Store.SaveLast(json);
            if (snap.Group.StartsWith("GPV") && snap.Group != prefs.Group) prefs.Group = snap.Group;
            var seen = prefs.HouseGroupsSeen;
            if (snap.HouseGroups.Any(g => !seen.Contains(g))) { prefs.HouseGroupsSeen = seen.Concat(snap.HouseGroups).ToList(); prefs.Attach(snap); }
            Apply(ctx, prev, snap);
            return snap;
        }
        finally { if (own) web.Destroy(); }
    }

    public static void Apply(Context ctx, Snapshot? prev, Snapshot snap)
    {
        EnsureChannel(ctx);
        var now = DateTime.Now;
        if (prev != null)
        {
            foreach (var (day, name) in new[] { (now.Date, "сьогодні"), (now.Date.AddDays(1), "завтра") })
            {
                string? a = Schedule.DaySignature(prev, day), b = Schedule.DaySignature(snap, day);
                if (b == null || a == b) continue;
                var w = Schedule.OffWindows(snap, day);
                Notify(ctx, $"sched@{day:yyyyMMdd}@{b}",
                    a == null ? $"Опубліковано графік на {name}" : $"Графік на {name} змінився",
                    a == null ? $"{day:dd.MM}: {w}" : $"Відключення: {w}");
            }
        }

        if (snap.Emergency)
            Notify(ctx, $"emergency@{now:yyyyMMdd}", "Екстрені відключення світла",
                "За наказом НЕК Укренерго введено екстрені відключення. Графіки зараз не діють.");
        var st = Status.Compute(snap, now);
        if (st.SiteOff && snap.OutageReason is { } r && !r.Contains("Стабілізаційне"))
            Notify(ctx, $"site@{snap.OutageStart:yyyyMMddHHmm}@{r}", "Відключення за вашою адресою",
                r + (snap.OutageEnd.HasValue ? $"\nОрієнтовно до {snap.OutageEnd:HH:mm dd.MM}" : ""));

        if (snap.Emergency) ScheduleWarnings(ctx, new Snapshot(), now); // drop schedule warnings
        else ScheduleWarnings(ctx, snap, now);
        StatusWidget.UpdateAll(ctx, snap);
    }

    /// <summary>Alarms 30 min before the next cuts of the flat and the lift.</summary>
    private static void ScheduleWarnings(Context ctx, Snapshot snap, DateTime now)
    {
        var list = new List<(DateTime At, string Key, string Title, string Body)>();
        void Collect(Snapshot s, string prefix, Func<DateTime, DateTime?, string> title, Func<DateTime, DateTime?, string> body)
        {
            // Every switch to "off" within the next 36 hours.
            var t = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute >= 30 ? 30 : 0, 0).AddMinutes(30);
            for (; t < now.AddHours(36); t = t.AddMinutes(30))
            {
                var before = Schedule.StateAt(s, t.AddMinutes(-30));
                if (Schedule.StateAt(s, t) != PowerState.Off || before == PowerState.Off || before == PowerState.Unknown) continue;
                var back = Schedule.NextChange(s, t, PowerState.Off);
                list.Add((t.AddMinutes(-WarnMinutes), $"{prefix}@{t:yyyyMMddHHmm}", title(t, back), body(t, back)));
            }
        }
        string Until(DateTime off, DateTime? back) => back.HasValue
            ? (back.Value.TimeOfDay == TimeSpan.Zero ? " до 24:00" : $" до {back:HH:mm}") : "";
        Collect(snap, "off", (o, b) => $"Через {WarnMinutes} хв вимкнуть світло",
            (o, b) => $"Відключення о {o:HH:mm}{Until(o, b)} · {snap.GroupName}");
        foreach (var ln in snap.Lines)
        {
            string what = ln.Label == "під'їзд/ліфт" ? "ліфт" : ln.Title;
            Collect(ln.Data, "line" + ln.Group, (o, b) => $"Через {WarnMinutes} хв вимкнеться {what}",
                (o, b) => $"{ln.Short}: без світла з {o:HH:mm}{Until(o, b)}");
        }

        var am = (AlarmManager)ctx.GetSystemService(Context.AlarmService)!;
        int code = 100;
        foreach (var w in list.OrderBy(x => x.At).Take(16))
        {
            var i = new Intent(ctx, typeof(AlarmReceiver));
            i.PutExtra("key", w.Key); i.PutExtra("title", w.Title); i.PutExtra("body", w.Body);
            var pi = PendingIntent.GetBroadcast(ctx, code++, i, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
            long ms = new DateTimeOffset(w.At < now ? now.AddSeconds(5) : w.At).ToUnixTimeMilliseconds();
            if (w.At.AddMinutes(WarnMinutes) <= now) continue;
            am.SetAndAllowWhileIdle(AlarmType.RtcWakeup, ms, pi);
        }
        for (; code < 116; code++)
        {
            var pi = PendingIntent.GetBroadcast(ctx, code, new Intent(ctx, typeof(AlarmReceiver)),
                PendingIntentFlags.NoCreate | PendingIntentFlags.Immutable);
            if (pi != null) am.Cancel(pi);
        }
    }

    public static void Notify(Context ctx, string key, string title, string body)
    {
        if (!Store.MarkSent(key)) return;
        EnsureChannel(ctx);
        var open = PendingIntent.GetActivity(ctx, 0, new Intent(ctx, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var n = new NotificationCompat.Builder(ctx, Channel)
            .SetSmallIcon(Resource.Drawable.ic_bolt)!
            .SetContentTitle(title)!
            .SetContentText(body)!
            .SetStyle(new NotificationCompat.BigTextStyle().BigText(body))!
            .SetContentIntent(open)!
            .SetAutoCancel(true)!
            .SetPriority(NotificationCompat.PriorityHigh)!
            .Build()!;
        try { NotificationManagerCompat.From(ctx).Notify(Math.Abs(key.GetHashCode()), n); } catch { }
    }

    /// <summary>Periodic background refresh every 30 minutes (Android's minimum is 15).</summary>
    public static void SchedulePeriodic(Context ctx)
    {
        var req = new PeriodicWorkRequest.Builder(typeof(RefreshWorker), TimeSpan.FromMinutes(30))
            .SetConstraints(new Constraints.Builder().SetRequiredNetworkType(NetworkType.Connected!)!.Build()!)!
            .Build();
        WorkManager.GetInstance(ctx).EnqueueUniquePeriodicWork("dtek-refresh", ExistingPeriodicWorkPolicy.Keep!, (PeriodicWorkRequest)req);
    }
}

[BroadcastReceiver(Exported = false)]
public sealed class AlarmReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent?.GetStringExtra("key") is not { } key) return;
        Refresher.Notify(context, key, intent.GetStringExtra("title") ?? "", intent.GetStringExtra("body") ?? "");
        StatusWidget.UpdateAll(context, Store.LoadLast());
    }
}

/// <summary>WorkManager job: runs the WebView refresh on the main thread and waits for it.</summary>
public sealed class RefreshWorker : Worker
{
    public RefreshWorker(Context ctx, WorkerParameters p) : base(ctx, p) { }

    public override Result DoWork()
    {
        var done = new TaskCompletionSource<bool>();
        new Handler(Looper.MainLooper!).Post(async () =>
        {
            try { await Refresher.RunAsync(ApplicationContext); done.TrySetResult(true); }
            catch { done.TrySetResult(false); }
        });
        bool ok = done.Task.Wait(TimeSpan.FromMinutes(3)) && done.Task.Result;
        return ok ? Result.InvokeSuccess() : Result.InvokeRetry();
    }
}
