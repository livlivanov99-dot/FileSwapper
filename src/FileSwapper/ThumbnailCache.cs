using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace FileSwapper;
public static class ThumbnailCache
{
    static readonly object sync=new();
    static readonly Dictionary<string,BitmapSource> images=new(StringComparer.OrdinalIgnoreCase);
    static readonly Queue<string> order=new();
    static readonly SemaphoreSlim slots=new(2);
    public static async Task<BitmapSource?> GetAsync(string path,bool directory,CancellationToken token)
    {
        string key;
        try{key=path+"|"+File.GetLastWriteTimeUtc(path).Ticks+"|"+(directory?0:new FileInfo(path).Length);}catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
        lock(sync)if(images.TryGetValue(key,out var cached))return cached;
        if(!await slots.WaitAsync(TimeSpan.FromMilliseconds(300),token))return null;
        var work=Task.Run(()=>
        {
            try{
                var image=ExplorerDestination.CachedPreview(path,directory);if(image==null)return null;
                double scale=Math.Min(1,160d/Math.Max(image.PixelWidth,image.PixelHeight));
                if(scale<1){image=new TransformedBitmap(image,new ScaleTransform(scale,scale));image.Freeze();}
                lock(sync){if(!images.ContainsKey(key)){images[key]=image;order.Enqueue(key);while(order.Count>48)images.Remove(order.Dequeue());}}
                return image;
            }catch(Exception ex){App.Log("Миниатюра: "+ex.Message);return null;}finally{slots.Release();}
        });
        try{return await work.WaitAsync(TimeSpan.FromMilliseconds(650),token);}catch(TimeoutException){return null;}
    }
}

