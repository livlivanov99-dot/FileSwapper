using System;
using System.Runtime.InteropServices;
namespace FileSwapper;
// A lightweight native notification arms drop targets before Windows resolves
// the drag's destination, including very quick movements. No input is blocked.
sealed class MouseDragWatch : IDisposable
{
    readonly HookProc callback;
    readonly IntPtr hook;
    readonly Action dragStarted;
    int x, y;
    bool held, armed;
    public MouseDragWatch(Action dragStarted)
    {
        this.dragStarted = dragStarted; callback = Hook;
        hook = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) App.Log("Быстрый захват мыши недоступен: " + Marshal.GetLastWin32Error());
    }
    IntPtr Hook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            int msg = message.ToInt32();
            if (msg == 0x201) { var point = Marshal.PtrToStructure<MouseInfo>(data); x = point.X; y = point.Y; held = true; armed = false; }
            else if (msg == 0x202) { held = false; }
            else if (msg == 0x200 && held && !armed)
            {
                var point = Marshal.PtrToStructure<MouseInfo>(data);
                if (Math.Abs(point.X - x) > 8 || Math.Abs(point.Y - y) > 8) { armed = true; try { dragStarted(); } catch (Exception ex) { App.Log(ex.Message); } }
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }
    public void Dispose() { if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook); GC.KeepAlive(callback); }
    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] struct MouseInfo { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr Extra; }
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
