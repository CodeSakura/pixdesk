using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Net.Http;
using System.Text.Json;

namespace PixDesk;

public partial class MainWindow
{
    string? expanding;
    void Expand(object sender,RoutedEventArgs e)
    {
        if(Current is not {} photo || Target is not {} screen || source==null || loading || exporting ||
           managing || expanding!=null)return;
        CancelSlide(screen);
        expanding=screen.Id; editDepth++;
        try
        {
            var window=new ExpandWindow(this,screen,currentKey,original,source){Owner=this};
            window.ShowDialog();
            if(window.ChangedDesktop)
            {
                var p=prefs.For(screen);
                if(p.Enabled){p.Reset();prefs.Write();}
            }
        }
        finally {expanding=null;editDepth--;ShowSchedule();}
    }

    internal void ImportExpansion(string file)
    {
        Add([file],false);
        SaveIndex();
    }
}

internal record WallpaperChange(string Previous,string Applied)
{
    static string PathFor(Display screen)=>Path.Combine(Library.Data,"undo-"+Storage.Key(screen.Id)+".json");
    internal static WallpaperChange? Read(Display screen)
    {
        try
        {
            var change=JsonSerializer.Deserialize<WallpaperChange>(File.ReadAllText(PathFor(screen)));
            return change!=null && File.Exists(change.Previous) && File.Exists(change.Applied)?change:null;
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){return null;}
    }
    internal bool Matches(string path)=>string.Equals(path,Applied,StringComparison.OrdinalIgnoreCase);
    internal static bool CanRestore(Display screen)
    {
        try {return Read(screen)?.Matches(Current(screen))==true;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException){return false;}
    }
    internal static string Current(Display screen)=>Library.Sandbox!=null?File.ReadAllText(PathFor(screen)+".mock"):Screens.CurrentWallpaper(screen);
    static void Set(Display screen,string path)
    {
        if(Library.Sandbox!=null)File.WriteAllText(PathFor(screen)+".mock",path);
        else Screens.Apply(screen,path);
    }
    internal static void Apply(Display screen,string next)
    {
        var previous=Current(screen);
        if(!File.Exists(previous))throw new IOException("无法读取原壁纸，无法保证撤回。请先存入图库。");
        var record=new WallpaperChange(previous,next);
        string path=PathFor(screen);
        var old=Read(screen);
        Storage.Write(path,JsonSerializer.Serialize(record));
        try {Set(screen,next);}
        catch
        {
            if(!record.Matches(Current(screen)))
            {
                if(old!=null)Storage.Write(path,JsonSerializer.Serialize(old));
                else File.Delete(path);
            }
            throw;
        }
    }
    internal static void Restore(Display screen)
    {
        var record=Read(screen);
        if(record==null || !record.Matches(Current(screen)))throw new IOException("桌面已更改或旧壁纸不可用，未执行撤回。");
        Set(screen,record.Previous);
        File.Delete(PathFor(screen));
    }
}

