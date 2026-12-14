using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Forms = System.Windows.Forms;

namespace FileSwapper;
public sealed record MotionSprite(string Name, Rect Bounds, BitmapSource Image);

public static class GenieGeometry
{
    public static Vector Normal(string side) => side switch { "Left"=>new(-1,0),"Top"=>new(0,-1),"Bottom"=>new(0,1),_=>new(1,0) };
    public static Point Vertex(Rect source,Point portal,string side,double u,double v,double progress,bool incoming=false)
    {
        double t=Math.Clamp(incoming?1-progress:progress,0,1);
        double leading=side switch{"Left"=>1-u,"Top"=>1-v,"Bottom"=>v,_=>u};
        double q=Math.Clamp(t+.085*Math.Sin(Math.PI*t)*(leading-.5)*2,0,1);q=q*q*(3-2*q);
        Vector n=Normal(side), tangent=new(-n.Y,n.X);Point p0=new(source.X+source.Width*u,source.Y+source.Height*v),center=new(source.X+source.Width/2,source.Y+source.Height/2);
        Vector local=p0-center;double across=Vector.Multiply(local,tangent),along=Vector.Multiply(local,n);
        Point p1=p0+(portal-center)*.18+n*54;
        Point p2=portal-n*82+tangent*(across*.09);
        Point p3=portal+n*62+tangent*(across*.018)+n*(along*.018);
        double s=1-q;
        return new(s*s*s*p0.X+3*s*s*q*p1.X+3*s*q*q*p2.X+q*q*q*p3.X,s*s*s*p0.Y+3*s*s*q*p1.Y+3*s*q*q*p2.Y+q*q*q*p3.Y);
    }
    public static double Alpha(double progress,bool incoming)
    {
        if(progress<=0||progress>=1)return 0;
        double smooth(double x){x=Math.Clamp(x,0,1);return x*x*(3-2*x);}
        return smooth(progress/(incoming?.13:.07))*(1-smooth((progress-(incoming?.88:.82))/(incoming?.12:.18)));
    }
}

public static class MotionArtwork
{
    public static BitmapSource Card(string name,BitmapSource? icon,int extra=0)
    {
        const int width=96,height=112;var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            for(int radius=8;radius>=1;radius--)
                dc.DrawRoundedRectangle(null,new Pen(new SolidColorBrush(Color.FromArgb((byte)(3+(8-radius)*2),70,215,255)),1.3),new Rect(10-radius,10-radius,76+radius*2,88+radius*2),14,14);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(25,0,12,25)),null,new Rect(5,7,86,99),13,13);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(218,23,39,57)),new Pen(new SolidColorBrush(Color.FromArgb(98,170,215,235)),.8),new Rect(3,3,90,101),12,12);
            if(icon!=null)dc.DrawImage(icon,new Rect(22,13,52,52));
            else
            {
                dc.DrawRoundedRectangle(Brushes.AliceBlue,null,new Rect(29,13,38,49),5,5);
                var line=new Pen(new SolidColorBrush(Color.FromRgb(125,159,184)),1.5);
                for(int i=0;i<4;i++)dc.DrawLine(line,new Point(37,28+i*6),new Point(59,28+i*6));
            }
            var text=new FormattedText(name,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,Brushes.White,1){MaxTextWidth=82,MaxTextHeight=18,Trimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center};dc.DrawText(text,new Point(7,77));
            if(extra>0)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(105,221,239)),null,new Rect(57,7,31,18),8,8);
                dc.DrawText(new FormattedText("+"+extra,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI Semibold"),10,new SolidColorBrush(Color.FromRgb(10,38,52)),1),new Point(62,9));
            }
        }
        var image=new RenderTargetBitmap(width*2,height*2,192,192,PixelFormats.Pbgra32);image.Render(visual);image.Freeze();return image;
    }
}

public sealed class FileMotionPlayer : IDisposable
{
    readonly List<MotionSession> sessions=new();
    public Task PlayAsync(IReadOnlyList<MotionSprite> sprites,Portal portal,bool incoming)
    {
        if(sprites.Count==0||!OverlayPolicy.CanPresent(portal.Screen))return Task.CompletedTask;
        var session=new MotionSession(sprites,portal,incoming);sessions.Add(session);
        session.Finished+=()=>sessions.Remove(session);session.Start();return session.Completion;
    }
    public void Dispose(){foreach(var session in sessions.ToArray())session.Dispose();sessions.Clear();}
}

sealed class MotionSession : IDisposable
{
    readonly IReadOnlyList<MotionSprite> sprites;
    readonly Portal portal;
    readonly bool incoming;
    readonly List<MotionWindow> windows=new();
    readonly Stopwatch clock=new();
    readonly TaskCompletionSource completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool ended;
    public event Action? Finished;
    public Task Completion=>completion.Task;
    public MotionSession(IReadOnlyList<MotionSprite> sprites,Portal portal,bool incoming){this.sprites=sprites;this.portal=portal;this.incoming=incoming;}
    public void Start()
    {
        Rect travel=new(portal.Anchor,new Size(1,1));foreach(var sprite in sprites)travel.Union(sprite.Bounds);travel.Inflate(150,150);
        foreach(var screen in Forms.Screen.AllScreens)
        {
            var b=screen.Bounds;if(!travel.IntersectsWith(new Rect(b.X,b.Y,b.Width,b.Height))||!OverlayPolicy.CanPresent(b))continue;
            var window=new MotionWindow(sprites,portal,incoming,b);windows.Add(window);window.Show();
        }
        if(windows.Count==0){Dispose();return;}
        clock.Start();CompositionTarget.Rendering+=Frame;
    }
    void Frame(object? sender,EventArgs args)
    {
        if(ended)return;
        try
        {
            double time=clock.Elapsed.TotalSeconds;
            foreach(var window in windows.ToArray())
            {
                if(!OverlayPolicy.CanPresent(window.ScreenBounds)){window.Close();windows.Remove(window);continue;}
                window.Frame(time);
            }
            if(windows.Count==0||time>(incoming?1.02:.90)+(sprites.Count-1)*.085)Dispose();
        }
        catch(Exception ex){App.Log("Анимация файлов: "+ex.Message);Dispose();}
    }
    public void Dispose()
    {
        if(ended)return;ended=true;CompositionTarget.Rendering-=Frame;
        foreach(var window in windows.ToArray())window.Close();windows.Clear();completion.TrySetResult();Finished?.Invoke();
    }
}

sealed class MotionWindow : Window
{
    readonly MotionSurface surface;
    IntPtr hwnd;
    public System.Drawing.Rectangle ScreenBounds{get;}
    public MotionWindow(IReadOnlyList<MotionSprite> sprites,Portal portal,bool incoming,System.Drawing.Rectangle screen)
    {
        ScreenBounds=screen;
        Title="File Swapper · полёт файлов";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;ShowInTaskbar=false;ShowActivated=false;IsHitTestVisible=false;
        surface=new MotionSurface(sprites,portal,incoming,screen);Content=surface;
        SourceInitialized+=(_,_)=>{hwnd=new WindowInteropHelper(this).Handle;SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000000|0x80|0x20);};
        Loaded+=(_,_)=>{SetWindowPos(hwnd,new IntPtr(-1),screen.X,screen.Y,screen.Width,screen.Height,0x10|0x40);};
    }
    public void Frame(double seconds)
    {
        double scale=PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11??1;
        surface.Frame(seconds,scale);
    }
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
