using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing=System.Drawing;
using Forms=System.Windows.Forms;
namespace FileSwapper;
// A short-lived, click-through snapshot conceals Shell refresh, never the files themselves.
public sealed class WorkspaceFreeze : IDisposable
{
    readonly List<Window> layers=new();readonly DispatcherTimer timer;readonly Stopwatch clock=Stopwatch.StartNew();
    readonly IntPtr foreground;readonly NativePoint cursor;bool disposed;

    public bool Active=>!disposed&&layers.Count>0;
    WorkspaceFreeze(){foreground=GetForegroundWindow();GetCursorPos(out cursor);timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};timer.Tick+=(_,_)=>Check();}
    public static WorkspaceFreeze? TryCapture(FolderTarget target)
    {
        IntPtr active=GetForegroundWindow();var type=new System.Text.StringBuilder(128);GetClassName(active,type,type.Capacity);
        if(target.Desktop?type.ToString() is not ("Progman" or "WorkerW"):target.Window==IntPtr.Zero||active!=target.Window)return null;
        if((GetAsyncKeyState(1)&0x8000)!=0)return null;
        Rect? view=target.Desktop?null:ExplorerDestination.ViewBounds(target);if(!target.Desktop&&view==null)return null;
        var session=new WorkspaceFreeze();
        try{
            foreach(var screen in Forms.Screen.AllScreens){if(!OverlayPolicy.CanPresent(screen.Bounds))continue;
                var work=screen.WorkingArea;Rect rect=new(work.X,work.Y,work.Width,work.Height);if(view is Rect clip)rect.Intersect(clip);if(rect.IsEmpty||rect.Width<2||rect.Height<2)continue;
                var area=Drawing.Rectangle.FromLTRB((int)rect.Left,(int)rect.Top,(int)rect.Right,(int)rect.Bottom);
                using var bitmap=new Drawing.Bitmap(area.Width,area.Height);using(var graphics=Drawing.Graphics.FromImage(bitmap))graphics.CopyFromScreen(area.Location,Drawing.Point.Empty,area.Size);
                var native=bitmap.GetHbitmap();BitmapSource image;try{image=Imaging.CreateBitmapSourceFromHBitmap(native,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());image.Freeze();}finally{DeleteObject(native);}
                var layer=new FreezeLayer(area,image);session.layers.Add(layer);layer.Show();layer.UpdateLayout();
            }
            if(session.layers.Count==0){session.Dispose();return null;}session.timer.Start();return session;
        }catch(Exception ex){App.Log("Фиксация вида папки: "+ex.Message);session.Dispose();return null;}
    }
    void Check()
    {
        GetCursorPos(out var point);bool moved=Math.Abs(point.X-cursor.X)>20||Math.Abs(point.Y-cursor.Y)>20;
        bool input=false;for(int key=1;key<256;key++)if((GetAsyncKeyState(key)&0x8000)!=0){input=true;break;}
        if(clock.Elapsed.TotalSeconds>3.5||GetForegroundWindow()!=foreground||input||moved){Dispose();}
    }
    public void Dispose(){if(disposed)return;disposed=true;timer.Stop();foreach(var layer in layers)layer.Close();layers.Clear();}
    [StructLayout(LayoutKind.Sequential)]struct NativePoint{public int X,Y;}
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder text,int count);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr value);
}
sealed class FreezeLayer:Window
{
    public FreezeLayer(Drawing.Rectangle area,BitmapSource image)
    {
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;ShowActivated=false;ShowInTaskbar=false;Topmost=true;IsHitTestVisible=false;
        Content=new Image{Source=image,Stretch=Stretch.Fill};
        SourceInitialized+=(_,_)=>{var hwnd=new WindowInteropHelper(this).Handle;SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000000|0x80|0x20);};
        Loaded+=(_,_)=>SetWindowPos(new WindowInteropHelper(this).Handle,new IntPtr(-1),area.X,area.Y,area.Width,area.Height,0x10|0x40);
    }
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
