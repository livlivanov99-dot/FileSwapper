using FileSwapper.Core;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

string root = Path.GetFullPath(args.FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "FileSwapper-tests-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var results = new List<object>(); int passed = 0, failed = 0;
async Task Test(string name, Func<Task> test)
{
    try { await test(); results.Add(new { name, ok = true }); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { results.Add(new { name, ok = false, error = ex.ToString() }); failed++; Console.WriteLine("FAIL " + name + " " + ex.Message); }
}
void Check(bool value, string message) { if (!value) throw new Exception(message); }
async Task Reject(Func<Task> action) { try { await action(); } catch { return; } throw new Exception("Operation unexpectedly accepted"); }
using var a = new Identity(Path.Combine(root, "a.pfx")); using var b = new Identity(Path.Combine(root, "b.pfx")); using var c = new Identity(Path.Combine(root, "c.pfx"));
string destination = Path.Combine(root, "received"), source = Path.Combine(root, "source"); Directory.CreateDirectory(destination); Directory.CreateDirectory(source);
await using var receiver = new TransferNode(b, "Получатель", Array.Empty<Peer>(), 0) { ConfirmPairing = _ => Task.FromResult(true), ResolveDestination = () => Task.FromResult(destination) };
await using var sender = new TransferNode(a, "Отправитель", Array.Empty<Peer>(), 0);
receiver.Start(); sender.Start();
var discovered = new DiscoveredPeer(b.Id, "Получатель", "127.0.0.1", receiver.Port, DateTime.UtcNow);
Peer? paired = null; using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
await Test("Pairing rejects incorrect code", async () => { receiver.Pairing.Open(); await Reject(() => sender.PairAsync(discovered, "000000", timeout.Token)); });
await Test("Mutual TLS pairing with one-time PIN", async () => { string pin = receiver.Pairing.Open(); paired = await sender.PairAsync(discovered, pin, timeout.Token); Check(paired.Id == b.Id, "Wrong identity"); Check(!receiver.Pairing.IsOpen, "PIN was not consumed"); });
await Test("Consumed PIN cannot be reused", async () => { await using var stranger = new TransferNode(c, "Stranger", Array.Empty<Peer>(), 0); await Reject(() => stranger.PairAsync(discovered, "000000", timeout.Token)); });
byte[] binary = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
File.WriteAllBytes(Path.Combine(source, "данные.bin"), binary);
string folder = Path.Combine(source, "Проект"); Directory.CreateDirectory(Path.Combine(folder, "вложенная", "пустая")); File.WriteAllText(Path.Combine(folder, "вложенная", "заметки.txt"), "Привет, Wi-Fi!\n🌀"); File.WriteAllBytes(Path.Combine(folder, "нулевой.txt"), Array.Empty<byte>());
var batch = SendBatch.Create(new[] { Path.Combine(source, "данные.bin"), folder });
await Test("Global transfer switch rejects reception and can be enabled again", async () =>
{
    receiver.SetTransfersEnabled(false);
    try { await Reject(() => sender.SendAsync(paired!, batch, timeout.Token)); Check(!File.Exists(Path.Combine(destination,"данные.bin")),"Disabled receiver published files"); }
    finally { receiver.SetTransfersEnabled(true); }
});
await Test("Streams Unicode, binary, empty files and nested empty folders", async () =>
{
    var result = await sender.SendAsync(paired!, batch, timeout.Token);
    Check(result.Files == 3, "Wrong count"); Check(File.ReadAllBytes(Path.Combine(destination, "данные.bin")).SequenceEqual(binary), "Binary mismatch");
    Check(File.ReadAllText(Path.Combine(destination, "Проект", "вложенная", "заметки.txt")) == "Привет, Wi-Fi!\n🌀", "Unicode mismatch");
    Check(Directory.Exists(Path.Combine(destination, "Проект", "вложенная", "пустая")), "Empty folder missing"); Check(new FileInfo(Path.Combine(destination, "Проект", "нулевой.txt")).Length == 0, "Empty file mismatch");
});
await Test("Extended Windows destination receives files without a drive-root exception", async () =>
{
    string extended = @"\\?\" + destination;
    receiver.ResolveDestination = () => Task.FromResult(extended);
    try
    {
        string path = Path.Combine(source, "extended-path.txt"); File.WriteAllText(path, "extended path regression");
        await sender.SendAsync(paired!, SendBatch.Create(new[] { path }), timeout.Token);
        Check(File.ReadAllText(Path.Combine(destination, "extended-path.txt")) == "extended path regression", "File not received");
    }
    finally { receiver.ResolveDestination = () => Task.FromResult(destination); }
});
await Test("Capacity check accepts normal and extended folders and handles unsupported queries", () =>
{
    Check(DestinationStorage.TryGetAvailableBytes(destination) > 0, "No local capacity");
    Check(DestinationStorage.TryGetAvailableBytes(@"\\?\" + destination) > 0, "No extended capacity");
    Check(DestinationStorage.TryGetAvailableBytes(Path.Combine(destination, "missing-folder")) == null, "Invalid provider result");
    bool rejected = false; try { DestinationStorage.EnsureCapacity(destination, long.MaxValue); } catch (IOException) { rejected = true; }
    Check(rejected, "Insufficient capacity was accepted"); return Task.CompletedTask;
});
await Test("Name collisions preserve existing files and folders", async () =>
{
    File.WriteAllText(Path.Combine(destination, "данные.bin"), "DO NOT OVERWRITE"); await sender.SendAsync(paired!, batch, timeout.Token);
    Check(File.ReadAllText(Path.Combine(destination, "данные.bin")) == "DO NOT OVERWRITE", "Existing file overwritten");
    Check(File.ReadAllBytes(Path.Combine(destination, "данные (1).bin")).SequenceEqual(binary), "Renamed copy missing"); Check(Directory.Exists(Path.Combine(destination, "Проект (1)")), "Folder collision failed");
});
async Task<(TcpClient Client, SslStream Tls)> Raw(Identity identity)
{
    var client = new TcpClient(); await client.ConnectAsync("127.0.0.1", receiver.Port, timeout.Token);
    var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) => cert != null && Identity.Fingerprint(cert) == b.Id);
    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "FileSwapper", ClientCertificates = new X509CertificateCollection { identity.Certificate }, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, CertificateRevocationCheckMode = X509RevocationMode.NoCheck }, timeout.Token); return (client, tls);
}
await Test("Unpaired client cannot send files", async () => { var r = await Raw(c); using var client = r.Client; using var tls = r.Tls; await Wire.WriteAsync(tls, new Request("send", "Stranger", Manifest: batch.Manifest), timeout.Token); Check(!(await Wire.ReadAsync<Response>(tls, timeout.Token)).Ok, "Unpaired accepted"); });
await Test("Wrong pinned server identity fails TLS", async () => { await using var wrong = new TransferNode(c, "Wrong", Array.Empty<Peer>(), 0); await Reject(() => wrong.PairAsync(discovered with { Id = a.Id }, "000000", timeout.Token)); });
await Test("Traversal, ADS, reserved names, ambiguous and duplicate paths rejected", () =>
{
    foreach (string path in new[] { "../evil", "/absolute", "C:/evil", "safe/../../evil", "x:ads", "NUL.txt", "CONOUT$", "trailing.", "trailing ", "a\\b", "a//b", "COM¹.txt" })
    { bool rejected = false; try { FileSafety.Validate(new(new() { new(path, 0, false) })); } catch (IOException) { rejected = true; } Check(rejected, path + " accepted"); }
    bool duplicate = false; try { FileSafety.Validate(new(new() { new("a", 0, false), new("A", 0, false) })); } catch (IOException) { duplicate = true; } Check(duplicate, "Case duplicate accepted"); return Task.CompletedTask;
});
await Test("Malformed manifest rejected over actual TLS channel", async () => { var r = await Raw(a); using var client = r.Client; using var tls = r.Tls; await Wire.WriteAsync(tls, new Request("send", "Sender", Manifest: new(new() { new("../escaped.txt", 3, false) })), timeout.Token); Check(!(await Wire.ReadAsync<Response>(tls, timeout.Token)).Ok, "Traversal accepted"); Check(!File.Exists(Path.Combine(root, "escaped.txt")), "Escaped file created"); });
await Test("Corrupt payload is rejected without publishing files", async () =>
{
    var r = await Raw(a); using var client = r.Client; using var tls = r.Tls; await Wire.WriteAsync(tls, new Request("send", "Sender", Manifest: new(new() { new("corrupt.txt", 4, false) })), timeout.Token); Check((await Wire.ReadAsync<Response>(tls, timeout.Token)).Ok, "Not ready"); await tls.WriteAsync(new byte[4], timeout.Token); await tls.WriteAsync(new byte[32], timeout.Token); Check(!(await Wire.ReadAsync<Response>(tls, timeout.Token)).Ok, "Corrupt accepted"); Check(!File.Exists(Path.Combine(destination, "corrupt.txt")), "Corrupt file published");
});
await Test("Cancelled transfer leaves no completed file or staging directory", async () =>
{
    var r = await Raw(a); using (r.Client) using (r.Tls) { await Wire.WriteAsync(r.Tls, new Request("send", "Sender", Manifest: new(new() { new("cancelled.bin", 1024 * 1024, false) })), timeout.Token); Check((await Wire.ReadAsync<Response>(r.Tls, timeout.Token)).Ok, "Not ready"); await r.Tls.WriteAsync(new byte[4096], timeout.Token); }
    for (int i = 0; i < 50 && Directory.EnumerateDirectories(destination, ".fileswapper-*").Any(); i++) await Task.Delay(50);
    Check(!File.Exists(Path.Combine(destination, "cancelled.bin")), "Partial file published"); Check(!Directory.EnumerateDirectories(destination, ".fileswapper-*").Any(), "Stage left behind");
});
await Test("Concurrent receive is rejected while first transfer is active", async () =>
{
    var r = await Raw(a); using (r.Client) using (r.Tls) { await Wire.WriteAsync(r.Tls, new Request("send", "Sender", Manifest: new(new() { new("busy.bin", 100000, false) })), timeout.Token); Check((await Wire.ReadAsync<Response>(r.Tls, timeout.Token)).Ok, "Not ready"); await Reject(() => sender.SendAsync(paired!, batch, timeout.Token)); }
    await Task.Delay(100);
});
await Test("Forgetting peer revokes incoming access", async () => { receiver.Forget(a.Id); var r = await Raw(a); using var client = r.Client; using var tls = r.Tls; await Wire.WriteAsync(tls, new Request("ping", "Sender"), timeout.Token); Check(!(await Wire.ReadAsync<Response>(tls, timeout.Token)).Ok, "Revoked peer accepted"); });
await Test("Pairing PIN locks after five wrong attempts", () => { var window = new PairingWindow(); string pin = window.Open(); for (int i = 0; i < 5; i++) Check(!window.TryUse("000000"), "Wrong code accepted"); Check(!window.TryUse(pin) && !window.IsOpen, "Lockout failed"); return Task.CompletedTask; });
await Test("Public network addresses are not accepted", () => { Check(!Wire.IsLocal(System.Net.IPAddress.Parse("8.8.8.8")), "Public allowed"); Check(Wire.IsLocal(System.Net.IPAddress.Parse("192.168.1.1")), "Private rejected"); return Task.CompletedTask; });
await Test("Move cleanup refuses deletion without delivery confirmation", async () =>
{
    string path = Path.Combine(source, "not-sent.txt"); File.WriteAllText(path, "must remain"); var notSent = SendBatch.Create(new[] { path });
    await Reject(() => MoveCleanup.RemoveConfirmedSourcesAsync(notSent, timeout.Token)); Check(File.Exists(path), "Unconfirmed source deleted");
});
receiver.Trust(new Peer(a.Id, "Sender", "127.0.0.1", sender.Port));
await Test("Explicit move removes verified originals after receipt, including empty folders", async () =>
{
    string moveFolder = Path.Combine(source, "перенос"); Directory.CreateDirectory(Path.Combine(moveFolder, "пустая")); File.WriteAllText(Path.Combine(moveFolder, "файл.txt"), "move me");
    var moving = SendBatch.Create(new[] { moveFolder }); await sender.SendAsync(paired!, moving, timeout.Token);
    Check(File.Exists(Path.Combine(moveFolder, "файл.txt")), "Send alone deleted source");
    var result = await MoveCleanup.RemoveConfirmedSourcesAsync(moving, timeout.Token); Check(result.RemovedFiles == 1 && result.RetainedPaths.Count == 0, "Cleanup retained items: " + string.Join(",", result.RetainedPaths));
    Check(!Directory.Exists(moveFolder), "Source directory remains"); Check(File.ReadAllText(Path.Combine(destination, "перенос", "файл.txt")) == "move me", "Destination lost");
});
await Test("Move cleanup preserves a source changed after delivery, even at the same size", async () =>
{
    string path = Path.Combine(source, "changed.txt"); File.WriteAllText(path, "AAAA"); var moving = SendBatch.Create(new[] { path }); await sender.SendAsync(paired!, moving, timeout.Token);
    File.WriteAllText(path, "BBBB"); var result = await MoveCleanup.RemoveConfirmedSourcesAsync(moving, timeout.Token);
    Check(result.RemovedFiles == 0 && result.RetainedPaths.Contains(path), "Changed source removed"); Check(File.ReadAllText(path) == "BBBB", "Changed file lost"); Check(File.ReadAllText(Path.Combine(destination, "changed.txt")) == "AAAA", "Received content changed");
});
await Test("Move cleanup preserves a locked source and new files in a folder", async () =>
{
    string moveFolder = Path.Combine(source, "locked-folder"); Directory.CreateDirectory(moveFolder); string path = Path.Combine(moveFolder, "locked.txt"); File.WriteAllText(path, "locked");
    var moving = SendBatch.Create(new[] { moveFolder }); await sender.SendAsync(paired!, moving, timeout.Token); File.WriteAllText(Path.Combine(moveFolder, "new.txt"), "new file");
    using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); var result = await MoveCleanup.RemoveConfirmedSourcesAsync(moving, timeout.Token);
    Check(result.RemovedFiles == 0 && result.RetainedPaths.Contains(path), "Locked source removed"); Check(File.Exists(Path.Combine(moveFolder, "new.txt")), "New file removed");
});
await Test("Animation hooks cannot interrupt delivery",async()=>
{
    sender.Started=_=>throw new InvalidOperationException("visual failure");receiver.Started=_=>throw new InvalidOperationException("visual failure");
    try{string path=Path.Combine(source,"safe-animation.txt");File.WriteAllText(path,"visuals never decide file delivery");await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);Check(File.ReadAllText(Path.Combine(destination,"safe-animation.txt"))=="visuals never decide file delivery","Data lost because of effect hook");}
    finally{sender.Started=null;receiver.Started=null;}
});
await Test("Receiver exposes actual committed names locally, without changing the wire receipt",async()=>
{
    var ready=new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);receiver.Received=value=>ready.TrySetResult(value);
    try
    {
        string path=Path.Combine(source,"landing.txt");File.WriteAllText(path,"incoming icon destination");File.WriteAllText(Path.Combine(destination,"landing.txt"),"existing");
        await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);var local=await ready.Task.WaitAsync(timeout.Token);
        Check(local.SavedPaths.Count==1&&local.SavedPaths[0]==Path.Combine(destination,"landing (1).txt"),"Wrong icon landing name");Check(local.SenderId==a.Id,"Wrong animation peer");
        string wire=JsonSerializer.Serialize(local);Check(!wire.Contains("SavedPaths")&&!wire.Contains("SenderId"),"Local visual metadata leaked into protocol");
    }
    finally{receiver.Received=null;}
});
await Test("Disabled outgoing peer is still paired and originals remain",async()=>
{
    string path=Path.Combine(source,"disabled.txt");File.WriteAllText(path,"must not be sent");sender.Trust(paired! with{Enabled=false});
    try{await Reject(()=>sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token));Check(File.Exists(path)&&!File.Exists(Path.Combine(destination,"disabled.txt")),"Disabled destination received data");}
    finally{sender.Trust(paired!);}
});
await Test("Disabling sending does not revoke incoming access",async()=>
{
    string back=Path.Combine(root,"reverse-received");Directory.CreateDirectory(back);sender.ResolveDestination=()=>Task.FromResult(back);
    var reverse=new Peer(a.Id,"Sender","127.0.0.1",sender.Port);receiver.Trust(reverse);sender.Trust(paired! with{Enabled=false});
    try{string path=Path.Combine(source,"reverse.txt");File.WriteAllText(path,"incoming remains allowed");await receiver.SendAsync(reverse,SendBatch.Create(new[]{path}),timeout.Token);Check(File.ReadAllText(Path.Combine(back,"reverse.txt"))=="incoming remains allowed","Incoming incorrectly blocked");}
    finally{sender.Trust(paired!);}
});
await Test("Verified files remain unpublished until receive animation finishes",async()=>
{
    string path=Path.Combine(source,"before-publish.txt");File.WriteAllText(path,"verified staging preview");bool called=false;
    receiver.BeforePublish=async(_,paths)=>{called=true;Check(File.ReadAllText(paths.Single())=="verified staging preview","Missing verified staged content");Check(!File.Exists(Path.Combine(destination,"before-publish.txt")),"File published before effect");await Task.Delay(50);};
    try{await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);Check(called&&File.Exists(Path.Combine(destination,"before-publish.txt")),"Not committed after effect");}finally{receiver.BeforePublish=null;}
});
await Test("Alternative Bluetooth-style stream preserves TLS identity and file checksum",async()=>
{
    var bridge=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);bridge.Start();
    int port=((System.Net.IPEndPoint)bridge.LocalEndpoint).Port;
    var inbound=Task.Run(async()=>{using var socket=await bridge.AcceptTcpClientAsync(timeout.Token);await receiver.AcceptAlternativeAsync(socket.GetStream(),"bt:000000000001");});
    sender.OpenAlternativeStream=async(_,token)=>{var client=new System.Net.Sockets.TcpClient();try{await client.ConnectAsync(System.Net.IPAddress.Loopback,port,token);return client.GetStream();}catch{client.Dispose();throw;}};
    try{string path=Path.Combine(source,"bluetooth-stream.txt");File.WriteAllText(path,"TLS over RFCOMM-shaped stream");await sender.SendAsync(paired! with{Address="bt:000000000002"},SendBatch.Create(new[]{path}),timeout.Token);await inbound.WaitAsync(timeout.Token);Check(File.ReadAllText(Path.Combine(destination,"bluetooth-stream.txt"))=="TLS over RFCOMM-shaped stream","Alternative transport corrupted delivery");}
    finally{sender.OpenAlternativeStream=null;bridge.Stop();}
});
await Test("Field certificates, PINs and revocation are isolated from existing LAN trust",async()=>
{
    using var fa=new Identity(Path.Combine(root,"field-a.pfx"));using var fb=new Identity(Path.Combine(root,"field-b.pfx"));
    string target=Path.Combine(root,"field-destination");Directory.CreateDirectory(target);
    await using var fieldServer=new TransferNode(fb,"Field server",Array.Empty<Peer>(),0){ConfirmPairing=_=>Task.FromResult(true),ResolveDestination=()=>Task.FromResult(target)};
    await using var fieldClient=new TransferNode(fa,"Field client",Array.Empty<Peer>(),0);fieldServer.Start();fieldClient.Start();
    string lanPin=receiver.Pairing.Open(),fieldPin=fieldServer.Pairing.Open();while(fieldPin==lanPin)fieldPin=fieldServer.Pairing.Open();
    var route=new DiscoveredPeer(fb.Id,"Field server","127.0.0.1",fieldServer.Port,DateTime.UtcNow);
    await Reject(()=>fieldClient.PairAsync(route,lanPin,timeout.Token));
    var fieldPeer=await fieldClient.PairAsync(route,fieldPin,timeout.Token);
    string path=Path.Combine(source,"independent-field.txt");File.WriteAllText(path,"isolated profile");await fieldClient.SendAsync(fieldPeer,SendBatch.Create(new[]{path}),timeout.Token);
    fieldServer.Forget(fa.Id);await Reject(()=>fieldClient.SendAsync(fieldPeer,SendBatch.Create(new[]{path}),timeout.Token));
    await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);
    Check(File.Exists(Path.Combine(target,"independent-field.txt"))&&File.Exists(Path.Combine(destination,"independent-field.txt")),"Field revocation interrupted existing LAN route");
});
await Test("Receive animation failure still publishes verified files",async()=>
{
    string path=Path.Combine(source,"failed-preview.txt");File.WriteAllText(path,"safe despite visual failure");receiver.BeforePublish=(_,_)=>throw new InvalidOperationException("preview failure");
    try{await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);Check(File.Exists(Path.Combine(destination,"failed-preview.txt")),"Visual failure interrupted delivery");}finally{receiver.BeforePublish=null;}
});
await Test("Incoming staging stays outside the visible destination",async()=>
{
    string path=Path.Combine(source,"private-cache.txt");File.WriteAllText(path,"private staging");bool called=false;
    receiver.BeforePublish=(_,paths)=>{called=true;string staged=paths.Single();Check(!staged.StartsWith(Path.TrimEndingDirectorySeparator(destination)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Staging still inside destination");Check(File.ReadAllText(staged)=="private staging","Invalid staged file");return Task.CompletedTask;};
    try{await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);Check(called&&File.Exists(Path.Combine(destination,"private-cache.txt")),"Cache delivery failed");}finally{receiver.BeforePublish=null;}
});
await Test("Extended destination selects the same private incoming cache",()=>
{
    string ordinary=IncomingStorage.Root(destination),extended=IncomingStorage.Root(@"\\?\"+destination);
    Check(string.Equals(ordinary,extended,StringComparison.OrdinalIgnoreCase),"Extended path changed staging volume");return Task.CompletedTask;
});
await Test("Incoming status completion cannot interrupt confirmed delivery",async()=>
{
    var ended=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);receiver.IncomingEnded=peer=>{ended.TrySetResult(peer);throw new InvalidOperationException("status UI failure");};
    try{string path=Path.Combine(source,"status-end.txt");File.WriteAllText(path,"safe after status completion");await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);Check(await ended.Task.WaitAsync(timeout.Token)==a.Id,"Wrong completed status peer");Check(File.ReadAllText(Path.Combine(destination,"status-end.txt"))=="safe after status completion","Delivery lost because of status hook");}finally{receiver.IncomingEnded=null;}
});
await Test("Progress and receipt observers cannot abort delivery",async()=>
{
    var observed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);sender.Progress=_=>throw new Exception("sender UI");receiver.Progress=_=>throw new Exception("receiver UI");receiver.Received=_=>{observed.TrySetResult();throw new Exception("receipt UI");};
    try{string path=Path.Combine(source,"observer-safe.bin");File.WriteAllBytes(path,new byte[270000]);await sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);await observed.Task.WaitAsync(timeout.Token);Check(new FileInfo(Path.Combine(destination,"observer-safe.bin")).Length==270000,"Observer lost data");}finally{sender.Progress=null;receiver.Progress=null;receiver.Received=null;}
});
await Test("Manifest preparation honours cancellation",()=>
{
    using var cancelled=new CancellationTokenSource();cancelled.Cancel();try{SendBatch.Create(new[]{source},cancelled.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){}return Task.CompletedTask;
});
await Test("Forgetting an active sender cancels receive and preserves originals",async()=>
{
    string path=Path.Combine(source,"revoked-live.bin");File.WriteAllBytes(path,new byte[4*1024*1024]);var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);receiver.Started=value=>{if(value.Incoming)started.TrySetResult();};
    try{var send=sender.SendAsync(paired!,SendBatch.Create(new[]{path}),timeout.Token);await started.Task.WaitAsync(timeout.Token);receiver.Forget(a.Id);await Reject(()=>send);Check(File.Exists(path)&&!File.Exists(Path.Combine(destination,"revoked-live.bin")),"Revoked transfer published data or removed source");}finally{receiver.Started=null;receiver.Trust(new Peer(a.Id,"Sender","127.0.0.1",sender.Port));}
});
await Test("Committed files still notify receiver when delivery acknowledgement is lost",async()=>
{
    var r=await Raw(a);using var client=r.Client;using var tls=r.Tls;var received=new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    receiver.BeforePublish=async(_,_)=>{client.Client.LingerState=new LingerOption(true,0);client.Dispose();await Task.Delay(80);};receiver.Received=result=>received.TrySetResult(result);
    try{byte[] payload={1,2,3,4};await Wire.WriteAsync(tls,new Request("send","Sender",Manifest:new(new(){new("lost-ack.bin",4,false)})),timeout.Token);Check((await Wire.ReadAsync<Response>(tls,timeout.Token)).Ok,"Not ready");await tls.WriteAsync(payload,timeout.Token);await tls.WriteAsync(SHA256.HashData(payload),timeout.Token);var saved=await received.Task.WaitAsync(TimeSpan.FromSeconds(5));Check(saved.SavedPaths.Count==1&&File.ReadAllBytes(saved.SavedPaths[0]).SequenceEqual(payload),"Missing local receipt after lost acknowledgement");}finally{receiver.BeforePublish=null;receiver.Received=null;}
});
File.WriteAllText(Path.Combine(root, "results.json"), JsonSerializer.Serialize(new { passed, failed, results }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{passed} passed, {failed} failed"); return failed == 0 ? 0 : 1;
