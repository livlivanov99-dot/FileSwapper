using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace FileSwapper;
public sealed record FolderTarget(string Path, IntPtr Window, bool Desktop);
public sealed record ShellVisualItem(string Path, Rect Bounds);

public static partial class ExplorerDestination
{
    public static FolderTarget ResolveTarget(string? fixedPath=null)
    {
        string path = fixedPath ?? Resolve(); IntPtr selected = IntPtr.Zero;
        var candidates = new Dictionary<IntPtr, string>();
        VisitShellWindows((item, hwnd, desktop) => { if (!desktop) { string? current = ActiveTabFolder(item); if (current != null && SamePath(current,path)) candidates[hwnd] = current; } });
        EnumWindows((hwnd,_) => { if (!candidates.ContainsKey(hwnd)) return true; selected = hwnd; return false; },IntPtr.Zero);
        return new(path,selected,selected==IntPtr.Zero && SamePath(path,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
    }
    public static Rect? ViewBounds(FolderTarget target)
    {
        Rect? result=null;
        VisitShellWindows((item,hwnd,desktop)=>{
            if(desktop||hwnd!=target.Window)return;object? view=null;
            try{view=OpenView(item);if(view==null||((IShellViewWindow)view).GetWindow(out var window)<0||!GetClientRect(window,out var rect))return;var point=new ShellPoint{X=rect.Left,Y=rect.Top};if(ClientToScreen(window,ref point))result=new Rect(point.X,point.Y,rect.Right-rect.Left,rect.Bottom-rect.Top);}catch(COMException){}finally{ReleaseCom(view);}
        });return result;
    }
    public static bool SamePath(string a,string b)
    {
        string Normalize(string p)
        {
            if(p.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))p=@"\\"+p[8..];
            else if(p.StartsWith(@"\\?\",StringComparison.OrdinalIgnoreCase))p=p[4..];
            return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(p));
        }
        try{return string.Equals(Normalize(a),Normalize(b),StringComparison.OrdinalIgnoreCase);}catch(ArgumentException){return false;}
    }
    public static IReadOnlyDictionary<string,ShellVisualItem> LocateItems(IEnumerable<string> paths,FolderTarget? target=null,Action<string>? trace=null)
    {
        var wanted=paths.Take(8).ToArray();var result=new Dictionary<string,ShellVisualItem>(StringComparer.OrdinalIgnoreCase);
        VisitShellWindows((item,hwnd,desktop)=>
        {
            if(target!=null && (target.Desktop!=desktop || !desktop&&target.Window!=IntPtr.Zero&&target.Window!=hwnd))return;
            string? folder=desktop?Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory):ActiveTabFolder(item);
            if(folder==null || target!=null&&!SamePath(folder,target.Path))return;
            var matches=wanted.Where(p=>!result.ContainsKey(p)&&SamePath(System.IO.Path.GetDirectoryName(p)!,folder)).ToArray();if(matches.Length==0)return;
            trace?.Invoke("Matched view: "+folder+"; items="+matches.Length);
            object? view=null,shellFolder=null;
            try
            {
                view=OpenView(item);if(view==null){trace?.Invoke("OpenView failed");return;}
                var fv=(IFolderView)view;Guid iid=typeof(IShellFolderNames).GUID;
                int folderHr=fv.GetFolder(ref iid,out shellFolder);if(folderHr<0||shellFolder==null){trace?.Invoke("GetFolder: "+folderHr.ToString("X"));return;}
                int windowHr=((IShellViewWindow)view).GetWindow(out IntPtr viewHwnd);if(windowHr<0){trace?.Invoke("GetWindow: "+windowHr.ToString("X"));return;}
                if(!GetClientRect(viewHwnd,out var viewport)){trace?.Invoke("Client rect unavailable");return;}
                fv.GetCurrentViewMode(out uint mode);fv.GetSpacing(out var spacing);
                IReadOnlyDictionary<string,Rect>? compactBounds=null;
                trace?.Invoke($"Mode={mode}; spacing={spacing.X},{spacing.Y}; viewport={viewport.Left},{viewport.Top},{viewport.Right},{viewport.Bottom}");
                foreach(string path in matches)
                {
                    IntPtr pidl=IntPtr.Zero;
                    try
                    {
                        uint eaten=0,attributes=0;
                        int parseHr=((IShellFolderNames)shellFolder).ParseDisplayName(viewHwnd,IntPtr.Zero,System.IO.Path.GetFileName(path),ref eaten,out pidl,ref attributes);if(parseHr<0||pidl==IntPtr.Zero){trace?.Invoke("Parse: "+parseHr.ToString("X"));continue;}
                        int positionHr=fv.GetItemPosition(pidl,out var position);trace?.Invoke($"Item={System.IO.Path.GetFileName(path)}; positionHr={positionHr:X}; position={position.X},{position.Y}");
                        if(positionHr<0)
                        {
                            compactBounds??=CompactItemBounds(viewHwnd,matches);
                            if(compactBounds.TryGetValue(path,out var rectangle)){result[path]=new(path,rectangle);trace?.Invoke("Accessible icon bounds: "+rectangle);}
                            continue;
                        }
                        bool compact=mode is 2 or 3 or 4 or 7;
                        double size=compact?24:Math.Clamp(spacing.X>0?spacing.X*.58:48,32,72);
                        if(position.X<viewport.Left-size||position.Y<viewport.Top-size||position.X>=viewport.Right||position.Y>=viewport.Bottom)continue;
                        if(!ClientToScreen(viewHwnd,ref position))continue;
                        // Shell positions include the item's icon origin. The ghost
                        // lands here; it never changes icon layout or selects files.
                        result[path]=new(path,new Rect(position.X,position.Y,size,size*1.24));
                    }
                    finally{if(pidl!=IntPtr.Zero)Marshal.FreeCoTaskMem(pidl);}
                }
            }
            catch(Exception ex)when(ex is COMException or InvalidCastException or ArgumentException){App.Log("Позиции значков: "+ex.Message);}
            finally{ReleaseCom(shellFolder);ReleaseCom(view);}
        });
        return result;
    }
    static object? OpenView(object item)
    {
        object? browser=null;
        try
        {
            Guid sid=new("4C96BE40-915C-11CF-99D3-00AA004AE837"),iid=typeof(IShellBrowser).GUID;
            if(((IServiceProvider)item).QueryService(ref sid,ref iid,out browser)<0||browser==null)return null;
            return ((IShellBrowser)browser).QueryActiveShellView(out object? view)>=0?view:null;
        }
        finally{ReleaseCom(browser);}
    }
    static readonly Dictionary<string,(Task<IReadOnlyDictionary<string,Rect>> Task,long Started)> compactQueries=new();
    static readonly System.Threading.SemaphoreSlim compactSlots=new(2);
    static IReadOnlyDictionary<string,Rect> CompactItemBounds(IntPtr hwnd,string[] paths)
    {
        // Details/list views can return E_NOTIMPL for GetItemPosition. Read only
        // visible item bounds on an MTA worker; never manipulate Explorer's UI.
        string key=hwnd.ToInt64()+"|"+string.Join("|",paths);
        if(compactQueries.TryGetValue(key,out var cached)&&(!cached.Task.IsCompleted||Environment.TickCount64-cached.Started<100))return WaitBounds(cached.Task);
        if(!compactSlots.Wait(0))return new Dictionary<string,Rect>();
        foreach(var old in compactQueries.Where(x=>x.Value.Task.IsCompleted).Select(x=>x.Key).ToArray())compactQueries.Remove(old);
        var task=Task.Run<IReadOnlyDictionary<string,Rect>>(()=>
        {
            var found=new Dictionary<string,Rect>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var root=AutomationElement.FromHandle(hwnd);if(root==null)return found;
                var itemType=new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem),new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.DataItem));
                foreach(string path in paths)
                {
                    string full=System.IO.Path.GetFileName(path),shortName=System.IO.Path.GetFileNameWithoutExtension(path);
                    var name=new PropertyCondition(AutomationElement.NameProperty,full,PropertyConditionFlags.IgnoreCase);
                    var matches=root.FindAll(TreeScope.Descendants,new AndCondition(itemType,name));
                    if(matches.Count==0&&shortName!=full)matches=root.FindAll(TreeScope.Descendants,new AndCondition(itemType,new PropertyCondition(AutomationElement.NameProperty,shortName,PropertyConditionFlags.IgnoreCase)));
                    if(matches.Count!=1)continue;var info=matches[0].Current;var rect=info.BoundingRectangle;if(info.IsOffscreen||rect.IsEmpty||rect.Width<3||rect.Height<3)continue;
                    double size=Math.Clamp(rect.Height-6,18,28);found[path]=new Rect(rect.X+3,rect.Y+(rect.Height-size)/2,size,size*1.24);
                }
            }
            catch(Exception ex)when(ex is ElementNotAvailableException or InvalidOperationException or COMException){ }
            finally{compactSlots.Release();}
            return found;
        });
        compactQueries[key]=(task,Environment.TickCount64);return WaitBounds(task);
    }
    static IReadOnlyDictionary<string,Rect> WaitBounds(Task<IReadOnlyDictionary<string,Rect>> task)
    {
        try{return task.Wait(180)?task.Result:new Dictionary<string,Rect>();}catch(AggregateException){return new Dictionary<string,Rect>();}
    }
    static void VisitShellWindows(Action<object,IntPtr,bool> visitor)
    {
        object? shell=null,windows=null;var items=new List<(object Item,IntPtr Hwnd)>();
        try
        {
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);dynamic app=shell!;windows=app.Windows();dynamic collection=windows;
            for(int i=0;i<(int)collection.Count;i++)
            {
                object? item=null;
                try{item=collection.Item(i);dynamic window=item;var hwnd=new IntPtr((long)window.HWND);if(!IsWindowVisible(hwnd)||IsIconic(hwnd)||IsCloaked(hwnd)){ReleaseCom(item);continue;}items.Add((item!,hwnd));}
                catch(COMException){ReleaseCom(item);}
            }
            IntPtr foreground=GetForegroundWindow();
            foreach(var entry in items.OrderByDescending(x=>x.Hwnd==foreground))visitor(entry.Item,entry.Hwnd,false);
            object? desktop=null;
            try{object where=0,root=0;int hwnd;desktop=collection.FindWindowSW(ref where,ref root,8,out hwnd,1);if(desktop!=null)visitor(desktop,new IntPtr(hwnd),true);}
            catch(Exception ex)when(ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){ }
            finally{ReleaseCom(desktop);}
        }
        catch(Exception ex)when(ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){App.Log("Вид Проводника: "+ex.Message);}
        finally{foreach(var entry in items)ReleaseCom(entry.Item);ReleaseCom(windows);ReleaseCom(shell);}
    }
    public static void NotifyCreated(IEnumerable<string> paths)
    {
        foreach(string path in paths.Take(32))SHChangeNotify(Directory.Exists(path)?8u:2u,0x2005,path,IntPtr.Zero);
    }
    public static BitmapSource? CachedPreview(string path,bool directory)
    {
        object? item=null;IntPtr bitmap=IntPtr.Zero;
        try
        {
            Guid iid=typeof(IShellItemImageFactory).GUID;
            if(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out item)>=0&&item!=null&&((IShellItemImageFactory)item).GetImage(new ShellSize{X=160,Y=160},0x1,out bitmap)>=0&&bitmap!=IntPtr.Zero)
            {var image=Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());image.Freeze();return image;}
        }
        catch(COMException){ }
        finally{if(bitmap!=IntPtr.Zero)DeleteObject(bitmap);ReleaseCom(item);}
        var info=new ShellFileInfo();
        if(SHGetFileInfo(path,directory?0x10u:0x80u,ref info,(uint)Marshal.SizeOf<ShellFileInfo>(),0x110)!=IntPtr.Zero&&info.Icon!=IntPtr.Zero)
        {try{var image=Imaging.CreateBitmapSourceFromHIcon(info.Icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());image.Freeze();return image;}finally{DestroyIcon(info.Icon);}}
        return null;
    }
    static void ReleaseCom(object? value){if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    [StructLayout(LayoutKind.Sequential)]struct ShellPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]struct ShellSize{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]struct ShellRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct ShellFileInfo{public IntPtr Icon;public int Index;public uint Attributes;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string DisplayName;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)]public string TypeName;}
    [ComImport,Guid("000214E3-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IShellViewWindow{[PreserveSig]int GetWindow(out IntPtr hwnd);[PreserveSig]int ContextSensitiveHelp(bool enter);}
    [ComImport,Guid("000214E6-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IShellFolderNames{[PreserveSig]int ParseDisplayName(IntPtr hwnd,IntPtr bind,[MarshalAs(UnmanagedType.LPWStr)]string name,ref uint eaten,out IntPtr pidl,ref uint attributes);}
    [ComImport,Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IShellItemImageFactory{[PreserveSig]int GetImage(ShellSize size,uint flags,out IntPtr bitmap);}
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool ClientToScreen(IntPtr hwnd,ref ShellPoint point);
    [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr hwnd,out ShellRect rect);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out object? item);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern IntPtr SHGetFileInfo(string path,uint attributes,ref ShellFileInfo info,uint size,uint flags);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern void SHChangeNotify(uint eventId,uint flags,string path,IntPtr second);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr value);
    [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr value);
}
