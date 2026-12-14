using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;

namespace FileSwapper;
public sealed record ReceiveSound(string Id,string Name);
public sealed class ReceiveSounds : IDisposable
{
    public const string DefaultId="drop";
    public static IReadOnlyList<ReceiveSound> Choices {get;}=Array.AsReadOnly(new[]{
        new ReceiveSound("drop","Капля"),new ReceiveSound("glass","Стекло"),new ReceiveSound("spark","Искра"),
        new ReceiveSound("orbit","Орбита"),new ReceiveSound("glint","Блик"),new ReceiveSound("crystal","Кристалл"),
        new ReceiveSound("wave","Волна"),new ReceiveSound("silk","Шёлк"),new ReceiveSound("pulse","Пульс"),new ReceiveSound("aurora","Аврора")});
    public static string Normalize(string? id){foreach(var choice in Choices)if(choice.Id==id)return id;return DefaultId;}
    readonly ConcurrentDictionary<string,Lazy<Task<Clip>>> clips=new();
    readonly object gate=new();
    int generation;bool disposed;
    sealed class Clip : IDisposable
    {
        readonly Stream stream;
        public SoundPlayer Player {get;}
        public Clip(string id)
        {
            stream=OpenWave(id);Player=new SoundPlayer(stream);
            try{Player.Load();}catch{Player.Dispose();stream.Dispose();throw;}
        }
        public void Dispose(){Player.Dispose();stream.Dispose();}
    }
    public static Stream OpenWave(string id)=>typeof(ReceiveSounds).Assembly.GetManifestResourceStream("FileSwapper.Assets.Sounds."+Normalize(id)+".wav")??throw new IOException("Звук уведомления недоступен.");
    // Loading and playback never hold up receipt, animation or the UI thread.
    // One global generation also cancels pending previews when mute is pressed.
    public async Task PlayAsync(string id)
    {
        int ticket;Task<Clip> pending;
        lock(gate)
        {
            if(disposed)return;ticket=++generation;id=Normalize(id);
            pending=clips.GetOrAdd(id,key=>new Lazy<Task<Clip>>(()=>Task.Run(()=>new Clip(key)),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }
        try
        {
            var clip=await pending.ConfigureAwait(false);
            lock(gate){if(!disposed&&generation==ticket)clip.Player.Play();}
        }
        catch(Exception ex){App.Log("Звук уведомления: "+ex.Message);}
    }
    public void Stop()
    {
        lock(gate){generation++;foreach(var cached in clips.Values)if(cached.IsValueCreated&&cached.Value.IsCompletedSuccessfully)try{cached.Value.Result.Player.Stop();}catch(Exception ex){App.Log("Остановка звука: "+ex.Message);}}
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;Stop();disposed=true;
            foreach(var cached in clips.Values)if(cached.IsValueCreated)_=cached.Value.ContinueWith(t=>{if(t.IsCompletedSuccessfully)t.Result.Dispose();},TaskScheduler.Default);
        }
    }
}