public partial class ExpandWindow : Window
{
    internal sealed record EngineOption(ExpansionModel? Local,CloudProvider? Cloud)
    {
        internal string Tag=>Cloud==null?Local!.Value.ToString():"cloud:"+Cloud.Id;
        internal string Label=>Cloud==null?(Local==ExpansionModel.Illustrious?"Illustrious XL 2.0":"SDXL Inpainting"):Cloud.Label+"  ·  "+Cloud.Model;
        internal bool IsCloud=>Cloud!=null;
    }
    readonly MainWindow host;
    readonly PicturePipeline.PictureKey key;
    Display screen;
    readonly Dimensions sourceSize;
    Expansion plan;
    string? folder, result;
    bool saved, cancelOnExit, blocked;
    EngineOption? resultEngine;
    internal HttpMessageHandler? CloudHandler=null;
    EngineOption? SelectedEngine=>(Engine.SelectedItem as ComboBoxItem)?.Tag as EngineOption;
    ExpansionModel SelectedModel=>(SelectedEngine?.Local)??ExpansionModel.Sdxl;
    // The default outpaint prompt is written for the canvas the screen needs; these are the
    // two targets in use (widescreen and tall).
    bool Widescreen=>screen.W>=screen.H;
    static string ModelLabel(ExpansionModel model)=>model==ExpansionModel.Illustrious?"Illustrious XL 2.0":"SDXL Inpainting";
    static string Label(EngineOption? engine)=>engine==null?"":engine.IsCloud?"云端 "+engine.Cloud!.Label:"本地 "+ModelLabel(engine.Local!.Value);
    string? editing;
    static string Safe(string text)=>string.Concat(text.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'-':c));
    CancellationTokenSource? running;
    internal bool ChangedDesktop {get;private set;}

    internal ExpandWindow(MainWindow owner,Display target,PicturePipeline.PictureKey input,Dimensions size,BitmapSource preview)
    {
        host=owner; key=input;screen=target;sourceSize=size;
        InitializeComponent();
        Resources.MergedDictionaries.Add(owner.Resources);
        Theme.Attach(this);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-20);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-20);
        Use.Content="应用到 "+screen.Label;
        DisplayInfo.Text=$"{screen.Label}    ·    {screen.Resolution}";
        Before.Source=preview;
        var available=Screens.Read();
        ScreenBox.ItemsSource=available;
        if(available.FirstOrDefault(d=>d.Id==screen.Id) is {} live)screen=live;
        ScreenBox.SelectedItem=screen;
        // The list normally contains the screen picked in the main window; if the display set
        // changed in between, still show what this dialog is planning for.
        if(ScreenBox.SelectedItem==null)
        {
            available.Insert(0,screen);
            ScreenBox.ItemsSource=null;
            ScreenBox.ItemsSource=available;
            ScreenBox.SelectedItem=screen;
        }
        Place.ItemsSource=size.Ratio>screen.Ratio?new[]{"靠上","偏上","居中","偏下","靠下"}:new[]{"靠左","偏左","居中","偏右","靠右"};
        Place.SelectedIndex=2;
        BuildEngines();
        SelectEngine(Inference.Engine);
        LoadCloudForm(CloudSettings.Read().Providers.FirstOrDefault());
        UpdateCloudState();
        SyncWatermarks();
        Fine.IsChecked=!blocked && (plan.Vertical?plan.W:plan.H)>1600;
        Fine.Checked+=(_,_)=>UpdateMode();
        Fine.Unchecked+=(_,_)=>UpdateMode();
        UpdateMode();
        Closing+=(_,args)=>{
            if(running!=null){args.Cancel=true;cancelOnExit=true;running.Cancel();}
        };
        Closed+=(_,_)=>{Before.Source=After.Source=null;Clean(folder);};
        UpdateActions();
    }

    // Local engines first so the stored preference and the self-check keep their indexes;
    // every configured cloud service with a chosen model follows.
    void BuildEngines()
    {
        AnimeModel.IsEnabled=Inference.HasIllustrious;
        AnimeModel.Content=Inference.HasIllustrious?"本地 · Illustrious XL 2.0  ·  二次元":"本地 · Illustrious XL 2.0  ·  未安装";
        AnimeModel.Tag=new EngineOption(ExpansionModel.Illustrious,null);
        SdxlItem.Tag=new EngineOption(ExpansionModel.Sdxl,null);
        while(Engine.Items.Count>2)Engine.Items.RemoveAt(2);
        foreach(var provider in CloudSettings.Read().Providers)
        {
            if(provider.Model.Trim().Length==0)continue;
            Engine.Items.Add(new ComboBoxItem {
                Content="云端 · "+provider.Label+"  ·  "+provider.Model,
                ToolTip=provider.Url+(provider.Builtin&&DreamToModels.Find(provider.Model) is {} known?"   ·   "+known.Note:""),
                Tag=new EngineOption(null,provider)
            });
        }
    }
    void SelectEngine(string key)
    {
        for(int i=0;i<Engine.Items.Count;i++)
            if(Engine.Items[i] is ComboBoxItem item && item.Tag is EngineOption option &&
                string.Equals(option.Tag,key,StringComparison.OrdinalIgnoreCase))
            { Engine.SelectedIndex=i; return; }
        Engine.SelectedIndex=Inference.HasIllustrious?0:1;
    }
    void EngineChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!IsInitialized)return;
        var engine=SelectedEngine;
        if(engine?.IsCloud==true)CloudPanel.Visibility=Visibility.Visible;
        UpdateCloudState();
        UpdateMode();
        UpdateActions();
        if(resultEngine is {} previous && engine!=null)
            Note.Text=previous.Tag==engine.Tag?$"当前预览 · {Label(previous)}":$"预览仍为 {Label(previous)}，点击重新生成以切换。";
        if(engine!=null)
            try {Inference.Engine=engine.Tag;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Note.Text="模型已切换，未能保存偏好。";}
    }
    // Switching screens re-plans the canvas; a result computed for the old screen cannot be
    // applied to the new one, so it is dropped with an explanation.
    void ScreenChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!IsInitialized || ScreenBox.SelectedItem is not Display picked)return;
        if(running!=null){ScreenBox.SelectedItem=screen;return;}
        if(picked.Id==screen.Id)return;
        screen=picked;
        Use.Content="应用到 "+screen.Label;
        DisplayInfo.Text=$"{screen.Label}    ·    {screen.Resolution}";
        if(result!=null)
        {
            After.Source=null;
            Clean(folder);folder=result=null;resultEngine=null;saved=false;Progress.Value=0;
            Note.Text="已切换目标屏幕，画布随之变化，请重新生成。";
        }
        Place.ItemsSource=sourceSize.Ratio>screen.Ratio?new[]{"靠上","偏上","居中","偏下","靠下"}:new[]{"靠左","偏左","居中","偏右","靠右"};
        Place.SelectedIndex=2;
        Replan();
        UpdateActions();
    }
    void UpdateCloudState()
    {
        var engine=SelectedEngine;
        bool cloud=engine?.IsCloud==true;
        int ready=CloudSettings.Read().Providers.Count(p=>p.Model.Trim().Length>0);
        CloudToggle.Content=(CloudPanel.Visibility==Visibility.Visible?"▾  ":"▸  ")+"云端服务"+
            (ready>0?$"  ·  已添加 {ready}":"  ·  未添加");
        CloudToggle.Foreground=cloud?Brush("#DDDEEB"):Brush("#B4B7CB");
        RefreshCloudList();
        HeaderMode.Text=cloud?"云端生成   ·   原图保留":"本地生成   ·   原图保留";
    }
    // The list doubles as the editor: selecting a row loads it into the fields above.
    void RefreshCloudList(string? select=null)
    {
        var providers=CloudSettings.Read().Providers;
        CloudList.ItemsSource=providers.Select(p=>p.Model.Trim().Length==0?p.Label+"  ·  未选模型":p.Label+"  ·  "+p.Model).ToList();
        CloudList.SelectedIndex=providers.FindIndex(p=>p.Id==(select??editing));
    }
    void CloudPicked(object sender,SelectionChangedEventArgs e)
    {
        if(!IsInitialized || CloudList.SelectedIndex<0)return;
        var providers=CloudSettings.Read().Providers;
        if(CloudList.SelectedIndex>=providers.Count)return;
        editing=providers[CloudList.SelectedIndex].Id;
        LoadCloudForm(providers[CloudList.SelectedIndex]);
    }
    void LoadCloudForm(CloudProvider? provider)
    {
        editing=provider?.Id;
        bool wasInitialized=IsInitialized;
        CloudName.Text=provider?.Name??string.Empty;
        CloudUrl.Text=provider?.Url??CloudPaint.DefaultBase;
        CloudKey.Password=provider?.Key??string.Empty;
        CloudModel.Text=provider?.Model??string.Empty;
        if(wasInitialized)SyncWatermarks();
    }
    static System.Windows.Media.Brush Brush(string color)
    {
        var brush=(System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }
    void SaveCloud(object sender,RoutedEventArgs e)
    {
        try
        {
            var settings=CloudSettings.Read();
            string url=CloudUrl.Text.Trim();
            if(url.Length==0){CloudHint.Text="请填写服务地址。";return;}
            string model=CloudModel.Text.Trim();
            if(model.Length==0){CloudHint.Text="请先「获取模型」或直接填写模型 ID。";return;}
            // Editing the selected row updates it; typing another address adds a service, and
            // the same address plus model is merged instead of duplicated.
            var selected=editing==null?null:settings.Find(editing);
            bool sameAddress=selected!=null && string.Equals(selected.Url.Trim(),url,StringComparison.OrdinalIgnoreCase);
            var existing=sameAddress?selected
                :settings.Providers.FirstOrDefault(p=>string.Equals(p.Url.Trim(),url,StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.Model.Trim(),model,StringComparison.OrdinalIgnoreCase));
            // A new entry that points at DreamTo keeps the mask-capable Gemini protocol.
            var provider=existing?.Clone() ??
                (url.Contains("dreamto.ai",StringComparison.OrdinalIgnoreCase)?CloudProvider.DreamTo():new CloudProvider());
            if(CloudName.Text.Trim().Length>0)provider.Name=CloudName.Text.Trim();
            else if(provider.Name.Length==0)provider.Name=provider.Host;
            provider.Url=url;
            provider.Key=CloudKey.Password.Trim();
            provider.Model=model;
            if(provider.Builtin && DreamToModels.Find(model) is {} known)provider.Free=known.Free;
            settings.Add(provider);
            editing=provider.Id;
            BuildEngines();
            SelectEngine("cloud:"+provider.Id);
            CloudHint.Text=$"已添加 {provider.Label} · {model}"+(provider.Mask?"（支持蒙版）":"");
            UpdateCloudState();
            UpdateActions();
        }
        catch(Exception ex){CloudHint.Text=ex.Message;}
    }
    void RemoveCloud(object sender,RoutedEventArgs e)
    {
        var settings=CloudSettings.Read();
        var provider=(editing!=null?settings.Find(editing):null)
            ??(CloudList.SelectedIndex>=0 && CloudList.SelectedIndex<settings.Providers.Count?settings.Providers[CloudList.SelectedIndex]:null);
        if(provider==null){CloudHint.Text="先选中一个服务。";return;}
        settings.Remove(provider.Id);
        LoadCloudForm(CloudSettings.Read().Providers.FirstOrDefault());
        BuildEngines();
        Engine.SelectedIndex=Inference.HasIllustrious?0:1;
        CloudHint.Text=$"已删除 {provider.Label}";
        UpdateCloudState();
        UpdateActions();
    }
    void ToggleCloud(object sender,RoutedEventArgs e)
    {
        CloudPanel.Visibility=CloudPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        UpdateCloudState();
        UpdateActions();
    }
    void SyncWatermarks()
    {
        KeyHint.Visibility=CloudKey.Password.Length==0?Visibility.Visible:Visibility.Collapsed;
        NameHint.Visibility=CloudName.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        UrlHint.Visibility=CloudUrl.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    }
    void FieldTyped(object sender,RoutedEventArgs e)=>SyncWatermarks();
    async void FetchModels(object sender,RoutedEventArgs e)
    {
        CloudFetch.IsEnabled=false;
        CloudHint.Text="正在获取模型…";
        try
        {
            var provider=new CloudProvider {
                Name=CloudName.Text.Trim(),Url=CloudUrl.Text.Trim(),Key=CloudKey.Password.Trim(),
                Protocol=CloudProtocol.OpenAi,Builtin=CloudUrl.Text.Contains("dreamto.ai",StringComparison.OrdinalIgnoreCase)
            };
            var models=await CloudPaint.Models(provider,CloudHandler,CancellationToken.None);
            CloudModel.ItemsSource=models;
            if(CloudModel.Text.Trim().Length==0)CloudModel.SelectedIndex=0;
            string balance="";
            if(provider.Builtin)
                try {balance="   ·   余额 $"+await CloudPaint.Balance(provider,CloudHandler,CancellationToken.None);}
                catch(Exception ex) when(ex is IOException or HttpRequestException or JsonException){}
            CloudHint.Text=$"取到 {models.Count} 个模型{balance}";
        }
        catch(Exception ex){CloudHint.Text=ex.Message;}
        finally {CloudFetch.IsEnabled=true;}
    }

    static void Clean(string? path)
    {
        if(path==null)return;
        try
        {
            foreach(string item in new[]{"canvas.png","mask.png","prediction.png","result.png"})
                File.Delete(Path.Combine(path,item));
            if(Directory.Exists(path))
                foreach(var item in Directory.EnumerateFiles(path,"edge*.png"))File.Delete(item);
            Directory.Delete(path);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
    void UpdateActions()
    {
        bool idle=running==null;
        bool ready=!blocked;
        // The panel stays usable even when this screen cannot take the picture: that is how
        // the user reads the reason and picks another screen.
        Options.IsEnabled=true;
        Engine.IsEnabled=idle;
        ScreenBox.IsEnabled=idle;
        Fine.IsEnabled=idle && ready;
        Hint.IsEnabled=idle;
        bool cloudOpen=CloudPanel.Visibility==Visibility.Visible;
        CloudName.IsEnabled=CloudUrl.IsEnabled=CloudKey.IsEnabled=CloudModel.IsEnabled=idle && cloudOpen;
        CloudFetch.IsEnabled=CloudSave.IsEnabled=CloudRemove.IsEnabled=CloudList.IsEnabled=idle && cloudOpen;
        Place.IsEnabled=result==null;
        // While a run is in flight the same button cancels it.
        GenerateButton.IsEnabled=!idle || ready;
        GenerateButton.ToolTip=blocked?StatusText.Text:result!=null?"用当前设置再生成一张":"准备画布并生成";
        GenerateButton.Content=!idle?"取消生成":result!=null?"重新生成":"开始扩图";
        ComparePanel.IsEnabled=Discard.IsEnabled=Use.IsEnabled=idle && result!=null;
        Keep.IsEnabled=idle && result!=null && !saved;
        Keep.Content=saved?"已存入图库":"存入图库";
        Undo.IsEnabled=idle && WallpaperChange.CanRestore(screen);
    }
    void UpdateMode()
    {
        if(blocked){FineInfo.Text=string.Empty;HintHelp.Text=string.Empty;return;}
        bool fine=Fine.IsChecked==true;
        FineInfo.Text=SelectedEngine?.IsCloud==true
            ?(fine?"按边缘分段，每段一次云端请求":"整张画布一次云端请求")
            :(fine?$"分 {plan.Tiles().Count} 段，54 步采样":"快速生成，34 步");
        HintHelp.Text=fine?(plan.Vertical?"用 | 分开上下两侧描述":"用 | 分开左右两侧描述"):string.Empty;
        Hint.ToolTip=fine?(plan.Vertical?"例如 sky | stone floor":"例如 gripping hand | wooden window"):"例如 sunset sky, soft clouds";
    }
    void PositionChanged(object sender,SelectionChangedEventArgs e)=>Replan();
    // Recomputes the canvas for the current picture, screen and anchor. Called on every
    // change that can affect it, not only on the combo event.
    void Replan()
    {
        if(Place.SelectedIndex<0)return;
        try
        {
            plan=Expansion.Plan(sourceSize,screen,Place.SelectedIndex*.25);
            blocked=false;
            Board.Width=After.Width=plan.W;Board.Height=After.Height=Guide.Height=plan.H;
            Before.Width=sourceSize.W;Before.Height=sourceSize.H;
            Canvas.SetLeft(Before,plan.X);Canvas.SetTop(Before,plan.Y);
            Guide.Width=Math.Max(1,plan.W/450.0);
            SizeInfo.Text=$"画布   {plan.W} × {plan.H}   ·   {(plan.Vertical?"上下":"左右")}补边 {(plan.Added * 100):0.#}%\n原图   {sourceSize.W} × {sourceSize.H}";
            StatusText.Text=$"可以在 {screen.Label} 上扩图：{plan.W} × {plan.H}，补画 {(plan.Added * 100):0.#}%";
            StatusText.Foreground=Brush("#A8E0C0");
            StatusStrip.Background=Brush("#1E2A24");
            UpdateMode();
            ShowSplit();
        }
        catch(InvalidOperationException ex)
        {
            blocked=true;Note.Text=ex.Message;Board.Width=Before.Width=sourceSize.W;Board.Height=Before.Height=sourceSize.H;
            SizeInfo.Text=$"原图   {sourceSize.W} × {sourceSize.H}\n目标   {screen.Label}   {screen.Resolution}";
            StatusText.Text=ex.Message+" 可以换一块屏幕或换一张图片再试。";
            StatusText.Foreground=Brush("#FFC2A8");
            StatusStrip.Background=Brush("#2C2320");
        }
        UpdateActions();
    }
    void CompareChanged(object sender,RoutedPropertyChangedEventArgs<double> e)=>ShowSplit();
    void ShowSplit()
    {
        if(Guide==null || Reveal==null)return;
        double edge=plan.W*Reveal.Value;
        After.Clip=new RectangleGeometry(new Rect(0,0,edge,plan.H));
        Canvas.SetLeft(Guide,edge);
        Guide.Visibility=result!=null && Reveal.Value is >0 and <1?Visibility.Visible:Visibility.Collapsed;
    }
    void ShowBefore(object sender,RoutedEventArgs e)=>Reveal.Value=0;
    void Compare(object sender,RoutedEventArgs e)=>Reveal.Value=.5;
    void ShowAfter(object sender,RoutedEventArgs e)=>Reveal.Value=1;
    void ResetResult(object sender,RoutedEventArgs e)
    {
        After.Source=null;
        Clean(folder);folder=result=null;resultEngine=null;saved=false;Progress.Value=0;
        UpdateActions();ShowSplit();
        Note.Text="已撤销预览。已保存的副本和桌面不变。";
    }
    void CheckSource()
    {
        if(PicturePipeline.PictureKey.Read(key.Path)!=key)throw new IOException("原图已改变，请关闭后重新选择。");
    }
    async void Generate(object sender,RoutedEventArgs e)
    {
        if(running!=null){running.Cancel();return;}
        await GenerateAsync();
    }
    internal async Task GenerateAsync()
    {
        if(blocked || running!=null)return;
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        running=stop;
        string? pending=null;
        var token=stop.Token;
        try
        {
            UpdateActions();
            var engine=SelectedEngine;
            Note.ToolTip=null;Note.Text="准备画布…";Progress.Value=1;
            var path=Path.Combine(Library.Data,"Temp","expand-"+Guid.NewGuid().ToString("N"));
            pending=Directory.CreateDirectory(path).FullName;
            var output=Path.Combine(path,"result.png");
            var tiles=Fine.IsChecked==true?plan.Tiles():null;
            await PicturePipeline.Run(()=>{
                CheckSource();
                bool narrow=engine?.Local==ExpansionModel.Illustrious;
                if(tiles!=null)plan.PrepareDetail(key.Path,path,tiles,token,narrow);
                else plan.Prepare(key.Path,path,narrow);
                return true;
            },token);
            var progress=new Progress<int>(v=>{
                if(running!=stop)return;
                Progress.Value=v;
                Note.Text=v<21?(engine?.IsCloud==true?$"正在准备 {Label(engine)}…":$"正在载入 {Label(engine)}…"):v<92?$"{Label(engine)}  ·  {v}%":"校验原图像素…";
            });
            if(engine?.Cloud is {} chosen)
            {
                var provider=CloudSettings.Read().Find(chosen.Id)??chosen;
                if(provider.Model.Trim().Length==0)throw new InvalidOperationException("请先为这个云端服务选择模型。");
                await CloudPaint.Paint(path,provider,Widescreen,Hint.Text.Trim(),progress,token,tiles,CloudHandler);
            }
            else
                await Inference.Run(path,engine?.Local??ExpansionModel.Sdxl,false,Hint.Text.Trim(),progress,token,tiles,
                    Prompts.Local(Widescreen));
            token.ThrowIfCancellationRequested();
            var image=await PicturePipeline.Run(()=>{
                CheckSource();
                plan.Composite(key.Path,tiles==null?Path.Combine(path,"prediction.png"):path,output,token,tiles);
                CheckSource();
                return Library.Load(output,1920);
            },token);
            token.ThrowIfCancellationRequested();
            After.Source=image;
            Clean(folder);
            folder=path;result=output;resultEngine=engine;pending=null;
            saved=false;Reveal.Value=1;ShowSplit();Progress.Value=100;
            Note.Text=$"{Label(engine)}  ·  原图像素校验通过";
        }
        catch(Exception) when(stop.IsCancellationRequested){Note.Text="已取消或超时，原图未变。";Progress.Value=0;}
        catch(Exception ex){Note.Text=ex.Message; Note.ToolTip=ex.Message;Progress.Value=0;}
        finally
        {
            Clean(pending);running=null;UpdateActions();
            if(cancelOnExit)Close();
        }
    }
    void Save(object sender,RoutedEventArgs e)
    {
        if(result==null || saved)return;
        try
        {
            var name=Path.GetFileNameWithoutExtension(key.Path);
            if(name.Length>80)name=name[..(char.IsHighSurrogate(name[79])?79:80)];
            var dir=Directory.CreateDirectory(Path.Combine(Library.Root,"扩图")).FullName;
            // Put the engine in the name so a cloud and a local result of the same picture
            // can be compared side by side in the gallery.
            string tag=resultEngine==null?"扩图":resultEngine.IsCloud
                ?"云端-"+Safe(resultEngine.Cloud!.Label+"-"+resultEngine.Cloud.Model)
                :"本地-"+Safe(ModelLabel(resultEngine.Local!.Value));
            var file=Path.Combine(dir,$"{name}_{tag}_{screen.W}x{screen.H}.png");
            for(int n=2;File.Exists(file);n++)file=Path.Combine(dir,$"{name}_{tag}_{screen.W}x{screen.H}-{n}.png");
            string tmp=file+".part";
            try { File.Copy(result,tmp); File.Move(tmp,file); } finally {File.Delete(tmp);}
            host.ImportExpansion(file);
            saved=true;Note.Text="已保存无损副本，可在本地图库的「扩图」文件夹查看。";
            UpdateActions();
        }
        catch(Exception ex){Note.Text=ex.Message;}
    }
    async void Apply(object sender,RoutedEventArgs e)
    {
        if(result==null || running!=null)return;
        using var stop=new CancellationTokenSource();
        running=stop;UpdateActions();GenerateButton.IsEnabled=false;
        try
        {
            Note.Text="正在生成屏幕尺寸的壁纸…";
            var dir=Directory.CreateDirectory(Path.Combine(Library.Data,"Wallpapers")).FullName;
            string file=Path.Combine(dir,"expanded-"+Guid.NewGuid().ToString("N")+".png");
            await PicturePipeline.Run(()=>{
                Framing.ExportFile(result,new Dimensions(plan.W,plan.H),new Rect(0,0,1,1),false,screen.W,screen.H,file);
                return true;
            },stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            WallpaperChange.Apply(screen,file);
            ChangedDesktop=true;Note.Text="已应用，可在下次更换壁纸前撤回。";
        }
        catch(Exception ex){Note.Text=ex.Message;}
        finally {running=null;UpdateActions();if(cancelOnExit)Close();}
    }
    void Revert(object sender,RoutedEventArgs e)
    {
        try
        {
            WallpaperChange.Restore(screen);
            ChangedDesktop=true;Note.Text="已恢复该屏幕之前的壁纸。";
        }
        catch(Exception ex){Note.Text=ex.Message;}
        UpdateActions();
    }
}
