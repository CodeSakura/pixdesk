using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PixDesk;

public class Photo : INotifyPropertyChanged
{
    public Photo(string path)
    {
        FullPath=Path.GetFullPath(path);
        Name=Path.GetFileName(FullPath);
        var directory=Path.GetDirectoryName(FullPath);
        Downloaded=FullPath.StartsWith(Library.Downloads+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        InLikes=string.Equals(directory,Library.Likes,StringComparison.OrdinalIgnoreCase);
        Sample=FullPath==Library.Sample;
        WorkId=Downloaded||InLikes?Catalog.IdOf(FullPath):"";
        Page=int.TryParse(System.Text.RegularExpressions.Regex.Match(Name,@"_p(\d+)").Groups[1].Value,out var n)?n+1:1;
        CopyPath=InLikes?FullPath:Path.Combine(Library.Likes,Path.GetFileNameWithoutExtension(Name)+"_"+Storage.Key(FullPath)+Path.GetExtension(Name));
        IsLiked=File.Exists(CopyPath);
    }
    public string FullPath {get;}
    public string Name {get;}
    public bool Sample {get;}
    public bool Downloaded {get;}
    public string WorkId {get;}
    internal Post? Metadata=>Catalog.Find(WorkId);
    public string Artist=>Metadata?.Artist??(Downloaded?"待补全":Badge);
    public string Title=>Metadata?.Title??Path.GetFileNameWithoutExtension(Name);
    public int Page {get;}
    public string Caption=>Metadata is {} p?$"{p.Artist}  ·  {p.Title}   {Page}/{p.Pages}":Title;
    public string Info=>Caption+"\n"+FullPath;
    public void NotifyPost()
    {
        foreach(string key in new[]{nameof(Caption),nameof(Title),nameof(Artist),nameof(Info)})
            PropertyChanged?.Invoke(this,new(key));
    }
    public bool InLikes {get;}
    public string Badge=>Sample?"示例":Downloaded?"Pixiv":InLikes?"喜爱":"本地";
    public string CopyPath {get;}
    public bool IsLiked {get;private set;}
    public event PropertyChangedEventHandler? PropertyChanged;
    public void RefreshLike()
    {
        IsLiked=File.Exists(CopyPath);
        PropertyChanged?.Invoke(this,new(nameof(IsLiked)));
    }
    public System.Windows.Media.Imaging.BitmapSource? Thumb
    {
        get => PicturePipeline.Thumb(FullPath);
    }
}

internal record Removed(string Folder,string Original,bool WasLike,bool HadOriginal)
{
    public string Name=>Path.GetFileName(Original);
    public string Kind=>WasLike?"喜爱副本":HadOriginal?"下载图片":"图库记录";
    public string Date=>Directory.GetCreationTime(Folder).ToString("MM-dd  HH:mm");
    public string Source=>HadOriginal||WasLike?Path.Combine(Folder,"image"+Path.GetExtension(Original)):Original;
    public System.Windows.Media.Imaging.BitmapSource? Thumb
    {
        get => PicturePipeline.Thumb(Source);
    }
}

internal static class Storage
{
    public static string Key(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.ToUpperInvariant())))[..16];
    public static void Write(string path,string text)
    {
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllText(tmp,text);File.Move(tmp,path,true);}
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
    public static void Like(Photo photo)
    {
        Directory.CreateDirectory(Library.Likes);
        var dest=photo.CopyPath;
        if(File.Exists(dest)) return;
        string tmp=Path.Combine(Library.Likes,Guid.NewGuid().ToString("N")+".part");
        try { File.Copy(photo.FullPath,tmp); File.Move(tmp,dest); }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
    public static Removed Archive(Photo p,bool onlyLike)
    {
        // Keep external files in place, even if they were imported via a folder.
        bool moveOriginal=!onlyLike && p.Downloaded && File.Exists(p.FullPath);
        if(!onlyLike && p.Sample) throw new InvalidOperationException("示例图不可移除。");
        if(p.InLikes) onlyLike=true;
        var dir=Directory.CreateDirectory(Path.Combine(Library.Bin,Guid.NewGuid().ToString("N"))).FullName;
        var entry=new Removed(dir,p.FullPath,onlyLike,moveOriginal);
        var meta=Path.Combine(dir,"item.json");
        var extra=Path.Combine(dir,"favorite"+Path.GetExtension(p.Name));
        Write(meta,JsonSerializer.Serialize(entry,new JsonSerializerOptions{IgnoreReadOnlyProperties=true}));
        try
        {
            if(onlyLike) File.Move(p.CopyPath,entry.Source);
            else
            {
                if(File.Exists(p.CopyPath)) File.Move(p.CopyPath,extra);
                if(moveOriginal) File.Move(p.FullPath,entry.Source);
            }
        }
        catch
        {
            if(File.Exists(extra)) File.Move(extra,p.CopyPath);
            File.Delete(meta);
            throw;
        }
        return entry;
    }
    public static List<Removed> History()
    {
        var list=new List<Removed>();
        if(!Directory.Exists(Library.Bin)) return list;
        foreach(var d in Directory.EnumerateDirectories(Library.Bin))
        {
            var path=Path.Combine(d,"item.json");
            if(!File.Exists(path) || !Guid.TryParseExact(Path.GetFileName(d),"N",out _)) continue;
            try
            {
                var r=JsonSerializer.Deserialize<Removed>(File.ReadAllText(path));
                if(r!=null && r.Folder==d && Path.IsPathFullyQualified(r.Original) && Library.IsPhoto(r.Original)) list.Add(r);
            }
            catch(Exception ex) when(ex is IOException or JsonException or ArgumentException) {}
        }
        return list.OrderByDescending(x=>Directory.GetCreationTimeUtc(x.Folder)).ToList();
    }
    public static string Restore(Removed entry)
    {
        var p=new Photo(entry.Original);
        string meta=Path.Combine(entry.Folder,"item.json");
        string extra=Path.Combine(entry.Folder,"favorite"+Path.GetExtension(p.Name));
        if(entry.WasLike)
        {
            if(!File.Exists(p.FullPath) && !p.InLikes) throw new IOException("请先恢复原图，或在最近删除目录里取回副本。");
            File.Move(entry.Source,p.CopyPath);
        }
        else
        {
            if(entry.HadOriginal)
            {
                if(!p.Downloaded) throw new IOException("原图路径与下载目录不相符。");
                File.Move(entry.Source,p.FullPath);
            }
            else if(!File.Exists(p.FullPath)) throw new IOException("外部原图不存在。");
            try { if(File.Exists(extra)) File.Move(extra,p.CopyPath); }
            catch { if(entry.HadOriginal) File.Move(p.FullPath,entry.Source); throw; }
        }
        File.Delete(meta);
        if(!Directory.EnumerateFileSystemEntries(entry.Folder).Any()) Directory.Delete(entry.Folder,false);
        return p.FullPath;
    }
}
