using System.Text.Json;
using System.Windows;

namespace PixDesk;

internal record Frame(double X,double Y,double Width,double Height,bool Fit,int W,int H)
{
    public Rect Box=>new(X,Y,Width,Height);
    public bool Valid(Display d)=>W>0 && H>0 && (long)W*d.H==(long)H*d.W && X>=0 && Y>=0 && Width>0 && Height>0 && X+Width<=1.00001 && Y+Height<=1.00001;
}

internal class Playlist
{
    public bool Enabled {get;set;}
    public int Seconds {get;set;}=600;
    public int Source {get;set;}
    public string Folder {get;set;}="";
    public string CategoryId {get;set;}="";
    public string CategoryName {get;set;}="";
    public bool Randomize {get;set;}=true;
    public int Layout {get;set;}
    public string Last {get;set;}="";
    public int Slot {get;set;}
    public DateTime NextUtc {get;set;}
    public Dictionary<string,Frame> Crops {get;set;}=new();
    public string SourceName=>Source switch {1=>"Pixiv 下载",2=>"本地图库",3=>Path.GetFileName(Folder),4 or 5=>CategoryName,_=>"我的喜爱"};
    public string Period=>Seconds%3600==0?$"{Seconds/3600} 小时":Seconds%60==0?$"{Seconds/60} 分钟":$"{Seconds} 秒";
    public void Reset()=>NextUtc=DateTime.UtcNow.AddSeconds(Math.Clamp(Seconds,10,604800));
    public Playlist Clone()=> (Playlist)MemberwiseClone();
    internal void Normalize()
    {
        Folder??=""; CategoryId??=""; CategoryName??=""; Last??="";
        if(Source is <0 or >5) { Enabled=false; Source=0; }
        if(Layout is <0 or >2) Layout=0;
        if(Slot is not (0 or 1))Slot=0;
        Seconds=Math.Clamp(Seconds,10,604800);
        Crops??=new();
        foreach(var key in Crops.Where(c=>c.Value==null).Select(c=>c.Key).ToArray()) Crops.Remove(key);
    }
}

internal class Preferences
{
    public bool RemotePrivacy {get;set;}
    public bool AlwaysPrivate {get;set;}
    public bool Tray {get;set;}=true;
    public bool Paused {get;set;}
    public bool RememberCrop {get;set;}=true;
    public bool PreventDuplicates {get;set;}=true;
    public bool PauseBattery {get;set;}
    public bool NextAfterLike {get;set;}
    public Dictionary<string,Playlist> Screens {get;set;}=new();
    static string FileName=>Path.Combine(Library.Data,"settings.json");
    public Playlist For(Display d)
    {
        if(!Screens.TryGetValue(d.Id,out var value)) Screens[d.Id]=value=new();
        return value;
    }
    public static Preferences Read()
    {
        if(!File.Exists(FileName)) return new();
        try
        {
            var prefs=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName))??throw new JsonException();
            prefs.Screens??=new();
            foreach(var id in prefs.Screens.Keys.ToArray())
            {
                if(prefs.Screens[id] is {} plan)plan.Normalize();
                else prefs.Screens.Remove(id);
            }
            return prefs;
        }
        catch(JsonException)
        {
            File.Copy(FileName,FileName+"."+DateTime.Now.Ticks+".bak");
            return new();
        }
    }
    public void Write()=>Storage.Write(FileName,JsonSerializer.Serialize(this,new JsonSerializerOptions{ WriteIndented=true,IgnoreReadOnlyProperties=true }));
}

internal record Slide(string File,string Key);

internal static class Rotation
{
    public static List<Slide> Sources(Playlist plan, IReadOnlyList<Photo> photos)
    {
        if(plan.Source is 4 or 5)
            return photos.Where(p=>p.Downloaded && plan.CategoryId!="" &&
                    (plan.Source==4 ? p.Metadata?.UserId : p.WorkId)==plan.CategoryId && File.Exists(p.FullPath))
                .OrderBy(p=>p.WorkId).ThenBy(p=>p.Page)
                .Select(p=>new Slide(p.FullPath,p.FullPath)).ToList();
        if(plan.Source==2)
            return photos.Where(p=>!p.Sample && !p.InLikes && File.Exists(p.FullPath))
                .Select(p=>new Slide(p.FullPath,p.FullPath)).OrderBy(s=>s.File,StringComparer.OrdinalIgnoreCase).ToList();
        if(plan.Source==0)
            return photos.Where(p=>PhotoIndex.Liked(p) && File.Exists(p.FullPath))
                .OrderBy(p=>p.FullPath,StringComparer.OrdinalIgnoreCase).Select(p=>new Slide(p.FullPath,p.FullPath)).ToList();
        string path=plan.Source==1?Library.Downloads:plan.Folder;
        if(!Directory.Exists(path))return [];
        return (plan.Source==1?Catalog.Pictures(path):Directory.EnumerateFiles(path).Where(Library.IsPhoto)).Where(f=>!PhotoIndex.Hidden(f)).OrderBy(f=>System.Text.RegularExpressions.Regex.Replace(f,@"_p(\d+)",m=>"_p"+m.Groups[1].Value.PadLeft(9,'0')),StringComparer.OrdinalIgnoreCase)
            .Select(f=>new Slide(f,f)).ToList();
    }

    public static List<Slide> Sequence(List<Slide> files,Playlist plan,HashSet<string> otherScreens)
    {
        if(files.Count<2) return files;
        int index=files.FindIndex(f=>f.Key==plan.Last);
        if(plan.Randomize) Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(files));
        else if(index>=0) files=files.Skip(index+1).Concat(files.Take(index+1)).ToList();
        return files.OrderBy(s=>s.Key==plan.Last?2:otherScreens.Contains(s.Key)?1:0).ToList();
    }

    // The two alternating PNGs keep Windows' file cache fresh and bound disk usage.
    public static string Render(Slide item,Display screen,Playlist plan,bool remember,CancellationToken ct=default)
    {
        var key=PicturePipeline.PictureKey.Read(item.File,item.Key);
        var size=Library.SizeOf(item.File);
        double ratio=size.Ratio;
        bool fit=plan.Layout==2;
        Rect crop;
        if(remember && plan.Layout==0 && PhotoIndex.Crop(item.Key,screen,plan) is {} saved)
        {
            fit=saved.Fit;
            crop=saved.Box;
        }
        else
        {
            Point anchor=new(.5,.5);
            if(plan.Layout==0) anchor=Framing.Smart(PicturePipeline.Locate(key,size,item.File,ct:ct),ratio,screen.Ratio);
            crop=Framing.Box(ratio,screen.Ratio,1,anchor);
        }
        string dir=Directory.CreateDirectory(Path.Combine(Library.Data,"Wallpapers")).FullName;
        string file=Path.Combine(dir,$"rotation-{Storage.Key(screen.Id)}-{1-plan.Slot}.png");
        ct.ThrowIfCancellationRequested();
        Framing.ExportFile(item.File,size,crop,fit,screen.W,screen.H,file);
        if(PicturePipeline.PictureKey.Read(item.File,item.Key)!=key) throw new IOException("图片已更改，稍后重试。");
        return file;
    }
}
