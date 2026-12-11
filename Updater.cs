using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace DtekWidget;

/// <summary>
/// Self-update from GitHub releases (Vicdk13/dtek-widget). The release carries a single
/// self-contained DtekWidget.exe. A running exe can be renamed on Windows, so the update is:
/// download → rename current to .old → put new in place → restart. The .old file is removed on next start.
/// </summary>
public static class Updater
{
    public const string Repo = "Vicdk13/dtek-widget";
    public const string AssetName = "DtekWidget.exe";

    public static Version Current =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DtekWidget.exe");

    public static void CleanupOld()
    {
        try { File.Delete(ExePath + ".old"); } catch { }
    }

    /// <summary>Returns the new version if one was installed (the caller restarts), else null.</summary>
    public static async Task<Version?> CheckAndInstallAsync()
    {
        // Only a single-file build can replace itself.
        if (!File.Exists(ExePath) || File.Exists(Path.Combine(AppContext.BaseDirectory, "DtekWidget.dll"))) return null;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DtekWidget-updater");
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || Normalize(latest) <= Normalize(Current)) return null;

        string? url = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            if (string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase))
                url = a.GetProperty("browser_download_url").GetString();
        if (url == null) return null;

        string tmp = ExePath + ".new";
        await using (var s = await http.GetStreamAsync(url))
        await using (var f = File.Create(tmp))
            await s.CopyToAsync(f);
        if (new FileInfo(tmp).Length < 1_000_000) { File.Delete(tmp); return null; } // not a real build

        string old = ExePath + ".old";
        try { File.Delete(old); } catch { }
        File.Move(ExePath, old);
        File.Move(tmp, ExePath);
        return latest;
    }

    public static void Restart()
    {
        Process.Start(new ProcessStartInfo(ExePath, "--after-update") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
