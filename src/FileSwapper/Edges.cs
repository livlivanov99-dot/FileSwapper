using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileSwapper.Core;
using Forms = System.Windows.Forms;

namespace FileSwapper;
public sealed record Portal(System.Drawing.Rectangle Screen, string Side, Point Anchor);

public sealed class EdgeManager : IDisposable
{
    readonly App app;
    readonly List<EdgeWindow> windows = new();
    readonly DispatcherTimer timer;
    MouseDragWatch? mouse;
    readonly WorkspaceWatch workspace;
    string signature = "";
    public EdgeManager(App app)
    {
        this.app = app; timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        workspace = new WorkspaceWatch(() => { foreach(var window in windows)window.Tick(); app.RefreshOverlayVisibility(); });
        timer.Tick += (_, _) => { foreach (var window in windows) window.Tick(); timer.Interval = TimeSpan.FromMilliseconds(windows.Any(w => w.IsGlowing) ? 32 : 150); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
    }
    void DisplayChanged(object? sender, EventArgs e) => Application.Current.Dispatcher.BeginInvoke(() => { OverlayPolicy.Invalidate(); signature = ""; Refresh(); });
    public void Refresh()
    {
        var screens = Forms.Screen.AllScreens;
        var peers = app.ActivePaused ? new List<Peer>() : app.ActivePeers.Select(p => app.OnlinePeer(p.Id)).OfType<Peer>().Where(p=>p.Enabled&&!p.Paused).ToList();
        string next = string.Join(";",screens.Select(s=>s.Bounds.ToString())) + "|" + app.Settings.Animations + "|" + app.Settings.GlowColor + "|" + string.Join(";", peers.Select(p => p.Id + p.Side + p.Name)); if (next == signature) return; signature = next;
        foreach (var window in windows) window.Close(); windows.Clear();
        foreach(var screen in screens)
        foreach (var group in peers.GroupBy(p => p.Side))
        {
            var items = group.ToArray(); for (int i = 0; i < items.Length; i++) { var window = new EdgeWindow(app, items[i], screen.Bounds, i, items.Length); windows.Add(window); window.Show(); }
        }
        if (windows.Count > 0) { mouse ??= new MouseDragWatch(() => { foreach (var window in windows) window.Arm(); }); timer.Start(); }
        else { mouse?.Dispose(); mouse = null; timer.Stop(); }
    }
    public Portal GetPortal(string peerId, Point? align = null)
    {
        var target=align is Point at ? Forms.Screen.FromPoint(new System.Drawing.Point((int)at.X,(int)at.Y)) : Forms.Screen.FromPoint(Forms.Cursor.Position);
        var window = windows.FirstOrDefault(w => w.PeerId == peerId && w.ScreenBounds==target.Bounds) ?? windows.FirstOrDefault(w=>w.PeerId==peerId); if (window != null) return window.GetPortal(align);
        var screen = target.Bounds; string side = app.ActivePeers.FirstOrDefault(p => p.Id == peerId)?.Side ?? "Right";
        Point point = side switch { "Left" => new(screen.Left,screen.Top+screen.Height/2), "Top" => new(screen.Left+screen.Width/2,screen.Top), "Bottom" => new(screen.Left+screen.Width/2,screen.Bottom), _ => new(screen.Right,screen.Top+screen.Height/2) };
        return new(screen,side,point);
    }
    public void Preview()
    {
        if (windows.Count == 0) { app.Panel.SetStatus("Края появятся, когда привязанный компьютер будет в сети."); return; }
        foreach (var window in windows) window.Preview(); timer.Interval = TimeSpan.FromMilliseconds(32);
    }
    public void Pulse(string id) { foreach (var window in windows.Where(w => w.PeerId == id)) window.Preview(1.5); timer.Interval = TimeSpan.FromMilliseconds(32); }
    public void Dispose() { workspace.Dispose(); mouse?.Dispose(); timer.Stop(); Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged; foreach (var window in windows) window.Close(); windows.Clear(); }
}

public sealed class EdgeWindow : Window
{
    const int DropEdgeDepth = 5;
    readonly App app;
    readonly Peer peer;
    readonly System.Drawing.Rectangle bounds;
    readonly bool vertical;
    readonly int index, count;
    readonly EdgeGlow glow;
    readonly Border label;
    readonly Stopwatch clock = Stopwatch.StartNew();
    DateTime previewUntil, armedUntil, hoverUntil;
    double lastTick;
    IntPtr hwnd;
    bool active, leftWasDown;
    NativePoint dragStart;
    System.Drawing.Rectangle segment, surface;
    bool geometryReady;
    public System.Drawing.Rectangle ScreenBounds => bounds;
    public string PeerId => peer.Id;
    public bool IsGlowing => Opacity > .002;
    public bool DropEnabled => active;
    public EdgeWindow(App app, Peer peer, System.Drawing.Rectangle bounds, int index, int count)
    {
        this.app = app; this.peer = peer; this.bounds = bounds; this.index = index; this.count = count; vertical = peer.Side is "Left" or "Right";
        Title = "File Swapper · край · " + peer.Name; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = MainWindow.Brush("#01000000"); Topmost = true; ShowInTaskbar = false; ShowActivated = false; AllowDrop = true; Opacity = 0;
        var grid = new Grid { ClipToBounds = true }; glow = new EdgeGlow(peer.Side); grid.Children.Add(glow);
        label = new Border { Background = MainWindow.Brush("#D9172B3C"), BorderBrush=MainWindow.Brush("#505DB3C8"), BorderThickness=new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10,5,10,5), VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center, IsHitTestVisible=false, Visibility=Visibility.Collapsed };
        label.Child = new TextBlock { Text=peer.Name, FontSize=11, Foreground=MainWindow.Brush("#C4F6FF"), TextTrimming=TextTrimming.CharacterEllipsis, MaxWidth=180 };
        if(vertical) label.LayoutTransform = new RotateTransform(peer.Side=="Left" ? -90 : 90); grid.Children.Add(label); Content=grid;
        SourceInitialized += (_,_) => { hwnd=new WindowInteropHelper(this).Handle; HwndSource.FromHwnd(hwnd).AddHook(Hook); SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000000|0x80|0x20); };
        Loaded += (_,_) =>
        {
            surface=EdgeLayout.Surface(bounds,peer.Side);segment=EdgeLayout.DropZone(bounds,peer.Side,index,count);geometryReady=true;
            SetWindowPos(hwnd,new IntPtr(-1),surface.X,surface.Y,surface.Width,surface.Height,0x0010|0x0040);
        };
        DragEnter+=Dragging; DragOver+=Dragging; DragLeave+=(_,_)=>hoverUntil=DateTime.MinValue;
        Drop+=async(_,e)=>
        {
            if (!segment.Contains(Forms.Cursor.Position) || !MonitorEdges.Exposed(bounds,peer.Side,Forms.Cursor.Position,Forms.Screen.AllScreens.Select(s=>s.Bounds).ToArray()) || !OverlayPolicy.CanPresent(bounds) || !AtEdge(Forms.Cursor.Position) || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length==0) { e.Effects=DragDropEffects.None;e.Handled=true;return; }
            GetCursorPos(out var cursor); var point=new Point(cursor.X,cursor.Y);
            e.Effects=DragDropEffects.Copy;e.Handled=true;Preview(1.5); await app.SendAsync(peer.Id,files,point);
        };
    }
    bool AtEdge(System.Drawing.Point p) => segment.Contains(p) && (peer.Side switch { "Left"=>p.X-bounds.Left, "Right"=>bounds.Right-1-p.X, "Top"=>p.Y-bounds.Top, _=>bounds.Bottom-1-p.Y }) is >=0 and <DropEdgeDepth;
    void Dragging(object sender,DragEventArgs e)
    {
        bool valid=segment.Contains(Forms.Cursor.Position)&&MonitorEdges.Exposed(bounds,peer.Side,Forms.Cursor.Position,Forms.Screen.AllScreens.Select(s=>s.Bounds).ToArray())&&OverlayPolicy.CanPresent(bounds)&&AtEdge(Forms.Cursor.Position)&&e.Data.GetDataPresent(DataFormats.FileDrop)&&!app.ActivePaused;
        e.Effects=valid?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;if(valid){hoverUntil=DateTime.UtcNow.AddMilliseconds(250);Preview(.3);}
    }
    public Portal GetPortal(Point? align)
    {
        double from=vertical?segment.Top:segment.Left, length=vertical?segment.Height:segment.Width;
        double along=align is Point p?(vertical?p.Y:p.X):from+length/2;
        double inset=Math.Min(48,length/3);along=Math.Clamp(along,from+inset,Math.Max(from+inset,from+length-inset));
        return new(bounds,peer.Side,peer.Side switch {"Left"=>new(bounds.Left,along),"Right"=>new(bounds.Right,along),"Top"=>new(along,bounds.Top),_=>new(along,bounds.Bottom)});
    }
    public void Preview(double seconds=3) { if(!OverlayPolicy.CanPresent(bounds))return;previewUntil=DateTime.UtcNow.AddSeconds(seconds);Tick(); }
    public void Arm() { if(!OverlayPolicy.CanPresent(bounds))return;armedUntil=DateTime.UtcNow.AddMilliseconds(220);Tick(); }
    public void Tick()
    {
        if(hwnd==IntPtr.Zero)return;
        if(!OverlayPolicy.CanPresent(bounds)) { previewUntil=armedUntil=hoverUntil=DateTime.MinValue; SetActive(false);Opacity=0;label.Visibility=Visibility.Collapsed;return; }
        GetCursorPos(out var cursor);
        bool exposed=MonitorEdges.Exposed(bounds,peer.Side,new System.Drawing.Point(cursor.X,cursor.Y),Forms.Screen.AllScreens.Select(s=>s.Bounds).ToArray());
        if(!exposed){SetActive(false);Opacity=0;return;}
        bool held=(GetAsyncKeyState(1)&0x8000)!=0;
        if(held&&!leftWasDown)dragStart=cursor;leftWasDown=held;
        if(held&&(Math.Abs(cursor.X-dragStart.X)>8||Math.Abs(cursor.Y-dragStart.Y)>8))armedUntil=DateTime.UtcNow.AddMilliseconds(180);
        bool near=AtEdge(new System.Drawing.Point(cursor.X,cursor.Y));
        bool inSegment=vertical?cursor.Y>=segment.Top&&cursor.Y<segment.Bottom:cursor.X>=segment.Left&&cursor.X<segment.Right;
        bool armed=DateTime.UtcNow<armedUntil;SetActive(armed&&inSegment);
        bool visible=app.Settings.Animations&&(armed&&near&&inSegment||DateTime.UtcNow<previewUntil);
        double target=visible?1:0, now=clock.Elapsed.TotalSeconds,dt=Math.Clamp(now-lastTick,.016,.2);lastTick=now;
        double next=app.Settings.Animations?Opacity+(target-Opacity)*(1-Math.Exp(-dt/(target>Opacity?.075:.16))):target;
        if(Math.Abs(next-target)<.002)next=target;Opacity=next;
        label.Visibility=armed&&near&&inSegment&&DateTime.UtcNow<hoverUntil?Visibility.Visible:Visibility.Collapsed;
        double dpi=PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11??1;
        label.RenderTransform=vertical?new TranslateTransform(0,(segment.Top+segment.Height/2d-bounds.Top-bounds.Height/2d)/dpi):new TranslateTransform((segment.Left+segment.Width/2d-bounds.Left-bounds.Width/2d)/dpi,0);
        if(Opacity>.002)glow.Advance(now,app.Settings.Animations,DateTime.UtcNow<hoverUntil?1.12:1);
    }
    void SetActive(bool value)
    {
        if(value==active)return;active=value;int style=GetWindowLong(hwnd,-20);SetWindowLong(hwnd,-20,value?style&~0x20:style|0x20);Background=Brushes.Transparent;
    }
    IntPtr Hook(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled)
    {
        if(msg==0x46&&geometryReady&&l!=IntPtr.Zero)
        {
            var position=Marshal.PtrToStructure<WindowPosition>(l);position.X=surface.X;position.Y=surface.Y;position.Width=surface.Width;position.Height=surface.Height;position.Flags&=~3u;Marshal.StructureToPtr(position,l,false);
        }
        if(msg==0x21){handled=true;return new IntPtr(3);}if(msg==0x84&&(!active||!AtEdge(Forms.Cursor.Position))){handled=true;return new IntPtr(-1);}return IntPtr.Zero; }
    [StructLayout(LayoutKind.Sequential)]struct WindowPosition{public IntPtr Window,After;public int X,Y,Width,Height;public uint Flags;}
    [StructLayout(LayoutKind.Sequential)]struct NativePoint{public int X,Y;}
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}



