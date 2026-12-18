using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PixDesk;

internal record PixivLink(string Id,bool IsUser)
{
    public static PixivLink Parse(string raw)
    {
        if(!Uri.TryCreate(raw.Trim(),UriKind.Absolute,out var uri) || uri.Scheme is not ("https" or "http") ||
           uri.Host is not ("www.pixiv.net" or "pixiv.net") || !uri.IsDefaultPort || uri.UserInfo.Length!=0)
            throw new FormatException("请粘贴完整的 Pixiv 作品或画师主页链接。");
        var match=Regex.Match(uri.AbsolutePath,@"^/(?:[a-z]{2}(?:-[a-zA-Z]{2})?/)?(?:(?:artworks|i)/([1-9][0-9]{0,14})|(?:users|u)/([1-9][0-9]{0,14})(?:/artworks)?)/?$");
        if(match.Success) return match.Groups[1].Success ? new(match.Groups[1].Value,false) : new(match.Groups[2].Value,true);
        if(uri.AbsolutePath is "/member.php" or "/member_illust.php")
        {
            var key=uri.AbsolutePath=="/member.php"?"id":"illust_id";
            var id=Regex.Match(uri.Query,"[?&]"+key+"=([1-9][0-9]{0,14})(?:&|$)");
            if(id.Success) return new(id.Groups[1].Value,key=="id");
        }
        throw new FormatException("支持 pixiv.net/artworks/作品号 或 pixiv.net/users/画师号。");
    }
}

internal record DownloadEvent(string Message,string? File=null,int Done=0,int Count=0);
internal record BatchResult(int Added,int Skipped,List<string> Failures)
{
    public string Summary => $"已完成    新增 {Added} 张   ·   已有 {Skipped} 张   ·   失败 {Failures.Count} 项";
}

