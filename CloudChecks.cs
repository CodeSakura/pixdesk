using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PixDesk;

internal static partial class Checks
{
    // Serves the cloud endpoints from memory. The whole integration is verified without a key
    // or a network round trip, and both response shapes (inline base64 and link) run.
    internal sealed class FakeCloud:HttpMessageHandler
    {
        internal enum Shape { Gemini, OpenAiInline, OpenAiLink }
        internal Shape Mode=Shape.Gemini;
        internal HttpStatusCode Status=HttpStatusCode.OK;
        internal int Calls;
        internal string Url="";
        internal string Key="";
        internal string Body="";
        internal List<string> Published=["custom-image-1","custom-image-2"];
        internal string Image=FakePng(48,32,90,60,30);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;
            Url=request.RequestUri!.ToString();
            Key=request.Headers.TryGetValues("Authorization",out var values)?string.Join(" ",values):"";
            Body=request.Content==null?"":await request.Content.ReadAsStringAsync(ct);
            if(Status!=HttpStatusCode.OK)
                return Json($"{{\"error\":{{\"code\":\"unauthorized\",\"http_status\":{(int)Status},\"message\":\"nope\",\"request_id\":\"req_x\",\"type\":\"authentication_error\"}}}}",Status);
            if(Url.EndsWith("/v1/balance"))return Json("{\"balance\":12.345678}");
            if(Url.EndsWith("/v1/models"))
                return Json("{\"data\":["+string.Join(",",Published.Select(id=>$"{{\"id\":\"{id}\"}}"))+"]}");
            if(Url.EndsWith(".png"))return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(Convert.FromBase64String(Image))};
            if(Mode==Shape.Gemini)
                return Json($"{{\"candidates\":[{{\"content\":{{\"role\":\"model\",\"parts\":[{{\"inlineData\":{{\"mimeType\":\"image/png\",\"data\":\"{Image}\"}}}}]}},\"finishReason\":\"STOP\",\"index\":0}}],\"modelVersion\":\"gemini-nano-banana-3\",\"responseId\":\"r\"}}");
            return Json(Mode==Shape.OpenAiLink
                ?"{\"created\":1,\"data\":[{\"url\":\"https://fake.provider.test/out.png\"}],\"output_format\":\"png\",\"size\":\"1024x1024\"}"
                :$"{{\"created\":1,\"data\":[{{\"b64_json\":\"{Image}\"}}],\"output_format\":\"png\",\"size\":\"1024x1024\"}}");
        }
        static HttpResponseMessage Json(string body,HttpStatusCode status=HttpStatusCode.OK)=>
            new(status){Content=new StringContent(body,Encoding.UTF8,"application/json")};
    }
    internal static string FakePng(int w,int h,byte b,byte g,byte r)
    {
        var pixels=new byte[w*h*4];
        for(int i=0;i<w*h;i++){pixels[i*4]=b;pixels[i*4+1]=g;pixels[i*4+2]=r;pixels[i*4+3]=255;}
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4)));
        using var stream=new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }

    // Providers, credentials, size windows and error mapping: no window, no network.
    // Real end-to-end call against a live service, using the key from the environment so no
    // credential is ever stored in the repository. Only runs with --cloud-live.
    internal static async Task CheckCloudLive(TextWriter log,string? url,string? model,string key)
    {
        if(string.IsNullOrWhiteSpace(key))
        {
            log.WriteLine("SKIP live cloud call: set PIXDESK_CLOUD_KEY first");
            return;
        }
        var provider=new CloudProvider {
            Name="live",Url=string.IsNullOrWhiteSpace(url)?CloudPaint.DefaultBase:url!,
            Key=key,Model=string.IsNullOrWhiteSpace(model)?"MiniMax-H3-Image":model!,
            // Mirrors what the window stores: a DreamTo address keeps the preset behaviour.
            Protocol=CloudProtocol.OpenAi,
            Builtin=(url??CloudPaint.DefaultBase).Contains("dreamto.ai",StringComparison.OrdinalIgnoreCase)
        };
        log.WriteLine($"live: {provider.Url} · {provider.Model}");
        try {log.WriteLine($"live balance: ${await CloudPaint.Balance(provider,null,default)}");}
        catch(IOException ex){log.WriteLine("live balance: "+ex.Message);}
        List<string> models;
        try {models=await CloudPaint.Models(provider,null,default);}
        catch(Exception ex) when(ex is IOException or HttpRequestException or JsonException)
        {
            // A rejected key or an unreachable host is a result, not a crash: report it and stop.
            log.WriteLine("FAIL live cloud: "+ex.Message);
            return;
        }
        log.WriteLine($"live models ({models.Count}): "+string.Join(", ",models.Take(24)));
        Require(models.Count>0,"live model list");
        // A real outpaint on the same canvas the window would send, then the shared pixel check.
        string dir=Directory.CreateDirectory(Path.GetFullPath("live")).FullName;
        string picture=File.Exists("vertical-2x3.png")?Path.GetFullPath("vertical-2x3.png"):Path.GetFullPath("test.png");
        var plan=Expansion.Plan(Library.SizeOf(picture),new Display("live",8,0,0,1440,2560),.5);
        plan.Prepare(picture,dir);
        var canvas=Library.SizeOf(Path.Combine(dir,"canvas.png"));
        var watch=System.Diagnostics.Stopwatch.StartNew();
        try {await CloudPaint.Paint(dir,provider,false,"",new Progress<int>(),default,null,null);}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or HttpRequestException)
        {
            log.WriteLine($"FAIL live outpaint after {watch.Elapsed.TotalSeconds:0.0}s: "+ex.Message);
            return;
        }
        watch.Stop();
        log.WriteLine($"live paint: {watch.Elapsed.TotalSeconds:0.0}s · canvas {canvas.W} × {canvas.H} → prediction {Library.SizeOf(Path.Combine(dir,"prediction.png"))}");
        string output=Path.Combine(dir,"live-outpaint.png");
        plan.Composite(picture,Path.Combine(dir,"prediction.png"),output,default);
        Require(Library.SizeOf(output)==new Dimensions(plan.W,plan.H),"live composite size");
        log.WriteLine($"PASS live cloud outpaint: {provider.Model} returned a usable canvas · {output}");
    }

    internal static void CheckCloudRules(TextWriter log)
    {
        string store=Path.Combine(Library.Data,"cloud.json");
        Directory.CreateDirectory(Library.Data);
        if(File.Exists(store))File.Delete(store);
        Require(CloudSettings.Read().Providers.Count==1 && CloudSettings.Read().Providers[0].Builtin,"DreamTo preset on first run");
        var settings=CloudSettings.Read();
        var mine=new CloudProvider {Name="我的中转",Url="https://proxy.example.com",Key="sk-check-0123456789",Model="custom-image-1"};
        settings.Add(mine);
        var back=CloudSettings.Read();
        if(!back.Providers.Any(p=>p.Name=="我的中转" && p.Key=="sk-check-0123456789" && p.Model=="custom-image-1"))
            throw new Exception("provider round trip");
        Require(!File.ReadAllText(store).Contains("sk-check-0123456789"),"keys stored encrypted");
        Require(back.Find(mine.Id) is {} found && found.Host=="proxy.example.com" && found.Label=="我的中转","provider lookup");
        // The single-endpoint file written by 0.8.x becomes one provider.
        File.WriteAllText(store,"""{"Key":"sk-legacy-0001","Base":"https://api.dreamto.ai","Model":"MiniMax-H3-Image"}""");
        var migrated=CloudSettings.Read();
        Require(migrated.Providers.Count==1 && migrated.Providers[0].Model=="MiniMax-H3-Image" &&
            migrated.Providers[0].Key=="",$"legacy file migrates ({migrated.Providers.Count})");
        migrated.Remove(migrated.Providers[0].Id);
        // An empty list falls back to the DreamTo preset so the panel is never unusable.
        var after=CloudSettings.Read();
        Require(after.Providers.Count==1 && after.Providers[0].Builtin && after.Providers[0].Id=="dreamto","preset returns when the list empties");
        if(File.Exists(store))File.Delete(store);

        Require(CloudPaint.GeminiSize(new Dimensions(1536,2048))=="1536x2048","gemini exact pixel size");
        Require(CloudPaint.GeminiSize(new Dimensions(300,900))=="2K","gemini fallback size");
        var parts=CloudPaint.OpenAiSize(new Dimensions(704,1536)).Split('x').Select(int.Parse).ToArray();
        Require((long)parts[0]*parts[1]>=655360 && (long)parts[0]*parts[1]<=20_000_000,"openai pixel window");
        Require(Math.Abs((double)parts[0]/parts[1]-704.0/1536)<0.02,"openai keeps aspect");
        bool refused=false;
        try {CloudPaint.OpenAiSize(new Dimensions(3200,600));} catch(InvalidOperationException){refused=true;}
        Require(refused,"openai aspect guard");
        void Message(HttpStatusCode status,string expected)
        {
            try {CloudPaint.Failure(status,"{}");throw new Exception("accepted "+status);}
            catch(IOException ex){Require(ex.Message.Contains(expected),$"{status}: "+ex.Message);}
        }
        Message(HttpStatusCode.Unauthorized,"API Key");
        Message(HttpStatusCode.PaymentRequired,"余额");
        Message((HttpStatusCode)429,"频繁");
        Message(HttpStatusCode.BadGateway,"重试");
        Message((HttpStatusCode)400,"参数");
        Require(CloudPaint.Finish("SAFETY").Contains("审核") && CloudPaint.Finish("NO_IMAGE").Contains("没有生成"),"finish reasons");
        Require(DreamToModels.List.Any(m=>m.Id=="MiniMax-H3-Image" && m.Free),"free preset model listed");
        // The local CLIP encoders drop everything after 77 tokens, so the compressed variant
        // has to stay well inside that and still carry every constraint.
        foreach(bool wide in new[]{true,false})
        {
            string local=Prompts.Local(wide);
            int words=local.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length;
            // Rough token budget: ~1.5 CLIP tokens per word here, so 34 words stays under 77.
            Require(words<=34 && local.Length<=240,$"local prompt stays short ({words} words, {local.Length} chars)");
            Require(local.Contains(wide?"16:9":"9:16") && local.Contains("keep original unchanged") &&
                local.Contains("same subject") && local.Contains("matching perspective") && local.Contains("seamless") &&
                local.Contains("watermark") && local.Contains("no duplicate subject"),"local prompt constraints");
        }
        string cloud=Prompts.Cloud(true,"soft sky");
        Require(cloud.Contains("widescreen 16:9") && cloud.Contains("uncropped and unstretched") &&
            cloud.EndsWith("soft sky",StringComparison.Ordinal),"cloud prompt wording and hint");
        // The worker composes hint first, then the host instruction, and keeps its old text
        // when no instruction is sent.
        using(var worker=new StreamReader(Library.Resource("inference.py")))
        {
            string code=worker.ReadToEnd();
            Require(code.Contains("job.get(\"prompt\")") && code.Contains("describe(local, focus, base)"),
                "worker uses the host instruction");
        }
        log.WriteLine("PASS cloud providers, encrypted keys, legacy migration, size windows and error mapping");
    }

    // Full cloud outpaint: canvas, bands, both protocols, the model list and the pixel check.
    internal static async Task CheckCloudPaint(TextWriter log)
    {
        string dir=Directory.CreateDirectory(Path.Combine(Path.GetFullPath("cloud"),"canvas")).FullName;
        var plan=Expansion.Plan(Library.SizeOf("test.png"),new Display("cloud",1,0,0,1920,1200),.5);
        plan.Prepare("test.png",dir);
        var canvas=Library.SizeOf(Path.Combine(dir,"canvas.png"));
        var progress=new Progress<int>();

        // The DreamTo preset: Gemini protocol, mask parts, exact canvas size.
        var dreamto=CloudProvider.DreamTo();
        dreamto.Key="dt-check-key";
        var fake=new Checks.FakeCloud();
        await CloudPaint.Paint(dir,dreamto,true,"soft sky",progress,default,null,fake);
        Require(fake.Calls==1 && fake.Url.EndsWith(":generateContent") && fake.Url.Contains(dreamto.Model),"gemini endpoint");
        Require(fake.Key=="Bearer dt-check-key","provider key sent");
        Require(fake.Body.Contains("\"referenceType\":\"BASE_IMAGE\"") && fake.Body.Contains("\"referenceType\":\"MASK\""),"gemini mask parts");
        Require(fake.Body.Contains("widescreen 16:9") && fake.Body.Contains("uncropped and unstretched") &&
            fake.Body.Contains("do not repeat the main subject") && fake.Body.Contains("soft sky"),"default outpaint prompt");
        Require(fake.Body.Contains($"\"imageSize\":\"{canvas.W}x{canvas.H}\"") || fake.Body.Contains("\"imageSize\":\"2K\""),"gemini canvas size");
        Require(Library.SizeOf(Path.Combine(dir,"prediction.png"))==canvas,"prediction keeps the canvas size");
        plan.Composite("test.png",Path.Combine(dir,"prediction.png"),Path.Combine(dir,"gemini.png"),default);
        Require(Library.SizeOf(Path.Combine(dir,"gemini.png"))==new Dimensions(plan.W,plan.H),"gemini composite size");

        // A user added endpoint: its own URL, key and model, OpenAI image protocol.
        var custom=new CloudProvider {Name="我的中转",Url="https://proxy.example.com/api",Key="sk-custom",Model="custom-image-1"};
        fake=new FakeCloud {Mode=FakeCloud.Shape.OpenAiInline};
        await CloudPaint.Paint(dir,custom,false,"hair",progress,default,null,fake);
        Require(fake.Url=="https://proxy.example.com/api/v1/images/generations","custom endpoint: "+fake.Url);
        Require(fake.Key=="Bearer sk-custom" && fake.Body.Contains("\"model\":\"custom-image-1\""),"custom model and key");
        Require(fake.Body.Contains("\"image\":[\"data:image/png;base64,") && !fake.Body.Contains("referenceType"),"reference image body");
        Require(fake.Body.Contains("tall 9:16"),"tall variant for a portrait canvas");
        // DreamTo-only fields must not leak to other gateways.
        Require(!fake.Body.Contains("output_format") && !fake.Body.Contains("enhance_prompt"),"no DreamTo-only fields on a custom endpoint");
        plan.Composite("test.png",Path.Combine(dir,"prediction.png"),Path.Combine(dir,"custom.png"),default);
        Require(Library.SizeOf(Path.Combine(dir,"custom.png"))==new Dimensions(plan.W,plan.H),"custom composite size");

        // A link answer is downloaded; bands are one request each.
        fake=new FakeCloud {Mode=FakeCloud.Shape.OpenAiLink};
        await CloudPaint.Paint(dir,custom,false,"",progress,default,null,fake);
        Require(fake.Calls==2 && Library.SizeOf(Path.Combine(dir,"prediction.png"))==canvas,"link download path");
        var tiles=plan.Tiles();
        plan.PrepareDetail("test.png",dir,tiles,default);
        fake=new FakeCloud();
        await CloudPaint.Paint(dir,dreamto,false,"sky | floor",progress,default,tiles,fake);
        Require(fake.Calls==tiles.Count,"one request per side band");
        foreach(var tile in tiles)
            Require(Library.SizeOf(Path.Combine(dir,tile.Id+"-out.png"))==Library.SizeOf(Path.Combine(dir,tile.Id+".png")),"band output size");
        plan.Composite("test.png",dir,Path.Combine(dir,"tiles.png"),default,tiles);
        Require(Library.SizeOf(Path.Combine(dir,"tiles.png"))==new Dimensions(plan.W,plan.H),"band composite size");

        // The model list comes from the endpoint; DreamTo falls back to its curated list.
        Require((await CloudPaint.Models(custom,new FakeCloud(),default)).SequenceEqual(["custom-image-1","custom-image-2"]),"model list from endpoint");
        Require((await CloudPaint.Models(dreamto,new FakeCloud {Status=HttpStatusCode.NotFound},default)).Count>=4,"curated fallback for the preset");
        bool listed=false;
        try {await CloudPaint.Models(custom,new FakeCloud {Status=HttpStatusCode.NotFound},default);}
        catch(IOException){listed=true;}
        Require(listed,"a custom endpoint reports its own failure");

        bool missing=false;
        try {await CloudPaint.Paint(dir,new CloudProvider {Url="https://x.test"},false,"",progress,default,null,new FakeCloud());}
        catch(InvalidOperationException){missing=true;}
        Require(missing,"missing key refused");
        fake=new FakeCloud {Status=HttpStatusCode.PaymentRequired};
        try {await CloudPaint.Paint(dir,dreamto,false,"",progress,default,null,fake);throw new Exception("402 accepted");}
        catch(IOException ex){Require(ex.Message.Contains("余额"),ex.Message);}
        Require(await CloudPaint.Balance(dreamto,new FakeCloud(),default)=="12.345678","balance read");
        log.WriteLine("PASS cloud outpaint: preset and custom endpoints, canvas and bands, model list, pixel check");
    }
}

