using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using FileSwapper.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
namespace FileSwapper;
public sealed class BluetoothMode:IDisposable
{
    static readonly RfcommServiceId ServiceId=RfcommServiceId.FromUuid(new Guid("fd105ba0-0ee2-4413-a518-12ea7791d044"));
    readonly App app;readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    readonly Dictionary<string,DiscoveredPeer> peers=new();readonly List<Stream> active=new();
    readonly Dictionary<string,DeviceInformation> candidates=new();
    DeviceWatcher? watcher;bool pairing;
    public IReadOnlyList<DirectCandidate> Candidates=>candidates.Values.Select(d=>new DirectCandidate(d.Id,string.IsNullOrWhiteSpace(d.Name)?"Bluetooth-устройство":d.Name)).ToArray();
    RfcommServiceProvider? provider;StreamSocketListener? listener;CancellationTokenSource? stop;bool scanning,disposed;
    public string Status{get;private set;}="Bluetooth выключен";
    public event Action? Changed;
    public IReadOnlyList<DiscoveredPeer> Peers=>peers.Values.Where(p=>DateTime.UtcNow-p.Seen<TimeSpan.FromSeconds(40)).ToArray();
    public BluetoothMode(App app){this.app=app;timer.Tick+=async(_,_)=>await ScanAsync();}
    void Report(string status){Status=status;Changed?.Invoke();App.Log("Bluetooth: "+status);}
    public async Task SetEnabledAsync(bool value)
    {
        Stop();if(!value||disposed)return;var session=stop=new CancellationTokenSource();var token=session.Token;
        try
        {
            var created=await RfcommServiceProvider.CreateAsync(ServiceId).AsTask(token);
            if(stop!=session)return;provider=created;
            if(provider==null)throw new IOException("Адаптер не поддерживает RFCOMM-сервер.");
            listener=new StreamSocketListener();listener.ConnectionReceived+=Received;
            await listener.BindServiceNameAsync(ServiceId.AsString(),SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication).AsTask(token);
            if(stop!=session)return;
            using var writer=new DataWriter();writer.WriteByte(0x25);string identity=app.FieldIdentity.Id+"|"+app.Settings.Name;byte[] data=System.Text.Encoding.UTF8.GetBytes(identity);if(data.Length>250)data=System.Text.Encoding.UTF8.GetBytes(app.FieldIdentity.Id+"|File Swapper");writer.WriteByte((byte)data.Length);writer.WriteBytes(data);provider.SdpRawAttributes[0x0300]=writer.DetachBuffer();
            if(stop!=session)return;provider.StartAdvertising(listener,true);Report("Bluetooth: поиск устройств");StartWatcher();timer.Start();await ScanAsync();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(stop==session){Stop();Report("Bluetooth недоступен: "+ex.Message);}}
    }
    void StartWatcher()
    {
        watcher=DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(false),null,DeviceInformationKind.AssociationEndpoint);
        watcher.Added+=Added;watcher.Updated+=Updated;watcher.Removed+=Removed;watcher.Start();
    }
    void Added(DeviceWatcher sender,DeviceInformation info)=>app.Dispatcher.BeginInvoke(()=>{if(sender==watcher&&candidates.Count<64){candidates[info.Id]=info;Changed?.Invoke();}});
    void Updated(DeviceWatcher sender,DeviceInformationUpdate update)=>app.Dispatcher.BeginInvoke(()=>{if(sender==watcher&&candidates.TryGetValue(update.Id,out var info)){info.Update(update);Changed?.Invoke();}});
    void Removed(DeviceWatcher sender,DeviceInformationUpdate update)=>app.Dispatcher.BeginInvoke(()=>{if(sender==watcher){candidates.Remove(update.Id);Changed?.Invoke();}});
    public async Task PairDeviceAsync(string id)
    {
        if(pairing||stop==null||!candidates.TryGetValue(id,out var info))return;
        pairing=true;using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try{using var hold=app.Panel.HoldOpen();Report("Bluetooth: сопряжение с «"+info.Name+"»");await DevicePairingDialog.PairAsync(app,info,timeout.Token);candidates.Remove(id);Report("Bluetooth: сопряжение выполнено · поиск File Swapper");await ScanAsync();}
        catch(OperationCanceledException){Report("Bluetooth: сопряжение отменено");}catch(Exception ex){Report("Bluetooth: "+ex.Message);}finally{pairing=false;Changed?.Invoke();}
    }
    async void Received(StreamSocketListener sender,StreamSocketListenerConnectionReceivedEventArgs args)
    {
        Stream? stream=null;
        try
        {
            if(sender!=listener||stop==null){args.Socket.Dispose();return;}
            stream=new SocketStream(args.Socket);lock(active)active.Add(stream);
            await app.FieldNode.AcceptAlternativeAsync(stream,"bt:"+args.Socket.Information.RemoteAddress.CanonicalName);
        }
        catch(Exception ex){App.Log("Bluetooth-приём: "+ex.Message);stream?.Dispose();}
        finally{if(stream!=null)lock(active)active.Remove(stream);}
    }
    public async Task ScanAsync()
    {
        if(scanning||stop==null)return;scanning=true;var session=stop;var token=session.Token;
        try
        {
            var devices=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true)).AsTask(token);
            foreach(var info in devices.Take(16))
            {
                token.ThrowIfCancellationRequested();
                using var lookup=CancellationTokenSource.CreateLinkedTokenSource(token);lookup.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    using var device=await BluetoothDevice.FromIdAsync(info.Id).AsTask(lookup.Token);if(device==null)continue;
                    var services=await device.GetRfcommServicesForIdAsync(ServiceId,BluetoothCacheMode.Uncached).AsTask(lookup.Token);
                    foreach(var service in services.Services)
                    using(service)
                    {
                        var attributes=await service.GetSdpRawAttributesAsync(BluetoothCacheMode.Uncached).AsTask(lookup.Token);if(!attributes.TryGetValue(0x0300,out var buffer))continue;
                        using var reader=DataReader.FromBuffer(buffer);if(reader.UnconsumedBufferLength<2||reader.ReadByte()!=0x25)continue;uint length=reader.ReadByte();if(reader.UnconsumedBufferLength<length)continue;string text=reader.ReadString(length);var parts=text.Split('|',2);
                        if(parts.Length!=2||parts[0].Length!=64||!parts[0].All(Uri.IsHexDigit)||parts[0]==app.FieldIdentity.Id)continue;
                        if(stop!=session)return;peers[parts[0]]=new(parts[0],parts[1].Length>64?parts[1][..64]:parts[1],"bt:"+device.BluetoothAddress.ToString("X12"),1,DateTime.UtcNow);
                    }
                }
                catch(OperationCanceledException)when(!token.IsCancellationRequested){App.Log("Bluetooth: SDP lookup timed out for "+info.Name);}
                catch(OperationCanceledException){throw;}catch(Exception ex){App.Log("Bluetooth-поиск устройства: "+ex.Message);}
            }
            if(stop==session){foreach(string key in peers.Where(p=>DateTime.UtcNow-p.Value.Seen>TimeSpan.FromSeconds(40)).Select(p=>p.Key).ToArray())peers.Remove(key);Report("Bluetooth: "+Peers.Count+" ПК с File Swapper");}
        }
        catch(OperationCanceledException){}catch(Exception ex){if(stop==session)Report("Bluetooth: "+ex.Message);}finally{scanning=false;}
    }
    public async Task<Stream> OpenAsync(Peer peer,CancellationToken token)
    {
        if(stop==null||!ulong.TryParse(peer.Address.AsSpan(3),System.Globalization.NumberStyles.HexNumber,null,out var address))throw new IOException("Bluetooth-канал недоступен.");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);linked.CancelAfter(TimeSpan.FromSeconds(40));
        using var device=await BluetoothDevice.FromBluetoothAddressAsync(address).AsTask(linked.Token)??throw new IOException("Bluetooth-ПК не найден.");
        var services=await device.GetRfcommServicesForIdAsync(ServiceId,BluetoothCacheMode.Uncached).AsTask(linked.Token);var service=services.Services.FirstOrDefault()??throw new IOException("На Bluetooth-ПК не запущен автономный File Swapper 1.1.");
        using(service)
        {
            var socket=new StreamSocket();try{await socket.ConnectAsync(service.ConnectionHostName,service.ConnectionServiceName,SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication).AsTask(linked.Token);return new SocketStream(socket);}catch{socket.Dispose();throw;}
        }
    }
    void Stop()
    {
        if(watcher!=null){watcher.Added-=Added;watcher.Updated-=Updated;watcher.Removed-=Removed;try{if(watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)watcher.Stop();}catch{}watcher=null;}candidates.Clear();
        timer.Stop();stop?.Cancel();stop?.Dispose();stop=null;
        try{provider?.StopAdvertising();}catch{}provider=null;
        if(listener!=null){listener.ConnectionReceived-=Received;listener.Dispose();listener=null;}
        lock(active){foreach(var stream in active.ToArray())stream.Dispose();active.Clear();}peers.Clear();Status="Bluetooth выключен";Changed?.Invoke();
    }
    public void Dispose(){if(disposed)return;disposed=true;Stop();}
    sealed class SocketStream:Stream
    {
        readonly StreamSocket socket;readonly Stream input,output;
        public SocketStream(StreamSocket socket){this.socket=socket;input=socket.InputStream.AsStreamForRead();output=socket.OutputStream.AsStreamForWrite();}
        public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override int Read(byte[] b,int o,int c)=>input.Read(b,o,c);public override void Write(byte[] b,int o,int c)=>output.Write(b,o,c);
        public override Task<int> ReadAsync(byte[] b,int o,int c,CancellationToken t)=>input.ReadAsync(b,o,c,t);public override Task WriteAsync(byte[] b,int o,int c,CancellationToken t)=>output.WriteAsync(b,o,c,t);
        public override ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken t=default)=>input.ReadAsync(b,t);public override ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken t=default)=>output.WriteAsync(b,t);
        public override void Flush()=>output.Flush();public override Task FlushAsync(CancellationToken t)=>output.FlushAsync(t);public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long l)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing){try{input.Dispose();}finally{try{output.Dispose();}finally{socket.Dispose();}}}base.Dispose(disposing);}
    }
}
