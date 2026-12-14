using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
namespace FileSwapper;
public static class TaskbarTargets
{
    static readonly ConcurrentDictionary<IntPtr,Rect> cache=new();static int busy;
    public static Rect? Get(IntPtr hwnd)=>cache.TryGetValue(hwnd,out var rect)?rect:null;
    public static void Clear()=>cache.Clear();
    public static bool Matches(string window,string button)=>!string.IsNullOrWhiteSpace(button)&&button.Length>3&&(window.Equals(button,StringComparison.CurrentCultureIgnoreCase)||button.Contains(window,StringComparison.CurrentCultureIgnoreCase));
    public static void Refresh(IntPtr window,string title)
    {
        if(string.IsNullOrWhiteSpace(title)||Interlocked.Exchange(ref busy,1)!=0)return;
        _=Task.Run(()=>{try{
            var tray=FindWindow("Shell_TrayWnd",null);if(tray==IntPtr.Zero)return;
            var root=AutomationElement.FromHandle(tray);var buttons=root.FindAll(TreeScope.Descendants,new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)));
            Rect? found=null;
            foreach(AutomationElement button in buttons){var item=button.Current;if(item.IsOffscreen||!Matches(title,item.Name))continue;var rect=item.BoundingRectangle;if(rect.IsEmpty||rect.Width<4||rect.Height<4)continue;if(found!=null)return;found=rect;}
            if(found is Rect target)cache[window]=target;
        }catch(Exception ex)when(ex is COMException or ElementNotAvailableException or InvalidOperationException){}finally{Volatile.Write(ref busy,0);}});
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr FindWindow(string type,string? name);
}
