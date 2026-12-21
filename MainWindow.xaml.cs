using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PixDesk;

public partial class MainWindow : Window
{
    internal readonly ObservableCollection<Photo> photos=new();
    readonly Dictionary<string,Photo> known=new(StringComparer.OrdinalIgnoreCase);
    Dimensions original;
    PicturePipeline.PictureKey currentKey;
    CancellationTokenSource? selection;
    bool suspended;
    Photo? parked;
    record Pose(Point Center,double Zoom,string Mode,int Person,string Screen);
    Pose? parkedPose;
    BitmapSource? source;
    Focus? focus;
    Point center=new(.5,.5),dragStart,dragCenter;
    bool fit,dragging,exporting,loading;
    int generation,person=-1;
    string mode="smart";
    CancellationTokenSource? pending;
    Display? Target=>Displays.SelectedItem as Display;
    Photo? Current=>suspended?parked:Photos.SelectedItem as Photo;
    double Ratio=>source==null?1:original.Ratio;
    Rect Selection=>Framing.Box(Ratio,Target?.Ratio??1,Zoom.Value,center);

    public MainWindow()
    {
        InitializeComponent();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-20);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-20);
        PreviewKeyDown+=Shortcuts;
        StateChanged+=(_,_)=>SyncVisibility();
        IsVisibleChanged+=(_,_)=>SyncVisibility();
        Theme.Attach(this);
        ThemeWatched=true;
        Loaded+=(_,_)=>{
            if(started) return;
            started=true;
            Catalog.Read();
            ReadDisplays();
            if(File.Exists(Library.Index)) Add(File.ReadLines(Library.Index).Where(File.Exists),false);
            Add(Catalog.Pictures(Library.Downloads).OrderByDescending(File.GetLastWriteTimeUtc).ThenBy(f=>f),false);
            Add([Library.Sample],false);
            SyncLikes();
            PhotoIndex.Migrate(photos,prefs);
            InitStrip();
            SystemEvents.DisplaySettingsChanged+=DisplaysChanged;
            SystemEvents.UserPreferenceChanged+=PreferenceChanged;
            StartRotation();
            SyncVisibility();
            if(!IsChecking) _=FillCatalog();
        };
        Closed+=(_,_)=>{
            SystemEvents.DisplaySettingsChanged-=DisplaysChanged;
            if(ThemeWatched)SystemEvents.UserPreferenceChanged-=PreferenceChanged;
            selection?.Cancel(); pending?.Cancel(); StopRotation();
        };
    }

    bool ThemeWatched;
    // Follow a system light/dark switch without a restart.
    void PreferenceChanged(object sender,UserPreferenceChangedEventArgs e)
    {
        if(e.Category!=UserPreferenceCategory.General && e.Category!=UserPreferenceCategory.VisualStyle)return;
        Dispatcher.InvokeAsync(()=>{
            Theme.Apply(this);
            foreach(Window window in OwnedWindows)Theme.Apply(window);
        });
    }

    void SyncVisibility()
    {
        if(!started || strip==null || exiting)return;
        bool offscreen=!IsVisible || WindowState==WindowState.Minimized;
        if(suspended==offscreen)return;
        if(offscreen)
        {
            parked=Current;
            parkedPose=source!=null && !loading && Target!=null?new(center,Zoom.Value,mode,person,Target.Id):null;
            suspended=true;
            generation++;
            selection?.Cancel();
            if(dragging)Stage.ReleaseMouseCapture();
            loading=false;source=null;focus=null;
            UpdateButtons();
            Original.Source=Preview.Source=Backdrop.Source=null;
            changingView=true;
            try { Photos.ItemsSource=null; }
            finally{changingView=false;}
            return;
        }
        var old=parked;
        parked=null;
        suspended=false;
        changingView=true;
        try
        {
            Photos.ItemsSource=strip;
            Photos.SelectedItem=old!=null && strip.Contains(old)?old:At(0);
            if(Current!=null) Photos.ScrollIntoView(Current);
        }
        finally { changingView=false; }
        if(Current!=old)parkedPose=null;
        ShowSchedule();
        LoadSelection();
    }

    void DisplaysChanged(object? sender,EventArgs args)=>Dispatcher.InvokeAsync(ReadDisplays);
    void ReadDisplays()
    {
        var old=Target;
        var screens=Screens.Read();
        Displays.ItemsSource=screens;
        Displays.SelectedItem=screens.Find(s=>s.Id==old?.Id)??screens.Find(s=>s.Portrait)??screens.FirstOrDefault();
        if(screens.Count==0) Status.Text="未检测到可用显示器。";
        UpdateButtons();
    }
    void Refresh(object sender,RoutedEventArgs e)=>ReadDisplays();
    void SelectDisplay(object sender,SelectionChangedEventArgs e)
    {
        if(Target is not {} dest) return;
        TargetSize.Text=dest.Resolution;
        ApplyButton.Content="应用到 "+dest.Label;
        Displays.ScrollIntoView(dest);
        Reset("smart");
        Remembered();
        ShowSchedule();
    }

    internal void Add(IEnumerable<string> files,bool top=true)
    {
        Photo? first=null;
        var save=new List<string>();
        foreach(var file in files)
        {
            if(!Library.IsPhoto(file) || PhotoIndex.Hidden(file)) continue;
            if(!known.TryGetValue(file,out var photo))
            {
                photo=new Photo(file);
                known[file]=photo;
                if(top) photos.Insert(save.Count,photo); else photos.Add(photo);
                if(top) save.Add(file);
            }
            first??=photo;
        }
        InvalidateRows();
        RefreshCounts();
        if(top && save.Count>0) SaveIndex();
        if(top && first!=null) Select(first);
        if(top && first==null) Status.Text="没有可导入的 JPG、PNG、BMP 或 TIFF 图片。";
    }
    void Select(Photo p)
    {
        if(suspended){if(parked==null && strip.Contains(p))parked=p;return;}
        if(!strip.Contains(p)){SwitchTo(All,p);return;}
        Photos.SelectedItem=p;Photos.ScrollIntoView(p);RefreshCounts();
    }

    void SelectPhoto(object sender,SelectionChangedEventArgs e)
    {
        if(!changingView)LoadSelection();
    }

    async void LoadSelection()
    {
        if(suspended || exiting)return;
        selection?.Cancel();
        var restore=parkedPose;
        parkedPose=null;
        RefreshCounts();
        int id=++generation;
        source=null; focus=null; loading=true;
        UpdateButtons();
        Original.Source=Preview.Source=Backdrop.Source=null;
        Frame.Visibility=Shade.Visibility=Visibility.Collapsed;
        if(Current is not {} photo)
        {
            loading=false;
            PhotoName.Text=SizeLabel.Text=Detail.Text="";
            PhotoName.ToolTip=null;
            Analysis.Content="";Analysis.IsEnabled=false;
            if(pending==null && !exporting) Status.Text="请选择其他文件夹或导入图片。";
            return;
        }
        PhotoName.Text=photo.Caption;
        PhotoName.ToolTip=photo.Info;
        SizeLabel.Text="";
        Analysis.Content="分析中…"; Analysis.IsEnabled=false;
        using var request=new CancellationTokenSource();
        selection=request;
        var token=request.Token;
        try
        {
            // Coalesce wheel/key repeats before starting a native decoder.
            await Task.Delay(58,token);
            var dpi=VisualTreeHelper.GetDpi(Stage);
            int longSide=Math.Clamp((int)Math.Ceiling(Math.Max(Stage.ActualWidth*dpi.DpiScaleX,Stage.ActualHeight*dpi.DpiScaleY)),1280,2048);
            var item=await PicturePipeline.Run(()=>{
                var key=PicturePipeline.PictureKey.Read(photo.FullPath);
                var size=Library.SizeOf(photo.FullPath);
                token.ThrowIfCancellationRequested();
                return (key,size,img:Library.Decode(photo.FullPath,size,longSide));
            },token);
            if(id!=generation || token.IsCancellationRequested) return;
            original=item.size;currentKey=item.key;
            source=item.img;
            Original.Source=source;
            SizeLabel.Text=$"{original.W} × {original.H}";
            Reset("smart");
            var result=await PicturePipeline.Run(()=>PicturePipeline.Locate(item.key,item.size,photo.FullPath,item.img,token),token);
            if(id!=generation || token.IsCancellationRequested) return;
            focus=result;
            if(mode=="smart" && restore!=null && restore.Screen==Target?.Id)
            {
                Reset(restore.Mode,restore.Person);
                SetZoom(restore.Zoom);
                center=restore.Center;mode=restore.Mode;
                Redraw();
            }
            else if(mode=="smart") { Reset("smart"); Remembered(); }
            UpdateLabel();
            if(pending==null && !exporting) Status.Text=photo.Badge=="示例" ? "内置示例   ·   可粘贴 Pixiv 链接，或拖入本地图片" : photo.FullPath;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) {}
        catch(Exception ex)
        {
            if(id==generation) { Analysis.Content="读取失败"; Status.Text="无法打开图片 · "+ex.Message; }
        }
        finally
        {
            if(selection==request)selection=null;
            if(id==generation) { loading=false; UpdateButtons(); }
        }
    }
    void UpdateLabel()
    {
        if(focus==null) return;
        int n=focus.Heads.Count;
        Analysis.IsEnabled=true;
        Analysis.Content=n switch{
            0=>focus.ModelOk?"视觉重心":"视觉重心 · 模型不可用",
            1=>"✦  已定位人物",
            _=>person<0?$"✦  检出 {n} 人  ›":$"人物 {person+1} / {n}  ›"
        };
        Analysis.ToolTip=n>1?"点击切换要保留的人物":"点击恢复智能取景";
    }
    void NextFace(object sender,RoutedEventArgs e)
    {
        if(focus==null) return;
        int n=focus.Heads.Count;
        Reset("smart",n>1 && person+1<n ? person+1:-1);
        SavePose(person<0);
    }
    bool adjustingZoom;
    void SetZoom(double value)
    {
        adjustingZoom=true;
        try{Zoom.Value=value;}finally{adjustingZoom=false;}
    }
    void SavePose(bool clear=false)
    {
        if(!prefs.RememberCrop || Target is not {} d || Current is not {} p || source==null || loading)return;
        var r=Selection;
        try
        {
            PhotoIndex.SetFrame(p,d,clear?null:new Frame(r.X,r.Y,r.Width,r.Height,fit,d.W,d.H));
            Status.Text=clear?"已恢复智能取景":d.Label+" · 已记住此图构图";
        }
        catch(IOException ex){Status.Text="构图未保存 · "+ex.Message;}
    }
    void Smart(object sender,RoutedEventArgs e){Reset("smart");SavePose(true);}
    void Center(object sender,RoutedEventArgs e){Reset("center");SavePose();}
    void Fit(object sender,RoutedEventArgs e){Reset("fit");SavePose();}
    void Reset(string next,int index=-1)
    {
        if(!IsInitialized) return;
        fit=next=="fit";
        SetZoom(1);
        Zoom.IsEnabled=!fit;
        person=index;
        mode=next;
        center=mode=="smart" && focus!=null && Target!=null ? Framing.Smart(focus,Ratio,Target.Ratio,index) : new(.5,.5);
        Stage.Cursor=fit?Cursors.Arrow:Cursors.SizeAll;
        UpdateLabel(); Redraw();
    }
    void UpdateButtons()
    {
        ExpandButton.IsEnabled=SaveButton.IsEnabled=Target!=null && source!=null && !exporting && !loading;
        ApplyButton.IsEnabled=SaveButton.IsEnabled && !PrivacyBlocked;
        if(ExpandButton.IsEnabled && Target is {} screen)
            ExpandButton.ToolTip=Expansion.Unavailable(original,screen)??"本地显卡补边 · 保留整张原图";
    }

    void ResizeStage(object sender,SizeChangedEventArgs e)=>Redraw();
    void Redraw()
    {
        if(!IsInitialized || source==null || Target==null || Stage.ActualWidth<1 || Stage.ActualHeight<1) return;
        if(highlight!=mode)
        {
            highlight=mode;
            foreach(var (button,name) in new[]{(SmartButton,"smart"),(CenterButton,"center"),(FitButton,"fit")})
            {
                button.Background=mode==name?Brush("#38314F"):Brush("#24252F");
                button.Foreground=mode==name?Brush("#D6CBFF"):Brush("#CCCED8");
            }
        }
        double w=Math.Min(Stage.ActualWidth,Stage.ActualHeight*Ratio), h=w/Ratio;
        Artboard.Width=Original.Width=w; Artboard.Height=Original.Height=h;
        Rect r=Selection;
        var view=new Rect(r.Left*w,r.Top*h,r.Width*w,r.Height*h);
        Frame.Visibility=Shade.Visibility=fit?Visibility.Collapsed:Visibility.Visible;
        Frame.Width=view.Width; Frame.Height=view.Height;
        Canvas.SetLeft(Frame,view.Left); Canvas.SetTop(Frame,view.Top);
        Shade.Data=new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(new(0,0,w,h)),new RectangleGeometry(view));
        double pw=Math.Min(PreviewArea.ActualWidth,PreviewArea.ActualHeight*Target.Ratio);
        PreviewCard.Width=pw; PreviewCard.Height=pw/Target.Ratio;
        Backdrop.Source=fit?source:null;
        Preview.Stretch=fit?Stretch.Uniform:Stretch.Fill;
        var region=Framing.Region(source,r);
        Preview.Source=fit?source:new CroppedBitmap(source,region);
        var pixels=Framing.Region(original,r);
        Detail.Text=fit?"保留完整画面  ·  柔化背景":$"取景 {pixels.Width} × {pixels.Height}    ·    {(double)Target.W/pixels.Width:0.##}×";
        UpdateButtons();
    }
    string? highlight;
    readonly Dictionary<string,Brush> colors=new();
    Brush Brush(string color)
    {
        if(colors.TryGetValue(color,out var brush))return brush;
        brush=(Brush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return colors[color]=brush;
    }
    void StartDrag(object sender,MouseButtonEventArgs e)
    {
        if(source==null || fit || Target==null) return;
        var p=e.GetPosition(Artboard);
        double w=Artboard.Width,h=Artboard.Height;
        if(p.X<0 || p.Y<0 || p.X>w || p.Y>h) return;
        if(!Selection.Contains(new Point(p.X/w,p.Y/h))) center=new(p.X/w,p.Y/h);
        var r=Selection;
        dragCenter=new(r.X+r.Width/2,r.Y+r.Height/2);
        dragStart=p;
        dragging=Stage.CaptureMouse();
        Guides.Visibility=Visibility.Visible;
        mode="manual"; Redraw();
    }
    void MoveDrag(object sender,MouseEventArgs e)
    {
        if(!dragging) return;
        var movement=e.GetPosition(Artboard)-dragStart;
        center=new(dragCenter.X+movement.X/Artboard.Width,dragCenter.Y+movement.Y/Artboard.Height);
        var r=Selection; center=new(r.X+r.Width/2,r.Y+r.Height/2);
        Redraw();
    }
    void EndDrag(object sender,MouseButtonEventArgs e){if(dragging)SavePose();Stage.ReleaseMouseCapture();}
    void LostDrag(object sender,MouseEventArgs e){dragging=false;Guides.Visibility=Visibility.Collapsed;}
    void Roll(object sender,MouseWheelEventArgs e)
    {
        if(!fit && source!=null) Zoom.Value=Math.Clamp(Zoom.Value+Math.Sign(e.Delta)*.08,1,3.5);
    }
    void Zoomed(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(!IsInitialized) return;
        mode="manual"; Percent.Text=$"{Zoom.Value*100:0}%"; Redraw();
        if(!adjustingZoom)SavePose();
    }
    void ScrollList(object sender,MouseWheelEventArgs e)
    {
        var list=(ListBox)sender;
        if(list.Items.Count==0) return;
        list.SelectedIndex=Math.Clamp(list.SelectedIndex-Math.Sign(e.Delta),0,list.Items.Count-1);
        list.ScrollIntoView(list.SelectedItem);
        e.Handled=true;
    }

    void Import(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Multiselect=true,Filter="图片|*.jpg;*.png;*.jpeg;*.bmp;*.tiff;*.tif"};
        if(dlg.ShowDialog(this)==true) Add(dlg.FileNames);
    }
    void ImportFolder(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFolderDialog{Title="选择图片文件夹"};
        if(dlg.ShowDialog(this)==true) BrowseFolder(dlg.FolderName);
    }
    void DragFiles(object sender,DragEventArgs e)
    {
        if(e.Data.GetDataPresent(DataFormats.FileDrop)){e.Effects=DragDropEffects.Copy;e.Handled=true;}
    }
    void DropFiles(object sender,DragEventArgs e)
    {
        if(e.Data.GetData(DataFormats.FileDrop) is not string[] files)return;
        if(files.Length==1 && Directory.Exists(files[0])) BrowseFolder(files[0]);
        else Add(files.SelectMany(f=>Directory.Exists(f)?Directory.EnumerateFiles(f):new[]{f}));
    }
    void OpenDownloads(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo(Library.Downloads){UseShellExecute=true});
    void UrlChanged(object sender,TextChangedEventArgs e){if(Placeholder!=null) Placeholder.Visibility=Url.Text.Length==0?Visibility.Visible:Visibility.Collapsed;}
    void Paste(object sender,RoutedEventArgs e){ if(Clipboard.ContainsText()) Url.Text=Clipboard.GetText().Trim(); Url.Focus(); }
    void UrlKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter && pending==null) Download(sender,e);}

    async void Download(object sender,RoutedEventArgs e)
    {
        if(pending!=null) { pending.Cancel(); DownloadButton.Content="取消中…"; return; }
        PixivLink link;
        try { link=PixivLink.Parse(Url.Text); }
        catch(Exception ex){Status.Text=ex.Message;Url.Focus();return;}
        using var cancel=new CancellationTokenSource();
        pending=cancel;
        Status.Text=link.IsUser?"正在读取画师作品列表…":"正在解析多图投稿…";
        DownloadButton.Content="取消下载";
        bool first=true;
        var progress=new Progress<DownloadEvent>(p=>{
            if(pending!=cancel) return;
            Status.Text=p.Message;
            if(p.File==null || PhotoIndex.Hidden(p.File)) return;
            if(!known.TryGetValue(p.File,out var item))
            {
                item=new Photo(p.File);
                photos.Insert(0,item);
                known[p.File]=item;
                RefreshCounts();
            }
            if(first && editDepth==0 && (scope==All || scope==Downloads || Current==null && strip.Contains(item)))Select(item);
            first=false;
        });
        try
        {
            using var pixiv=new Pixiv();
            var result=await Task.Run(()=>pixiv.Fetch(link,Library.Downloads,progress,cancel.Token));
            Status.Text=result.Summary;
            if(result.Failures.Count>0)
            {
                Status.Text+="  ·  "+result.Failures[0];
                MessageBox.Show(this,result.Summary+"\n\n"+string.Join("\n",result.Failures.Take(6))+
                    "\n\n请检查网络及作品权限，重新下载会跳过已有原图。","下载结果",MessageBoxButton.OK,MessageBoxImage.Information);
            }
        }
        catch(OperationCanceledException){ Status.Text=cancel.IsCancellationRequested?"已取消，下载完成的图片已保留。":"请求超时，请检查网络后重试。"; }
        catch(Exception ex){Status.Text="下载中断 · "+ex.Message;}
        finally { pending=null; DownloadButton.Content="下载原图"; }
    }
    void Save(object sender,RoutedEventArgs e)
    {
        if(Current==null || Target==null) return;
        var dlg=new SaveFileDialog{Filter="PNG 图片|*.png",InitialDirectory=Library.Root,
            FileName=$"{Path.GetFileNameWithoutExtension(Current.FullPath)}_{Target.W}x{Target.H}.png"};
        if(dlg.ShowDialog(this)==true)
        {
            if(known.ContainsKey(dlg.FileName)) {Status.Text="请另选文件名，避免覆盖图库原图。";return;}
            Output(dlg.FileName,false);
        }
    }
    void Apply(object sender,RoutedEventArgs e)
    {
        var dir=Path.Combine(Library.Data,"Wallpapers");
        Directory.CreateDirectory(dir);
        Output(Path.Combine(dir,$"{DateTime.Now:yyyyMMdd-HHmmss-fff}.png"),true);
    }
    async void Output(string file,bool apply)
    {
        if(exporting || loading || Target is not {} screen || source==null || Current is not {} selected) return;
        var crop=Selection; bool full=fit;var size=original;var key=currentKey;
        string origin=selected.FullPath;
        if(apply) CancelSlide(screen);
        exporting=true; UpdateButtons();
        Status.Text="正在生成 "+screen.Resolution+" 壁纸…";
        try
        {
            await PicturePipeline.Run(()=>{
                if(PicturePipeline.PictureKey.Read(origin)!=key)
                    throw new IOException("原图已更改，请重新选择后再试。");
                Framing.ExportFile(origin,size,crop,full,screen.W,screen.H,file);
                return true;
            });
            if(apply)
            {
                Screens.Apply(screen,file);
                if(origin!=null) RecordApplied(screen,origin,crop,full);
            }
            Status.Text=apply?$"已应用到 {screen.Label}  ·  {screen.Resolution}":"已保存到 "+file;
        }
        catch(Exception ex){Status.Text=ex.Message; MessageBox.Show(this,ex.Message,"未能完成操作",MessageBoxButton.OK,MessageBoxImage.Warning);}
        finally {exporting=false;UpdateButtons();}
    }
}
