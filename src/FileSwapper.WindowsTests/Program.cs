using System;
using System.IO;
using System.Windows;
using System.Linq;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Text.Json;
using FileSwapper;
class Program
{
    [STAThread] static int Main(string[] args)
    {
        int passed = 0; var results = new List<object>();
        void Check(string name, bool condition) { if (!condition) throw new Exception(name); passed++; results.Add(new { name, ok = true }); Console.WriteLine("PASS " + name); }
        // These tests use an in-memory data object and never touch the real clipboard.
        var data = new DataObject(DataFormats.FileDrop, new[] { @"C:\test\one.txt", @"C:\test\two.txt" });
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(2u)));
        Check("Explicit Cut marker with exact files enables move", CutIntent.Matches(data, new[] { @"C:\test\one.txt", @"C:\test\two.txt" }));
        Check("Cut matching is independent of order", CutIntent.Matches(data, new[] { @"C:\test\two.txt", @"C:\test\one.txt" }));
        Check("Windows paths match case-insensitively", CutIntent.Matches(data, new[] { @"C:\TEST\ONE.TXT", @"C:\test\two.txt" }));
        Check("Different files cannot inherit a stale cut intent", !CutIntent.Matches(data, new[] { @"C:\test\other.txt" }));
        Check("Partial selection remains a copy", !CutIntent.Matches(data, new[] { @"C:\test\one.txt" }));
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1u)));
        Check("Copy marker never deletes sources", !CutIntent.Matches(data, new[] { @"C:\test\one.txt", @"C:\test\two.txt" }));
        var plain = new DataObject(DataFormats.FileDrop, new[] { @"C:\test\one.txt" });
        Check("Ordinary file drag defaults to copy", !CutIntent.Matches(plain, new[] { @"C:\test\one.txt" }));
        var picker = new SidePicker("Right", "ПК 1");
        Check("Computers card exposes all four screen edges", picker.Children.OfType<RadioButton>().Select(b => (string)b.Tag).Order().SequenceEqual(new[] { "Bottom", "Left", "Right", "Top" }));
        int changes = 0; string selected = ""; picker.Selected += side => { changes++; selected = side; };
        foreach (var direction in SidePicker.Directions)
        {
            var button = picker.Children.OfType<RadioButton>().Single(b => (string)b.Tag == direction.Id); button.IsChecked = true;
            Check("Side selection updates exactly one edge: " + direction.Id, picker.SelectedSide == direction.Id && selected == direction.Id && picker.Children.OfType<RadioButton>().Count(b => b.IsChecked == true) == 1);
        }
        var independent = new SidePicker("Left", "ПК 2");
        Check("Each computer retains an independent edge selection", independent.SelectedSide == "Left" && picker.SelectedSide == "Right" && changes == 4);
        var screen = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var bottomWork = new System.Drawing.Rectangle(0, 0, 1920, 1032);
        var p = FlyoutPlacement.Calculate(screen, bottomWork, new System.Drawing.Rectangle(1800, 1040, 24, 24), 412, 556);
        Check("Flyout opens above bottom tray within work area", p.Y + 556 <= 1022 && p.X >= 10 && p.X + 412 <= 1910);
        p = FlyoutPlacement.Calculate(screen, new System.Drawing.Rectangle(0, 48, 1920, 1032), new System.Drawing.Rectangle(1800, 5, 24, 24), 412, 556);
        Check("Flyout opens below top taskbar", p.Y >= 58);
        p = FlyoutPlacement.Calculate(screen, new System.Drawing.Rectangle(48, 0, 1872, 1080), new System.Drawing.Rectangle(8, 1000, 24, 24), 412, 556);
        Check("Flyout opens beside left taskbar", p.X >= 58);
        p = FlyoutPlacement.Calculate(screen, new System.Drawing.Rectangle(0, 0, 1872, 1080), new System.Drawing.Rectangle(1880, 1000, 24, 24), 412, 556);
        Check("Flyout opens beside right taskbar", p.X + 412 <= 1862);
        p = FlyoutPlacement.Calculate(new System.Drawing.Rectangle(-1920, 0, 1920, 1080), new System.Drawing.Rectangle(-1920, 0, 1920, 1032), new System.Drawing.Rectangle(-120, 1040, 24, 24), 412, 556);
        Check("Flyout supports monitors with negative coordinates", p.X >= -1910 && p.X + 412 <= -10);
        var fixedPosition = FlyoutPlacement.Calculate(screen, bottomWork, new System.Drawing.Rectangle(0, 1032, 1920, 48), 412, 556);
        var overflowPosition = FlyoutPlacement.Calculate(screen, bottomWork, new System.Drawing.Rectangle(17, 1151, 40, 40), 412, 556);
        Check("Hidden-icon overflow never shifts the flyout left or up", fixedPosition == overflowPosition && fixedPosition.X == 1498 && fixedPosition.Y == 466);
        var original=new Rect(200,180,72,88);
        foreach(string side in new[]{"Left","Right","Top","Bottom"})
        {
            var anchor=side switch{"Left"=>new Point(0,300),"Top"=>new Point(400,0),"Bottom"=>new Point(400,720),_=>new Point(1280,300)};
            var start=GenieGeometry.Vertex(original,anchor,side,.2,.7,0);
            Check("Genie starts at the file position: "+side,Math.Abs(start.X-(original.X+original.Width*.2))<.001&&Math.Abs(start.Y-(original.Y+original.Height*.7))<.001);
            var finish=GenieGeometry.Vertex(original,anchor,side,.5,.5,1);var expected=anchor+GenieGeometry.Normal(side)*62;
            Check("Genie collapses past the selected edge: "+side,(finish-expected).Length<.001);
            bool finite=true,reversible=true;
            for(int step=0;step<=40;step++){double time=step/40.0;Point a=GenieGeometry.Vertex(original,anchor,side,.1,.9,time);Point b=GenieGeometry.Vertex(original,anchor,side,.1,.9,1-time,true);finite&=double.IsFinite(a.X)&&double.IsFinite(a.Y);reversible&=(a-b).Length<.001;}
            Check("Incoming deformation reverses outgoing without invalid vertices: "+side,finite&&reversible);
        }
        Check("Motion fades cleanly at both ends",GenieGeometry.Alpha(0,false)==0&&GenieGeometry.Alpha(1,true)==0&&GenieGeometry.Alpha(.5,true)>.9);
        Check("Fullscreen game covers the monitor",OverlayPolicy.Covers(screen,screen));
        Check("Maximized non-Explorer also suppresses overlays",OverlayPolicy.Covers(bottomWork,bottomWork));
        Check("Windowed program does not count as fullscreen",!OverlayPolicy.Covers(new System.Drawing.Rectangle(20,30,900,600),bottomWork));
        Check("Desktop and Explorer stay eligible",OverlayPolicy.IsWorkspace("Progman")&&OverlayPolicy.IsWorkspace("WorkerW")&&OverlayPolicy.IsWorkspace("CabinetWClass")&&!OverlayPolicy.IsWorkspace("GameWindow"));
        Check("Shell paths normalize extended drive and UNC prefixes",ExplorerDestination.SamePath(@"\\?\C:\test\",@"C:\test")&&ExplorerDestination.SamePath(@"\\?\UNC\server\share\folder",@"\\server\share\folder"));
        var legacy=JsonSerializer.Deserialize<FileSwapper.Core.Peer>("{\"Id\":\"old\",\"Name\":\"Older PC\",\"Address\":\"127.0.0.1\",\"Port\":45833,\"Side\":\"Left\"}");
        Check("Existing pairings default to sending enabled",legacy is {Enabled:true,Side:"Left"});
        string oldProfile=Settings.DirectoryPath;
        try
        {
            Settings.DirectoryPath=Path.Combine(args.Length>0?Path.GetDirectoryName(Path.GetFullPath(args[0]))!:Path.GetTempPath(),"peer-toggle-profile");
            new Settings{Name="Test",Peers=new(){new FileSwapper.Core.Peer("saved","Test PC","127.0.0.1",45833,"Top",false)}}.Save();
            var restored=Settings.Load();Check("Per-peer sending switch survives restart and preserves the side",restored.Peers.Single() is {Enabled:false,Side:"Top"});
        }
        finally{Settings.DirectoryPath=oldProfile;}
        Check("Flyout grows with device content",FlyoutPlacement.FitHeight(720,1032,1)>FlyoutPlacement.FitHeight(400,1032,1));
        Check("Flyout reaches work area before scrolling",FlyoutPlacement.FitHeight(1800,1032,1)==1012);
        Check("Flyout respects physical work area at 150 percent DPI",FlyoutPlacement.FitHeight(1800,1032,1.5)*1.5<=1012.01);
        var leftMonitor=new System.Drawing.Rectangle(-1280,0,1280,1024);var mainMonitor=new System.Drawing.Rectangle(0,0,1920,1080);var aboveMonitor=new System.Drawing.Rectangle(0,-900,1600,900);
        Check("Shared left seam stays available for moving files between monitors",!MonitorEdges.Exposed(mainMonitor,"Left",new System.Drawing.Point(0,500),new[]{leftMonitor,mainMonitor}));
        Check("Outer edge works on a monitor with negative coordinates",MonitorEdges.Exposed(leftMonitor,"Left",new System.Drawing.Point(-1280,500),new[]{leftMonitor,mainMonitor}));
        Check("Partially exposed edge remains available",MonitorEdges.Exposed(mainMonitor,"Left",new System.Drawing.Point(0,1050),new[]{leftMonitor,mainMonitor}));
        Check("Vertically stacked displays do not intercept shared edge",!MonitorEdges.Exposed(mainMonitor,"Top",new System.Drawing.Point(500,0),new[]{mainMonitor,aboveMonitor}));
        Check("Outer right edge works on secondary display",MonitorEdges.Exposed(mainMonitor,"Right",new System.Drawing.Point(1920,500),new[]{leftMonitor,mainMonitor}));
        foreach(var edgeSide in new[]{"Left","Right","Top","Bottom"})
        {
            bool continuous=true;int w=edgeSide is "Left" or "Right"?132:300,h=edgeSide is "Left" or "Right"?300:132;
            var glow=new EdgeGlow(edgeSide);glow.Measure(new Size(w,h));glow.Arrange(new Rect(0,0,w,h));glow.UpdateLayout();
            foreach(double frame in new[]{0d,.5,1.9,3.4,6.7})
            {
                glow.Advance(frame,true);var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(w,h,96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render(glow);var pixels=new byte[w*h*4];bitmap.CopyPixels(pixels,w*4,0);
                foreach(int along in new[]{0,1,40,150,298,299})
                {
                    int x=edgeSide=="Left"?0:edgeSide=="Right"?w-1:along;
                    int y=edgeSide=="Top"?0:edgeSide=="Bottom"?h-1:along;
                    if(pixels[(y*w+x)*4+3]<70)continuous=false;
                }
            }
            Check("Animated edge stays continuous at ends and center: "+edgeSide,continuous);
        }
        var oldAccent=EffectColors.Accent;try{
            EffectColors.Accent=System.Windows.Media.Colors.Magenta;var tint=EffectColors.Tint(System.Windows.Media.Color.FromArgb(123,20,140,255));
            Check("Glow palette changes hue while preserving alpha",tint.A==123&&tint.R>tint.G&&tint.B>tint.G);
            Check("Glow color accepts valid hexadecimal values",EffectColors.Parse("#23AB45")==System.Windows.Media.Color.FromRgb(35,171,69));
            Check("Invalid stored glow color has safe default",EffectColors.Parse("not-a-color")==System.Windows.Media.Color.FromRgb(70,215,255));
        }finally{EffectColors.Accent=oldAccent;}
        var oldSettings=JsonSerializer.Deserialize<Settings>("{\"Name\":\"Old PC\",\"Peers\":[]}");
        Check("System window effects are opt-in for existing installations",oldSettings is {WindowAnimations:false,GlowColor:"#46D7FF"});
        using(var effect=new WindowEffects()){Check("Disabled window effects hold no snapshots or overlays",!effect.Enabled&&effect.CachedCount==0&&effect.ActiveCount==0);effect.SetEnabled(false);Check("Disabling an idle window effect is harmless",!effect.Enabled);}
        foreach(string side in new[]{"Left","Right","Top","Bottom"}){
            var monitor=new System.Drawing.Rectangle(-1920,-200,1920,1080);var surface=EdgeLayout.Surface(monitor,side);var first=EdgeLayout.DropZone(monitor,side,0,2);var second=EdgeLayout.DropZone(monitor,side,1,2);
            bool vertical=side is "Left" or "Right";
            Check("Full glow remains independent of two peer drop zones: "+side,(vertical?surface.Height==monitor.Height&&first.Bottom==second.Top&&second.Bottom==monitor.Bottom:surface.Width==monitor.Width&&first.Right==second.Left&&second.Right==monitor.Right));
        }
        Check("Taskbar target matches the exact window title",TaskbarTargets.Matches("Notes - Notepad","Notes - Notepad"));
        Check("Taskbar target rejects empty and unrelated buttons",!TaskbarTargets.Matches("Notes - Notepad","")&&!TaskbarTargets.Matches("Notes - Notepad","Calculator"));
        Check("Defaults retain safe optional animation state",new Settings() is {Animations:true,WindowAnimations:false,GlowColor:"#46D7FF"});
        string historyProfile=Settings.DirectoryPath;
        try{
            Settings.DirectoryPath=Path.Combine(args.Length>0?Path.GetDirectoryName(Path.GetFullPath(args[0]))!:Path.GetTempPath(),"history-profile");
            var history=new Settings();for(int i=0;i<12;i++)history.TransferHistory.Add(new TransferHistoryEntry(new DateTime(2026,1,1).AddMinutes(i),"Transfer "+i,"1 file",i%2==0?@"C:\Test\Received":null));history.Save();var loaded=Settings.Load();
            Check("Transfer history keeps the newest ten operations across restarts",loaded.TransferHistory.Count==10&&loaded.TransferHistory[0].Title=="Transfer 2"&&loaded.TransferHistory[9].Title=="Transfer 11");
            Check("Only local incoming history entries retain a folder action",loaded.TransferHistory[0].Folder==@"C:\Test\Received"&&loaded.TransferHistory[1].Folder==null);
        }finally{Settings.DirectoryPath=historyProfile;}
        Check("Short transfers never show a progress popup",!DeferredTransferStatus.ShouldShow(true,TimeSpan.FromSeconds(4.99)));
        Check("Active transfers show status at five seconds",DeferredTransferStatus.ShouldShow(true,TimeSpan.FromSeconds(5)));
        Check("Completed transfers never open a late popup",!DeferredTransferStatus.ShouldShow(false,TimeSpan.FromSeconds(12)));
        var motionTestSurface=new MotionSurface(new[]{new MotionSprite("test",new Rect(20,30,70,80),MotionArtwork.Card("test",null))},new Portal(new System.Drawing.Rectangle(0,0,800,600),"Right",new Point(800,300)),true,new System.Drawing.Rectangle(0,0,800,600));motionTestSurface.Measure(new Size(800,600));motionTestSurface.Arrange(new Rect(0,0,800,600));motionTestSurface.Frame(.2);
        var geometry=(System.Windows.Media.Media3D.MeshGeometry3D)((System.Windows.Media.Media3D.GeometryModel3D)((System.Windows.Media.Media3D.Model3DGroup)((System.Windows.Media.Media3D.ModelVisual3D)motionTestSurface.Children[0]).Content).Children[1]).Geometry;
        var reused=geometry.Positions;var oldPoint=reused[0];motionTestSurface.Frame(.3);
        Check("Animation updates vertices without allocating a replacement collection",ReferenceEquals(reused,geometry.Positions)&&geometry.Positions[0]!=oldPoint&&geometry.Positions.Count==133);
        string normalizeProfile=Settings.DirectoryPath;
        try{Settings.DirectoryPath=Path.Combine(args.Length>0?Path.GetDirectoryName(Path.GetFullPath(args[0]))!:Path.GetTempPath(),"normalize-profile");var broken=new Settings{Peers=new(){new FileSwapper.Core.Peer("same","PC","127.0.0.1",-1,"bad"),new FileSwapper.Core.Peer("SAME","duplicate","127.0.0.1",45833)}};broken.Save();var normalized=Settings.Load();Check("Malformed legacy peer parameters are repaired without dropping pairing",normalized.Peers.Count==1&&normalized.Peers[0].Side=="Right"&&normalized.Peers[0].Port==45833);}finally{Settings.DirectoryPath=normalizeProfile;}
        var soundDigests=new HashSet<string>();
        foreach(var sound in ReceiveSounds.Choices)
        {
            using var wav=ReceiveSounds.OpenWave(sound.Id);using var dataStream=new MemoryStream();wav.CopyTo(dataStream);byte[] bytes=dataStream.ToArray();
            using var player=new System.Media.SoundPlayer(new MemoryStream(bytes));player.Load();
            bool valid=System.Text.Encoding.ASCII.GetString(bytes,0,4)=="RIFF"&&System.Text.Encoding.ASCII.GetString(bytes,8,4)=="WAVE"&&BitConverter.ToInt16(bytes,20)==1&&BitConverter.ToInt16(bytes,22)==1&&BitConverter.ToInt32(bytes,24)==48000&&BitConverter.ToInt16(bytes,34)==16;
            double duration=(bytes.Length-44)/96000d;int peak=0;for(int i=44;i<bytes.Length;i+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(bytes,i)));
            Check("Notification WAV decodes without clipping: "+sound.Id,valid&&duration>=.3&&duration<.9&&peak>1000&&peak<12000&&BitConverter.ToInt16(bytes,44)==0&&BitConverter.ToInt16(bytes,bytes.Length-2)==0);
            soundDigests.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
        Check("Notification palette contains ten distinct recordings",soundDigests.Count==10);
        string soundProfile=Settings.DirectoryPath;
        try
        {
            Settings.DirectoryPath=Path.Combine(args.Length>0?Path.GetDirectoryName(Path.GetFullPath(args[0]))!:Path.GetTempPath(),"sound-profile");
            new Settings{ReceiveSoundEnabled=false,ReceiveSoundId="aurora"}.Save();var savedSound=Settings.Load();
            Check("Muted state and sound selection persist across restarts",!savedSound.ReceiveSoundEnabled&&savedSound.ReceiveSoundId=="aurora");
            new Settings{ReceiveSoundEnabled=false,ReceiveSoundId="missing"}.Save();savedSound=Settings.Load();
            Check("Unknown sound safely falls back without unmuting",!savedSound.ReceiveSoundEnabled&&savedSound.ReceiveSoundId==ReceiveSounds.DefaultId);
        }finally{Settings.DirectoryPath=soundProfile;}
        string directProfile=Settings.DirectoryPath;
        try{Settings.DirectoryPath=Path.Combine(args.Length>0?Path.GetDirectoryName(Path.GetFullPath(args[0]))!:Path.GetTempPath(),"autonomous-profile");new Settings{Autonomous=true,DirectDevices=new(){"device-a","device-a",""}}.Save();var direct=Settings.Load();Check("Autonomous preference persists and remembered devices are normalized",direct.Autonomous&&direct.DirectDevices.Count==1&&direct.DirectDevices[0]=="device-a");}finally{Settings.DirectoryPath=directProfile;}
        Check("Incoming pending request and discovery are the same P2P endpoint",AutonomousMode.EndpointKey("WiFiDirect#E8:8D:A6:AF:FC:3D_PendingRequest")==AutonomousMode.EndpointKey("WiFiDirect#e8:8d:a6:af:fc:3d"));
        Check("Different P2P computers remain distinct after endpoint normalization",AutonomousMode.EndpointKey("WiFiDirect#E8:8D:A6:AF:FC:3D")!=AutonomousMode.EndpointKey("WiFiDirect#08:D2:3E:B9:B4:BF"));
        Check("Previously approved P2P endpoint reconnects without a duplicate confirmation",DevicePairingDialog.CanConfirmRemembered(true,Windows.Devices.Enumeration.DevicePairingKinds.ConfirmOnly));
        Check("Unknown P2P endpoints always require confirmation",!DevicePairingDialog.CanConfirmRemembered(false,Windows.Devices.Enumeration.DevicePairingKinds.ConfirmOnly));
        Check("PIN pairing never uses remembered push-button auto-confirmation",!DevicePairingDialog.CanConfirmRemembered(true,Windows.Devices.Enumeration.DevicePairingKinds.ProvidePin)&&!DevicePairingDialog.CanConfirmRemembered(true,Windows.Devices.Enumeration.DevicePairingKinds.ConfirmPinMatch));
        Check("A remembered field device can reconnect when Linux starts a fresh WPS group",AutonomousMode.CanReconnect(false,true,true));
        Check("Auto-reconnect never authorizes an unknown native endpoint",!AutonomousMode.CanReconnect(true,false,true));
        Check("An unfinished unpaired field setup cannot reconnect automatically",!AutonomousMode.CanReconnect(false,true,false));
        var deckParameters=AutonomousMode.ConnectionParameters();var regularParameters=AutonomousMode.ConnectionParameters();
        Check("Deck compatibility prefers the physically verified Windows GO role",deckParameters.GroupOwnerIntent==14&&regularParameters.GroupOwnerIntent==14);
        Check("Both radio modes use GO negotiation and retain PBC plus PIN fallback",deckParameters.PreferredPairingProcedure==Windows.Devices.WiFiDirect.WiFiDirectPairingProcedure.GroupOwnerNegotiation&&deckParameters.PreferenceOrderedConfigurationMethods.Count==2);
        Check("P2P role is automatic without changing field trust",typeof(Settings).GetProperty("PreferWindowsGroupOwner")==null);
        string fieldProfile=Settings.DirectoryPath;
        try
        {
            Settings.DirectoryPath=Path.Combine(args.Length>0?Path.GetDirectoryName(Path.GetFullPath(args[0]))!:Path.GetTempPath(),"field-isolation");
            var profiles=new Settings{Peers=new(){new FileSwapper.Core.Peer("same-id","LAN","192.168.1.2",45833,"Left")},FieldPeers=new(){new FileSwapper.Core.Peer("same-id","Field","bt:000000000001",1,"Right",false)}};
            profiles.TransferHistory.Add(new TransferHistoryEntry(DateTime.Now,"LAN","LAN",null));profiles.FieldHistory.Add(new TransferHistoryEntry(DateTime.Now,"Field","Field",null));profiles.Save();var separate=Settings.Load();
            Check("LAN and field retain independent sides, switches and history after restart",separate.Peers.Single().Side=="Left"&&separate.FieldPeers.Single().Side=="Right"&&!separate.FieldPeers.Single().Enabled&&separate.TransferHistory.Single().Title=="LAN"&&separate.FieldHistory.Single().Title=="Field");
            separate.FieldPeers.Clear();separate.FieldHistory.Clear();separate.Save();separate=Settings.Load();Check("Removing field connections cannot erase LAN pairings or history",separate.Peers.Count==1&&separate.TransferHistory.Count==1&&separate.FieldPeers.Count==0);
        }finally{Settings.DirectoryPath=fieldProfile;}
        Console.WriteLine("Connected displays in test environment: "+System.Windows.Forms.Screen.AllScreens.Length);
        if (args.Length > 0) { string path = Path.GetFullPath(args[0]); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(new { passed, failed = 0, results }, new JsonSerializerOptions { WriteIndented = true })); }
        Console.WriteLine(passed + " passed, 0 failed"); return 0;
    }
}
