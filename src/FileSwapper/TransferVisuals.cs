using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using FileSwapper.Core;
namespace FileSwapper;
public sealed class TransferVisuals : IDisposable
{
    readonly App app;readonly FileMotionPlayer incomingPlayer=new(),outgoingPlayer=new();
    readonly CancellationTokenSource stop=new();Task lastPresentation=Task.CompletedTask;
    OutgoingVisual? outgoing;IncomingVisual? pending,active;FolderTarget? nextDestination;
    sealed record OutgoingVisual(string Peer,IReadOnlyList<MotionSprite> Sprites,Portal Portal);
    sealed class IncomingVisual : IDisposable
    {
        public string Peer;public FolderTarget Target;public WorkspaceFreeze? Freeze;public BitmapSource?[]? Icons;public bool Cancelled;
        public IncomingVisual(string peer,FolderTarget target){Peer=peer;Target=target;}
        public void Dispose(){Freeze?.Dispose();Freeze=null;Icons=null;}
    }
    public bool IncomingFrozen=>active?.Freeze?.Active==true||pending?.Freeze?.Active==true;
    public int FrozenReceives {get;private set;} public int LandedItems {get;private set;} public int IncomingPlayed {get;private set;}
    public TransferVisuals(App app)=>this.app=app;
    public string ResolveDestination(string? fixedPath=null){nextDestination=ExplorerDestination.ResolveTarget(fixedPath);return nextDestination.Path;}
    public async Task PrepareOutgoingAsync(string peer,string[] paths,Point? drop,CancellationToken token)
    {
        outgoing=null;if(!app.Settings.Animations)return;
        try{
            var portal=app.Edges.GetPortal(peer,drop);var icons=await LoadIcons(paths,token);
            var positions=ExplorerDestination.LocateItems(paths);
            outgoing=new(peer,BuildSprites(paths,positions,portal,icons),portal);
        }catch(OperationCanceledException){throw;}catch(Exception ex){App.Log("Подготовка анимации: "+ex.Message);}
    }
    static Task<BitmapSource?[]> LoadIcons(IEnumerable<string> paths,CancellationToken token)=>Task.WhenAll(paths.Take(8).Select(p=>ThumbnailCache.GetAsync(p,Directory.Exists(p),token)));
    public void Started(TransferStarted value)
    {
        if(app.Settings.Animations)app.Edges.Pulse(value.PeerId);
        if(value.Incoming){pending?.Dispose();pending=new(value.PeerId,nextDestination??new FolderTarget(value.Destination!,IntPtr.Zero,false));nextDestination=null;}
        else if(outgoing is OutgoingVisual visual&&visual.Peer==value.PeerId){outgoing=null;if(app.Settings.Animations)_=PlaySafeAsync(visual.Sprites,visual.Portal,false);}
    }
    public async Task BeforePublishAsync(string peer,string[] stagedPaths)
    {
        var context=pending;if(context==null||context.Peer!=peer||!app.Settings.Animations)return;
        try{
            // Data delivery cannot wait indefinitely for an older visual or a thumbnail handler.
            try{await lastPresentation.WaitAsync(TimeSpan.FromSeconds(2),stop.Token);}catch(TimeoutException){}
            if(context.Cancelled||!app.Settings.Animations)return;
            context.Icons=await LoadIcons(stagedPaths,stop.Token);
            if(context.Cancelled||!stagedPaths.All(p=>File.Exists(p)||Directory.Exists(p)))return;
            context.Freeze=WorkspaceFreeze.TryCapture(context.Target);
            if(context.Freeze!=null){FrozenReceives++;await Task.Delay(60,stop.Token);}
        }catch(OperationCanceledException){}catch(Exception ex){context.Dispose();App.Log("Подготовка приёма: "+ex.Message);}
    }
    public Task PresentReceivedAsync(TransferResult result)
    {
        var context=pending;pending=null;var previous=lastPresentation;
        return lastPresentation=PresentQueuedAsync(previous,result,context);
    }
    async Task PresentQueuedAsync(Task previous,TransferResult result,IncomingVisual? context)
    {
        try{
            await previous.WaitAsync(stop.Token);active=context;LandedItems=0;
            if(!app.Settings.Animations||result.SavedPaths.Count==0||context?.Cancelled==true)return;
            var portal=app.Edges.GetPortal(result.SenderId);
            ExplorerDestination.NotifyCreated(result.SavedPaths);
            var paths=result.SavedPaths.Take(8).ToArray();IReadOnlyDictionary<string,ShellVisualItem> positions=new Dictionary<string,ShellVisualItem>();
            for(int attempt=0;attempt<10;attempt++){
                if(!app.Settings.Animations||context?.Cancelled==true||stop.IsCancellationRequested)return;
                positions=ExplorerDestination.LocateItems(paths,context?.Target);if(positions.Count==paths.Length)break;
                await Task.Delay(80,stop.Token);
            }
            var visible=paths.Select((path,index)=>(path,index)).Where(item=>positions.TryGetValue(item.path,out var spot)&&OverlayPolicy.CanPresent(System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(spot.Bounds.X+spot.Bounds.Width/2),(int)(spot.Bounds.Y+spot.Bounds.Height/2))).Bounds)).ToArray();
            LandedItems=visible.Length;
            if(visible.Length>0){var spot=positions[visible[0].path].Bounds;portal=app.Edges.GetPortal(result.SenderId,new Point(spot.X+spot.Width/2,spot.Y+spot.Height/2));}
            var sprites=BuildSprites(visible.Select(x=>x.path).ToArray(),positions,portal,visible.Select(x=>context?.Icons?.ElementAtOrDefault(x.index)).ToArray());
            if(app.Panel.InspectionMode)App.Log($"Анимация приёма: файлов={paths.Length}; позиций={positions.Count}; фиксация={context?.Freeze?.Active==true}");
            // A missing/cancelled snapshot must never suppress the actual incoming flight.
            if(sprites.Count>0){IncomingPlayed++;app.Edges.Pulse(result.SenderId);await PlaySafeAsync(sprites,portal,true);}
        }catch(OperationCanceledException){}catch(Exception ex){App.Log("Анимация приёма: "+ex.Message);}
        finally{context?.Dispose();if(ReferenceEquals(active,context))active=null;}
    }
    IReadOnlyList<MotionSprite> BuildSprites(IReadOnlyList<string> paths,IReadOnlyDictionary<string,ShellVisualItem> positions,Portal portal,IReadOnlyList<BitmapSource?> icons)
    {
        var sprites=new List<MotionSprite>();Vector normal=GenieGeometry.Normal(portal.Side),tangent=new(-normal.Y,normal.X);int count=Math.Min(8,paths.Count);
        for(int i=0;i<count;i++){
            string name=Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[i]));
            var image=MotionArtwork.Card(name,icons.ElementAtOrDefault(i),i==count-1?Math.Max(0,paths.Count-count):0);
            Rect rect;if(positions.TryGetValue(paths[i],out var item))rect=item.Bounds;
            else{Point center=portal.Anchor-normal*(210+(i%2)*24)+tangent*((i-(count-1)/2d)*82);rect=new Rect(center.X-38,center.Y-44,76,88);}
            sprites.Add(new(name,rect,image));
        }
        return sprites;
    }
    async Task PlaySafeAsync(IReadOnlyList<MotionSprite> sprites,Portal portal,bool receive)
    {try{await (receive?incomingPlayer:outgoingPlayer).PlayAsync(sprites,portal,receive);}catch(Exception ex){App.Log("Визуальный эффект: "+ex.Message);}}
    public void IncomingEnded(string peer){if(pending?.Peer==peer){pending.Cancelled=true;pending.Dispose();pending=null;}}
    public void CancelIncoming(){if(pending!=null){pending.Cancelled=true;pending.Dispose();}if(active!=null){active.Cancelled=true;active.Dispose();}incomingPlayer.Dispose();}
    public void Dispose(){stop.Cancel();CancelIncoming();outgoingPlayer.Dispose();stop.Dispose();}
}
