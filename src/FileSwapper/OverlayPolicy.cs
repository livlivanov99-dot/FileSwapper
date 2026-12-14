using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;

namespace FileSwapper;
public static class OverlayPolicy
{
    static readonly Dictionary<string, (DateTime Time, bool Allowed)> cache = new();
    public static string LastDecision { get; private set; } = "";
    public static bool Covers(Rectangle window, Rectangle area, int tolerance = 2) =>
        window.Left <= area.Left + tolerance && window.Top <= area.Top + tolerance
        && window.Right >= area.Right - tolerance && window.Bottom >= area.Bottom - tolerance;
    public static bool IsWorkspace(string name) => name is "Progman" or "WorkerW" or "CabinetWClass" or "ExploreWClass";
    public static bool CanPresent(Rectangle monitor)
    {
        string key = monitor.ToString(); DateTime now = DateTime.UtcNow;
        if (cache.TryGetValue(key, out var value) && (now - value.Time).TotalMilliseconds < 100) return value.Allowed;
        var screen = Forms.Screen.FromRectangle(monitor); bool allowed = true;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            // Transparent HUD/capture/desktop-decoration windows are not apps
            // covering the workspace and must not disable file sharing.
            if ((GetWindowLong(hwnd,-20) & 0x20) != 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid); if (pid == Environment.ProcessId) return true;
            var name = new StringBuilder(128); GetClassName(hwnd, name, name.Capacity); string type = name.ToString();
            if (type is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            NativeRect rect;
            if (DwmGetWindowAttributeRect(hwnd, 9, out rect, Marshal.SizeOf<NativeRect>()) != 0 && !GetWindowRect(hwnd, out rect)) return true;
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (!Covers(bounds, monitor) && !Covers(bounds, screen.WorkingArea)) return true;
            // The highest covering window decides. A maximized Explorer in front
            // of a game is a valid workspace; a game covering Explorer is not.
            allowed = IsWorkspace(type); LastDecision=type+" · "+bounds+" · allowed="+allowed; return false;
        }, IntPtr.Zero);
        cache[key] = (now, allowed); return allowed;
    }
    public static bool CanNotify => CanPresent(Forms.Screen.PrimaryScreen!.Bounds);
    public static void Invalidate() => cache.Clear();
    delegate bool EnumProc(IntPtr hwnd, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int length);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetWindowAttributeRect(IntPtr hwnd, int attribute, out NativeRect value, int size);
}
