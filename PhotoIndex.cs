using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace PixDesk;

internal sealed record AttributesForPhoto(string Path,bool Liked=false,string[]? Tags=null,
    Dictionary<string,Frame>? Frames=null,DateTime? Removed=null,DateTime? Unliked=null);

// Sparse sidecar index. The image and its EXIF data are never rewritten.
internal static class PhotoIndex
{
    static string FileName=>Path.Combine(Library.Data,"photos.json");
    static readonly object Gate=new();
    static readonly JsonSerializerOptions Options=new(){IgnoreReadOnlyProperties=true};
    static Dictionary<string,AttributesForPhoto> items=new();
    static string Id(string path)=>Storage.Key(Path.GetFullPath(path));
    internal static void Load()
    {
        lock(Gate)
        {
            items=File.Exists(FileName)?JsonSerializer.Deserialize<Dictionary<string,AttributesForPhoto>>(File.ReadAllText(FileName),Options)
                ??throw new IOException("图片属性索引无法读取"):new();
        }
    }
    internal static AttributesForPhoto Get(string path)
    {
        lock(Gate)return items.GetValueOrDefault(Id(path))??new(path);
    }
    internal static bool Hidden(string path)=>Get(path).Removed!=null;
    internal static bool Liked(Photo photo)
    {
        lock(Gate)
        {
            if(items.TryGetValue(Id(photo.FullPath),out var info))return info.Liked && info.Removed==null;
            return File.Exists(photo.CopyPath);
        }
    }
    static void Commit(Dictionary<string,AttributesForPhoto> next)
    {
        Storage.Write(FileName,JsonSerializer.Serialize(next,Options));
        items=next;
    }
    internal static void Migrate(IEnumerable<Photo> photos,Preferences prefs)
    {
        lock(Gate)
        {
            var next=new Dictionary<string,AttributesForPhoto>(items);
            foreach(var p in photos)
            {
                string key=Id(p.FullPath);
                if(next.TryGetValue(key,out var old) && old.Frames!=null)continue;
                var frames=prefs.Screens.Where(pair=>pair.Value.Crops.ContainsKey(key))
                    .ToDictionary(pair=>pair.Key,pair=>pair.Value.Crops[key]);
                if(old!=null || p.IsLiked || frames.Count>0)next[key]=(old??new(p.FullPath,p.IsLiked)) with {Frames=frames};
            }
            if(next.Count!=items.Count || next.Any(kv=>kv.Value!=items[kv.Key]))Commit(next);
        }
    }
    internal static void Update(Photo p,Func<AttributesForPhoto,AttributesForPhoto> change)
    {
        lock(Gate)
        {
            var key=Id(p.FullPath);
            var info=items.GetValueOrDefault(key)??new(p.FullPath,Liked(p));
            var next=new Dictionary<string,AttributesForPhoto>(items){[key]=change(info)};
            Commit(next);
        }
    }
    internal static void Batch(Photo[] photos,MainWindow.ActionKind action)
    {
        lock(Gate)
        {
            var next=new Dictionary<string,AttributesForPhoto>(items);
            var now=DateTime.UtcNow;
            foreach(var p in photos)
            {
                var key=Id(p.FullPath);
                var x=items.GetValueOrDefault(key)??new(p.FullPath,p.IsLiked);
                next[key]=action switch {
                    MainWindow.ActionKind.Like=>x with{Liked=true,Unliked=null},
                    MainWindow.ActionKind.Unlike=>x with{Liked=false,Unliked=now},
                    _=>x with{Removed=now,Unliked=null}
                };
            }
            Commit(next);
        }
    }
    internal static void SetFrame(Photo p,Display d,Frame? frame)
    {
        Update(p,info=>{
            var frames=new Dictionary<string,Frame>(info.Frames??new());
            if(frame==null)frames.Remove(d.Id);else frames[d.Id]=frame;
            return info with {Frames=frames};
        });
    }
    internal static Frame? Crop(string path,Display screen,Playlist plan)
    {
        lock(Gate)
        {
            var key=Id(path);
            var frame=items.TryGetValue(key,out var info)?info.Frames?.GetValueOrDefault(screen.Id):plan.Crops.GetValueOrDefault(key);
            return frame?.Valid(screen)==true?frame:null;
        }
    }
    internal static List<Removed> History()
    {
        lock(Gate)return items.Values.Where(i=>i.Removed!=null || i.Unliked!=null)
            .Select(i=>new Removed("",i.Path,i.Removed==null,false,i.Removed??i.Unliked)).ToList();
    }
}

public partial class MainWindow
{
    void EditTags(object sender,RoutedEventArgs e)
    {
        if(Current is not {} p)return;
        var text=new TextBox{Text=string.Join("，",PhotoIndex.Get(p.FullPath).Tags??[]),Margin=new Thickness(0,10,0,14),Padding=new Thickness(7),MaxLength=300};
        var ok=new Button{Content="保存",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right};
        var pane=new StackPanel{Margin=new Thickness(20)};
        pane.Children.Add(new TextBlock{Text="图片标签 · 逗号分隔，留空清除"});pane.Children.Add(text);pane.Children.Add(ok);
        var dialog=new Window{Title="PixDesk · 标签",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=420,SizeToContent=SizeToContent.Height,Background=Background,Foreground=Foreground,Content=pane,ResizeMode=ResizeMode.NoResize};
        dialog.Resources.MergedDictionaries.Add(Resources);
        ok.Click+=(_,_)=>dialog.DialogResult=true;
        dialog.ContentRendered+=(_,_)=>text.Focus();
        if(dialog.ShowDialog()!=true)return;
        var tags=text.Text.Split([',','，','、',';','；'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(PathOrder).ToArray();
        PhotoIndex.Update(p,info=>info with{Tags=tags});
        SyncStrip();Status.Text=tags.Length==0?"已清除标签":"已保存标签 · "+string.Join("、",tags);
    }
}
