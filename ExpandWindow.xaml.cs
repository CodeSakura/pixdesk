using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    readonly MainWindow host;
    readonly PicturePipeline.PictureKey key;
    readonly Display screen;
    readonly Dimensions sourceSize;
    Expansion plan;
    string? folder, result;
    bool saved, cancelOnExit, blocked;
    ExpansionModel SelectedModel=>Engine.SelectedIndex==0?ExpansionModel.Illustrious:ExpansionModel.Sdxl;
    static string ModelLabel(ExpansionModel model)=>model==ExpansionModel.Illustrious?"Illustrious XL 2.0":"SDXL Inpainting";
    ExpansionModel? resultModel;
    CancellationTokenSource? running;
    internal bool ChangedDesktop {get;private set;}

    internal ExpandWindow(MainWindow owner,Display target,PicturePipeline.PictureKey input,Dimensions size,BitmapSource preview)
    {
        host=owner; key=input;screen=target;sourceSize=size;
        InitializeComponent();
        Resources.MergedDictionaries.Add(owner.Resources);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-20);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-20);
        Use.Content="应用到 "+screen.Label;
        DisplayInfo.Text=$"{screen.Label}    ·    {screen.Resolution}";
        Before.Source=preview;
        Place.ItemsSource=size.Ratio>screen.Ratio?new[]{"靠上","偏上","居中","偏下","靠下"}:new[]{"靠左","偏左","居中","偏右","靠右"};
        Place.SelectedIndex=2;
        AnimeModel.IsEnabled=Inference.HasIllustrious;
        if(!AnimeModel.IsEnabled)AnimeModel.Content="Illustrious XL 2.0  ·  未安装";
        Engine.SelectedIndex=Inference.Choice==ExpansionModel.Illustrious?0:1;
        Engine.SelectionChanged+=(_,_)=>{
            if(resultModel is {} previous)
                Note.Text=previous==SelectedModel?$"当前预览 · {ModelLabel(previous)}":$"预览仍为 {ModelLabel(previous)}，点击重新生成以切换。";
            try {Inference.Choice=SelectedModel;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){Note.Text="模型已切换，未能保存偏好。";}
        };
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
        Options.IsEnabled=idle && !blocked;
        Place.IsEnabled=result==null;
        GenerateButton.IsEnabled=!blocked;
        GenerateButton.Content=!idle?"取消生成":result!=null?"重新生成":"开始扩图";
        ComparePanel.IsEnabled=Discard.IsEnabled=Use.IsEnabled=idle && result!=null;
        Keep.IsEnabled=idle && result!=null && !saved;
        Keep.Content=saved?"已存入图库":"存入图库";
        Undo.IsEnabled=idle && WallpaperChange.CanRestore(screen);
    }
    void UpdateMode()
    {
        if(blocked)return;
        bool fine=Fine.IsChecked==true;
        FineInfo.Text=fine?$"分 {plan.Tiles().Count} 段 · 54 步采样 · 耗时较长":"快速生成 · 34 步 · 适合简单背景";
        HintHelp.Text=fine?(plan.Vertical?"上 | 下，例如 sky | stone floor":"左 | 右，例如 curled fingers | straight window bars"):"建议用英文，如 sunset sky, soft clouds";
        Hint.ToolTip=fine?(plan.Vertical?"例如 blue sky | stone floor":"例如 gripping hand | wooden window"):"例如 sunset sky, soft clouds";
    }
    void PositionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(Place.SelectedIndex<0)return;
        try
        {
            plan=Expansion.Plan(sourceSize,screen,Place.SelectedIndex*.25);
            Board.Width=After.Width=plan.W;Board.Height=After.Height=Guide.Height=plan.H;
            Before.Width=sourceSize.W;Before.Height=sourceSize.H;
            Canvas.SetLeft(Before,plan.X);Canvas.SetTop(Before,plan.Y);
            Guide.Width=Math.Max(1,plan.W/450.0);
            SizeInfo.Text=$"原图    {sourceSize.W} × {sourceSize.H}\n画布    {plan.W} × {plan.H}\n补画    {plan.Added:P1}   ·   {(plan.Vertical?"上下":"左右")}补边";
            UpdateMode();
            ShowSplit();
        }
        catch(InvalidOperationException ex)
        {
            blocked=true;Note.Text=ex.Message;Board.Width=Before.Width=sourceSize.W;Board.Height=Before.Height=sourceSize.H;
            SizeInfo.Text=ex.Message;
        }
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
        Clean(folder);folder=result=null;resultModel=null;saved=false;Progress.Value=0;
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
            var engine=SelectedModel;
            Note.ToolTip=null;Note.Text="准备画布…";Progress.Value=1;
            var path=Path.Combine(Library.Data,"Temp","expand-"+Guid.NewGuid().ToString("N"));
            pending=Directory.CreateDirectory(path).FullName;
            var output=Path.Combine(path,"result.png");
            var tiles=Fine.IsChecked==true?plan.Tiles():null;
            await PicturePipeline.Run(()=>{
                CheckSource();
                bool narrow=engine==ExpansionModel.Illustrious;
                if(tiles!=null)plan.PrepareDetail(key.Path,path,tiles,token,narrow);
                else plan.Prepare(key.Path,path,narrow);
                return true;
            },token);
            var progress=new Progress<int>(v=>{
                if(running!=stop)return;
                Progress.Value=v;
                Note.Text=v<21?$"正在载入 {ModelLabel(engine)}…":v<92?$"{ModelLabel(engine)}  ·  {v}%":"校验原图像素…";
            });
            await Inference.Run(path,engine,Kind.SelectedIndex==1,Hint.Text.Trim(),progress,token,tiles);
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
            folder=path;result=output;resultModel=engine;pending=null;
            saved=false;Reveal.Value=1;ShowSplit();Progress.Value=100;
            Note.Text=$"{ModelLabel(engine)}  ·  原图像素校验通过";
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
            var file=Path.Combine(dir,$"{name}_{screen.W}x{screen.H}_{Guid.NewGuid():N}.png");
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
