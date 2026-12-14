using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace FileSwapper.Core;

public sealed class Discovery : IAsyncDisposable
{
    public const int DiscoveryPort = 45832;
    record Beacon(string App, int Version, string Id, string Name, int Port, bool Query, bool Paused = false);
    readonly UdpClient udp;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<string, DiscoveredPeer> found = new();
    readonly string id;
    readonly Func<string> name;
    readonly int port;
    readonly int discoveryPort;
    public bool AllowBroadcast {get;set;}=true;
    public Func<string,bool>? AcceptAddress {get;set;}
    public Func<bool> IsPaused { get; set; } = () => false;
    Task? receive, broadcast;
    public Action? Changed { get; set; }
    public Action<string>? Error { get; set; }
    public IReadOnlyList<DiscoveredPeer> Peers => found.Values.Where(p => DateTime.UtcNow - p.Seen < TimeSpan.FromSeconds(14)).OrderBy(p => p.Name).ToList();
    public DiscoveredPeer? Find(string peerId)=>found.TryGetValue(peerId,out var peer)&&DateTime.UtcNow-peer.Seen<TimeSpan.FromSeconds(14)?peer:null;
    void NotifyChanged(){try{Changed?.Invoke();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    void NotifyError(string message){try{Error?.Invoke(message);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    public Discovery(string id, Func<string> name, int port,int discoveryPort=DiscoveryPort)
    {
        this.id = id; this.name = name; this.port = port;this.discoveryPort=discoveryPort;
        udp = new UdpClient(AddressFamily.InterNetwork); udp.Client.ExclusiveAddressUse = false;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort)); udp.EnableBroadcast = true;
    }
    public void Start() { receive = Task.Run(ReceiveAsync); broadcast = Task.Run(BroadcastAsync); }
    byte[] Payload(bool query) => JsonSerializer.SerializeToUtf8Bytes(new Beacon("FileSwapper", 1, id, name(), port, query, IsPaused()));
    public async Task ProbeAsync(string address)
    {
        if(!IPAddress.TryParse(address,out var ip)||!Wire.IsLocal(ip))return;
        await udp.SendAsync(Payload(true),new IPEndPoint(ip,discoveryPort),stop.Token);
    }
    public async Task ScanAsync()
    {
        if(!AllowBroadcast)return;
        var destinations=new HashSet<IPAddress>{IPAddress.Broadcast};
        foreach(var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback))
        {
            try{foreach(var address in ni.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&Wire.IsLocal(a.Address))){byte[] ip=address.Address.GetAddressBytes(),mask=address.IPv4Mask.GetAddressBytes();destinations.Add(new IPAddress(ip.Zip(mask,(b,m)=>(byte)(b|~m)).ToArray()));}}
            catch(NetworkInformationException){/* Adapter changed while enumerating; retry on the next beacon. */}
        }
        byte[] data=Payload(true);foreach(var address in destinations){try{await udp.SendAsync(data,new IPEndPoint(address,discoveryPort),stop.Token);}catch(SocketException ex){NotifyError(ex.Message);}}
    }
    async Task BroadcastAsync()
    {
        try { while (!stop.IsCancellationRequested) { try{await ScanAsync();NotifyChanged();}catch(Exception ex)when(ex is SocketException or NetworkInformationException){if(!stop.IsCancellationRequested)NotifyError(ex.Message);} await Task.Delay(TimeSpan.FromSeconds(3), stop.Token); } }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { if (!stop.IsCancellationRequested) NotifyError(ex.Message); }
    }
    async Task ReceiveAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var packet = await udp.ReceiveAsync(stop.Token);
                if(AcceptAddress!=null&&!AcceptAddress(packet.RemoteEndPoint.Address.ToString()))continue;
                if (packet.Buffer.Length > 2048 || !Wire.IsLocal(packet.RemoteEndPoint.Address)) continue;
                Beacon? beacon; try { beacon = JsonSerializer.Deserialize<Beacon>(packet.Buffer, Wire.Json); } catch (JsonException) { continue; }
                if (beacon == null || beacon.App != "FileSwapper" || beacon.Version != 1 || beacon.Id == id || beacon.Id?.Length != 64 || !beacon.Id.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(beacon.Name) || beacon.Name.Length > 64 || beacon.Port is < 1 or > 65535) continue;
                if (found.Count >= 256 && !found.ContainsKey(beacon.Id)) continue;
                found[beacon.Id] = new(beacon.Id, beacon.Name, packet.RemoteEndPoint.Address.ToString(), beacon.Port, DateTime.UtcNow, beacon.Paused);
                if (beacon.Query) await udp.SendAsync(Payload(false), packet.RemoteEndPoint, stop.Token);
                NotifyChanged();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { if (!stop.IsCancellationRequested) NotifyError(ex.Message); }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); udp.Dispose(); if (receive != null) await receive; if (broadcast != null) await broadcast; stop.Dispose();
    }
}

