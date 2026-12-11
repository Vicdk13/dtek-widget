using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DtekWidget;

/// <summary>
/// Small status label that sits on the left end of the taskbar (where Windows puts the weather):
/// a coloured dot, "Світло є / Світла немає" and the next change. Click shows/hides the big widget.
/// </summary>
public sealed class TaskbarBadge : Window
{
    private readonly Ellipse _dot = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
    private readonly TextBlock _line1 = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    private readonly TextBlock _line2 = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCC, 0xD6)) };
    private readonly Border _root;
    private readonly DispatcherTimer _keepOnTop = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private IntPtr _hwnd;
    private bool _hiddenForFullscreen;

    public event Action? Clicked;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int idx, int v);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    public TaskbarBadge()
    {
        Title = "ДТЕК — статус";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(_line1);
        lines.Children.Add(_line2);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(lines);

        // Nearly transparent background so the whole area is clickable; a soft highlight on hover like taskbar buttons.
        _root = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 3, 12, 3),
            Child = row,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        _root.MouseEnter += (_, _) => _root.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        _root.MouseLeave += (_, _) => _root.Background = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0));
        _root.MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        Content = _root;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(_hwnd, GWL_EXSTYLE, GetWindowLong(_hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        };
        SizeChanged += (_, _) => Place();
        _keepOnTop.Tick += (_, _) => KeepOnTop();
        Loaded += (_, _) => { Place(); _keepOnTop.Start(); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(Place);
    }

    public void Update(Brush dot, string line1, string line2, string tooltip)
    {
        _dot.Fill = dot;
        _line1.Text = line1;
        _line2.Text = line2;
        _line2.Visibility = string.IsNullOrEmpty(line2) ? Visibility.Collapsed : Visibility.Visible;
        ToolTip = tooltip;
    }

    /// <summary>Left end of the primary taskbar, vertically centred.</summary>
    private void Place()
    {
        if (_hwnd == IntPtr.Zero) return;
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !GetWindowRect(tray, out var r)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
        double tbH = (r.B - r.T) / sy;
        double h = ActualHeight > 0 ? ActualHeight : 40;
        Left = r.L / sx + 6;
        Top = r.T / sy + Math.Max(0, (tbH - h) / 2);
    }

    private void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool fs = ForegroundIsFullscreen();
        if (fs != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = fs;
            Opacity = fs ? 0 : 1;
            IsHitTestVisible = !fs;
        }
        if (!fs) SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>A game or a video in full screen covers the taskbar: the label must not float over it.</summary>
    private bool ForegroundIsFullscreen()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd) return false;
        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);
        if (sb.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        if (!GetWindowRect(fg, out var w)) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(fg, 2), ref mi)) return false;
        return w.L <= mi.rcMonitor.L && w.T <= mi.rcMonitor.T && w.R >= mi.rcMonitor.R && w.B >= mi.rcMonitor.B;
    }
}
