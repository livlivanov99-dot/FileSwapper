using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileSwapper;
public static partial class ExplorerDestination
{
    public static string Resolve()
    {
        var paths = new Dictionary<IntPtr, string>(); object? shell = null, windows = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            dynamic app = shell!; windows = app.Windows(); dynamic collection = windows;
            for (int i = 0; i < (int)collection.Count; i++)
            {
                object? item = null;
                try
                {
                    item = collection.Item(i); dynamic window = item;
                    var hwnd = new IntPtr((long)window.HWND);
                    if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) continue;
                    string? path = ActiveTabFolder(item);
                    // Shell automation fallback also covers older Explorer versions.
                    if (path == null && ((string)window.FullName).EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase)) path = (string)window.Document.Folder.Self.Path;
                    if (path != null && Path.IsPathFullyQualified(path) && Directory.Exists(path)) paths[hwnd] = path;
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                finally { if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
            }
        }
        catch (COMException) { }
        finally { if (windows != null && Marshal.IsComObject(windows)) Marshal.ReleaseComObject(windows); if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell); }
        string? result = null;
        EnumWindows((hwnd, _) => { if (!paths.TryGetValue(hwnd, out var path)) return true; result = path; return false; }, IntPtr.Zero);
        return result ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }
    static bool IsCloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
    static string? ActiveTabFolder(object window)
    {
        object? browser = null, view = null, folder = null;
        try
        {
            var service = (IServiceProvider)window;
            Guid sid = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IShellBrowser).GUID;
            if (service.QueryService(ref sid, ref iid, out browser) < 0 || browser == null) return null;
            if (((IShellBrowser)browser).QueryActiveShellView(out view) < 0 || view == null) return null;
            Guid persist = typeof(IPersistFolder2).GUID;
            if (((IFolderView)view).GetFolder(ref persist, out folder) < 0 || folder == null) return null;
            if (((IPersistFolder2)folder).GetCurFolder(out var pidl) < 0) return null;
            try { var text = new StringBuilder(32768); return SHGetPathFromIDListEx(pidl, text, (uint)text.Capacity, 0) ? text.ToString() : null; }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return null; }
        finally { foreach (var item in new[] { folder, view, browser }) if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
    }
    delegate bool EnumWindowsProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool SHGetPathFromIDListEx(IntPtr pidl, StringBuilder path, uint size, uint flags);
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? obj); }
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd); [PreserveSig] int ContextSensitiveHelp(bool enter);
        [PreserveSig] int InsertMenusSB(IntPtr a, IntPtr b); [PreserveSig] int SetMenuSB(IntPtr a, IntPtr b, IntPtr c); [PreserveSig] int RemoveMenusSB(IntPtr a);
        [PreserveSig] int SetStatusTextSB(IntPtr a); [PreserveSig] int EnableModelessSB(bool a); [PreserveSig] int TranslateAcceleratorSB(IntPtr a, ushort b);
        [PreserveSig] int BrowseObject(IntPtr a, uint b); [PreserveSig] int GetViewStateStream(uint a, out IntPtr b); [PreserveSig] int GetControlWindow(uint a, out IntPtr b);
        [PreserveSig] int SendControlMsg(uint a, uint b, IntPtr c, IntPtr d, out IntPtr e);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object? view);
    }
    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode); [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid iid, out IntPtr items);
        [PreserveSig] int GetSelectionMarkedItem(out int index);
        [PreserveSig] int GetFocusedItem(out int index);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out ShellPoint point);
        [PreserveSig] int GetSpacing(out ShellPoint point);
        [PreserveSig] int GetDefaultSpacing(out ShellPoint point);
    }
    [ComImport, Guid("1AC3D9F0-175C-11D1-95BE-00609797EA4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IPersistFolder2
    {
        [PreserveSig] int GetClassID(out Guid id); [PreserveSig] int Initialize(IntPtr pidl); [PreserveSig] int GetCurFolder(out IntPtr pidl);
    }
}
