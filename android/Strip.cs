using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.Widget;

namespace DtekAndroid;

public static class Colors
{
    public static readonly Color Bg = Color.Rgb(0x15, 0x1A, 0x21);
    public static readonly Color Panel = Color.Rgb(0x1D, 0x23, 0x2C);
    public static readonly Color Text = Color.Rgb(0xE8, 0xEC, 0xF1);
    public static readonly Color Muted = Color.Rgb(0x8B, 0x95, 0xA3);
    public static readonly Color On = Color.Rgb(0x3D, 0xDC, 0x97);
    public static readonly Color Off = Color.Rgb(0xFF, 0x6B, 0x6B);
    public static readonly Color Maybe = Color.Rgb(0xF2, 0xB8, 0x4B);
    public static readonly Color OnCell = Color.Argb(0x55, 0x3D, 0xDC, 0x97);
    public static readonly Color OffCell = Color.Argb(0xE0, 0xFF, 0x6B, 0x6B);
    public static readonly Color MaybeCell = Color.Argb(0xB0, 0xF2, 0xB8, 0x4B);
    public static readonly Color NoData = Color.Rgb(0x2A, 0x32, 0x3D);

    public static Color For(PowerState s) => s switch
    {
        PowerState.On => On, PowerState.Off => Off, PowerState.Maybe => Maybe, _ => Muted
    };
}

/// <summary>Draws one day as 48 half-hour cells (flat), a thin row for the lift and hour ticks.</summary>
public static class Strip
{
    public static Bitmap Render(Snapshot snap, DateTime day, int width, float density, bool marker)
    {
        float cellH = 16 * density, liftH = 6 * density, gap = 2 * density, label = 12 * density;
        var lineDays = snap.Lines.Select(l => l.Data.Days.FirstOrDefault(d => d.Day == day.Date)).Where(d => d != null).ToList();
        float rows = lineDays.Count * (gap + liftH);
        float h = cellH + rows + gap + label;
        var bmp = Bitmap.CreateBitmap(width, (int)Math.Ceiling(h), Bitmap.Config.Argb8888!)!;
        var c = new Canvas(bmp);
        var p = new Paint { AntiAlias = true };
        var d = snap.Days.FirstOrDefault(x => x.Day == day.Date);
        float hourW = width / 24f, cellGap = Math.Max(1, density);

        for (int hr = 0; hr < 24; hr++)
        {
            for (int half = 0; half < 2; half++)
            {
                float x0 = hr * hourW + half * hourW / 2, x1 = x0 + hourW / 2 - (half == 1 ? cellGap : 0);
                p.Color = d == null ? Colors.NoData : Cell(Schedule.SlotState(d.Hours[hr], half == 1));
                c.DrawRect(x0, 0, x1, cellH, p);
                for (int li = 0; li < lineDays.Count; li++)
                {
                    p.Color = Cell(Schedule.SlotState(lineDays[li]!.Hours[hr], half == 1));
                    float y0 = cellH + gap + li * (gap + liftH);
                    c.DrawRect(x0, y0, x1, y0 + liftH, p);
                }
            }
        }
        p.Color = Colors.Muted;
        p.TextSize = 10 * density;
        float ty = h - 2 * density;
        foreach (var hr in new[] { 0, 6, 12, 18 })
            c.DrawText(hr.ToString("00"), hr * hourW, ty, p);
        c.DrawText("24", width - p.MeasureText("24"), ty, p);

        if (marker && day.Date == DateTime.Today)
        {
            float x = (float)(DateTime.Now.TimeOfDay.TotalHours * hourW);
            p.Color = Colors.Text;
            c.DrawRect(x - density, 0, x + density, cellH + rows, p);
        }
        return bmp;
    }

    private static Color Cell(PowerState s) => s switch
    {
        PowerState.On => Colors.OnCell, PowerState.Off => Colors.OffCell, PowerState.Maybe => Colors.MaybeCell, _ => Colors.NoData
    };
}

/// <summary>Home-screen widget: status, next change, lift line and today's strip.</summary>
[BroadcastReceiver(Label = "ДТЕК графік", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/status_widget")]
public sealed class StatusWidget : AppWidgetProvider
{
    public override void OnUpdate(Context? context, AppWidgetManager? manager, int[]? ids)
    {
        if (context == null) return;
        UpdateAll(context, Store.LoadLast());
        Refresher.SchedulePeriodic(context);
    }

    public static void UpdateAll(Context ctx, Snapshot? snap)
    {
        var mgr = AppWidgetManager.GetInstance(ctx)!;
        var ids = mgr.GetAppWidgetIds(new ComponentName(ctx, Java.Lang.Class.FromType(typeof(StatusWidget))));
        if (ids == null || ids.Length == 0) return;
        var v = new RemoteViews(ctx.PackageName, Resource.Layout.widget_status);
        var now = DateTime.Now;
        if (snap == null)
        {
            v.SetTextViewText(Resource.Id.w_title, "ДТЕК");
            v.SetTextViewText(Resource.Id.w_next, "Відкрий застосунок і обери адресу");
            v.SetTextViewText(Resource.Id.w_lift, "");
        }
        else
        {
            var st = Status.Compute(snap, now);
            v.SetTextViewText(Resource.Id.w_title, st.Title);
            v.SetTextColor(Resource.Id.w_dot, Colors.For(st.State));
            v.SetTextViewText(Resource.Id.w_next, st.Next.Split('\n')[0]);
            v.SetTextViewText(Resource.Id.w_lift, st.Lift.Split('\n')[0]);
            float density = ctx.Resources!.DisplayMetrics!.Density;
            v.SetImageViewBitmap(Resource.Id.w_strip, Strip.Render(snap, now.Date, (int)(280 * density), density, true));
            v.SetTextViewText(Resource.Id.w_updated, $"оновлено {snap.FetchedAt:HH:mm}");
        }
        var open = Android.App.PendingIntent.GetActivity(ctx, 0, new Intent(ctx, typeof(MainActivity)),
            Android.App.PendingIntentFlags.Immutable);
        v.SetOnClickPendingIntent(Resource.Id.w_root, open);
        mgr.UpdateAppWidget(ids, v);
    }
}
