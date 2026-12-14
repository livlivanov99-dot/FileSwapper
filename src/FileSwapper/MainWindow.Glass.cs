using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FileSwapper;
public partial class MainWindow
{
    GlassBackdrop? glass;
    HwndSource? glassSource;
    bool syncingGlass;
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try { glass=GlassBackdrop.TryCreate(); }
        catch(Exception ex) { App.Log("Glass backdrop: "+ex.Message); }
        if(glass==null)return;
        PanelRoot.Background=new LinearGradientBrush(Color.FromArgb(174,24,40,60),Color.FromArgb(195,12,23,39),90);
        glassSource=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        glassSource?.AddHook(GlassProc);
        IsVisibleChanged+=(_,_)=>SyncGlass();
        LocationChanged+=(_,_)=>SyncGlass();
        SizeChanged+=(_,_)=>SyncGlass();
        Activated+=(_,_)=>SyncGlass();
        Closed+=(_,_)=>{glassSource?.RemoveHook(GlassProc);glass?.Dispose();glass=null;};
        SyncGlass();
    }
    IntPtr GlassProc(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled)
    {
        if(message==0x0046 && lp!=IntPtr.Zero)
        {
            var pos=Marshal.PtrToStructure<GlassWindowPos>(lp);
            if((pos.Flags&0x80)!=0)glass?.Hide();
            else if(GetWindowRect(hwnd,out var rect))
            {
                int x=(pos.Flags&2)==0?pos.X:rect.Left,y=(pos.Flags&2)==0?pos.Y:rect.Top;
                int w=(pos.Flags&1)==0?pos.Cx:rect.Right-rect.Left,h=(pos.Flags&1)==0?pos.Cy:rect.Bottom-rect.Top;
                SyncGlass(new Int32Rect(x,y,Math.Max(0,w),Math.Max(0,h)));
            }
        }
        else if(message==0x0018 && wp==IntPtr.Zero)glass?.Hide();
        else if(message==0x0006 || message==0x0018)SyncGlass();
        return IntPtr.Zero;
    }
    void SyncGlass(Int32Rect? next=null)
    {
        if(glass==null||syncingGlass)return;
        if(!IsVisible||WindowState==WindowState.Minimized){glass.Hide();return;}
        syncingGlass=true;
        try
        {
            var hwnd=new WindowInteropHelper(this).Handle;
            if(!GetWindowRect(hwnd,out var r))return;
            var rect=next??new Int32Rect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
            int margin=(int)Math.Round(7*VisualTreeHelper.GetDpi(this).DpiScaleX);
            if(rect.Width<=margin*2||rect.Height<=margin*2){glass.Hide();return;}
            glass.Show(hwnd,new Int32Rect(rect.X+margin,rect.Y+margin,rect.Width-2*margin,rect.Height-2*margin));
        }
        finally{syncingGlass=false;}
    }
    [StructLayout(LayoutKind.Sequential)]struct GlassWindowPos{public IntPtr Hwnd,After;public int X,Y,Cx,Cy;public uint Flags;}
    [StructLayout(LayoutKind.Sequential)]struct GlassRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out GlassRect rect);
}
