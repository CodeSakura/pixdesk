using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PixDesk;

internal enum CloudProtocol { Gemini, OpenAi }

/// One configured cloud endpoint: a base URL, an API key and the image model to call.
/// The user names it, fetches the model list from the endpoint and adds what they want.
internal sealed class CloudProvider
{
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Name {get;set;}="";
    public string Url {get;set;}="";
    public string Key {get;set;}="";
    public string Model {get;set;}="";
    public CloudProtocol Protocol {get;set;}=CloudProtocol.OpenAi;
    public bool Mask {get;set;}
    public bool Free {get;set;}
    // The DreamTo preset: Gemini image protocol with mask editing, plus a curated model list.
    public bool Builtin {get;set;}
    internal string Label=>Name.Length>0?Name:Host;
    internal string Host
    {
        get
        {
            try {return new Uri(Url).Host;}
            catch(Exception e) when(e is UriFormatException or ArgumentException){return Url;}
        }
    }
    internal CloudProvider Clone()=>new()
    {
        Id=Id,Name=Name,Url=Url,Key=Key,Model=Model,Protocol=Protocol,Mask=Mask,Free=Free,Builtin=Builtin
    };
    internal static CloudProvider DreamTo()=>new()
    {
        Id="dreamto",Name="DreamTo",Url=CloudPaint.DefaultBase,Protocol=CloudProtocol.Gemini,Mask=true,Builtin=true,
        Model="gemini-nano-banana-3"
    };
}

/// Curated DreamTo image models, shown when the endpoint does not publish a model list.
internal sealed record CloudModel(string Id,string Label,bool Free,string Note);
internal static class DreamToModels
{
    internal static readonly CloudModel[] List=[
        new("gemini-nano-banana-3","Gemini Nano Banana 3",false,"二值蒙版编辑，1K / 2K"),
        new("gemini-3-pro-image","Gemini 3 Pro Image",false,"Nano Banana Pro，最高 4K"),
        new("gemini-3-1-flash-image","Gemini 3.1 Flash Image",false,"Nano Banana 2，速度更快"),
        new("gemini-3-1-flash-lite-image","Gemini 3.1 Flash Lite Image",false,"最便宜最快的图像档"),
        new("MiniMax-H3-Image","MiniMax H3 Image",true,"参考图编辑，DreamTo 免费"),
        new("seedream-5-5","Seedream 5.5",false,"字节图像模型，支持透明背景"),
        new("qwen-image-3-0","Qwen-Image 3.0",false,"通义图像编辑，1 ~ 3 张参考图"),
        new("gpt-image-2","GPT Image 2",false,"OpenAI 图像模型，尺寸灵活")
    ];
    internal static CloudModel? Find(string id)=>List.FirstOrDefault(m=>string.Equals(m.Id,id,StringComparison.OrdinalIgnoreCase));
}

/// All configured endpoints, persisted with each key encrypted for the current user.
internal sealed class CloudSettings
{
    internal sealed record Stored(List<CloudProvider> Providers,string Active);
    public List<CloudProvider> Providers {get;set;}=[];
    public string Active {get;set;}="";
    static string Store=>Path.Combine(Library.Data,"cloud.json");
    internal CloudProvider? Find(string id)=>Providers.FirstOrDefault(p=>p.Id==id);
    internal CloudProvider? FindByModel(string model)=>Providers.FirstOrDefault(p=>string.Equals(p.Model,model,StringComparison.OrdinalIgnoreCase));
    internal static CloudSettings Read()
    {
        var settings=new CloudSettings();
        try
        {
            if(File.Exists(Store))
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(Store));
                var root=doc.RootElement;
                if(root.TryGetProperty("Providers",out var list) && list.ValueKind==JsonValueKind.Array)
                {
                    foreach(var item in list.EnumerateArray())
                    {
                        var provider=JsonSerializer.Deserialize<CloudProvider>(item.GetRawText());
                        if(provider==null)continue;
                        provider.Key=Secret.Unprotect(provider.Key);
                        if(provider.Url.Trim().Length>0)settings.Providers.Add(provider);
                    }
                    if(root.TryGetProperty("Active",out var active) && active.GetString() is {} value)settings.Active=value;
                }
                else if(root.TryGetProperty("Base",out var baseUrl))settings.Providers.Add(Legacy(root,baseUrl));
            }
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException or FormatException or NotSupportedException){}
        if(settings.Providers.Count==0)settings.Providers.Add(CloudProvider.DreamTo());
        return settings;
    }
    // 0.8.x stored a single DreamTo endpoint; keep it as one provider.
    static CloudProvider Legacy(JsonElement root,JsonElement baseUrl)
    {
        string Field(string name)=>root.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
        var provider=CloudProvider.DreamTo();
        provider.Url=baseUrl.GetString() is {Length:>0} url?url:CloudPaint.DefaultBase;
        provider.Key=Secret.Unprotect(Field("Key"));
        if(Field("Model") is {Length:>0} model)provider.Model=model;
        return provider;
    }
    internal void Write()
    {
        Directory.CreateDirectory(Library.Data);
        var stored=new Stored(Providers.Select(p=>{
            var copy=p.Clone();
            copy.Key=Secret.Protect(copy.Key);
            return copy;
        }).ToList(),Active);
        Storage.Write(Store,JsonSerializer.Serialize(stored));
    }
    internal void Add(CloudProvider provider)
    {
        int at=Providers.FindIndex(p=>p.Id==provider.Id);
        if(at>=0)Providers[at]=provider.Clone(); else Providers.Add(provider.Clone());
        Active="cloud:"+provider.Id;
        Write();
    }
    internal void Remove(string id)
    {
        Providers.RemoveAll(p=>p.Id==id);
        if(Active=="cloud:"+id)Active="";
        Write();
    }
}

