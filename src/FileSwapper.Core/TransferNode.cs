using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FileSwapper.Core;

public sealed class TransferNode : IAsyncDisposable
{
    readonly Identity identity;
    readonly TcpListener listener;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<string, Peer> peers = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<int, Task> handlers = new();
    readonly ConcurrentDictionary<string,CancellationTokenSource> receivers=new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim connectionSlots = new(8), incoming = new(1), outgoing = new(1);
    int sequence;
    Task? acceptLoop;
    volatile bool transfersEnabled = true;
    public void SetTransfersEnabled(bool enabled)
    {
        transfersEnabled=enabled;
        if(!enabled) foreach(var receiver in receivers.Values) try { receiver.Cancel(); } catch(ObjectDisposedException) {}
    }
    public Func<Peer,CancellationToken,Task<Stream>>? OpenAlternativeStream { get; set; }
    public string Name { get; set; }
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public PairingWindow Pairing { get; } = new();
    public Func<Peer, Task<bool>> ConfirmPairing { get; set; } = _ => Task.FromResult(false);
    public Func<Task<string>> ResolveDestination { get; set; } = () => Task.FromResult(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
    public Action<Peer>? Paired { get; set; }
    public Action<TransferProgress>? Progress { get; set; }
    public Action<string>? Error { get; set; }
    public Action<TransferResult>? Received { get; set; }
    // Verified staging paths remain private until this bounded visual finishes.
    public Func<string, string[], Task>? BeforePublish { get; set; }
    public Action<TransferStarted>? Started { get; set; }
    public Action<string>? IncomingEnded { get; set; }
    void NotifyStarted(TransferStarted value) { try { Started?.Invoke(value); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); } }
    void NotifyProgress(TransferProgress value){try{Progress?.Invoke(value);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    void NotifyReceived(TransferResult value){try{Received?.Invoke(value);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    void NotifyError(string value){try{Error?.Invoke(value);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    public TransferNode(Identity identity, string name, IEnumerable<Peer> known, int port = 45833)
    {
        this.identity = identity; Name = name; foreach (var peer in known) peers[peer.Id] = peer;
        listener = new TcpListener(IPAddress.Any, port);
    }
    public void Start() { listener.Start(16); acceptLoop = Task.Run(AcceptAsync); }
    public void Trust(Peer peer) => peers[peer.Id] = peer;
    public void Forget(string id){peers.TryRemove(id,out _);if(receivers.TryGetValue(id,out var active))try{active.Cancel();}catch(ObjectDisposedException){}}
    async Task AcceptAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (!Wire.IsLocal(((IPEndPoint)client.Client.RemoteEndPoint!).Address) || !connectionSlots.Wait(0)) { client.Dispose(); continue; }
                client.NoDelay=true;
                int id = Interlocked.Increment(ref sequence);
                var task = HandleAsync(client); handlers[id] = task;
                _ = task.ContinueWith(_ => { handlers.TryRemove(id, out var ignored); connectionSlots.Release(); }, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (stop.IsCancellationRequested || ex is SocketException) { if (!stop.IsCancellationRequested) NotifyError(ex.Message); }
    }
    public async Task AcceptAlternativeAsync(Stream stream,string address)
    {
        if(stop.IsCancellationRequested||!address.StartsWith("bt:",StringComparison.Ordinal)||!connectionSlots.Wait(0)){stream.Dispose();return;}
        int id=Interlocked.Increment(ref sequence);var task=HandleStreamAsync(stream,address);handlers[id]=task;
        try{await task;}finally{handlers.TryRemove(id,out _);connectionSlots.Release();}
    }
    async Task HandleAsync(TcpClient client)
    {
        using(client)await HandleStreamAsync(client.GetStream(),((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString());
    }
    async Task HandleStreamAsync(Stream stream,string address)
    {
        using (stream)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var tls = new SslStream(stream, false, (_, certificate, _, _) => certificate != null);
            string? authorizedId = null;
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = identity.Certificate, ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, timeout.Token);
                if (tls.RemoteCertificate == null) return;
                string remoteId = Identity.Fingerprint(tls.RemoteCertificate);
                var request = await Wire.ReadAsync<Request>(tls, timeout.Token);
                if (request.Operation == "pair")
                {
                    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64 || !Pairing.TryUse(request.Code)) { await Wire.WriteAsync(tls, new Response(false, "Код неверен, истёк или приём привязки выключен."), timeout.Token); return; }
                    var peer = new Peer(remoteId, request.Name, address, 45833);
                    if (!await ConfirmPairing(peer).WaitAsync(timeout.Token)) { await Wire.WriteAsync(tls, new Response(false, "Привязка отклонена на другом компьютере."), timeout.Token); return; }
                    peers[remoteId] = peer; Paired?.Invoke(peer);
                    await Wire.WriteAsync(tls, new Response(true, Name), timeout.Token); return;
                }
                if (!peers.TryGetValue(remoteId, out var known)) { await Wire.WriteAsync(tls, new Response(false, "Компьютер не привязан."), timeout.Token); return; }
                if (request.Operation == "ping") { await Wire.WriteAsync(tls, new Response(true, Name), timeout.Token); return; }
                if (request.Operation != "send" || request.Manifest == null) { await Wire.WriteAsync(tls, new Response(false, "Неизвестная операция."), timeout.Token); return; }
                if (!transfersEnabled) { await Wire.WriteAsync(tls, new Response(false, "Приём и передача на этом компьютере выключены."), timeout.Token); return; }
                if (!incoming.Wait(0)) { await Wire.WriteAsync(tls, new Response(false, "На компьютере уже идёт приём. Попробуйте позже."), timeout.Token); return; }
                authorizedId = remoteId;receivers[remoteId]=timeout;
                try
                {
                    if(!transfersEnabled) throw new IOException("Приём выключен.");
                    long total = FileSafety.Validate(request.Manifest);
                    string destination = System.IO.Path.GetFullPath(await ResolveDestination().WaitAsync(timeout.Token));
                    if (!System.IO.Directory.Exists(destination)) throw new IOException("Папка приёма недоступна.");
                    FileSafety.EnsureNoLinks(destination);
                    DestinationStorage.EnsureCapacity(destination, total);
                    string stage = IncomingStorage.Create(destination,total);
                    System.IO.Directory.CreateDirectory(stage);
                    File.SetAttributes(stage, File.GetAttributes(stage) | FileAttributes.Hidden);
                    byte[]? rented=null;
                    try
                    {
                        NotifyStarted(new(remoteId, known.Name, true, destination, request.Manifest.Entries.Where(e => !e.Path.Contains('/')).ToArray()));
                        await Wire.WriteAsync(tls, new Response(true, "ready"), timeout.Token);
                        long done = 0; byte[] buffer = rented=ArrayPool<byte>.Shared.Rent(128*1024); long lastProgress=Environment.TickCount64-100,nextTimeoutRefresh=0;
                        foreach (var entry in request.Manifest.Entries.OrderBy(e => e.Path.Count(c => c == '/')))
                            if (entry.Directory) System.IO.Directory.CreateDirectory(FileSafety.PathInside(stage, entry.Path));
                        // File payload order follows the manifest, never the sorted directory order.
                        foreach (var entry in request.Manifest.Entries.Where(e => !e.Directory))
                        {
                            if (!peers.ContainsKey(remoteId)) throw new IOException("Компьютер отвязан.");
                            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                            await using (var output = new FileStream(FileSafety.PathInside(stage, entry.Path), FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous|FileOptions.SequentialScan))
                            {
                                long remaining = entry.Length;
                                while (remaining > 0)
                                {
                                    if(!peers.ContainsKey(remoteId))throw new IOException("Компьютер отвязан.");
                                    if(Environment.TickCount64>=nextTimeoutRefresh){timeout.CancelAfter(TimeSpan.FromSeconds(30));nextTimeoutRefresh=Environment.TickCount64+1000;}
                                    int read = await tls.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), timeout.Token);
                                    if (read == 0) throw new EndOfStreamException("Соединение прервано.");
                                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token); hash.AppendData(buffer, 0, read);
                                    remaining -= read; done += read;
                                    if (Environment.TickCount64 - lastProgress >= 100) { NotifyProgress(new(remoteId, known.Name, true, done, total, entry.Path, destination)); lastProgress = Environment.TickCount64; }
                                }
                            }
                            var digest = new byte[32]; timeout.CancelAfter(TimeSpan.FromSeconds(30)); await tls.ReadExactlyAsync(digest, timeout.Token);
                            if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), digest)) throw new IOException("Контрольная сумма файла не совпала.");
                        }
                        if (!peers.ContainsKey(remoteId)) throw new IOException("Компьютер отвязан.");
                        FileSafety.EnsureNoLinks(destination);
                        if (BeforePublish != null)
                        {
                            try { await BeforePublish(remoteId, request.Manifest.Entries.Where(e => !e.Path.Contains('/')).Select(e => FileSafety.PathInside(stage, e.Path)).ToArray()).WaitAsync(TimeSpan.FromSeconds(8), timeout.Token); }
                            catch (Exception ex) when (ex is not OperationCanceledException) { /* Visual failure must not prevent delivery. */ }
                            timeout.Token.ThrowIfCancellationRequested();
                            if (!peers.ContainsKey(remoteId)) throw new IOException("Компьютер отвязан.");
                        }
                        var committed = new List<string>();
                        try
                        {
                            foreach (var root in request.Manifest.Entries.Where(e => !e.Path.Contains('/'))) committed.Add(FileSafety.CommitRoot(FileSafety.PathInside(stage, root.Path), destination));
                        }
                        catch
                        {
                            // Roll back only items created by this batch; never touch pre-existing data.
                            foreach (var path in committed) { string back = System.IO.Path.Combine(stage, System.IO.Path.GetFileName(path)); if (System.IO.Directory.Exists(path)) System.IO.Directory.Move(path, back); else File.Move(path, back); }
                            throw;
                        }
                        var result = new TransferResult(destination, request.Manifest.Entries.Count(e => !e.Directory), total) { SavedPaths = committed.ToArray(), SenderId = remoteId };
                        NotifyProgress(new(remoteId, known.Name, true, total, total, "Готово", destination));
                        // Published files belong to the receiver even if the acknowledgement is lost.
                        try { await Wire.WriteAsync(tls, new Response(true, "complete", result), timeout.Token); }
                        finally { NotifyReceived(result); }
                    }
                    finally { if(rented!=null)ArrayPool<byte>.Shared.Return(rented);try { if (System.IO.Directory.Exists(stage)) System.IO.Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                }
                finally { try { IncomingEnded?.Invoke(remoteId); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); } receivers.TryRemove(remoteId,out _);incoming.Release(); }
            }
            catch (Exception ex)
            {
                try { using var errorTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)); await Wire.WriteAsync(tls, new Response(false, ex is OperationCanceledException ? "Соединение отменено или истекло время ожидания." : ex.Message), errorTimeout.Token); } catch { }
                if (authorizedId != null && !stop.IsCancellationRequested) NotifyError("Приём: " + ex.Message);
            }
        }
    }
    async Task<(IDisposable Client, SslStream Tls)> ConnectAsync(Peer peer, CancellationToken token)
    {
        IDisposable? owner=null;SslStream? tls=null;
        try
        {
            Stream stream;
            if(peer.Address.StartsWith("bt:",StringComparison.Ordinal))
            {
                if(OpenAlternativeStream==null)throw new IOException("Bluetooth-транспорт выключен.");
                stream=await OpenAlternativeStream(peer,token);owner=stream;
            }
            else
            {
                if (!IPAddress.TryParse(peer.Address, out var ip) || !Wire.IsLocal(ip)) throw new IOException("Разрешены только адреса локальной сети.");
                var client=new TcpClient{NoDelay=true};owner=client;await client.ConnectAsync(ip,peer.Port,token);stream=client.GetStream();
            }
            tls=new SslStream(stream,false,(_,certificate,_,_)=>certificate!=null&&Identity.Fingerprint(certificate).Equals(peer.Id,StringComparison.OrdinalIgnoreCase));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="FileSwapper",ClientCertificates=new X509CertificateCollection{identity.Certificate},EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,CertificateRevocationCheckMode=X509RevocationMode.NoCheck},token);
            return(owner,tls);
        }
        catch{tls?.Dispose();owner?.Dispose();throw;}
    }
    public async Task<Peer> PairAsync(DiscoveredPeer discovered, string code, CancellationToken token)
    {
        var peer = new Peer(discovered.Id, discovered.Name, discovered.Address, discovered.Port);
        var connection = await ConnectAsync(peer, token);
        using var client = connection.Client; using var tls = connection.Tls;
        await Wire.WriteAsync(tls, new Request("pair", Name, code), token);
        var response = await Wire.ReadAsync<Response>(tls, token);
        if (!response.Ok) throw new IOException(response.Message);
        peer = peer with { Name = response.Message }; peers[peer.Id] = peer; Paired?.Invoke(peer); return peer;
    }
    public async Task<TransferResult> SendAsync(Peer peer, SendBatch batch, CancellationToken token)
    {
        if (!peers.TryGetValue(peer.Id,out var authorized)) throw new IOException("Сначала привяжите компьютер.");
        if (!authorized.Enabled || !peer.Enabled) throw new IOException("Передача на этот компьютер выключена.");
        if (!await outgoing.WaitAsync(0, token)) throw new IOException("Дождитесь завершения текущей отправки.");
        byte[]? rented=null;
        try
        {
            batch.DeliveryConfirmed = false; batch.Digests.Clear();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var connection = await ConnectAsync(peer, timeout.Token); using var client = connection.Client; using var tls = connection.Tls;
            long total = FileSafety.Validate(batch.Manifest), done = 0;
            await Wire.WriteAsync(tls, new Request("send", Name, Manifest: batch.Manifest), timeout.Token);
            var ready = await Wire.ReadAsync<Response>(tls, timeout.Token); if (!ready.Ok) throw new IOException(ready.Message);
            NotifyStarted(new(peer.Id, peer.Name, false, null, batch.Manifest.Entries.Where(e => !e.Path.Contains('/')).ToArray()));
            byte[] buffer = rented=ArrayPool<byte>.Shared.Rent(128*1024); long lastProgress=Environment.TickCount64-100,nextTimeoutRefresh=0;
            foreach (var entry in batch.Manifest.Entries.Where(e => !e.Directory))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var source = new FileStream(batch.Sources[entry.Path], FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.Asynchronous|FileOptions.SequentialScan);
                if (source.Length != entry.Length) throw new IOException("Размер файла изменился: " + entry.Path);
                long remaining = entry.Length;
                while (remaining > 0)
                {
                    if (!peers.TryGetValue(peer.Id,out var livePeer) || !livePeer.Enabled) throw new IOException("Компьютер отвязан или передача на него выключена.");
                    if(Environment.TickCount64>=nextTimeoutRefresh){timeout.CancelAfter(TimeSpan.FromSeconds(30));nextTimeoutRefresh=Environment.TickCount64+1000;} int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), timeout.Token);
                    if (read == 0) throw new EndOfStreamException("Файл изменился во время передачи.");
                    await tls.WriteAsync(buffer.AsMemory(0, read), timeout.Token); hash.AppendData(buffer, 0, read); remaining -= read; done += read;
                    if (Environment.TickCount64 - lastProgress >= 100) { NotifyProgress(new(peer.Id, peer.Name, false, done, total, entry.Path)); lastProgress = Environment.TickCount64; }
                }
                byte[] digest = hash.GetHashAndReset(); batch.Digests[entry.Path] = digest;
                await tls.WriteAsync(digest, timeout.Token);
            }
            timeout.CancelAfter(TimeSpan.FromMinutes(2)); await tls.FlushAsync(timeout.Token);
            var completed = await Wire.ReadAsync<Response>(tls, timeout.Token);
            if (!completed.Ok) throw new IOException(completed.Message);
            NotifyProgress(new(peer.Id, peer.Name, false, total, total, "Готово"));
            var result = completed.Result ?? throw new IOException("Нет подтверждения доставки.");
            batch.DeliveryConfirmed = true;
            return result;
        }
        finally { if(rented!=null)ArrayPool<byte>.Shared.Return(rented);outgoing.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop();
        if (acceptLoop != null) await acceptLoop;
        await Task.WhenAll(handlers.Values.ToArray()); stop.Dispose();
    }
}
