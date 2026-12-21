using System.Text.RegularExpressions;

namespace PixDesk;

/// One row of the set-oriented views. A row is a downloaded work folder (deletable as a
/// whole), a set assembled from liked copies, a folder of local imports, or a single
/// imported image. Rows that are not backed by a complete download folder are read-only.
internal sealed record LibraryRow(string Key,string Title,string Artist,string Hint,Photo[] Files,DownloadSet? Set)
{
    public Photo Cover=>Files[0];
    public int Count=>Files.Length;
    public int Likes=>Files.Count(p=>p.IsLiked);
    public bool Deletable=>Set!=null;
    public string Kind=>Set!=null?"套图":"分组";
    public string Detail=>Set!=null?$"{Count} 张{(Likes>0?$"  ·  ♥ {Likes}":string.Empty)}":$"{Count} 张";
}

internal static class LibraryRows
{
    static readonly StringComparer PathOrder=StringComparer.OrdinalIgnoreCase;
    // Number of set rows a source would produce, without building the rows.
    public static int SetCount(IEnumerable<Photo> source)=>source.Select(KeyOf).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    public static LibraryRow[] Build(IEnumerable<Photo> source,bool deletable)
    {
        var files=source.ToArray();
        // Folder labels carry a parent prefix when sibling folders share a name.
        var labels=Labels(files.Select(p=>Path.GetDirectoryName(p.FullPath)!));
        return files.GroupBy(KeyOf,StringComparer.OrdinalIgnoreCase)
            .Select(g=>Create(g.Key,g.OrderBy(p=>p.Page).ThenBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToArray(),deletable,labels))
            .OrderBy(r=>r.Artist,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.Title,StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
    // Downloads group by work number so pages of one work stay together even when the
    // folder layout changes. Liked copies keep their own row per source image.
    public static string KeyOf(Photo p)=>
        p.Downloaded && p.WorkId!=""?"work:"+p.WorkId:
        p.InLikes?"like:"+Stem(p.Name):
        "dir:"+Path.GetDirectoryName(p.FullPath)!;

    static string Stem(string name)=>
        Regex.Replace(Path.GetFileNameWithoutExtension(name),@"_[0-9A-F]{16}$","");

    static LibraryRow Create(string key,Photo[] files,bool deletable,Dictionary<string,string> labels)
    {
        var cover=files[0];
        string folder=Path.GetDirectoryName(cover.FullPath)!;
        DownloadSet? set=null;
        // A deletable row must be one folder that holds exactly the pages of one work.
        if(deletable && key.StartsWith("work:",StringComparison.Ordinal) && files.All(DownloadSet.Eligible)
            && files.Select(p=>Path.GetDirectoryName(p.FullPath)).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1)
            set=new DownloadSet(folder,files);
        var post=cover.Metadata;
        string title,artist;
        if(key.StartsWith("work:",StringComparison.Ordinal))
        {
            title=post?.Title??"作品 "+cover.WorkId;
            artist=post?.Artist??cover.Artist;
        }
        else if(key.StartsWith("like:",StringComparison.Ordinal))
        {
            title=Stem(cover.Name);
            artist="独立收藏图片";
        }
        else
        {
            title=labels.TryGetValue(folder,out var label)?label:Leaf(folder);
            artist="本地导入";
        }
        string hint=set!=null
            ?$"{title}  ·  {artist}  ·  {files.Length} 张\n{folder}"
            :$"{title}  ·  {files.Length} 张\n{folder}";
        return new LibraryRow(key,title,artist,hint,files,set);
    }
    static string Leaf(string folder)
    {
        string leaf=Path.GetFileName(folder);
        return leaf.Length==0?folder:leaf;
    }
    // Folder label with just enough parent prefixes to stay unique among siblings.
    public static Dictionary<string,string> Labels(IEnumerable<string> folders)
    {
        var list=folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var chains=list.ToDictionary(f=>f,Chain,StringComparer.OrdinalIgnoreCase);
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in list)
        {
            var chain=chains[folder];
            string label=Leaf(folder);
            for(int depth=1;depth<=chain.Length;depth++)
            {
                label=string.Join(" / ",chain.Skip(chain.Length-depth));
                bool unique=Array.TrueForAll(list,other=>PathOrder.Equals(other,folder)
                    || Trail(chains[other],depth)!=label);
                if(unique)break;
            }
            map[folder]=label;
        }
        return map;
    }
    static string Trail(string[] chain,int depth)=>string.Join(" / ",chain.Skip(Math.Max(0,chain.Length-depth)));
    static string[] Chain(string folder)
    {
        var parts=new List<string>();
        string? current=folder;
        while(!string.IsNullOrEmpty(current))
        {
            parts.Insert(0,Leaf(current));
            current=Path.GetDirectoryName(current);
        }
        return parts.ToArray();
    }
}
