using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Devices.WiFiDirect;

namespace FileSwapper;
public sealed record DirectCandidate(string Id,string Name);
public sealed class AutonomousMode:IDisposable
{
    readonly App app;
    readonly Dictionary<string,DeviceInformation> found=new();
    readonly Dictionary<string,WiFiDirectDevice> links=new();
    readonly Dictionary<string,string> addresses=new();
    readonly Dictionary<string,DateTime> retry=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(3)};
    WiFiDirectAdvertisementPublisher? publisher;WiFiDirectConnectionListener? listener;DeviceWatcher? watcher;
    CancellationTokenSource? lifetime;bool connecting,disposed;
    string[] addressSnapshot=Array.Empty<string>();
    public static bool CanReconnect(bool systemPaired,bool remembered,bool fieldBound)=>remembered&&(systemPaired||fieldBound);
    public static string EndpointKey(string id)
    {
        const string pending="_PendingRequest";
        return (id.EndsWith(pending,StringComparison.OrdinalIgnoreCase)?id[..^pending.Length]:id).ToUpperInvariant();
    }
    public bool HasAddress(string address)=>Array.IndexOf(Volatile.Read(ref addressSnapshot),address)>=0;
    public string Status {get;private set;}="Автономный режим выключен";
    public bool Enabled=>lifetime!=null;
    public bool IsConnecting=>connecting;
    public IReadOnlyList<DirectCandidate> Candidates=>found.Values.Where(d=>!links.ContainsKey(EndpointKey(d.Id))).OrderBy(d=>d.Name).Select(d=>new DirectCandidate(d.Id,string.IsNullOrWhiteSpace(d.Name)?"Устройство Wi-Fi Direct":d.Name)).ToArray();
    public event Action? Changed;
    public AutonomousMode(App app){this.app=app;timer.Tick+=async(_,_)=>await TickAsync();}
    void Ui(Action action)=>app.Dispatcher.BeginInvoke(()=>{if(!disposed)action();});
    void SetStatus(string value){Status=value;App.Log("Wi-Fi Direct: "+value);Changed?.Invoke();}
    public void SetEnabled(bool enabled)
    {
        Stop();if(!enabled||disposed)return;
        lifetime=new CancellationTokenSource();
        try
        {
            publisher=new WiFiDirectAdvertisementPublisher();
            publisher.Advertisement.ListenStateDiscoverability=WiFiDirectAdvertisementListenStateDiscoverability.Intensive;
            publisher.Advertisement.IsAutonomousGroupOwnerEnabled=false;
            publisher.Advertisement.SupportedConfigurationMethods.Clear();
            publisher.Advertisement.SupportedConfigurationMethods.Add(WiFiDirectConfigurationMethod.PushButton);
            publisher.Advertisement.SupportedConfigurationMethods.Add(WiFiDirectConfigurationMethod.DisplayPin);
            publisher.StatusChanged+=PublisherStatus;
            listener=new WiFiDirectConnectionListener();listener.ConnectionRequested+=Requested;
            SetStatus("Поиск Wi-Fi Direct");StartDiscovery();publisher.Start();timer.Start();
        }
        catch(Exception ex){Stop();SetStatus("Wi-Fi Direct недоступен: "+ex.Message);}
    }
    void PublisherStatus(WiFiDirectAdvertisementPublisher sender,WiFiDirectAdvertisementPublisherStatusChangedEventArgs e)=>Ui(()=>
    {
        if(sender!=publisher)return;
        if(e.Status==WiFiDirectAdvertisementPublisherStatus.Aborted)SetStatus("Wi-Fi Direct: "+e.Error+". Проверьте адаптер и драйвер Wi-Fi.");
        else if(e.Status==WiFiDirectAdvertisementPublisherStatus.Started)SetStatus("Wi-Fi Direct: поиск устройств");
    });
    void StopDiscovery()
    {
        var old=watcher;watcher=null;if(old==null)return;
        old.Added-=Added;old.Updated-=Updated;old.Removed-=Removed;old.Stopped-=WatcherStopped;old.EnumerationCompleted-=ScanCompleted;
        try{if(old.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)old.Stop();}catch(Exception ex){App.Log("Wi-Fi Direct: stop discovery: "+ex.Message);}
    }
    void StartDiscovery()
    {
        StopDiscovery();
        watcher=DeviceInformation.CreateWatcher(WiFiDirectDevice.GetDeviceSelector(WiFiDirectDeviceSelectorType.AssociationEndpoint),null,DeviceInformationKind.AssociationEndpoint);
        watcher.Added+=Added;watcher.Updated+=Updated;watcher.Removed+=Removed;watcher.Stopped+=WatcherStopped;watcher.EnumerationCompleted+=ScanCompleted;
        watcher.Start();
    }
    public void Scan()
    {
        if(!Enabled||disposed){SetStatus("Включите автономный режим для поиска Wi-Fi Direct.");return;}
        if(connecting){SetStatus("Wi-Fi Direct: дождитесь завершения подключения.");return;}
        try{found.Clear();SetStatus("Wi-Fi Direct: новый поиск…");StartDiscovery();}
        catch(Exception ex){SetStatus("Wi-Fi Direct: поиск не запущен: "+ex.Message);}
    }
    void ScanCompleted(DeviceWatcher sender,object args)=>Ui(()=>
    {
        if(sender!=watcher||!Enabled)return;
        App.Log("Wi-Fi Direct: enumeration complete, devices="+found.Count+", watcher="+sender.Status);
        if(!connecting)SetStatus("Wi-Fi Direct: найдено устройств — "+Candidates.Count+". Поиск продолжает отслеживать изменения.");
    });
    void Added(DeviceWatcher sender,DeviceInformation info)=>Ui(()=>{if(sender!=watcher||found.Count>=64)return;found[info.Id]=info;Changed?.Invoke();});
    void Updated(DeviceWatcher sender,DeviceInformationUpdate update)=>Ui(()=>{if(sender==watcher&&found.TryGetValue(update.Id,out var info)){info.Update(update);Changed?.Invoke();}});
    void Removed(DeviceWatcher sender,DeviceInformationUpdate update)=>Ui(()=>{if(sender==watcher){found.Remove(update.Id);Changed?.Invoke();}});
    void WatcherStopped(DeviceWatcher sender,object args)=>Ui(()=>{if(sender==watcher&&Enabled)SetStatus("Поиск Wi-Fi Direct остановлен. Выключите и включите автономный режим.");});
    void Requested(WiFiDirectConnectionListener sender,WiFiDirectConnectionRequestedEventArgs args)
    {
        var request=args.GetConnectionRequest();
        app.Dispatcher.BeginInvoke(new Action(async()=>{using(request){if(!disposed&&sender==listener)await ConnectAsync(request.DeviceInformation,true);}}));
    }
    public async Task ConnectAsync(string id){if(found.TryGetValue(id,out var info))await ConnectAsync(info,false);}
    public static WiFiDirectConnectionParameters ConnectionParameters()
    {
        // Physical Deck test: Windows GO + a Linux PBC client completes WPS.
        var value=new WiFiDirectConnectionParameters{GroupOwnerIntent=14,PreferredPairingProcedure=WiFiDirectPairingProcedure.GroupOwnerNegotiation};
        value.PreferenceOrderedConfigurationMethods.Add(WiFiDirectConfigurationMethod.PushButton);
        value.PreferenceOrderedConfigurationMethods.Add(WiFiDirectConfigurationMethod.DisplayPin);
        return value;
    }
    async Task ConnectAsync(DeviceInformation info,bool incoming)
    {
        if(connecting||lifetime==null||links.ContainsKey(EndpointKey(info.Id)))return;
        connecting=true;var session=lifetime;using var timeout=CancellationTokenSource.CreateLinkedTokenSource(session.Token);timeout.CancelAfter(TimeSpan.FromSeconds(75));var token=timeout.Token;string peerKey=EndpointKey(info.Id);bool remembered=app.Settings.DirectDevices.Any(id=>EndpointKey(id)==peerKey);
        try
        {
            using var hold=app.Panel.HoldOpen();
            if(incoming&&!remembered&&info.Pairing.IsPaired)
            {
                app.ShowPanel();if(MessageBox.Show(app.Panel,"Создать прямое Wi-Fi-соединение с «"+info.Name+"»?\nПередача файлов отдельно защищена кодом привязки File Swapper.","Автономный режим",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            }
            SetStatus("Wi-Fi Direct: подключение к «"+info.Name+"»…");
            var parameters=ConnectionParameters();
            App.Log("Wi-Fi Direct: incoming="+incoming+", GO intent="+parameters.GroupOwnerIntent+", paired="+info.Pairing.IsPaired+", peer="+info.Name);
            if(!info.Pairing.IsPaired)
            {
                await DevicePairingDialog.PairAsync(app,info,token,parameters,DevicePairingKinds.ConfirmOnly|DevicePairingKinds.DisplayPin|DevicePairingKinds.ProvidePin,allowRememberedConfirmation:remembered&&app.Settings.FieldPeers.Count>0);

            }
            token.ThrowIfCancellationRequested();
            // Microsoft requires this call on the UI thread.
            var device=await WiFiDirectDevice.FromIdAsync(info.Id,parameters).AsTask(token);
            if(device==null)throw new InvalidOperationException("Драйвер не создал прямое соединение.");
            if(lifetime!=session){device.Dispose();return;}
            var endpoint=device.GetConnectionEndpointPairs().Select(p=>p.RemoteHostName.CanonicalName).FirstOrDefault(ip=>IPAddress.TryParse(ip,out var address)&&address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&FileSwapper.Core.Wire.IsLocal(address));
            if(endpoint==null){device.Dispose();throw new InvalidOperationException("У прямого соединения нет локального IPv4-адреса.");}
            links[EndpointKey(info.Id)]=device;addresses[EndpointKey(info.Id)]=endpoint;Volatile.Write(ref addressSnapshot,addresses.Values.ToArray());device.ConnectionStatusChanged+=Disconnected;
            app.Settings.DirectDevices.RemoveAll(id=>EndpointKey(id)==peerKey);app.Settings.DirectDevices.Add(peerKey);app.Settings.Save();
            SetStatus("Wi-Fi Direct подключён · поиск File Swapper");await ProbeAsync(endpoint);
        }
        catch(OperationCanceledException){if(lifetime==session&&!session.IsCancellationRequested)SetStatus("Wi-Fi Direct: время подключения истекло. На Deck проверьте Wi-Fi backend; повторите поиск.");}
        catch(Exception ex){if(lifetime==session)SetStatus("Wi-Fi Direct: "+ex.Message);}
        finally{retry[peerKey]=DateTime.UtcNow.AddSeconds(30);connecting=false;Changed?.Invoke();}
    }
    void Disconnected(WiFiDirectDevice device,object args)=>Ui(()=>
    {
        if(device.ConnectionStatus!=WiFiDirectConnectionStatus.Disconnected)return;
        var item=links.FirstOrDefault(p=>p.Value==device);if(item.Key==null)return;
        links.Remove(item.Key);addresses.Remove(item.Key);Volatile.Write(ref addressSnapshot,addresses.Values.ToArray());device.ConnectionStatusChanged-=Disconnected;device.Dispose();SetStatus("Прямое соединение потеряно · повторный поиск");
    });
    async Task ProbeAsync(string ip){try{if(app.FieldDiscovery!=null)await app.FieldDiscovery.ProbeAsync(ip);}catch(Exception ex){App.Log("Прямой поиск: "+ex.Message);}}
    async Task TickAsync()
    {
        if(lifetime==null)return;
        foreach(string ip in addresses.Values.ToArray())await ProbeAsync(ip);
        // Linux may report each new non-persistent group as unpaired. Reconnect
        // only an explicitly approved endpoint; file trust remains separate.
        if(connecting||app.Settings.FieldPeers.Any(p=>app.OnlinePeer(p.Id,true)!=null))return;
        var known=found.Values.FirstOrDefault(d=>CanReconnect(d.Pairing.IsPaired,app.Settings.DirectDevices.Any(id=>EndpointKey(id)==EndpointKey(d.Id)),app.Settings.FieldPeers.Count>0)&&!links.ContainsKey(EndpointKey(d.Id))&&(!retry.TryGetValue(EndpointKey(d.Id),out var after)||DateTime.UtcNow>=after));
        if(known!=null)await ConnectAsync(known,false);
    }
    void Stop()
    {
        timer.Stop();lifetime?.Cancel();lifetime?.Dispose();lifetime=null;
        StopDiscovery();
        if(listener!=null){listener.ConnectionRequested-=Requested;listener=null;}
        if(publisher!=null){publisher.StatusChanged-=PublisherStatus;try{publisher.Stop();}catch{}publisher=null;}
        foreach(var device in links.Values){device.ConnectionStatusChanged-=Disconnected;device.Dispose();}links.Clear();addresses.Clear();Volatile.Write(ref addressSnapshot,Array.Empty<string>());found.Clear();retry.Clear();Status="Автономный режим выключен";Changed?.Invoke();
    }
    public void Dispose(){if(disposed)return;disposed=true;Stop();}
}
