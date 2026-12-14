using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FileSwapper.Core;
using Forms = System.Windows.Forms;

namespace FileSwapper;
public partial class App : Application
{
    public WindowEffects WindowEffects { get; } = new();
    public ReceiveSounds Sounds { get; } = new();
    public AutonomousMode? Autonomous { get; private set; }
    public BluetoothMode? Bluetooth { get; private set; }
    public Identity FieldIdentity {get;private set;}=null!;
    public TransferNode FieldNode {get;private set;}=null!;
    public Discovery? FieldDiscovery {get;private set;}
    public System.Collections.Generic.List<Peer> ActivePeers=>Settings.PeersFor(Settings.Autonomous);
    public TransferNode NodeFor(bool field)=>field?FieldNode:Node;
    public System.Collections.Generic.IReadOnlyList<DiscoveredPeer> NearbyFor(bool field)
    {
        if(!field)return Discovery?.Peers??Array.Empty<DiscoveredPeer>();
        if(!Settings.Autonomous)return Array.Empty<DiscoveredPeer>();
        return (FieldDiscovery?.Peers??Array.Empty<DiscoveredPeer>()).Concat(Bluetooth?.Peers??Array.Empty<DiscoveredPeer>()).GroupBy(p=>p.Id).Select(g=>g.First()).ToArray();
    }

    public System.Collections.Generic.IReadOnlyList<DiscoveredPeer> Nearby=>NearbyFor(false);

    public DeferredTransferStatus Statuses {get;private set;}=null!;
    public Settings Settings { get; private set; } = null!;
    public Identity Identity { get; private set; } = null!;
    public TransferNode Node { get; private set; } = null!;
    public Discovery? Discovery { get; private set; }
    public MainWindow Panel { get; private set; } = null!;
    public EdgeManager Edges { get; private set; } = null!;
    public TransferVisuals Visuals { get; private set; } = null!;
    public Forms.NotifyIcon Tray { get; private set; } = null!;
    public CancellationTokenSource? Sending { get; private set; }
    string? sendingPeer;
    bool sendingField;
    public bool IsPaused(bool field)=>field?!Settings.Autonomous:Paused;
    public bool ActivePaused=>IsPaused(Settings.Autonomous);
    string? fixedReceiveFolder;
    public bool Paused { get; private set; }
    public bool Exiting { get; private set; }
    public event Action? DevicesChanged;
    Mutex? mutex;
    EventWaitHandle? openPanel;
    RegisteredWaitHandle? openRegistration;