/// Windows DPAPI for the stored API keys. No extra package: the two crypt32 entry points
/// are enough, and they bind the ciphertext to the current user profile.
internal static class Secret
{
    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CryptProtectData(ref Blob input,string? description,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CryptUnprotectData(ref Blob input,IntPtr description,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr handle);
    const uint ForbidUi=0x1;
    internal static string Protect(string text)
    {
        if(text.Length==0)return "";
        byte[] plain=Encoding.UTF8.GetBytes(text);
        var input=new Blob {Size=plain.Length,Data=Marshal.AllocHGlobal(plain.Length)};
        try
        {
            Marshal.Copy(plain,0,input.Data,plain.Length);
            if(!CryptProtectData(ref input,"PixDesk cloud key",IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,ForbidUi,out var output))
                throw new IOException("无法加密 API Key。");
            try
            {
                byte[] cipher=new byte[output.Size];
                Marshal.Copy(output.Data,cipher,0,output.Size);
                return Convert.ToBase64String(cipher);
            }
            finally {LocalFree(output.Data);}
        }
        finally {Marshal.FreeHGlobal(input.Data);}
    }
    internal static string Unprotect(string stored)
    {
        if(string.IsNullOrEmpty(stored))return "";
        byte[] cipher;
        try {cipher=Convert.FromBase64String(stored);}
        catch(FormatException){return "";}
        var input=new Blob {Size=cipher.Length,Data=Marshal.AllocHGlobal(cipher.Length)};
        try
        {
            Marshal.Copy(cipher,0,input.Data,cipher.Length);
            if(!CryptUnprotectData(ref input,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,ForbidUi,out var output))return "";
            try
            {
                byte[] plain=new byte[output.Size];
                Marshal.Copy(output.Data,plain,0,output.Size);
                return Encoding.UTF8.GetString(plain);
            }
            finally {LocalFree(output.Data);}
        }
        finally {Marshal.FreeHGlobal(input.Data);}
    }
}

/// Cloud outpainting on top of the same canvas + mask the local worker consumes, so the
/// lossless composition and the original-pixel verification are shared by both paths.
internal static class CloudPaint
{
    internal const string DefaultBase="https://api.dreamto.ai";
    internal sealed record Job(string Id,string Image,string? Mask,Dimensions Size,string Output,bool First);

    static HttpClient New(HttpMessageHandler? handler)
    {
        var client=handler==null?new HttpClient():new HttpClient(handler,false);
        client.Timeout=TimeSpan.FromMinutes(10);
        return client;
    }
    static string Trim(string url)=>url.Trim().TrimEnd('/');
    static HttpRequestMessage Request(HttpMethod method,string url,string key,string? body=null)
    {
        var request=new HttpRequestMessage(method,url);
        if(key.Trim().Length>0)request.Headers.TryAddWithoutValidation("Authorization","Bearer "+key.Trim());
        if(body!=null)request.Content=new StringContent(body,Encoding.UTF8,"application/json");
        return request;
    }

