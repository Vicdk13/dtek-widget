using System.Windows;

namespace DtekWidget;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--test-toast")
        {
            new Microsoft.Toolkit.Uwp.Notifications.ToastContentBuilder()
                .AddText("Перевірка сповіщень ДТЕК")
                .AddText("Так виглядатиме попередження за 30 хв до відключення")
                .AddAttributionText("ДТЕК Київські електромережі")
                .Show();
            Thread.Sleep(1500);
            return;
        }
        string? snapshot =args.Length == 2 && args[0] == "--snapshot" ? args[1] : null;
        bool debug = snapshot != null || args.Contains("--settings-snapshot") || args.Contains("--history-snapshot");
        if (!debug && Installer.InstallIfNeeded(args)) return; // the installed copy takes over
        Updater.CleanupOld();

        using var mutex = new Mutex(false, @"Local\DtekWidget.SingleInstance");
        bool first;
        try { first = mutex.WaitOne(args.Contains("--after-update") ? 20000 : 0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first && !debug) return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log(e.Exception); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);
        var settings = Settings.Load();
        // Create the window inside Run so async continuations come back to the UI thread.
        app.Startup += (_, _) =>
        {
            var w = new Widget(settings);
            if (args.Length == 2 && args[0] == "--history-snapshot")
            {
                bool opened = false;
                w.DataUpdated += async () =>
                {
                    if (opened) return;
                    opened = true;
                    var hw = new HistoryWindow(settings);
                    hw.Show();
                    await Task.Delay(8000);
                    Widget.SaveSnapshot(hw, args[1]);
                    app.Shutdown();
                };
                w.Show();
                return;
            }
            if (args.Length == 2 && args[0] == "--settings-snapshot")
            {
                bool opened = false;
                w.DataUpdated += async () =>
                {
                    if (opened) return;
                    opened = true;
                    w.OpenSettings();
                    await Task.Delay(9000);
                    foreach (Window win in app.Windows)
                        if (win is SettingsWindow sw) Widget.SaveSnapshot(sw, args[1]);
                    app.Shutdown();
                };
                w.Show();
                return;
            }
            if (snapshot != null)
            {
                var b = new TaskbarBadge();
                w.Badge = b;
                b.Show();
                w.DataUpdated += () => w.Dispatcher.BeginInvoke(() =>
                {
                    w.SaveSnapshot(snapshot);
                    Widget.SaveSnapshot(b, System.IO.Path.ChangeExtension(snapshot, null) + "-badge.png");
                    app.Shutdown();
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Show();
                return;
            }

            if (settings.ShowTaskbarBadge)
            {
                var badge = new TaskbarBadge { ContextMenu = w.ContextMenu };
                badge.Clicked += () => w.SetShown(!w.IsVisible);
                w.Badge = badge;
                badge.Show();
            }
            // Clicking a notification opens the widget.
            Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.OnActivated += _ =>
                w.Dispatcher.BeginInvoke(() => { w.SetShown(true); w.Activate(); });

            AddVersionMenu(app, w);
            new AlertWatcher().Start();
            StartUpdateChecks(app);
            if (args.Contains("--after-update"))
                Notify("Віджет ДТЕК оновлено", $"Версія {Updater.Current.ToString(3)}");

            // The widget window always exists (it hosts the hidden browser); it may simply be hidden.
            w.Show();
            if (!settings.ShowWidget) w.Hide();
        };
        app.Run();
    }

    private static void AddVersionMenu(Application app, Widget w)
    {
        if (w.ContextMenu == null) return;
        var item = new System.Windows.Controls.MenuItem { Header = $"Перевірити оновлення (версія {Updater.Current.ToString(3)})" };
        item.Click += async (_, _) =>
        {
            item.Header = "Перевіряю…";
            try
            {
                var v = await Updater.CheckAndInstallAsync();
                if (v != null) { Updater.Restart(); app.Shutdown(); return; }
                item.Header = $"Остання версія встановлена ({Updater.Current.ToString(3)})";
            }
            catch (Exception ex) { item.Header = "Не вдалося перевірити: " + ex.Message; }
        };
        w.ContextMenu.Items.Insert(Math.Max(0, w.ContextMenu.Items.Count - 2), item);
    }

    /// <summary>Checks GitHub a few minutes after start and then every 6 hours.</summary>
    private static void StartUpdateChecks(Application app)
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        t.Tick += async (_, _) =>
        {
            t.Interval = TimeSpan.FromHours(6);
            try
            {
                var v = await Updater.CheckAndInstallAsync();
                if (v != null) { Updater.Restart(); app.Shutdown(); }
            }
            catch (Exception ex) { Log(ex); }
        };
        t.Start();
    }

    private static void Notify(string title, string body)
    {
        try { new Microsoft.Toolkit.Uwp.Notifications.ToastContentBuilder().AddText(title).AddText(body).Show(); } catch { }
    }

    private static void Log(Exception? ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Settings.DataDir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.DataDir, "error.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\n\n");
        }
        catch { }
    }
}
