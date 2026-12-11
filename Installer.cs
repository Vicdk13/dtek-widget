using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DtekWidget;

/// <summary>
/// First start of a downloaded DtekWidget.exe: copies itself to %LOCALAPPDATA%\Programs\DtekWidget,
/// adds autostart (HKCU Run) and a Start menu shortcut, then starts the installed copy.
/// A copy that already has its own data folder (a "portable" setup) is left where it is.
/// </summary>
public static class Installer
{
    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DtekWidget");

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>True when this process handed over to the installed copy and must exit.</summary>
    public static bool InstallIfNeeded(string[] args)
    {
        if (args.Contains("--portable") || args.Contains("--after-update")) return false;
        string? exe = Environment.ProcessPath;
        if (exe == null) return false;
        string dir = Path.GetDirectoryName(exe)!;
        if (string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
        if (Directory.Exists(Path.Combine(dir, "data"))) return false;      // portable / developer copy
        if (File.Exists(Path.Combine(dir, "DtekWidget.dll"))) return false; // not a single-file build

        try
        {
            Directory.CreateDirectory(InstallDir);
            string target = Path.Combine(InstallDir, "DtekWidget.exe");
            foreach (var p in Process.GetProcessesByName("DtekWidget"))
                if (p.Id != Environment.ProcessId) try { p.Kill(); p.WaitForExit(3000); } catch { }
            File.Copy(exe, target, true);
            SetAutostart(target, true);
            CreateStartMenuShortcut(target);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = InstallDir });
            return true;
        }
        catch
        {
            return false; // run from where it is
        }
    }

    public static void SetAutostart(string exe, bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("DtekWidget", $"\"{exe}\"");
        else k.DeleteValue("DtekWidget", false);
    }

    private static void CreateStartMenuShortcut(string target)
    {
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ДТЕК графік відключень.lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = target;
            sc.WorkingDirectory = InstallDir;
            sc.Description = "Графік відключень ДТЕК";
            sc.Save();
        }
        catch { }
    }
}
