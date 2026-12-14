using System;
using System.Windows.Threading;
using FileSwapper.Core;
namespace FileSwapper;
public sealed class DeferredTransferStatus : IDisposable
{
    sealed class Session{public bool Active,Shown;public long Started;public string Peer="";public TransferProgress? Progress;public TransferToast? Toast;public int Version,Rendered=-1;}
    readonly Session incoming=new(),outgoing=new();readonly App app;readonly DispatcherTimer timer;
    public int IncomingShown {get;private set;} public int OutgoingShown {get;private set;}
    public static bool ShouldShow(bool active,TimeSpan elapsed)=>active&&elapsed>=TimeSpan.FromSeconds(5);
    public DeferredTransferStatus(App app){this.app=app;timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};timer.Tick+=(_,_)=>Tick();}
    public void Begin(bool receive,string peer,string name)
    {
        var session=receive?incoming:outgoing;if(session.Active&&session.Peer==peer)return;
        session.Active=true;session.Shown=false;session.Started=Environment.TickCount64;session.Peer=peer;session.Progress=new(peer,name,receive,0,0,"Подготовка файлов…");session.Version++;session.Rendered=-1;session.Toast?.Hide();session.Toast?.ResetTracking();timer.Start();
    }
    public void Update(TransferProgress value)
    {
        var session=value.Incoming?incoming:outgoing;if(!session.Active||session.Peer!=value.PeerId)return;
        if(value.File=="Готово"){End(value.Incoming);return;}session.Progress=value;session.Version++;
    }
    public void End(bool receive,string? peer=null)
    {
        var session=receive?incoming:outgoing;if(peer!=null&&peer!=session.Peer)return;session.Active=false;session.Progress=null;session.Toast?.Hide();if(!incoming.Active&&!outgoing.Active)timer.Stop();
    }
    public void RefreshVisibility(){if(!OverlayPolicy.CanNotify){incoming.Toast?.Hide();outgoing.Toast?.Hide();}}
    void Tick(){Render(incoming,true);Render(outgoing,false);}
    void Render(Session session,bool receive)
    {
        if(!ShouldShow(session.Active,TimeSpan.FromMilliseconds(Environment.TickCount64-session.Started))||session.Progress==null)return;
        if(!OverlayPolicy.CanNotify){session.Toast?.Hide();return;}
        session.Toast??=new TransferToast(app);session.Toast.VerticalOffset=!receive&&incoming.Active?159:0;
        if(session.Rendered==session.Version&&session.Toast.IsVisible)return;
        session.Toast.Update(session.Progress);session.Rendered=session.Version;
        if(!session.Shown){session.Shown=true;if(receive)IncomingShown++;else OutgoingShown++;}
    }
    public void Dispose(){timer.Stop();incoming.Toast?.Close();outgoing.Toast?.Close();}
}