    // Model ids published by the endpoint (OpenAI shape). The DreamTo preset falls back to
    // its curated list when the endpoint does not answer.
    internal static async Task<List<string>> Models(CloudProvider provider,HttpMessageHandler? handler,CancellationToken ct)
    {
        var found=new List<string>();
        if(provider.Url.Trim().Length>0)
        {
            try
            {
                using var client=New(handler);
                using var request=Request(HttpMethod.Get,Trim(provider.Url)+"/v1/models",provider.Key);
                using var response=await client.SendAsync(request,ct);
                string body=await response.Content.ReadAsStringAsync(ct);
                if(response.IsSuccessStatusCode)
                {
                    using var doc=JsonDocument.Parse(body);
                    if(doc.RootElement.TryGetProperty("data",out var data) && data.ValueKind==JsonValueKind.Array)
                        foreach(var item in data.EnumerateArray())
                        {
                            string? id=item.ValueKind==JsonValueKind.String?item.GetString():
                                item.TryGetProperty("id",out var value)?value.GetString():null;
                            if(!string.IsNullOrWhiteSpace(id) && !found.Contains(id!))found.Add(id!);
                        }
                }
                else if(!provider.Builtin)Failure(response.StatusCode,body);
            }
            catch(Exception e) when(e is IOException or JsonException or HttpRequestException or TaskCanceledException)
            {
                if(!provider.Builtin)throw;
            }
        }
        if(found.Count==0 && provider.Builtin)found.AddRange(DreamToModels.List.Select(m=>m.Id));
        if(found.Count==0)throw new IOException("没有从该地址取到模型列表，请手动填写模型 ID。");
        return found;
    }
    // Free endpoint on DreamTo; used only to show the balance next to the model list.
    internal static async Task<string> Balance(CloudProvider provider,HttpMessageHandler? handler,CancellationToken ct)
    {
        using var client=New(handler);
        using var request=Request(HttpMethod.Get,Trim(provider.Url)+"/v1/balance",provider.Key);
        using var response=await client.SendAsync(request,ct);
        string body=await response.Content.ReadAsStringAsync(ct);
        Failure(response.StatusCode,body);
        using var doc=JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("balance").GetDecimal().ToString("0.######");
    }
    internal static async Task Paint(string dir,CloudProvider provider,bool widescreen,string hint,
        IProgress<int> progress,CancellationToken ct,List<Expansion.Tile>? tiles=null,HttpMessageHandler? handler=null)
    {
        if(provider.Key.Trim().Length==0)throw new InvalidOperationException("请先填写 API Key。");
        if(provider.Model.Trim().Length==0)throw new InvalidOperationException("请先选择或填写模型 ID。");
        if(provider.Url.Trim().Length==0)throw new InvalidOperationException("请先填写服务地址。");
        var jobs=Jobs(dir,tiles);
        using var client=New(handler);
        for(int i=0;i<jobs.Count;i++)
        {
            ct.ThrowIfCancellationRequested();
            int step=Math.Max(1,68/Math.Max(1,jobs.Count));
            progress.Report(20+i*step);
            await One(client,provider,widescreen,hint,jobs[i],ct);
            progress.Report(Math.Min(92,20+(i+1)*step));
        }
    }
    static List<Job> Jobs(string dir,List<Expansion.Tile>? tiles)
    {
        if(tiles==null)
        {
            string canvas=Path.Combine(dir,"canvas.png");
            return [new("canvas",canvas,Path.Combine(dir,"mask.png"),Library.SizeOf(canvas),Path.Combine(dir,"prediction.png"),true)];
        }
        return tiles.Select(t=>{
            string image=Path.Combine(dir,t.Id+".png");
            return new Job(t.Id,image,Path.Combine(dir,t.Id+"-mask.png"),Library.SizeOf(image),Path.Combine(dir,t.Id+"-out.png"),t.First);
        }).ToList();
    }
    static async Task One(HttpClient client,CloudProvider provider,bool widescreen,string hint,Job job,CancellationToken ct)
    {
        byte[] image=await File.ReadAllBytesAsync(job.Image,ct);
        bool masked=provider.Mask && job.Mask!=null;
        byte[]? mask=masked?await File.ReadAllBytesAsync(job.Mask!,ct):null;
        // A per-side hint (split on |) is the only thing that differs between side bands.
        var hints=hint.Split('|',2,StringSplitOptions.TrimEntries);
        string local=hints.Length==0?"":hints[job.First || hints.Length==1?0:1];
        string prompt=Prompts.Cloud(widescreen,local);
        using var response=await Send(client,()=>provider.Protocol==CloudProtocol.Gemini
            ?GeminiRequest(provider,job,image,mask,prompt)
            :OpenAiRequest(provider,job,image,prompt),ct);
        string body=await response.Content.ReadAsStringAsync(ct);
        Failure(response.StatusCode,body);
        byte[] result=provider.Protocol==CloudProtocol.Gemini?GeminiImage(body):await OpenAiImage(client,body,ct);
        Save(result,job.Size,job.Output);
    }
    // Gateways throttle image endpoints hard (429 "too many requests"). The canvas request is
    // idempotent, so back off and retry instead of making the user press generate again.
    static readonly int[] Backoff=[0,6,20,45];
    static async Task<HttpResponseMessage> Send(HttpClient client,Func<HttpRequestMessage> build,CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            int wait=Backoff[Math.Min(attempt,Backoff.Length-1)];
            if(wait>0)await Task.Delay(TimeSpan.FromSeconds(wait),ct);
            using var request=build();
            var response=await client.SendAsync(request,ct);
            if((int)response.StatusCode!=429 || attempt==Backoff.Length-1)return response;
            response.Dispose();
        }
    }

