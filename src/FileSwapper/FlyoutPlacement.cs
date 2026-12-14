using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Point = System.Drawing.Point;

namespace FileSwapper;
public static class FlyoutPlacement
{
    public static Point Calculate(Rectangle screen, Rectangle work, Rectangle taskbar, int width, int height, int gap = 10)
    {
        // Always the right edge of the main taskbar's work area. A notification
        // icon can live in a movable overflow popup, which must never anchor us.
        int x = work.Right - width - gap, y = work.Bottom - height - gap;
        if (work.Top > screen.Top) y = work.Top + gap;
        else if (taskbar.Width >= screen.Width / 2 && taskbar.Top >= screen.Top + screen.Height / 2)
            y = Math.Min(work.Bottom, taskbar.Top) - height - gap;
        return new Point(Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - width - gap)),
            Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - height - gap)));
    }
    public static double FitHeight(double desired,double available,double scale) => Math.Min(Math.Max(240,desired),Math.Max(100,(available-20)/scale));
    public static void Place(Window window)
    {
        IntPtr taskbarWindow = FindWindow("Shell_TrayWnd", null);
        var screen = taskbarWindow != IntPtr.Zero ? Forms.Screen.FromHandle(taskbarWindow) : Forms.Screen.PrimaryScreen!;
        var work = screen.WorkingArea;
        Rectangle taskbar = GetWindowRect(taskbarWindow, out var bar) ? Rectangle.FromLTRB(bar.Left, bar.Top, bar.Right, bar.Bottom)
            : new Rectangle(work.Left, work.Bottom, work.Width, 1);
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        double scale = 1;
        IntPtr monitor = MonitorFromPoint(new NativePoint { X = screen.Bounds.Left + screen.Bounds.Width / 2, Y = screen.Bounds.Top + screen.Bounds.Height / 2 }, 2);
        if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0) scale = dpi / 96.0;
        window.Width = Math.Min(440, Math.Max(280, (work.Width - 24) / scale));
        window.Height = FitHeight(window is MainWindow content ? content.PreferredHeight : 400,work.Height,scale);
        if(window is MainWindow sizing) sizing.SetScrollLimit(sizing.PreferredHeight>window.Height+1);
        int width = (int)Math.Round(window.Width * scale), height = (int)Math.Round(window.Height * scale);
        var point = Calculate(screen.Bounds, work, taskbar, width, height);
        SetWindowPos(hwnd, new IntPtr(-1), point.X, point.Y, width, height, 0x0010);
        if (window is MainWindow panel && panel.InspectionMode) App.Log($"Расположение панели · экран={screen.Bounds} · рабочая область={work} · панель задач={taskbar} · окно={point}, {width}×{height} · dpi={scale}");
    }
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
