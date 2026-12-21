using System.Windows;
using System.Linq;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using System.ComponentModel;
using Microsoft.Win32;

namespace PixDesk;

public partial class MainWindow
{
    readonly Preferences prefs=Preferences.Read();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly SemaphoreSlim renderer=new(1);
    readonly Dictionary<string,CancellationTokenSource> active=new();
    readonly Dictionary<string,string> issues=new();
    readonly Dictionary<string,int> retryOffsets=new();
    Forms.NotifyIcon? tray;
    Forms.ToolStripMenuItem? trayPause;
    bool started,exiting,locked,hiddenOnce;
    int editDepth;
    bool IsChecking=>Library.Sandbox!=null;
    List<Display> Connected=>Displays.Items.OfType<Display>().ToList();
    bool HasPlayback=>prefs.Screens.Values.Any(p=>p.Enabled);
    bool OnBattery=>prefs.PauseBattery && Forms.SystemInformation.PowerStatus.PowerLineStatus==Forms.PowerLineStatus.Offline;

    void StartRotation()
    {
        ShowSchedule();
        if(IsChecking) return;
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 PixDesk",null,(_,_)=>Dispatcher.InvokeAsync(Reveal));
        menu.Items.Add("所有轮换屏幕换一张",null,(_,_)=>Dispatcher.InvokeAsync(()=>Tick(true)));
        trayPause=new Forms.ToolStripMenuItem("暂停全部轮换");
        trayPause.Click+=(_,_)=>Dispatcher.InvokeAsync(()=>{
            prefs.Paused=!prefs.Paused; prefs.Write(); ShowSchedule();
        });
        menu.Items.Add(trayPause);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 PixDesk",null,(_,_)=>Dispatcher.InvokeAsync(()=>{
            if(editDepth>0){Reveal();return;}
            exiting=true; Close();
        }));
        tray=new Forms.NotifyIcon {
            Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Visible=true,Text="PixDesk · 多屏壁纸",ContextMenuStrip=menu
        };
        tray.DoubleClick+=(_,_)=>Dispatcher.InvokeAsync(Reveal);
        Closing+=OnClose;
        SystemEvents.SessionSwitch+=SessionSwitch;
        PrivacyBlocked=prefs.RemotePrivacy || privacy.Protected;
        WatchPrivacy();
        timer.Tick+=(_,_)=>{WatchPrivacy();Tick(false);};
        timer.Start();
        ShowSchedule();
        // Started by the autostart entry: go straight to the tray icon.
        if(Environment.GetCommandLineArgs().Contains("--tray")) Hide();
    }
    void SessionSwitch(object sender,SessionSwitchEventArgs e)
    {
        if(e.Reason==SessionSwitchReason.SessionLock) locked=true;
        if(e.Reason==SessionSwitchReason.SessionUnlock) locked=false;
    }
    void OnClose(object? sender,CancelEventArgs args)
    {
        if(!exiting && prefs.Tray && (HasPlayback || prefs.RemotePrivacy || pending!=null))
        {
            args.Cancel=true;
            Hide();
            if(!hiddenOnce)
            {
                hiddenOnce=true;
                tray?.ShowBalloonTip(3500,"PixDesk 已在后台运行","双击托盘图标打开窗口，右键可以暂停轮换或退出。",Forms.ToolTipIcon.Info);
            }
            return;
        }
        if(pending!=null && MessageBox.Show(this,"正在下载中，退出将中断剩余下载。确定退出？","退出 PixDesk",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
        {args.Cancel=true;exiting=false;return;}
        if(managing || exporting){args.Cancel=true;exiting=false;Status.Text="请等待当前文件操作完成。";return;}
        exiting=true;
    }
    internal void Reveal()
    {
        if(!IsVisible) Show();
        if(WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        Activate();
        foreach(Window owned in OwnedWindows) if(owned.IsVisible) owned.Activate();
    }
    void StopRotation()
    {
        exiting=true;
        metadataStop.Cancel();
        timer.Stop();
        foreach(var job in active.Values) job.Cancel();
        if(!IsChecking) SystemEvents.SessionSwitch-=SessionSwitch;
        if(tray!=null){tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Icon?.Dispose();tray.Dispose();}
    }
    void CancelSlide(Display d)
    {
        if(active.TryGetValue(d.Id,out var cancel)) cancel.Cancel();
    }
    void RecordApplied(Display d,string file,Rect box,bool fitMode)
    {
        var p=prefs.For(d);
        p.Last=file;

        p.Reset(); prefs.Write();
        ShowSchedule();
    }
    void Remembered()
    {
        if(!prefs.RememberCrop || Target is not {} d || Current==null || source==null) return;
        if(PhotoIndex.Crop(Current.FullPath,d,prefs.For(d)) is not {} saved)return;
        if(saved.Fit){Reset("fit");return;}
        SetZoom(Math.Clamp(Math.Min(1,d.Ratio/Ratio)/saved.Width,1,3.5));
        center=new(saved.X+saved.Width/2,saved.Y+saved.Height/2);
        mode="manual";Redraw();
    }
    void Tick(bool force)
    {
        if(exiting)return;
        PicturePipeline.ReclaimIdleModel(suspended);
        if(PrivacyBlocked || locked || exporting || managing) return;
        ShowSchedule();
        if(!force && (prefs.Paused || OnBattery)) return;
        foreach(var screen in Connected)
        {
            var plan=prefs.For(screen);
            if(plan.Enabled && (force || plan.NextUtc<=DateTime.UtcNow)) _=Advance(screen,force);
        }
    }
    void ShowSchedule()
    {
        if(trayPause!=null)
        {
            var label=prefs.Paused?"继续全部轮换":"暂停全部轮换";
            if(trayPause.Text!=label)trayPause.Text=label;
            if(trayPause.Enabled!=HasPlayback)trayPause.Enabled=HasPlayback;
        }
        if(suspended || Target is not {} d || Cycle==null) return;
        var p=prefs.For(d);
        bool busy=active.ContainsKey(d.Id);
        int left=(int)Math.Max(0,(p.NextUtc-DateTime.UtcNow).TotalSeconds);
        string countdown=left>=3600?$"{left/3600}时{left%3600/60}分":$"{left/60:00}:{left%60:00}";
        var problem=issues.GetValueOrDefault(d.Id);
        var paused=prefs.Paused || OnBattery;
        string name=p.SourceName;
        if(name.Length>7) name=name[..6]+"…";
        Cycle.Content=busy?"正在换图…":!p.Enabled?"设置定时轮换":paused?"轮换已暂停":problem!=null?"轮换待处理":$"{name}  ·  {countdown}";
        Cycle.ToolTip=problem??(p.Enabled?$"{p.SourceName} · 每 {p.Period} · 点击调整":$"设置 {d.Label} 的轮换来源和时间");
        PlayIcon.Text=p.Enabled && !paused?"\uE769":"\uE768";
        CyclePause.ToolTip=prefs.Paused?"恢复全部轮换":p.Enabled?"暂停此显示器的轮换":p.NextUtc!=default?"恢复轮换":"设置并启用轮换";
        CycleNext.IsEnabled=!PrivacyBlocked && !busy && !exporting;
        if(PrivacyBlocked)Cycle.Content="隐私保护中";
    }
    void PauseScreen(object sender,RoutedEventArgs e)
    {
        if(Target is not {} screen)return;
        var p=prefs.For(screen);
        if(prefs.Paused) prefs.Paused=false;
        else if(!p.Enabled)
        {
            if(p.NextUtc==default || Rotation.Sources(p,photos).Count==0){Settings(sender,e);return;}
            p.Enabled=true;
            p.Reset();
        }
        else { p.Enabled=false;CancelSlide(screen); }
        prefs.Write();ShowSchedule();
        Status.Text=p.Enabled?"已继续轮换":screen.Label+" 的轮换已停止，保留当前桌面。";
    }
    async void NextScreen(object sender,RoutedEventArgs e)
    {
        if(Target is {} d) await Advance(d,true);
    }
    async Task Advance(Display screen,bool manual)
    {
        if(PrivacyBlocked || active.ContainsKey(screen.Id) || expanding==screen.Id || exiting || exporting || managing) return;
        string id=screen.Id;
        var plan=prefs.For(screen);
        using var cancel=new CancellationTokenSource();
        active.Add(id,cancel);
        ShowSchedule();
        var ct=cancel.Token;
        try
        {
            await renderer.WaitAsync(ct);
            try
            {
                var items=photos.ToList();
                var snapshot=plan.Clone();
                snapshot.Crops=new(plan.Crops);
                var others=prefs.PreventDuplicates?Connected.Where(x=>x.Id!=id).Select(x=>prefs.For(x).Last).ToHashSet(StringComparer.OrdinalIgnoreCase):new HashSet<string>();
                var files=await Task.Run(()=>Rotation.Sequence(Rotation.Sources(snapshot,items),snapshot,others),ct);
                if(files.Count==0) throw new IOException(snapshot.Source==0?"请先收藏图片，再开始轮换。":"轮换目录没有可用图片，请检查图源。");
                if(files.Count==1 && files[0].Key==plan.Last && !manual && plan.NextUtc!=default)
                {
                    plan.Reset(); issues.Remove(id); return;
                }
                Exception? lastError=null;
                // Keep each attempt bounded, but advance past broken files on the next tick.
                int start=retryOffsets.GetValueOrDefault(id)%files.Count;
                for(int i=0;i<Math.Min(files.Count,8);i++)
                {
                    var item=files[(start+i)%files.Count];
                    ct.ThrowIfCancellationRequested();
                    string file;
                    try { file=await PicturePipeline.Run(()=>Rotation.Render(item,screen,snapshot,prefs.RememberCrop,ct),ct); }
                    catch(Exception ex) when(ex is not OperationCanceledException){ lastError=ex;continue; }
                    ct.ThrowIfCancellationRequested();
                    if(PrivacyBlocked || exiting || managing || locked || exporting || !File.Exists(item.File) || prefs.For(screen)!=plan ||
                        (!manual && (!plan.Enabled || prefs.Paused || OnBattery))) return;
                    if(!IsChecking) Screens.Apply(screen,file);
                    plan.Slot=1-plan.Slot;
                    plan.Last=item.Key;plan.Reset();issues.Remove(id);retryOffsets.Remove(id);
                    prefs.Write();
                    if(pending==null) Status.Text=$"{screen.Label} 已切换   ·   {Path.GetFileName(item.File)}";
                    return;
                }
                if(files.Count>8 && !snapshot.Randomize)retryOffsets[id]=(start+8)%files.Count;
                throw new IOException("无法读取轮换图片。"+lastError?.Message);
            }
            finally {renderer.Release();}
        }
        catch(OperationCanceledException) {}
        catch(Exception ex)
        {
            plan.NextUtc=DateTime.UtcNow.AddMinutes(1);
            issues[id]=ex.Message;
            if(!exiting) Status.Text=screen.Label+" · "+ex.Message;
        }
        finally {active.Remove(id);if(!exiting) ShowSchedule();}
    }
    async void Settings(object sender,RoutedEventArgs e)
    {
        if(Target is not {} screen) return;
        var dialog=new SettingsWindow(screen,prefs,photos.ToList()){Owner=this};
        editDepth++;
        bool ok;
        try {ok=dialog.ShowDialog()==true;} finally {editDepth--;}
        if(!ok)return;
        CancelSlide(screen);
        prefs.Screens[screen.Id]=dialog.Plan;
        prefs.Tray=dialog.KeepRunning;
        prefs.RemotePrivacy=dialog.RemoteEnabled;
        prefs.AlwaysPrivate=dialog.ForcePrivate;
        if(prefs.RemotePrivacy)PrivacyBlocked=true;
        WatchPrivacy();
        prefs.PauseBattery=dialog.Battery;
        prefs.RememberCrop=dialog.Remember;
        prefs.NextAfterLike=dialog.AutoNext;
        prefs.PreventDuplicates=dialog.Unique;
        if(dialog.Plan.Enabled && dialog.StartNow) prefs.Paused=false;
        issues.Remove(screen.Id);retryOffsets.Remove(screen.Id);
        prefs.Write();
        string startup="";
        try { if(dialog.AutoStart) Startup.Enable(); else Startup.Disable(); }
        catch(Exception ex) { startup="  ·  开机自启未生效 · "+ex.Message; }
        ShowSchedule();
        Status.Text=screen.Label+(dialog.Plan.Enabled?$"  ·  {dialog.Plan.SourceName}  ·  每 {dialog.Plan.Period} 切换":"  ·  定时轮换关闭")+startup;
        if(dialog.Plan.Enabled && dialog.StartNow)
        {
            while(active.ContainsKey(screen.Id) && !exiting) await Task.Delay(100);
            if(!exiting) await Advance(screen,true);
        }
    }
}
