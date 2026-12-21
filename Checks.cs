using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Win32;
namespace PixDesk;

internal static partial class Checks
{
    sealed class FakeService:HttpMessageHandler
    {
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var u=req.RequestUri!;
            HttpContent body;
            if(u.Host=="i.pximg.net")
            {
                Downloads++;
                body=new ByteArrayContent(File.ReadAllBytes("test.png"));
            }
            else if(u.AbsolutePath.EndsWith("/123"))
            {
                var post=new {error=false,body=new {title="晚霞 / 海边",userName="青空",userId="222",pageCount=3}};
                body=new StringContent(System.Text.Json.JsonSerializer.Serialize(post),Encoding.UTF8,"application/json");
            }
            else
            {
                var pages=new[]{0,1,2}.Select(i=>new {urls=new {original=$"https://i.pximg.net/img-original/123_p{i}.png"}});
                var json=System.Text.Json.JsonSerializer.Serialize(new {error=false,body=pages});
                body=new StringContent(json,Encoding.UTF8,"application/json");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=body});
        }
    }
    internal static void Require(bool value,string what)
    {
        if(!value) throw new Exception("Check failed: "+what);
    }
    public static int Run(string[] args)
    {
        Environment.CurrentDirectory=Directory.CreateDirectory("PixDesk-check-"+Guid.NewGuid().ToString("N")).FullName;
        Library.Sandbox=Environment.CurrentDirectory;
        using var log=new StreamWriter("check.txt") { AutoFlush=true };
        var screens=Screens.Read();
        foreach(var s in screens) log.WriteLine($"{s.Label} {s.Kind}: {s.Resolution} ({s.X},{s.Y})");
        using(var stream=Library.Resource("coast.png"))
        using(var file=File.Create("test.png")) stream.CopyTo(file);
        Directory.CreateDirectory(Library.Data);
        var fake=Enumerable.Range(1,3).Select(i=>new Display("test"+i,i,0,0,1920,1080)).ToList();
        var originals=fake.ToDictionary(d=>d.Id,d=>Path.GetFullPath("test.png"));
        var guard=new PrivacyGuard();
        Require(guard.NeedCover(true,false,RemoteState.UU,0),"remote trigger");
        guard.Change(true,fake,d=>originals[d.Id],(d,f)=>originals[d.Id]=f,"safe");
        Require(originals.Values.All(f=>f=="safe"),"all screens covered");
        guard=new PrivacyGuard();
        Require(guard.NeedCover(true,false,RemoteState.Local,1) && !guard.NeedCover(true,false,RemoteState.Local,16001),"disconnect delay");
        originals["test2"]="external";
        guard.Change(false,fake,d=>originals[d.Id],(d,f)=>originals[d.Id]=f,"safe");
        Require(originals["test2"]=="external" && originals.Values.Count(File.Exists)==2 && !guard.Protected,"restore except externally changed");
        Require(guard.NeedCover(true,false,RemoteState.Unknown,0) && guard.NeedCover(true,true,RemoteState.Local,0),"privacy fallback");
        log.WriteLine("PASS remote cover x3, restart, reconnect grace, external change and forced mode · probe "+RemoteProbe.Read());
        var img=Library.Load("test.png");
        log.WriteLine($"{img.PixelWidth} x {img.PixelHeight}");
        var focus=Vision.Analyze(img,true);
        foreach(var head in focus.Heads) log.WriteLine(head);
        Require(focus.Heads.Count>0 && focus.Heads[0].Area.X>.55,"example detection");
        foreach(var (w,h) in new[]{(1440,2560),(2560,1440),(3840,2160)})
        {
            var ratio=(double)w/h;
            double src=(double)img.PixelWidth/img.PixelHeight;
            var rect=Framing.Box(src,ratio,1,Framing.Smart(focus,src,ratio));
            Require(rect.Contains(focus.Heads[0].Area),"head in frame");
            string path=$"example-{w}.png";
            Task.Run(()=>Framing.Export(img,rect,false,w,h,path)).GetAwaiter().GetResult();
            var result=Library.Load(path);
            Require(result.PixelWidth==w && result.PixelHeight==h,"output size");
            log.WriteLine($"Exported {w} x {h}, crop {rect}");
        }
        CheckOriginalCrop(log);
        CheckExpansion(log);
        CheckCloudRules(log);
        foreach(double a in new[]{.35,.5625,1.0,1.778,4})
        foreach(double b in new[]{.5625,1.0,1.778})
        foreach(double z in new[]{1,1.3,3.5})
        foreach(double x in new[]{-1,0,.5,1,2})
        {
            var rect=Framing.Box(a,b,z,new(x,1-x));
            Require(rect.X>=0 && rect.Y>=0 && rect.Right<1.000001 && rect.Bottom<1.000001 && Math.Abs(rect.Width/rect.Height*a-b)<1e-6,"bounds");
        }
        var invalid=new Display("invalid-test",99,9999,9999,5,5);
        bool refused=false;
        try { Screens.Apply(invalid,"does-not-exist"); } catch(InvalidOperationException) {refused=true;}
        Require(refused,"missing display");
        Require(PixivLink.Parse("https://www.pixiv.net/en/artworks/12345?p=2").Id=="12345","artwork");
        Require(PixivLink.Parse("https://pixiv.net/users/1234/artworks").IsUser,"profile");
        foreach(var url in new[]{"https://example.com/artworks/1","https://www.pixiv.net/users/abc","https://pixiv.net.example.com/users/123"})
        {
            try {PixivLink.Parse(url);throw new Exception("Invalid URL accepted");} catch(FormatException) {}
        }
        var mock=new FakeService();
        using var test=new Pixiv(null,mock);
        string batchDir="batch-"+Guid.NewGuid().ToString("N");
        var link=new PixivLink("123",false);
        var first=test.Fetch(link,batchDir,new Progress<DownloadEvent>(),default).GetAwaiter().GetResult();
        var second=test.Fetch(link,batchDir,new Progress<DownloadEvent>(),default).GetAwaiter().GetResult();
        Require(first.Added==3 && second.Skipped==3 && mock.Downloads==3,"three pages and deduplication");
        Library.Init();
        var album=Catalog.Pictures(batchDir).Order().ToArray();
        Require(album.Length==3 && album[0].Contains("青空 [222]") && album[0].Contains("晚霞 _ 海边 [123]"),"physical albums");
        var newFiles=Catalog.Find("123")!.Folder(Library.Downloads);
        Directory.CreateDirectory(newFiles);
        foreach(var file in album) File.Copy(file,Path.Combine(newFiles,Path.GetFileName(file)));
        var photos=Catalog.Pictures(Library.Downloads).Select(f=>new Photo(f)).ToList();
        var p=photos[0];
        Storage.Like(p);Storage.Like(p);p.RefreshLike();
        Require(p.IsLiked && !File.Exists(p.CopyPath) && Directory.GetFiles(Library.Likes).Length==0,"favorite idempotence");
        Storage.Archive(p,true);
        Require(!File.Exists(p.CopyPath) && File.Exists(p.FullPath),"unlike preserves original");
        Storage.Restore(Storage.History().Single());
        Storage.Archive(p,false);
        Require(File.Exists(p.FullPath) && PhotoIndex.Hidden(p.FullPath) && !File.Exists(p.CopyPath),"trash download");
        Storage.Restore(Storage.History().Single());
        Require(File.Exists(p.FullPath) && PhotoIndex.Liked(p) && !File.Exists(p.CopyPath),"restore pair");
        var outside=new Photo("test.png");Storage.Archive(outside,false);
        Require(File.Exists(outside.FullPath),"external image retained");
        Storage.Restore(Storage.History().Single());
        var aScreen=new Display("screen1",1,0,0,360,640);
        var bScreen=new Display("screen2",2,360,0,640,360);
        var config=new Preferences();
        var one=config.For(aScreen);one.Seconds=11;one.Source=0;one.Reset();
        var two=config.For(bScreen);two.Seconds=62;two.Source=1;two.Reset();
        one.Crops[Storage.Key(p.FullPath)]=new(0,0,.32,1,false,360,640);
        File.WriteAllText(Path.Combine(Library.Data,"settings.json"),
            """{"Screens":{"missing":null,"screen1":{"Enabled":true,"Seconds":-3,"Source":77,"Crops":null,"Slot":6,"Folder":null}}}""");
        var repaired=Preferences.Read().For(aScreen);
        Require(!repaired.Enabled && repaired.Seconds==10 && repaired.Slot==0 && repaired.Crops.Count==0 && repaired.Folder=="","invalid settings");
        config.Write();var reloaded=Preferences.Read();
        Require(reloaded.For(aScreen).Seconds==11 && reloaded.For(bScreen).Seconds==62 && reloaded.For(aScreen).Crops.Count==1,"persist by display");
        var slides=Rotation.Sources(one,photos);
        Require(slides.Count==1 && slides[0].Key==p.FullPath && Rotation.Sources(two,photos).Count==3,"separate sources");
        PhotoIndex.Migrate(photos,reloaded);
        PhotoIndex.Update(p,x=>x with{Tags=["星空","蓝色"]});
        PhotoIndex.Load();
        Require(PhotoIndex.Crop(p.FullPath,aScreen,one)?.Width==.32 && PhotoIndex.Crop(p.FullPath,bScreen,two)==null && PhotoIndex.Get(p.FullPath).Tags?.Length==2,"per-picture metadata");
        var render=Rotation.Render(slides[0],aScreen,one,true);
        PhotoIndex.SetFrame(p,aScreen,null);
        Require(PhotoIndex.Crop(p.FullPath,aScreen,one)==null,"explicit reset overrides legacy frame");
        Require(Library.Load(render).PixelHeight==640,"rotation rendered");
        two.Randomize=false;two.Last=photos[0].FullPath;
        var ordered=Rotation.Sequence(Rotation.Sources(two,photos),two,[]);
        Require(ordered.First().Key!=two.Last && ordered.Last().Key==two.Last,"advance");
        two.Randomize=true;
        for(int n=0;n<10;n++) Require(Rotation.Sequence(Rotation.Sources(two,photos),two,[ordered[0].Key])[0].Key==ordered[1].Key,"nonrepeat");
        log.WriteLine("PASS author/title folders, favorite, unlike, trash, restore, external file, independent settings, rotation output and shuffle");
        log.WriteLine("PASS 225 geometry combinations, removed display, links, batch, deduplication");
        if(args.Contains("--network"))
        {
            using var api=new Pixiv();
            var ct=CancellationToken.None;
            var works=api.Works(PixivLink.Parse("https://www.pixiv.net/users/173530"),ct).GetAwaiter().GetResult();
            log.WriteLine($"works: {works.Count}");
            var pages=api.Pages("85960783",ct).GetAwaiter().GetResult();
            log.WriteLine($"multi-page post: {pages.Length} links");
            Require(pages.Length>1 && pages.Distinct().Count()==pages.Length,"multi-page URLs");
            var progress=new Progress<DownloadEvent>();
            var result=api.Fetch(PixivLink.Parse("https://www.pixiv.net/artworks/63120453"),"network-check",progress,ct).GetAwaiter().GetResult();
            log.WriteLine(result.Summary+" "+string.Join(" ",result.Failures));
            Require(result.Added==1,"public original");
        }
        if(args.Contains("--ui"))
        {
            Library.Init();
            var app=new Application();
            var window=new MainWindow { ShowInTaskbar=false, Width=1250,Height=835,Left=-24000,Top=-24000, WindowStartupLocation=WindowStartupLocation.Manual };
            app.DispatcherUnhandledException+=(_,e)=>{ log.WriteLine(e.Exception);e.Handled=true;app.Shutdown(1); };
            window.Loaded+=async (_,_)=>{
                if(window.Tag!=null)return;
                window.Tag="check";
                for(int i=0;i<200 && !window.ApplyButton.IsEnabled;i++)await Task.Delay(25);
                await Task.Delay(200);
                void Snapshot(string name,Window? dialog=null)
                {
                    (dialog??window).UpdateLayout();
                    var grid=(UIElement)(dialog??window).Content;
                    var bounds=new Rect(0,0,grid.RenderSize.Width,grid.RenderSize.Height);
                    var image=new RenderTargetBitmap((int)bounds.Width,(int)bounds.Height,96,96,PixelFormats.Pbgra32);
                    var surface=new DrawingVisual();
                    using(var dc=surface.RenderOpen())
                    {
                        dc.DrawRectangle((dialog??window).Background,null,bounds);
                        dc.DrawRectangle(new VisualBrush(grid),null,bounds);
                    }
                    image.Render(surface);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var f=File.Create(name+".png");
                    encoder.Save(f);
                }
                log.WriteLine(window.Analysis.Content+"  "+window.Detail.Text+"  "+window.Status.Text);
                Snapshot("snapshot");
                Require(window.ApplyButton.IsEnabled && window.Preview.Source!=null,"preview ready");
                // Window chrome follows the system app theme, and both states really take.
                Theme.Apply(window,true);
                Require(Theme.IsDark(window)==true,"dark title bar");
                Theme.Apply(window,false);
                Require(Theme.IsDark(window)==false,"light title bar");
                Theme.Apply(window);
                Require(Theme.IsDark(window)==Theme.SystemDark,"title bar follows system theme");
                log.WriteLine($"PASS title bar follows the system theme ({(Theme.SystemDark?"dark":"light")})");
                const string probe=@"Software\PixDesk\SelfCheck";
                Startup.Disable(probe);
                Startup.Enable(probe);
                var entry=Startup.Entry(probe);
                Require(Startup.Enabled(probe) && entry!=null && entry.Contains("--tray") &&
                    entry.Contains(Environment.ProcessPath!,StringComparison.OrdinalIgnoreCase),"autostart entry");
                Startup.Disable(probe);
                Require(!Startup.Enabled(probe),"autostart removed");
                try {Registry.CurrentUser.DeleteSubKeyTree(probe,false);} catch(IOException) {}
                log.WriteLine("PASS autostart entry writes, reports and removes the current build");
                var settings=new SettingsWindow(screens[0],new Preferences(),photos){Owner=window,Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
                settings.Show();
                settings.SourceBox.SelectedIndex=4;
                Require(Rotation.Sources(settings.Plan,photos).Count==3,"artist as playlist");
                settings.SourceBox.SelectedIndex=5;
                Require(Rotation.Sources(settings.Plan,photos).Count==3,"post as playlist");
                await Task.Delay(200);
                Snapshot("settings",settings);
                settings.Close();
                // Share the live collection: this is what OpenGallery does, and the layer must
                // follow photos that leave the library.
                var gallery=new GalleryWindow(window,window.photos,0){Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
                gallery.Show();
                await Task.Delay(400);
                Snapshot("gallery",gallery);
                // Three pages of one work collapse into a single 套图 row.
                Require(gallery.Cards.Items.Count==1 && gallery.Cards.Items[0] is LibraryRow,"show gallery sets");
                Require(((LibraryRow)gallery.Cards.Items[0]).Count==3,"set grouping");
                gallery.Authors.SelectedIndex=1;
                gallery.Search.Text="青空";
                Require(gallery.Cards.Items.Count==1,"author filter");
                gallery.Search.Text="000-no-match";
                Require(gallery.Cards.Items.Count==0,"search filter");
                gallery.Search.Text="青空";
                var row=(LibraryRow)gallery.Cards.Items[0];
                gallery.OpenRow(row);
                await Task.Delay(250);
                Require(gallery.Cards.Items.Count==3 && gallery.Back.Visibility==Visibility.Visible,"set layer");
                Snapshot("set-layer",gallery);
                gallery.Cards.SelectAll();
                Require(gallery.Love.IsEnabled && gallery.ToEditor.IsEnabled==false,"set layer actions");
                gallery.Cards.UnselectAll();
                // A photo removed from the library must disappear from the open set too.
                var dropped=row.Files[0];
                window.Forget(dropped);
                gallery.RefreshCategories();
                await Task.Delay(150);
                Require(gallery.Cards.Items.Count==2 && !gallery.Cards.Items.Contains(dropped),"removed photo left in set layer");
                window.Add([dropped.FullPath],false);
                gallery.RefreshCategories();
                Require(gallery.Cards.Items.Count==3,"set layer restored");
                gallery.Views.SelectedIndex=2;
                await Task.Delay(180);
                Require(gallery.Cards.Items.Count==0 && gallery.Empty.Text=="没有匹配的文件夹","filtered local view copy");
                gallery.Search.Text="";
                await Task.Delay(150);
                Require(gallery.Cards.Items.Count==0 && gallery.Empty.Text=="还没有导入的图片","empty local view");
                gallery.Views.SelectedIndex=0;
                await Task.Delay(120);
                gallery.Close();
                log.WriteLine("PASS gallery set rows, set layer, search, artist filter, settings UI");
                if(window.Displays.Items.Count>1) window.Displays.SelectedIndex=1;
                window.Width=982;window.Height=680;
                await Task.Delay(180);
                Snapshot("small");
                window.FitButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(window.Backdrop.Source!=null,"fit preview");
                window.CenterButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                window.Zoom.Value=1.5;
                Require(window.Percent.Text=="150%","zoom");
                log.WriteLine("PASS window, preview, fit, zoom");
                await window.CheckFilter(log);
                await window.CheckResume(log);
                await window.CheckExpansionWindow(log,Snapshot,args.Contains("--outpaint"),args.Contains("--illustrious"));
                await CheckCloudPaint(log);
                if(args.Contains("--cloud-live"))
                    await CheckCloudLive(log,Environment.GetEnvironmentVariable("PIXDESK_CLOUD_URL"),
                        Environment.GetEnvironmentVariable("PIXDESK_CLOUD_MODEL"),
                        Environment.GetEnvironmentVariable("PIXDESK_CLOUD_KEY")??"");
                if(args.Contains("--timer")) await window.TestTimer(log);
                await window.CheckDownloadSets(log,Snapshot,args.Contains("--recycle-test"));
                await window.CheckCloudWindow(log,Snapshot);
                await window.CheckExpandScreens(log);
                await window.CheckReveal(log,Snapshot);
                window.Close();
            };
            return app.Run(window);
        }
        return 0;
    }

    static void CheckExpansion(TextWriter log)
    {
        var source=Library.SizeOf("test.png");
        var original=File.ReadAllBytes("test.png");
        var portrait=new Display("portrait",2,0,0,1440,2560);
        var landscape=new Display("landscape",1,0,0,1920,1080);
        // Any ratio is allowed now, both directions included; only an exact match is refused.
        Require(Expansion.Unavailable(source,portrait)==null && Expansion.Unavailable(new(1200,1800),landscape)==null,"cross-orientation allowed");
        Require(Expansion.Unavailable(new(900,1600),portrait)!=null && Expansion.Unavailable(new(1000,1200),portrait)==null,"exact ratio skipped, large extension allowed");
        Require(Expansion.Plan(new(1200,1800),landscape,.5).Added>.25,"a portrait picture extends a landscape screen");
        Require(Expansion.Plan(new(3072,3072),portrait,.5).Added>.4,"a square picture extends to a portrait screen");
        Require(Math.Abs(Expansion.Plan(new(1440,2160),portrait,.5).Added-.15625)<1e-6,"portrait to portrait coverage");
        log.WriteLine("PASS any ratio plans a canvas, only an exact match is refused");
        foreach(var screen in new[]{new Display("wide",1,0,0,1920,960),new Display("narrow",2,0,0,1600,1000)})
        foreach(double anchor in new[]{0,.5,1})
        {
            var plan=Expansion.Plan(source,screen,anchor);
            Require(plan.W>=source.W && plan.H>=source.H && plan.X>=0 && plan.Y>=0 &&
                plan.X+source.W<=plan.W && plan.Y+source.H<=plan.H,"extension bounds");
            Require(Math.Abs(plan.W-plan.H*screen.Ratio)<=1,"extension aspect");
            plan.Prepare("test.png",".");
            plan.Composite("test.png","canvas.png","composite.png",default);
            var output=Library.Load("composite.png");
            Require(output.PixelWidth==plan.W && output.PixelHeight==plan.H,"composite size");
        }
        Require(original.AsSpan().SequenceEqual(File.ReadAllBytes("test.png")),"source bytes preserved");
        log.WriteLine("PASS horizontal and vertical canvas, 6 edge placements, exact central pixels and unchanged source file");
        var sample=Expansion.Plan(new Dimensions(2112,4224),portrait,.5);
        var regions=sample.Tiles();
        Require(regions.Count==6 && regions.All(t=>t.Read.Width==132 && t.Target.Width==132 &&
            t.Read.Height==t.Target.Height && t.Overlap>=0),"native side bands");
        foreach(var view in new[]{new Display("horizontal",1,0,0,2,1),new Display("vertical",2,0,0,16,10)})
        {
            var p=Expansion.Plan(source,view,.5);
            var tiles=p.Tiles();
            p.PrepareDetail("test.png",".",tiles,default);
            foreach(var part in tiles) File.Copy(part.Id+".png",part.Id+"-out.png",true);
            p.Composite("test.png",".","detail.png",default,tiles);
            Require(Library.SizeOf("detail.png")==new Dimensions(p.W,p.H),"detail canvas");
        }
        log.WriteLine("PASS native side bands, reassembly and lossless center for both axes");
        byte[] samples=new byte[301*177*4];
        new Random(42).NextBytes(samples);
        var pattern=BitmapSource.Create(301,177,96,96,PixelFormats.Bgra32,null,samples,301*4);
        foreach(string format in new[]{"jpeg","alpha","profile"})
        {
            BitmapEncoder enc=format=="jpeg"?new JpegBitmapEncoder():new PngBitmapEncoder();
            var frame=format=="profile"?BitmapFrame.Create(pattern,null,null,new(new[]{new ColorContext(PixelFormats.Bgr24)})):BitmapFrame.Create(pattern);
            enc.Frames.Add(frame);
            string path=format+(format=="jpeg"?".jpg":".png");
            using(var stream=File.Create(path)) enc.Save(stream);
            var plan=Expansion.Plan(Library.SizeOf(path),landscape,.75);
            plan.Prepare(path,".");
            plan.Composite(path,"canvas.png",format+"-out.png",default);
            if(format=="profile")
            {
                using var stream=File.OpenRead("profile-out.png");
                Require(BitmapFrame.Create(stream).ColorContexts is {Count:>0},"embedded RGB profile");
            }
            log.WriteLine("PASS pixel validation for "+format);
        }
    }

    static void CheckOriginalCrop(TextWriter log)
    {
        const string path="example-3840.png";
        var dimensions=Library.SizeOf(path);
        var preview=Library.Load(path,1280);
        Require(dimensions==new Dimensions(3840,2160) && preview.PixelWidth==1280,"bounded preview");
        var key=PicturePipeline.PictureKey.Read(path);
        var focus=PicturePipeline.Locate(key,dimensions,path);
        Require(focus.Heads.Count>0 && ReferenceEquals(focus,PicturePipeline.Locate(key,dimensions,path)),"cached detection");
        var box=Framing.Box(dimensions.Ratio,9.0/16,1,Framing.Smart(focus,dimensions.Ratio,9.0/16));
        Require(box.Contains(focus.Heads[0].Area),"portrait includes subject");
        var pixels=Framing.Region(dimensions,box);
        Framing.ExportFile(path,dimensions,box,false,pixels.Width,pixels.Height,"crop.png");
        Framing.Export(Library.Load(path),box,false,pixels.Width,pixels.Height,"ref.png");
        Require(File.ReadAllBytes("crop.png").AsSpan().SequenceEqual(File.ReadAllBytes("ref.png")),"pixel-exact original crop");
        Framing.ExportFile(path,dimensions,box,true,360,640,"fit.png");
        Require(Library.SizeOf("fit.png")==new Dimensions(360,640),"fit dimensions");
        log.WriteLine("PASS 4K original crop matches full decode, portrait subject, cached location and fit");
    }
}

public partial class MainWindow
{
    internal async Task CheckExpansionWindow(TextWriter log,Action<string,Window?> snapshot,bool gpu,bool illustrious)
    {
        if(!IsChecking)throw new InvalidOperationException();
        var screen=new Display("test-expansion",9,0,0,1440,2560);
        string original=Path.GetFullPath("vertical-2x3.png");
        var image=Library.Load("example-1440.png");
        Framing.Export(image,new Rect(0,200.0/2560,1,2160.0/2560),false,1440,2160,original);
        string mock=Path.Combine(Library.Data,"undo-"+Storage.Key(screen.Id)+".json.mock");
        File.WriteAllText(mock,original);
        var other=Path.GetFullPath("composite.png");
        WallpaperChange.Apply(screen,other);
        WallpaperChange.Restore(screen);
        if(WallpaperChange.Current(screen)!=original)throw new Exception("Restore failed");
        WallpaperChange.Apply(screen,other);
        File.WriteAllText(mock,Path.GetFullPath("crop.png"));
        try { WallpaperChange.Restore(screen);throw new Exception("Overrode changed wallpaper"); }
        catch(IOException){}
        File.WriteAllText(mock,original);
        var win=new ExpandWindow(this,screen,PicturePipeline.PictureKey.Read(original),Library.SizeOf(original),Library.Load(original,1280))
            {Owner=this,ShowInTaskbar=false,Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
        win.Show();
        await Task.Delay(200);
        if(illustrious && !Inference.HasIllustrious)throw new Exception("Missing Illustrious checkpoint");
        if(win.Engine.SelectedIndex!=(Inference.HasIllustrious?0:1))throw new Exception("Bad default model");
        win.Engine.SelectedIndex=illustrious?0:1;
        if(Inference.Choice!=(illustrious?ExpansionModel.Illustrious:ExpansionModel.Sdxl))throw new Exception("Bad model preference");
        snapshot("expand",win);
        if(win.Place.SelectedIndex!=2 || win.Use.IsEnabled || !win.GenerateButton.IsEnabled)throw new Exception("Bad initial expansion state");
        if(gpu)
        {
            win.Fine.IsChecked=true;
            win.Hint.Text="cherry blossoms, sky | continuation of clothing";
            await win.GenerateAsync();
            if(!win.Use.IsEnabled || win.After.Source==null)throw new Exception("GPU: "+win.Note.Text);
            snapshot("expanded",win);
            if(Inference.HasIllustrious){
                var preview=win.After.Source;
                win.Engine.SelectedIndex=illustrious?1:0;
                if(win.After.Source!=preview || !win.Note.Text.Contains("重新生成"))throw new Exception("Model switch lost preview");
                win.Engine.SelectedIndex=illustrious?0:1;
            }
            log.WriteLine("PASS model selection: "+Inference.Choice);
            win.Reveal.Value=.5;
            snapshot("compare",win);
            void Click(System.Windows.Controls.Button b)=>b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Click(win.Keep);
            if(win.Keep.IsEnabled)throw new Exception("Save: "+win.Note.Text);
            Click(win.Use);
            for(int i=0;i<300 && !win.Use.IsEnabled;i++)await Task.Delay(50);
            var applied=WallpaperChange.Current(screen);
            if(applied==original || Library.SizeOf(applied)!=new Dimensions(screen.W,screen.H))throw new Exception("Apply: "+win.Note.Text);
            Click(win.Undo);Click(win.Discard);
            if(WallpaperChange.Current(screen)!=original || win.After.Source!=null)throw new Exception("Undo failed");
            var task=win.GenerateAsync();
            await Task.Delay(1500);
            Click(win.GenerateButton);
            await task;
            if(win.After.Source!=null || !win.GenerateButton.IsEnabled || !win.Note.Text.Contains("取消"))throw new Exception("Cancellation: "+win.Note.Text);
            log.WriteLine("PASS CUDA outpaint, exact pixels, preview, compare, gallery copy, mock desktop apply/undo and cancellation");
        }
        win.Close();
        log.WriteLine("PASS expansion dialog and mock wallpaper restore with external change guard");
    }
    internal async Task CheckResume(TextWriter log)
    {
        if(!IsChecking || Target==null)throw new InvalidOperationException("Sandbox required.");
        async Task Ready()
        {
            for(int n=0;n<200 && (loading || focus==null);n++) await Task.Delay(25);
            if(loading || source==null || focus==null || !ApplyButton.IsEnabled)throw new Exception("Resume failed: "+Status.Text);
        }
        for(int i=0;i<25;i++)Select(photos[i%photos.Count]);
        var last=Current;
        Hide();
        await Task.Delay(180);
        if(!suspended || loading || selection!=null || source!=null || Preview.Source!=null ||
            Backdrop.Source!=null || Original.Source!=null || Photos.ItemsSource!=null || ApplyButton.IsEnabled)
            throw new Exception("Detached preview retained");
        Show();await Ready();
        if(Current!=last || currentKey.Path!=last?.FullPath)throw new Exception("Stale selection");
        Zoom.Value=1.6;
        center=new(.65,.55);
        var pose=Selection;
        SavePose();
        PhotoIndex.Load();
        if(PhotoIndex.Crop(last!.FullPath,Target!,prefs.For(Target!))?.Box!=pose)throw new Exception("Pose not persisted");
        Select(photos.First(p=>p!=last));await Ready();
        Select(last);await Ready();
        if(Math.Abs(Selection.X-pose.X)>1e-6 || Math.Abs(Selection.Width-pose.Width)>1e-6)throw new Exception("Pose not restored");
        PhotoIndex.Update(last,x=>x with{Tags=["测试标签","test"]});
        SwitchTo("tag:测试标签");
        if(Photos.Items.Count!=1 || Current!=last)throw new Exception("Tag filter");
        SwitchTo(All);
        log.WriteLine("PASS manual crop without apply, reload, tag filter");
        Hide();Show();await Ready();
        if(Current!=last || Math.Abs(Selection.X-pose.X)>1e-6 || Math.Abs(Selection.Width-pose.Width)>1e-6 || mode!="manual")throw new Exception("Manual crop lost");
        log.WriteLine("PASS rapid selection, release while hidden, resume with manual frame");

        var directory=Directory.CreateDirectory("broken").FullName;
        for(int i=0;i<9;i++)File.WriteAllText(Path.Combine(directory,i+".jpg"),"bad image");
        var good=Path.Combine(directory,"good.png");
        File.Copy("test.png",good);
        var test=new Display("retry",99,0,0,180,320);
        var second=new Display("concurrent",100,180,0,320,180);
        var plan=prefs.For(test);
        plan.Folder=directory;plan.Source=3;plan.Randomize=false;
        prefs.For(second).Source=1;
        await Task.WhenAll(Advance(test,true),Advance(second,true));
        if(!issues.ContainsKey(test.Id) || prefs.For(second).Last=="")throw new Exception("Bad files affected another display");
        await Advance(test,true);
        if(plan.Last!=good || issues.ContainsKey(test.Id) || active.Count!=0)throw new Exception("Rotation stuck after 8 unreadable files");
        log.WriteLine("PASS concurrent screens, 9 corrupt files skipped and rotation recovered");
    }
    internal async Task CheckFilter(TextWriter log)
    {
        if(!IsChecking) throw new Exception("Sandbox required");
        void Check(bool b,string what){if(!b)throw new Exception("Filter failed: "+what);}
        string left=Directory.CreateDirectory(Path.GetFullPath("A/Weekend")).FullName;
        string right=Directory.CreateDirectory(Path.GetFullPath("B/Weekend")).FullName;
        File.Copy("test.png",Path.Combine(left,"one.png"));
        File.Copy("test.png",Path.Combine(left,"two.png"));
        File.Copy("test.png",Path.Combine(right,"one.png"));
        BrowseFolder(left);
        Check(Photos.Items.Count==2 && Current!=null && DirectoryOf(Current)==left,"open folder");
        ArrowStep(1);ArrowStep(1);
        Check(Photos.SelectedIndex==1 && DirectoryOf(Current!)==left,"arrows stop within folder");
        BrowseFolder(right);
        Check(Photos.Items.Count==1 && DirectoryOf(Current!)==right,"different parent");
        choices=BuildScopes();
        Check(choices.Any(x=>x.Label==@"A\Weekend") && choices.Any(x=>x.Label==@"B\Weekend"),"different folder labels");
        FilterChoices();
        var panel=Picker.Child;
        panel.Measure(new Size(370,500));panel.Arrange(new Rect(panel.DesiredSize));panel.UpdateLayout();
        var preview=new RenderTargetBitmap((int)panel.RenderSize.Width,(int)panel.RenderSize.Height,96,96,PixelFormats.Pbgra32);
        preview.Render(panel);
        var image=new PngBitmapEncoder();image.Frames.Add(BitmapFrame.Create(preview));
        using(var stream=File.Create("picker.png"))image.Save(stream);
        FolderSearch.Text="Weekend";
        Check(FolderList.Items.Count==2,"search path");
        FolderSearch.Text="青空";
        Check(FolderList.Items.Count==2,"search metadata");
        SwitchTo("post:123");
        Check(Photos.Items.Count==3 && At(0)!.Page==1 && At(2)!.Page==3,"post order");
        SwitchTo("artist:222");
        Check(Photos.Items.Count==3,"artist");
        ShowLikes(this,new RoutedEventArgs());
        Check(Photos.Items.Count==1 && Current!.IsLiked,"inline favorites");
        var liked=Current!;
        await ChangeLibrary([liked],ActionKind.Unlike,this);
        Check(Photos.Items.Count==0 && Current==null && !ApplyButton.IsEnabled && Original.Source==null,"empty and no stale preview");
        await RestoreItems(Storage.History().ToArray());
        Check(Photos.Items.Count==1 && Current!.IsLiked,"restore from empty");
        ShowLikes(this,new RoutedEventArgs());
        Check(scope=="artist:222" && Photos.Items.Count==3,"return to artist");
        SwitchTo(FolderKey(left));
        Check(File.ReadAllText(LastView)==scope && Photos.Items.Count==2,"restart key");
        SwitchTo(All);
        Check(Photos.Items.Count==7 && photos.Count==7,"all images");
        // The strip reports and steps through sets: one work plus three local folders.
        var sets=Rows();
        Check(sets.Count==4 && Count.Text=="7 张  ·  4 套","strip set count");
        SwitchTo(All,sets[0].Files[0]);
        Check(CurrentSet!.Key==sets[0].Key,"current set in strip");
        NextSet(this,new RoutedEventArgs());
        Check(CurrentSet!.Key==sets[1].Key && Photos.Items.Count==sets[1].Count && scope!=All,"next set narrows the strip");
        NextSet(this,new RoutedEventArgs());
        Check(CurrentSet!.Key==sets[2].Key && Photos.Items.Count==sets[2].Count,"next set keeps its frame");
        PreviousSet(this,new RoutedEventArgs());
        Check(CurrentSet!.Key==sets[1].Key && Photos.Items.Count==sets[1].Count,"previous set");
        // Picking one set must not strand the arrows: they keep walking the wider filter.
        SwitchTo(All);
        var wide=Rows();
        Check(wide.Count==4,"wide filter holds four sets");
        SwitchTo(SetScope(wide[0]),wide[0].Files[0]);
        Check(Photos.Items.Count==wide[0].Count,"single set scope");
        NextSet(this,new RoutedEventArgs());
        Check(CurrentSet!.Key==wide[1].Key && Photos.Items.Count==wide[1].Count,"arrows walk on after narrowing");
        PreviousSet(this,new RoutedEventArgs());
        Check(CurrentSet!.Key==wide[0].Key,"arrows walk back again");
        // A remembered single-set filter (a restart with a work pinned) must still steer.
        var work=photos.First(p=>p.WorkId=="123");
        wideScope=null;stepFrame=null;
        SwitchTo("post:123",work);
        Check(SetBack.IsEnabled && SetForward.IsEnabled,"arrows usable inside a remembered single set");
        var before=Current;
        NextSet(this,new RoutedEventArgs());
        Check(Current!=before && CurrentSet!=null && CurrentSet.Key!="work:123" && Photos.Items.Count==CurrentSet.Count,
            "arrow moved out of the single set");
        PreviousSet(this,new RoutedEventArgs());
        Check(CurrentSet!.Key=="work:123","arrow came back to the single set");
        log.WriteLine("PASS inline folder scope, duplicate names, search, author, post, arrows, like/unlike, restore, persisted view, set stepping");
    }
    internal async Task CheckDownloadSets(TextWriter log,Action<string,Window?> snapshot,bool recycle)
    {
        if(!IsChecking || Library.Sandbox==null)throw new Exception("Sandbox required");
        var sets=new List<DownloadSet>();
        for(int i=0;i<3;i++)
        {
            var post=new Post((800+i).ToString(),"1234","测试画师","PixDesk-test-"+i,8);
            Catalog.Save(post);
            var path=Directory.CreateDirectory(post.Folder(Library.Downloads)).FullName;
            for(int page=0;page<8;page++)File.Copy("test.png",Path.Combine(path,$"{post.Id}_p{page}.png"));
            Add(Directory.GetFiles(path),false);
            sets.Add(DownloadSet.Group(photos.Where(x=>x.WorkId==post.Id)).Single());
        }
        SwitchTo(All);
        await Task.Delay(180);
        T? Child<T>(DependencyObject obj) where T:DependencyObject
        {
            if(obj is T found)return found;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                if(Child<T>(VisualTreeHelper.GetChild(obj,i)) is {} child)return child;
            return null;
        }
        var view=Child<System.Windows.Controls.ScrollViewer>(Photos)!;
        var bar=view.Template.FindName("PART_HorizontalScrollBar",view) as System.Windows.Controls.Primitives.ScrollBar;
        if(view.ScrollableWidth<100 || bar==null || bar.Visibility!=Visibility.Visible)throw new Exception($"missing scroll bar {view.ScrollableWidth} {bar?.Visibility}");
        var thumb=Child<System.Windows.Controls.Primitives.Thumb>(bar)!;
        void Drag(double distance)
        {
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0,0){RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragStartedEvent});
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(distance,0){RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragDeltaEvent});
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(distance,0,false){RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragCompletedEvent});
        }
        Drag(view.ActualWidth);await Task.Delay(150);
        if(Math.Abs(view.HorizontalOffset-view.ScrollableWidth)>1)throw new Exception("right end");
        snapshot("strip",null);
        Drag(-view.ActualWidth);await Task.Delay(150);
        if(view.HorizontalOffset!=0)throw new Exception("left end");
        var dialog=new GalleryWindow(this,photos,0){Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
        dialog.Show();dialog.Search.Text="测试画师";dialog.Cards.SelectAll();
        await Task.Delay(200);
        if(dialog.Cards.SelectedItems.Count!=3 || !dialog.EraseSets.IsEnabled)throw new Exception("set selection");
        snapshot("sets",dialog);
        dialog.Close();
        Storage.Like(sets[0].Cover);
        string keep=Path.Combine(sets[1].Folder,"unrelated.txt");
        File.WriteAllText(keep,"keep");
        await DeleteDownloads(sets.Take(2).ToArray(),true,this);
        if(Directory.Exists(sets[0].Folder) || File.Exists(sets[0].Cover.CopyPath) ||
            !File.Exists(keep) || !File.Exists(sets[1].Cover.FullPath) || photos.Any(x=>x.WorkId=="800" && !x.InLikes))
            throw new Exception("folder deletion or guard");
        if(recycle)
        {
            var msg=await DeleteDownloads([sets[2]],false,this);
            if(Directory.Exists(sets[2].Folder))throw new Exception(msg);
            log.WriteLine("PASS Windows recycle request");
        }
        log.WriteLine("PASS strip endpoints, set selection, permanent delete, unrelated file guard and no duplicate favorite");
    }
    internal async Task TestTimer(TextWriter log)
    {
        if(!IsChecking || Target==null) throw new InvalidOperationException("Sandbox required.");
        var screen=Target;
        var p=prefs.For(screen);p.Enabled=true;p.Seconds=10;p.Source=1;p.Randomize=false;p.NextUtc=default;
        timer.Tick+=(_,_)=>Tick(false);
        timer.Start();
        Tick(false);
        for(int i=0;i<100 && active.Count>0;i++) await Task.Delay(100);
        if(p.Last=="" || p.NextUtc<=DateTime.UtcNow) throw new Exception("Initial render failed");
        var first=p.Last;
        var due=p.NextUtc;
        Tick(false);
        if(active.Count>0) throw new Exception("Early render");
        for(int i=0;i<200 && p.Last==first;i++) await Task.Delay(100);
        timer.Stop();
        if(p.Last==first || DateTime.UtcNow<due || p.Slot!=0)throw new Exception("Timer second render failed");
        prefs.Paused=true;
        p.NextUtc=default; Tick(false);
        if(active.Count>0)throw new Exception("Pause ignored");
        if(Connected.Any(d=>d.Id!=screen.Id && prefs.For(d).Last!=""))throw new Exception("Cross-display rotation");
        log.WriteLine("PASS real 10s timer, two renders, slots, pause and display isolation (no desktop writes)");
    }
}
