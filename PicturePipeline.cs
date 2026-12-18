using System.Windows.Media.Imaging;

namespace PixDesk;

// A preview, a full-size export and an automatic render share the same memory budget.
internal static class PicturePipeline
{
    static readonly SemaphoreSlim Work = new(1,1);
    static readonly SemaphoreSlim Thumbnails = new(2,2);
    const int MaxLocations=384;
    static readonly Dictionary<PictureKey,Focus> locations=new();
    static readonly Queue<PictureKey> arrivals=new();
    static readonly object sync=new();
    static long lastUse;

    internal readonly record struct PictureKey(string Path,long Bytes,long Modified)
    {
        internal static PictureKey Read(string path,string? identity=null)
        {
            var f=new FileInfo(path);
            return new(identity??path,f.Length,f.LastWriteTimeUtc.Ticks);
        }
    }

    internal static async Task<T> Run<T>(Func<T> action,CancellationToken cancel=default)
    {
        await Work.WaitAsync(cancel).ConfigureAwait(false);
        try {return await Task.Run(action,cancel).ConfigureAwait(false);}
        finally {Work.Release();}
    }

    internal static BitmapSource? Thumb(string path)
    {
        // WPF's async image bindings can otherwise decode an entire album concurrently.
        Thumbnails.Wait();
        try { return Library.Load(path,248); }
        catch(Exception e) when(e is not OutOfMemoryException) { return null; }
        finally { Thumbnails.Release(); }
    }

    internal static Focus Locate(PictureKey key,Dimensions size,string file,BitmapSource? preview=null,CancellationToken ct=default)
    {
        lock(sync)
        {
            if(locations.TryGetValue(key,out var hit))return hit;
        }
        ct.ThrowIfCancellationRequested();
        var input=preview??Library.Decode(file,size,960);
        ct.ThrowIfCancellationRequested();
        var result=Vision.Analyze(input);
        Interlocked.Exchange(ref lastUse,Environment.TickCount64);
        lock(sync)
        {
            if(result.ModelOk && !locations.ContainsKey(key))
            {
                if(arrivals.Count>=MaxLocations)locations.Remove(arrivals.Dequeue());
                arrivals.Enqueue(key);
                locations.Add(key,result);
            }
        }
        return result;
    }

    internal static void ReclaimIdleModel(bool hidden)
    {
        long stamp=Interlocked.Read(ref lastUse);
        if(stamp==0 || Environment.TickCount64-stamp<55000 || !Work.Wait(0))return;
        _=Task.Run(()=>{
            try
            {
                if(Interlocked.Read(ref lastUse)!=stamp)return;
                Interlocked.Exchange(ref lastUse,0);
                Vision.Release();
                // The last render may be the last allocation for hours. Let the GC retire
                // WPF's native surfaces and the released tensor buffers only on idle.
                if(hidden) GC.Collect(GC.MaxGeneration,GCCollectionMode.Optimized,blocking:false);
            }
            finally { Work.Release(); }
        });
    }
}