internal sealed class Pixiv : IDisposable
{
    readonly HttpClient client;
    public Pixiv(string? session=null,HttpMessageHandler? handler=null)
    {
        if(handler==null)
        {
            var cookies=new CookieContainer();
            if(!string.IsNullOrEmpty(session))
                cookies.Add(new Uri("https://www.pixiv.net/"),new Cookie("PHPSESSID",session,"/"){Secure=true});
            handler=new HttpClientHandler { CookieContainer=cookies, AllowAutoRedirect=false, AutomaticDecompression=DecompressionMethods.All };
        }
        client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(50)};
        client.DefaultRequestHeaders.Referrer=new Uri("https://www.pixiv.net/");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.8");
    }
    public void Dispose()=>client.Dispose();

    async Task<HttpResponseMessage> Request(string url,CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            HttpResponseMessage res;
            try { res=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct); }
            catch(Exception e) when(!ct.IsCancellationRequested && attempt<2 && e is HttpRequestException or TaskCanceledException)
            { await Task.Delay(1300*(attempt+1),ct); continue; }
            if(res.IsSuccessStatusCode) return res;
            int code=(int)res.StatusCode;
            res.Dispose();
            if (code==429) throw new RateLimitException();
            if(code>=500 && attempt<2){ await Task.Delay(1800*(attempt+1),ct); continue; }
            throw new InvalidDataException(code switch{
                401 or 403 or 302 => $"Pixiv 拒绝访问 ({code})，请登录后重试或检查作品权限。",
                404 => "未找到作品或画师，可能已删除或设为非公开。",
                _ => $"Pixiv 返回 HTTP {code}，请检查网络和访问权限。"
            });
        }
    }
    async Task<JsonElement> Ajax(string path,CancellationToken ct)
    {
        using var res=await Request("https://www.pixiv.net/ajax/"+path,ct);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        using var body=await res.Content.ReadAsStreamAsync(timeout.Token);
        using var doc=await JsonDocument.ParseAsync(body,cancellationToken:timeout.Token);
        if(doc.RootElement.GetProperty("error").GetBoolean()) throw new InvalidDataException("Pixiv · "+doc.RootElement.GetProperty("message").GetString());
        return doc.RootElement.GetProperty("body").Clone();
    }

    public async Task<List<string>> Works(PixivLink target,CancellationToken ct)
    {
        if(!target.IsUser) return [target.Id];
        var body=await Ajax($"user/{target.Id}/profile/all",ct);
        var ids=new HashSet<string>();
        foreach(var key in new[]{"illusts","manga"})
            if(body.TryGetProperty(key,out var map) && map.ValueKind==JsonValueKind.Object)
                foreach(var p in map.EnumerateObject())
                    if(Regex.IsMatch(p.Name,@"^[1-9][0-9]{0,14}$")) ids.Add(p.Name);
        if(ids.Count==0) throw new InvalidDataException("没有可访问的插画或漫画，请检查画师链接及登录状态。");
        return ids.OrderByDescending(long.Parse).ToList();
    }
    public async Task<string[]> Pages(string id,CancellationToken ct)
    {
        var body=await Ajax($"illust/{id}/pages",ct);
        if(body.ValueKind!=JsonValueKind.Array || body.GetArrayLength()==0) throw new InvalidDataException("未找到可下载的图片。");
        return body.EnumerateArray().Select(p=>p.GetProperty("urls").GetProperty("original").GetString()??"").ToArray();
    }
    public async Task<Post?> Metadata(string id,CancellationToken ct)
    {
        if(Catalog.Find(id) is {} old) return old;
        try
        {
            var b=await Ajax($"illust/{id}",ct);
            string Text(string key)=>b.GetProperty(key).ToString().Trim();
            var post=new Post(id,Text("userId"),Text("userName"),Text("title"),b.GetProperty("pageCount").GetInt32());
            Catalog.Save(post);
            return post;
        }
        catch(Exception ex) when(!ct.IsCancellationRequested && ex is not RateLimitException) {return null;}
    }
    async Task<(string File,bool Added)> Save(string url,string id,int page,string root,CancellationToken ct)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="https" || !uri.IsDefaultPort ||
           uri.UserInfo.Length!=0 || !uri.Host.EndsWith(".pximg.net",StringComparison.OrdinalIgnoreCase) ||
           !uri.AbsolutePath.StartsWith("/img-original/",StringComparison.Ordinal))
            throw new InvalidDataException("无法取得原图，请确认登录状态与作品权限。");
        string ext=Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if(ext is not (".jpg" or ".jpeg" or ".png")) throw new InvalidDataException("此图片格式暂不支持。");
        var path=Path.Combine(root,$"{id}_p{page}{ext}");
        if(File.Exists(path) && new FileInfo(path).Length>0) return(path,false);
        using var response=await Request(url,ct);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                await response.Content.CopyToAsync(fs,timeout.Token);
                if(fs.Length<24 || (response.Content.Headers.ContentLength is long size && size!=fs.Length))
                    throw new InvalidDataException("文件未下载完整。");
            }
            _=Library.Load(tmp,64);
            ct.ThrowIfCancellationRequested();
            File.Move(tmp,path,true);
            return(path,true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
    public async Task<BatchResult> Fetch(PixivLink target,string root,IProgress<DownloadEvent> progress,CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        var works=await Works(target,ct);
        var existing=Catalog.Pictures(root).GroupBy(f=>Path.GetFileNameWithoutExtension(f),StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
        int added=0,skipped=0;
        var failures=new List<string>();
        for(int i=0;i<works.Count;i++)
        {
            ct.ThrowIfCancellationRequested();
            string id=works[i];
            progress.Report(new($"正在读取作品 {i+1} / {works.Count}   ·   {id}",null,i,works.Count));
            try
            {
                var info=await Metadata(id,ct);
                string output=info?.Folder(root)??Path.Combine(root,"待补全",id);
                string[] pages=await Pages(id,ct);
                for(int p=0;p<pages.Length;p++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if(existing.TryGetValue($"{id}_p{p}",out var found) && File.Exists(found) && new FileInfo(found).Length>0)
                        {
                            skipped++;
                            progress.Report(new($"已跳过已有图片 {skipped} 张",found,i,works.Count));
                            continue;
                        }
                        Directory.CreateDirectory(output);
                        var (file,fresh)=await Save(pages[p],id,p,output,ct);
                        if(fresh) added++; else skipped++;
                        progress.Report(new($"作品 {i+1} / {works.Count}   ·   第 {p+1} / {pages.Length} 张   ·   新增 {added}",file,i,works.Count));
                        if(fresh && p+1<pages.Length) await Task.Delay(400,ct);
                    }
                    catch(Exception e) when(!ct.IsCancellationRequested && e is not RateLimitException)
                    { failures.Add($"{id} 第 {p+1} 张 · {e.Message}"); }
                }
            }
            catch(Exception e) when(!ct.IsCancellationRequested && e is not RateLimitException)
            { failures.Add($"{id} · {e.Message}"); }
            if(i+1<works.Count) await Task.Delay(950,ct);
        }
        return new(added,skipped,failures);
    }
    sealed class RateLimitException() : Exception("Pixiv 正在限制请求频率，下载已暂停。稍后重新提交链接会跳过已下载的文件。");
}