    DateTime lastError = DateTime.MinValue;
    System.Drawing.Icon? trayImage;
    System.Windows.Threading.DispatcherTimer? diagnosticTimer;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        System.Windows.Controls.ToolTipService.IsEnabledProperty.OverrideMetadata(typeof(System.Windows.DependencyObject),new FrameworkPropertyMetadata(false));
        if (e.Args.Contains("--resolve-destination"))
        {
            int index = Array.IndexOf(e.Args, "--resolve-destination"); File.WriteAllText(e.Args[index + 1], ExplorerDestination.Resolve()); Shutdown(); return;
        }
        if (e.Args.Contains("--inspect-items"))
        {
            int index=Array.IndexOf(e.Args,"--inspect-items");var paths=System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(e.Args[index+1]))!;
            var trace=new System.Collections.Generic.List<string>();var items=ExplorerDestination.LocateItems(paths,null,trace.Add).Values.Select(x=>new{ x.Path, x.Bounds.X, x.Bounds.Y, x.Bounds.Width, x.Bounds.Height });
            File.WriteAllText(e.Args[index+2],System.Text.Json.JsonSerializer.Serialize(new{items,trace}));Shutdown();return;
        }
        int profile = Array.IndexOf(e.Args, "--profile");
        if (profile >= 0) Settings.DirectoryPath = Path.GetFullPath(e.Args[profile + 1]);
        var profileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Settings.DirectoryPath))).Substring(0, 16);
        openPanel = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\FileSwapper-Open-" + profileHash);
        mutex = new Mutex(true, "Local\\FileSwapper-" + profileHash, out bool created);
        if (!created) { openPanel.Set(); openPanel.Dispose(); mutex.Dispose(); Shutdown(); return; }
        DispatcherUnhandledException += (_, args) => { Report(args.Exception.Message); args.Handled = true; };
        try
        {
            bool firstRun = !File.Exists(Path.Combine(Settings.DirectoryPath, "settings.json"));
            Settings = Settings.Load(); Settings.Animations = true; EffectColors.Accent=EffectColors.Parse(Settings.GlowColor); Settings.Save(); Identity = new Identity(Path.Combine(Settings.DirectoryPath, "identity.pfx"));
            int receiveIndex=Array.IndexOf(e.Args,"--receive-folder");if(receiveIndex>=0)fixedReceiveFolder=Path.GetFullPath(e.Args[receiveIndex+1]);
            int portIndex=Array.IndexOf(e.Args,"--port");int port=portIndex>=0?int.Parse(e.Args[portIndex+1]):45833;
            Node = new TransferNode(Identity, Settings.Name, Settings.Peers,port);
            FieldIdentity=new Identity(Path.Combine(Settings.DirectoryPath,"field-identity.pfx"));
            FieldNode=new TransferNode(FieldIdentity,Settings.Name,Settings.FieldPeers,port==0?0:45835);FieldNode.SetTransfersEnabled(Settings.Autonomous);
            ConfigureNode(Node,false);ConfigureNode(FieldNode,true);
            Panel = new MainWindow(this); MainWindow = Panel; Edges = new EdgeManager(this);
            Visuals = new TransferVisuals(this); Statuses=new DeferredTransferStatus(this); WindowEffects.SetEnabled(Settings.WindowAnimations);
            if (e.Args.Contains("--inspect-ui")) { Panel.InspectionMode = true; Panel.ShowInTaskbar = true; }
            openRegistration = ThreadPool.RegisterWaitForSingleObject(openPanel, (_, _) => Dispatcher.BeginInvoke(ShowPanel), null, Timeout.Infinite, false);
            using var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/FileSwapper.ico")).Stream;
            using var icon = new System.Drawing.Icon(iconStream);
            trayImage = (System.Drawing.Icon)icon.Clone();
            Tray = new Forms.NotifyIcon { Text = "File Swapper · готов к передаче", Icon = trayImage, Visible = true };
            var menu = new Forms.ContextMenuStrip(); menu.Items.Add("Открыть File Swapper", null, (_, _) => ShowPanel());
            var pause = new Forms.ToolStripMenuItem("Приостановить передачу") { CheckOnClick = true };
            pause.CheckedChanged += (_, _) => { SetPaused(pause.Checked); }; menu.Items.Add(pause);
            menu.Items.Add("Показать края экрана", null, (_, _) => Edges.Preview()); menu.Items.Add(new Forms.ToolStripSeparator()); menu.Items.Add("Выход", null, async (_, _) => await QuitAsync());
            Tray.ContextMenuStrip = menu;
            bool trayWasVisible = false; DateTime lastTrayClick = DateTime.MinValue;
            Tray.MouseDown += (_, args) => { if (args.Button == Forms.MouseButtons.Left) trayWasVisible = Panel.IsVisible; };
            Tray.MouseClick += (_, args) =>
            {
                if (args.Button != Forms.MouseButtons.Left) return;
                bool hidePanel = trayWasVisible || Panel.IsVisible && (Panel.IsActive || Panel.DismissPending); trayWasVisible = false;
                if ((DateTime.UtcNow - lastTrayClick).TotalMilliseconds < 250) return; lastTrayClick = DateTime.UtcNow;
                if (hidePanel) Panel.Hide(); else ShowPanel();
            };
            if (!e.Args.Contains("--offline"))
            {
                Node.Start();FieldNode.Start();
                try { Discovery = new Discovery(Identity.Id, () => Settings.Name, Node.Port) { IsPaused = () => Paused }; Discovery.Changed = () => Dispatcher.BeginInvoke(() => { DevicesChanged?.Invoke(); Edges.Refresh(); }); Discovery.Error = error => Log("Поиск: " + error); Discovery.AcceptAddress=ip=>!(Autonomous?.HasAddress(ip)??false);Discovery.Start();
                    FieldDiscovery=new Discovery(FieldIdentity.Id,()=>Settings.Name,FieldNode.Port,45834){AllowBroadcast=false,IsPaused=()=>!Settings.Autonomous,AcceptAddress=ip=>Autonomous?.HasAddress(ip)??false};FieldDiscovery.Changed=()=>Dispatcher.BeginInvoke(()=>{DevicesChanged?.Invoke();Edges.Refresh();});FieldDiscovery.Start(); }
                catch (System.Net.Sockets.SocketException ex) { Report("Автопоиск недоступен: " + ex.Message); }
            }
            Bluetooth=new BluetoothMode(this);Bluetooth.Changed+=()=>{DevicesChanged?.Invoke();Edges.Refresh();};FieldNode.OpenAlternativeStream=(peer,token)=>Bluetooth.OpenAsync(peer,token);
            Autonomous=new AutonomousMode(this);Autonomous.Changed+=()=>{DevicesChanged?.Invoke();};
            if(!e.Args.Contains("--offline")&&Settings.Autonomous){Autonomous.SetEnabled(true);_=Bluetooth.SetEnabledAsync(true);}
            Edges.Refresh();
            int stateIndex=Array.IndexOf(e.Args,"--overlay-state");
            if(stateIndex>=0)
            {
                string statePath=Path.GetFullPath(e.Args[stateIndex+1]);
                int maxMotion=0; double maxGlow=0;
                diagnosticTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};
                diagnosticTimer.Tick+=(_,_)=>
                {
                    if(e.Args.Contains("--effects-test-loop")&&Settings.Peers.Count>0)Edges.Pulse(Settings.Peers[0].Id);
                    int motion=Windows.Cast<Window>().Count(w=>w.Title=="File Swapper · полёт файлов"&&w.IsVisible);maxMotion=Math.Max(maxMotion,motion);
                    maxGlow=Math.Max(maxGlow,Windows.OfType<EdgeWindow>().Select(w=>w.Opacity).DefaultIfEmpty(0).Max());
                    var state=new{ LongIncomingShown=Statuses.IncomingShown,LongOutgoingShown=Statuses.OutgoingShown,IncomingPlayed=Visuals.IncomingPlayed,IncomingFrozen=Visuals.IncomingFrozen,FrozenReceives=Visuals.FrozenReceives,LandedItems=Visuals.LandedItems,WindowEffectEnabled=WindowEffects.Enabled, WindowMinimized=WindowEffects.MinimizeCount,  WindowSnapshots=WindowEffects.CachedCount, WindowFlights=WindowEffects.ActiveCount, Allowed=OverlayPolicy.CanNotify, Reason=OverlayPolicy.LastDecision, Edges=Windows.OfType<EdgeWindow>().Select(w=>new{w.Opacity,w.IsVisible,w.DropEnabled}).ToArray(),MaxGlow=maxGlow, MotionWindows=motion,MaxMotionWindows=maxMotion,Toasts=Windows.OfType<TransferToast>().Count(w=>w.IsVisible) };
                    File.WriteAllText(statePath,System.Text.Json.JsonSerializer.Serialize(state));
                };diagnosticTimer.Start();
            }
            int inspectSend=Array.IndexOf(e.Args,"--inspect-send");
            if(profile>=0&&Panel.InspectionMode&&inspectSend>=0)
                Dispatcher.BeginInvoke(new Action(async()=>{for(int attempt=0;attempt<60;attempt++){var target=Settings.Peers.FirstOrDefault(p=>OnlinePeer(p.Id)!=null);if(target!=null){await SendAsync(target.Id,new[]{System.IO.Path.GetFullPath(e.Args[inspectSend+1])});return;}await Task.Delay(250);}Report("Тестовый получатель недоступен.");}));
            if (!e.Args.Contains("--tray") && (firstRun || e.Args.Contains("--settings"))) ShowPanel();
        }
        catch (Exception ex) { MessageBox.Show("Не удалось запустить File Swapper:\n" + ex.Message, "File Swapper", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); }
    }
    void ConfigureNode(TransferNode node,bool field)
    {
        node.ResolveDestination=()=>Dispatcher.InvokeAsync(()=>Visuals.ResolveDestination(fixedReceiveFolder)).Task;
        node.ConfirmPairing=peer=>Dispatcher.InvokeAsync(()=>{ShowPanel();using var hold=Panel.HoldOpen();return MessageBox.Show(Panel,"Привязать «"+peer.Name+"»?\nРежим: "+(field?"автономный":"локальная сеть"),"File Swapper · Привязка",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;}).Task;
        node.Paired=peer=>Dispatcher.Invoke(()=>{var list=Settings.PeersFor(field);var old=list.FirstOrDefault(p=>p.Id==peer.Id);var saved=peer with{Side=old?.Side??"Right",Enabled=old?.Enabled??true};list.RemoveAll(p=>p.Id==peer.Id);list.Add(saved);node.Trust(saved);Settings.Save();DevicesChanged?.Invoke();Edges.Refresh();});
        node.Progress=p=>Dispatcher.BeginInvoke(()=>{Statuses.Update(p);if(field==Settings.Autonomous&&Settings.Animations)Edges.Pulse(p.PeerId);});
        node.BeforePublish=(id,paths)=>field==Settings.Autonomous?Dispatcher.InvokeAsync(()=>Visuals.BeforePublishAsync(id,paths)).Task.Unwrap():Task.CompletedTask;
        node.Started=value=>Dispatcher.BeginInvoke(()=>{Statuses.Begin(value.Incoming,value.PeerId,Settings.PeersFor(field).FirstOrDefault(p=>p.Id==value.PeerId)?.Name??"Компьютер");if(field==Settings.Autonomous)Visuals.Started(value);});
        node.Received=result=>Dispatcher.BeginInvoke(()=>{Statuses.End(true);if(Settings.ReceiveSoundEnabled)_=Sounds.PlayAsync(Settings.ReceiveSoundId);Panel.AddActivity($"Получено {result.Files} файл(ов)",result.Destination,result.Destination,field);if(field==Settings.Autonomous)_=Visuals.PresentReceivedAsync(result);});
        node.IncomingEnded=id=>Dispatcher.BeginInvoke(()=>{Statuses.End(true,id);if(field==Settings.Autonomous)Visuals.IncomingEnded(id);});
        node.Error=error=>Dispatcher.BeginInvoke(()=>Report(error));
    }
    public void SetAutonomous(bool enabled)
    {
        if(Settings.Autonomous!=enabled)Sending?.Cancel();
        FieldNode.SetTransfersEnabled(enabled);if(!enabled)FieldNode.Pairing.Close();
        Settings.Autonomous=enabled;Settings.Save();Autonomous?.SetEnabled(enabled);if(Bluetooth!=null)_=Bluetooth.SetEnabledAsync(enabled);Edges.Refresh();DevicesChanged?.Invoke();
    }
    public void SetPaused(bool value)
    {
        Paused = value; Node.SetTransfersEnabled(!value); if(value&&!sendingField) Sending?.Cancel(); Node.ResolveDestination = value ? () => Task.FromException<string>(new IOException("Приём на этом компьютере приостановлен.")) : () => Dispatcher.InvokeAsync(() => Visuals.ResolveDestination(fixedReceiveFolder)).Task;
        _ = AnnounceStateAsync();
        Tray.Text = value ? "File Swapper · пауза" : "File Swapper · готов к передаче"; Edges.Refresh(); DevicesChanged?.Invoke();
    }
    public void SetFieldPaused(bool paused){Settings.FieldPaused=paused;Settings.Save();FieldNode.SetTransfersEnabled(!paused&&Settings.Autonomous);if(paused&&sendingField)Sending?.Cancel();Edges.Refresh();DevicesChanged?.Invoke();}
    async Task AnnounceStateAsync()
    {
        try { if(Discovery != null) await Discovery.ScanAsync(); } catch(Exception ex) { Log("Статус сети: "+ex.Message); }
    }
    public Peer? OnlinePeer(string id)=>OnlinePeer(id,Settings.Autonomous);
    public Peer? OnlinePeer(string id,bool field)
    {
        var saved = Settings.PeersFor(field).FirstOrDefault(p => p.Id == id); var live = field?(Settings.Autonomous?NearbyFor(true).FirstOrDefault(p=>p.Id==id):null):Discovery?.Find(id);
        return saved == null || live == null ? null : saved with { Address = live.Address, Port = live.Port, Name = live.Name, Paused = live.Paused };
    }
    public void ShowPanel() => Panel.ShowFlyout();
    internal void RefreshOverlayVisibility() { Statuses?.RefreshVisibility(); }
    public async Task SendAsync(string id, string[] paths, Point? drop = null,bool? fieldMode=null)
    {
        bool field=fieldMode??Settings.Autonomous;
        if (IsPaused(field)) { Report("Передача приостановлена в выбранном режиме."); return; }
        if (Sending != null) { Report("Дождитесь текущей отправки."); return; }
        var peer = OnlinePeer(id,field); if (peer == null) { Report("Компьютер сейчас недоступен."); return; }
        if (peer.Paused) { Report("На другом компьютере приём и передача выключены."); return; }
        if (!peer.Enabled) { Report("Передача на этот компьютер выключена."); return; }
        var move = CutIntent.Capture(paths);

        Sending = new CancellationTokenSource();
        sendingPeer = id;sendingField=field;Statuses.Begin(false,id,peer.Name);

        try
        {
            
            if(field==Settings.Autonomous)await Visuals.PrepareOutgoingAsync(id,paths,drop,Sending.Token);
            var batch = await Task.Run(() => SendBatch.Create(paths,Sending.Token), Sending.Token);
            var result = await Task.Run(() => NodeFor(field).SendAsync(peer, batch, Sending.Token));

            if (move != null)
            {
                var cleanup = await Task.Run(() => MoveCleanup.RemoveConfirmedSourcesAsync(batch, Sending.Token));
                if (cleanup.RetainedPaths.Count > 0)
                {
                    
                    Report("Файлы доставлены. Не удалось удалить изменённые или занятые оригиналы: " + string.Join(", ", cleanup.RetainedPaths.Take(3)));
                }
                else { move.ClearIfUnchanged();  }
            }
            Panel.AddActivity((move != null ? "Перенос на «" : "Копирование на «") + peer.Name + "»", result.Files + " файл(ов) · " + FileSwapper.MainWindow.Bytes(result.Bytes),field:field);
        }
        catch (OperationCanceledException) {  }
        catch (Exception ex) { Log(ex.ToString()); Report(ex.Message);  }
        finally { Statuses.End(false);Sending.Dispose(); Sending = null; sendingPeer = null; }
    }
    public void Forget(string id,bool field=false){NodeFor(field).Forget(id);Settings.PeersFor(field).RemoveAll(p=>p.Id==id);Settings.Save();Edges.Refresh();DevicesChanged?.Invoke();}
    public void SetPeerEnabled(string id,bool enabled,bool field=false)
    {
        var list=Settings.PeersFor(field);int index=list.FindIndex(p=>p.Id==id);if(index<0)return;
        var peer=list[index] with{Enabled=enabled};list[index]=peer;NodeFor(field).Trust(peer);Settings.Save();if(!enabled&&sendingPeer==id)Sending?.Cancel();Edges.Refresh();DevicesChanged?.Invoke();
    }
    public void Report(string message)
    {
        Log(message); Panel?.SetStatus(message);
        if (Tray != null && OverlayPolicy.CanNotify && DateTime.UtcNow - lastError > TimeSpan.FromSeconds(3)) { lastError = DateTime.UtcNow; Tray.ShowBalloonTip(5000, "File Swapper", message.Length > 230 ? message[..230] : message, Forms.ToolTipIcon.Info); }
    }
    public static void Log(string message) { try { string path = Path.Combine(Settings.DirectoryPath, "app.log"); if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Move(path, path + ".old", true); File.AppendAllText(path, DateTime.Now.ToString("s") + " " + message + Environment.NewLine); } catch { } }
    public async Task QuitAsync()
    {
        if (Exiting) return; Exiting = true; Sending?.Cancel(); diagnosticTimer?.Stop(); Tray.Visible = false; Sounds.Dispose(); Autonomous?.Dispose(); Bluetooth?.Dispose(); Edges.Dispose(); Visuals.Dispose(); WindowEffects.Dispose(); Statuses.Dispose();
        if (Discovery != null) await Discovery.DisposeAsync();if(FieldDiscovery!=null)await FieldDiscovery.DisposeAsync(); await Node.DisposeAsync();await FieldNode.DisposeAsync();
         Panel.Close(); Tray.Dispose(); trayImage?.Dispose(); Identity.Dispose();FieldIdentity.Dispose(); openRegistration?.Unregister(null); openPanel?.Dispose(); mutex?.Dispose(); Shutdown();
    }
}