    // ---- requests ------------------------------------------------------

    static HttpRequestMessage GeminiRequest(CloudProvider provider,Job job,byte[] image,byte[]? mask,string prompt)
    {
        var parts=new List<object> {new {text=prompt}};
        parts.Add(new {inlineData=new {mimeType="image/png",data=Convert.ToBase64String(image)},imageMetadata=new {referenceType="BASE_IMAGE"}});
        if(mask!=null)
            parts.Add(new {inlineData=new {mimeType="image/png",data=Convert.ToBase64String(mask)},imageMetadata=new {referenceType="MASK"}});
        var payload=new Dictionary<string,object?> {
            ["contents"]=new[] {new {role="user",parts}},
            ["generationConfig"]=new {responseModalities=new[] {"IMAGE"},imageConfig=new {imageSize=GeminiSize(job.Size)}}
        };
        return Request(HttpMethod.Post,$"{Trim(provider.Url)}/v1beta/models/{provider.Model}:generateContent",provider.Key,JsonSerializer.Serialize(payload));
    }
    static HttpRequestMessage OpenAiRequest(CloudProvider provider,Job job,byte[] image,string prompt)
    {
        var payload=new Dictionary<string,object?> {
            ["model"]=provider.Model,
            ["prompt"]=prompt,
            ["size"]=OpenAiSize(job.Size),
            ["image"]=new[] {"data:image/png;base64,"+Convert.ToBase64String(image)},
            ["response_format"]="b64_json"
        };
        // output_format and enhance_prompt are DreamTo extensions; other OpenAI-compatible
        // gateways may reject unknown fields, so only the preset gets them.
        if(provider.Builtin)
        {
            payload["output_format"]="png";
            // Keep our layout instructions verbatim instead of letting the service rewrite them.
            payload["enhance_prompt"]=false;
        }
        return Request(HttpMethod.Post,$"{Trim(provider.Url)}/v1/images/generations",provider.Key,JsonSerializer.Serialize(payload));
    }
    // Mask editing works up to 2K and accepts an exact pixel size.
    internal static string GeminiSize(Dimensions size)=>
        size.W is >=512 and <=2048 && size.H is >=512 and <=2048?$"{size.W}x{size.H}":"2K";
    // Images generations accept 655,360 - 20,000,000 pixels at 1:3 - 3:1.
    internal static string OpenAiSize(Dimensions size)
    {
        double ratio=(double)size.W/size.H;
        if(ratio<1/3.0 || ratio>3.0)
            throw new InvalidOperationException($"这个接口只接受 1:3 到 3:1 的画布，当前是 {size.W} × {size.H}。请改用 Gemini 协议的服务或本地模型。");
        double area=(double)size.W*size.H;
        double scale=Math.Max(Math.Sqrt(655360.0/area),1);
        scale=Math.Min(scale,Math.Sqrt(20_000_000.0/area));
        int w=Math.Max(256,(int)Math.Round(size.W*scale/8)*8), h=Math.Max(256,(int)Math.Round(size.H*scale/8)*8);
        long px=(long)w*h;
        if(px<655_360 || px>20_000_000)throw new InvalidOperationException($"云端不接受 {w} × {h} 的画布尺寸。");
        return $"{w}x{h}";
    }

