using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace PixDesk;

internal record Post(string Id,string UserId,string Artist,string Title,int Pages)
{
    public string ArtistLabel=>$"{Artist}  ·  {UserId}";
    public string WorkLabel=>$"{Title}  ·  {Id}";
    public string Folder(string root)=>Path.Combine(root,$"{Clean(Artist,36)} [{UserId}]",$"{Clean(Title,56)} [{Id}]");
    static string Clean(string name,int limit)
    {
        string value=new(name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)||char.IsControl(c)?'_':c).ToArray());
        value=value[..Math.Min(value.Length,limit)];
        if(value.Length>0 && char.IsHighSurrogate(value[^1])) value=value[..^1];
        value=value.Trim().Trim('.');
        return value==""?"未命名":value;
    }
}

internal static class Catalog
{
    static readonly ConcurrentDictionary<string,Post> map=new();
    static string DirectoryName=>Path.Combine(Library.Data,"Catalog");
    public static void Read()
    {
        if(!Directory.Exists(DirectoryName))return;
        foreach(var f in Directory.EnumerateFiles(DirectoryName,"*.json"))
        {
            try
            {
                var p=JsonSerializer.Deserialize<Post>(File.ReadAllText(f));
                if(p!=null && Valid(p)) map[p.Id]=p;
            }
            catch(Exception e) when(e is IOException or JsonException) {}
        }
    }
    static bool Valid(Post p)=>Regex.IsMatch(p.Id??"","^[0-9]{1,15}$") && Regex.IsMatch(p.UserId??"","^[0-9]{1,15}$") &&
         !string.IsNullOrWhiteSpace(p.Title) && !string.IsNullOrWhiteSpace(p.Artist);
    public static Post? Find(string id)=>map.TryGetValue(id,out var item)?item:null;
    public static void Save(Post item)
    {
        if(!Valid(item)) throw new InvalidDataException("缺少作者或作品信息。");
        Directory.CreateDirectory(DirectoryName);
        Storage.Write(Path.Combine(DirectoryName,item.Id+".json"),JsonSerializer.Serialize(item));
        map[item.Id]=item;
    }
    public static IEnumerable<string> Pictures(string root)
    {
        if(!Directory.Exists(root))return [];
        return Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden})
            .Where(Library.IsPhoto);
    }
    public static string IdOf(string path)=>Regex.Match(Path.GetFileName(path),@"^(\d{1,15})_p\d+(?:_|\.)").Groups[1].Value;
}
