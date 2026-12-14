using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;
namespace FileSwapper;
// Optional visual companion to native minimize/restore; never hides or changes other windows.
public sealed class WindowEffects : IDisposable
{
    readonly EventProc callback;
    readonly Dictionary<IntPtr,Snapshot> snapshots=new();
    readonly List<WindowFlight> flights=new();
    readonly DispatcherTimer timer;
    IntPtr hook;
    public bool Enabled => hook!=IntPtr.Zero;
    public int MinimizeCount { get; private set; }

    public int CachedCount => snapshots.Count;
    public int ActiveCount => flights.Count;
    sealed record Snapshot(Rect Bounds,BitmapSource Image);
    public WindowEffects()
    {
        callback=OnEvent;timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};timer.Tick+=(_,_)=>CaptureForeground();
    }
    public void SetEnabled(bool enabled)
    {
        if(enabled==Enabled)return;
        if(enabled){hook=SetWinEventHook(0x16,0x16,IntPtr.Zero,callback,0,0,2);if(hook!=IntPtr.Zero){timer.Start();CaptureForeground();}}
        else {if(hook!=IntPtr.Zero)UnhookWinEvent(hook);hook=IntPtr.Zero;timer.Stop();snapshots.Clear();TaskbarTargets.Clear();foreach(var flight in flights.ToArray())flight.Close();flights.Clear();}
    }
    void CaptureForeground()
    {
        var hwnd=GetForegroundWindow();
        if(!IsWindowVisible(hwnd)||IsIconic(hwnd)||(GetWindowLong(hwnd,-16)&0xC00000)!=0xC00000||(GetWindowLong(hwnd,-20)&0x80)!=0){snapshots.Remove(hwnd);return;}
        GetWindowThreadProcessId(hwnd,out uint pid);if(pid==Environment.ProcessId||!GetWindowRect(hwnd,out var r))return;
        var rect=Drawing.Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);var screen=Forms.Screen.FromRectangle(rect);
        if(rect.Width<160||rect.Height<100||(long)rect.Width*rect.Height>16000000||OverlayPolicy.Covers(rect,screen.Bounds)){snapshots.Remove(hwnd);return;}
        rect=Drawing.Rectangle.Intersect(rect,Forms.SystemInformation.VirtualScreen);if(rect.Width<1||rect.Height<1)return;
        try
        {
            using var full=new Drawing.Bitmap(rect.Width,rect.Height);using(var graphics=Drawing.Graphics.FromImage(full))graphics.CopyFromScreen(rect.Location,Drawing.Point.Empty,rect.Size);
            double scale=Math.Min(1,1024d/Math.Max(rect.Width,rect.Height));using var small=new Drawing.Bitmap(Math.Max(1,(int)(rect.Width*scale)),Math.Max(1,(int)(rect.Height*scale)));
            using(var graphics=Drawing.Graphics.FromImage(small))graphics.DrawImage(full,new Drawing.Rectangle(0,0,small.Width,small.Height));
            IntPtr bitmap=small.GetHbitmap();BitmapSource image;try{image=Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());image.Freeze();}finally{DeleteObject(bitmap);}
            var title=new System.Text.StringBuilder(512);GetWindowText(hwnd,title,title.Capacity);TaskbarTargets.Refresh(hwnd,title.ToString());
            snapshots[hwnd]=new(new Rect(rect.X,rect.Y,rect.Width,rect.Height),image);
            while(snapshots.Count>4)snapshots.Remove(snapshots.Keys.First(k=>k!=hwnd));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){App.Log("Эффект окна: "+ex.Message);}
    }
    void OnEvent(IntPtr h,uint id,IntPtr hwnd,int obj,int child,uint thread,uint time)
    {
        if(id!=0x16||!Enabled||obj!=0||child!=0||!snapshots.TryGetValue(hwnd,out var snapshot))return;
        Application.Current.Dispatcher.BeginInvoke(()=>
        {
            if(!Enabled)return;
            try
            {
                var screen=Forms.Screen.FromRectangle(new Drawing.Rectangle((int)snapshot.Bounds.X,(int)snapshot.Bounds.Y,(int)snapshot.Bounds.Width,(int)snapshot.Bounds.Height));
                if(flights.Count>=2){flights[0].Close();flights.RemoveAt(0);}
                var flight=new WindowFlight(snapshot.Bounds,snapshot.Image,screen,false,TaskbarTargets.Get(hwnd));flights.Add(flight);flight.Closed+=(_,_)=>flights.Remove(flight);flight.Show();MinimizeCount++;
            }
            catch(Exception ex){App.Log("Эффект окна: "+ex.Message);}
        });
    }
    public void Dispose(){SetEnabled(false);GC.KeepAlive(callback);}
    delegate void EventProc(IntPtr hook,uint id,IntPtr hwnd,int obj,int child,uint thread,uint time);
    [StructLayout(LayoutKind.Sequential)]struct NativeRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,EventProc proc,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")]static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder value,int count);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr bitmap);
}
sealed class WindowFlight : Window
{
    readonly MotionSurface surface;readonly Stopwatch clock=new();readonly Forms.Screen screen;IntPtr hwnd;
    public WindowFlight(Rect bounds,BitmapSource image,Forms.Screen screen,bool restoring,Rect? taskbarButton=null)
    {
        this.screen=screen;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;ShowInTaskbar=false;ShowActivated=false;Topmost=true;IsHitTestVisible=false;
        var work=screen.WorkingArea;var area=screen.Bounds;
        string side=work.Top>area.Top?"Top":work.Left>area.Left?"Left":work.Right<area.Right?"Right":"Bottom";
        Point anchor=side switch {"Top"=>new(area.Left+area.Width/2,area.Top),"Left"=>new(area.Left,area.Top+area.Height/2),"Right"=>new(area.Right,area.Top+area.Height/2),_=>new(area.Left+area.Width/2,area.Bottom)};
        if(taskbarButton is Rect button&&button.IntersectsWith(new Rect(area.X,area.Y,area.Width,area.Height)))anchor=new Point(button.X+button.Width/2,button.Y+button.Height/2);
        surface=new MotionSurface(new[]{new MotionSprite("Window",bounds,image)},new Portal(area,side,anchor),restoring,area);Content=surface;
        SourceInitialized+=(_,_)=>{hwnd=new WindowInteropHelper(this).Handle;SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000000|0x80|0x20);};
        Loaded+=(_,_)=>{SetWindowPos(hwnd,new IntPtr(-1),area.X,area.Y,area.Width,area.Height,0x10|0x40);clock.Start();CompositionTarget.Rendering+=Frame;};
        Closed+=(_,_)=>CompositionTarget.Rendering-=Frame;
    }
    void Frame(object? sender,EventArgs args)
    {
        double elapsed=clock.Elapsed.TotalSeconds;
        if(elapsed>.46){Close();return;}
        double scale=PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11??1;
        surface.Frame(elapsed*2.25,scale);
    }
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