    // ---- responses -----------------------------------------------------

    internal static byte[] GeminiImage(string body)
    {
        using var doc=JsonDocument.Parse(body);
        string? finish=null;
        if(doc.RootElement.TryGetProperty("candidates",out var list) && list.ValueKind==JsonValueKind.Array && list.GetArrayLength()>0)
        {
            var candidate=list[0];
            if(candidate.TryGetProperty("finishReason",out var reason))finish=reason.GetString();
            if(candidate.TryGetProperty("content",out var content) && content.TryGetProperty("parts",out var parts))
                foreach(var part in parts.EnumerateArray())
                    if(part.TryGetProperty("inlineData",out var data) && data.TryGetProperty("data",out var value) &&
                        value.GetString() is {Length:>0} encoded)
                        return Convert.FromBase64String(encoded);
        }
        throw new InvalidOperationException(Finish(finish));
    }
    internal static string Finish(string? finish)=>finish switch
    {
        "SAFETY" or "PROHIBITED_CONTENT" or "IMAGE_SAFETY" or "IMAGE_PROHIBITED_CONTENT"=>"云端内容审核未通过，没有生成图片。",
        "NO_IMAGE"=>"云端模型没有生成图片，换个描述或模型再试。",
        "MAX_TOKENS"=>"云端输出被截断，请缩小画布或换模型。",
        _=>"云端没有返回图片"+(finish==null?"。":"（"+finish+"）。")
    };
    static async Task<byte[]> OpenAiImage(HttpClient client,string body,CancellationToken ct)
    {
        using var doc=JsonDocument.Parse(body);
        if(!doc.RootElement.TryGetProperty("data",out var list) || list.ValueKind!=JsonValueKind.Array || list.GetArrayLength()==0)
            throw new InvalidOperationException("云端没有返回图片。");
        var item=list[0];
        if(item.TryGetProperty("b64_json",out var b64) && b64.GetString() is {Length:>0} encoded)return Convert.FromBase64String(encoded);
        if(item.TryGetProperty("url",out var url) && url.GetString() is {Length:>0} link)
        {
            using var response=await client.GetAsync(link,ct);
            if(!response.IsSuccessStatusCode)throw new IOException($"下载云端图片失败（HTTP {(int)response.StatusCode}）。");
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        throw new InvalidOperationException("云端没有返回图片。");
    }
    // The worker contract is an exact pixel size, so any cloud canvas is resampled to it.
    internal static void Save(byte[] data,Dimensions size,string path)
    {
        using var stream=new MemoryStream(data);
        BitmapSource image=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        if(image.Format!=PixelFormats.Bgra32)image=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
        if(image.PixelWidth!=size.W || image.PixelHeight!=size.H)
            image=new FormatConvertedBitmap(new TransformedBitmap(image,
                new ScaleTransform((double)size.W/image.PixelWidth,(double)size.H/image.PixelHeight)),PixelFormats.Bgra32,null,0);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(path);
        encoder.Save(output);
    }
    // DreamTo and most OpenAI-compatible services share this error envelope.
    internal static void Failure(HttpStatusCode status,string body)
    {
        if((int)status is >=200 and <300)return;
        string code="",message="";
        try
        {
            using var doc=JsonDocument.Parse(body);
            if(doc.RootElement.TryGetProperty("error",out var error))
            {
                if(error.ValueKind==JsonValueKind.String)message=error.GetString()??"";
                else
                {
                    if(error.TryGetProperty("code",out var c) && c.GetString() is {} c1)code=c1;
                    if(error.TryGetProperty("message",out var m) && m.GetString() is {} m1)message=m1;
                }
            }
        }
        catch(JsonException){}
        string? known=(int)status switch
        {
            400=>"请求参数不被接受，可能是这个模型不支持该尺寸。",
            401=>"API Key 无效或已失效，请重新填写。",
            402=>"余额不足，请充值或改用免费模型。",
            403=>"这个 API Key 没有调用该模型的权限。",
            404=>"地址或模型 ID 不存在，请检查填写的内容。",
            429=>"请求过于频繁，稍后重试。",
            502 or 503=>"上游生成失败或服务暂时不可用，可以重试（不按次扣费）。",
            _=>null
        };
        string tail=known??(message.Length>0?message:"");
        throw new IOException($"云端返回 HTTP {(int)status}"+(code.Length>0?$" · {code}":"")+"。"+tail);
    }
}