public partial class MainWindow
{
    // The same path through the window: add a service, fetch its models, generate, save, remove.
    internal async Task CheckCloudWindow(TextWriter log,Action<string,Window?> snapshot)
    {
        string store=Path.Combine(Library.Data,"cloud.json");
        if(File.Exists(store))File.Delete(store);
        var screen=new Display("cloud-window",10,0,0,1440,2560);
        string original=Path.GetFullPath("vertical-2x3.png");
        var win=new ExpandWindow(this,screen,PicturePipeline.PictureKey.Read(original),Library.SizeOf(original),Library.Load(original,1280))
            {Owner=this,ShowInTaskbar=false,Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
        win.Show();
        await Task.Delay(150);
        var fake=new Checks.FakeCloud();
        win.CloudHandler=fake;
        Checks.Require(win.CloudPanel.Visibility==Visibility.Collapsed,"cloud section starts collapsed");
        // The DreamTo preset ships configured, so one service is already usable.
        Checks.Require(((string)win.CloudToggle.Content).Contains("已添加 1"),"toggle shows the count: "+win.CloudToggle.Content);
        win.CloudToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Checks.Require(win.CloudPanel.Visibility==Visibility.Visible,"cloud section toggles open");
        // Fill the form the way a user would, fetch the model list, then add the service.
        win.CloudName.Text="我的中转";
        win.CloudUrl.Text="https://proxy.example.com";
        win.CloudKey.Password="sk-check";
        await Task.Delay(60);
        Checks.Require(win.NameHint.Visibility==Visibility.Collapsed && win.KeyHint.Visibility==Visibility.Collapsed,"placeholders clear while typing");
        win.CloudFetch.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        for(int i=0;i<80 && win.CloudModel.Items.Count==0;i++)await Task.Delay(50);
        Checks.Require(win.CloudModel.Items.Count==2 && win.CloudHint.Text.Contains("2 个模型"),"fetched models: "+win.CloudHint.Text);
        win.CloudModel.Text="custom-image-1";
        var framesBefore=win.Engine.Items.Count;
        win.CloudSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Task.Delay(80);
        Checks.Require(win.Engine.Items.Count==framesBefore+1 && win.Engine.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
            ((ExpandWindow.EngineOption)item.Tag).Cloud?.Model=="custom-image-1","adding a service adds an engine: "+win.CloudHint.Text);
        Checks.Require(win.CloudHint.Text.Contains("已添加"),win.CloudHint.Text);
        Checks.Require(CloudSettings.Read().Providers.Any(p=>p.Name=="我的中转" && p.Key=="sk-check"),"service stored");
        win.UpdateLayout();
        Checks.Require(win.CloudSave.IsVisible && win.CloudSave.ActualWidth>10 && win.CloudRemove.IsVisible && win.CloudRemove.ActualWidth>10,
            $"cloud buttons laid out (save {win.CloudSave.ActualWidth:0} remove {win.CloudRemove.ActualWidth:0} list {win.CloudList.ActualWidth:0})");
        snapshot("cloud",win);
        // Generate through the selected service, save, then remove it again.
        fake.Mode=Checks.FakeCloud.Shape.OpenAiInline;
        await win.GenerateAsync();
        Checks.Require(win.Use.IsEnabled && fake.Calls>=2,"cloud generation: "+win.Note.Text);
        Checks.Require(win.Note.Text.Contains("云端") && win.Note.Text.Contains("校验通过"),win.Note.Text);
        win.Keep.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Checks.Require(!win.Keep.IsEnabled,"cloud save: "+win.Note.Text);
        var saved=Directory.EnumerateFiles(Path.Combine(Library.Root,"扩图"),"*我的中转*.png").ToArray();
        Checks.Require(saved.Length==1,"saved name carries the service: "+string.Join(",",saved.Select(Path.GetFileName)));
        win.CloudRemove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Task.Delay(80);
        Checks.Require(win.Engine.Items.Count==framesBefore && !CloudSettings.Read().Providers.Any(p=>p.Name=="我的中转"),"service removed");
        win.Close();
        Inference.Engine=nameof(ExpansionModel.Sdxl);
        log.WriteLine("PASS cloud service form: fetch models, add, generate, tagged save, remove");
    }

    // A picture that already matches the screen must not lock the panel, and another screen
    // must be one click away.
    internal async Task CheckExpandScreens(TextWriter log)
    {
        var screens=Screens.Read();
        var portrait=screens.FirstOrDefault(d=>d.Portrait);
        var landscape=screens.FirstOrDefault(d=>!d.Portrait);
        if(portrait==null || landscape==null)
        {
            log.WriteLine("SKIP expansion screen switch: the host has only one orientation");
            return;
        }
        string exact=Path.GetFullPath("exact-screen.png");
        Framing.Export(Library.Load("test.png"),new Rect(0,0,1,1),false,portrait.W,portrait.H,exact);
        var win=new ExpandWindow(this,portrait,PicturePipeline.PictureKey.Read(exact),Library.SizeOf(exact),Library.Load(exact,1280))
            {Owner=this,ShowInTaskbar=false,Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
        win.Show();
        await Task.Delay(180);
        Checks.Require(!win.GenerateButton.IsEnabled && win.StatusText.Text.Contains("无需扩图"),"exact ratio is refused: "+win.StatusText.Text);
        Checks.Require(win.Engine.IsEnabled && win.ScreenBox.IsEnabled && win.Place.IsEnabled && win.CloudToggle.IsEnabled &&
            win.Hint.IsEnabled,"panel stays usable: "+win.StatusText.Text);
        Checks.Require(win.ScreenBox.Items.Count==screens.Count,"screen list is complete");
        win.ScreenBox.SelectedItem=landscape;
        await Task.Delay(150);
        Checks.Require(win.GenerateButton.IsEnabled && win.StatusText.Text.Contains("可以"),"switching screens unblocks: "+win.StatusText.Text);
        win.Close();
        File.Delete(exact);
        log.WriteLine("PASS expansion panel stays usable on an unsuitable screen and re-plans after a switch");
    }
}
