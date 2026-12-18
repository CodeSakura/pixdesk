using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;

namespace PixDesk;

public partial class MainWindow
{
    bool managing,filling;
    readonly CancellationTokenSource metadataStop=new();

    async Task FillCatalog()
    {
        if(filling || exiting)return;
        filling=true;
        try
        {
            using var api=new Pixiv(session);
            var ct=metadataStop.Token;
            var works=photos.Where(p=>p.Downloaded && p.Metadata==null && p.WorkId!="").Select(p=>p.WorkId).Distinct().ToArray();
            foreach(var id in works)
            {
                if(exiting)break;
                if(await Task.Run(()=>api.Metadata(id,ct),ct)!=null)
                {
                    foreach(var item in photos.Where(p=>p.WorkId==id)) item.NotifyPost();
                    InvalidateRows();
                    if(scope.StartsWith("post:") || scope.StartsWith("artist:"))SyncStrip();
                    if(Current is {} photo && photo.WorkId==id){PhotoName.Text=photo.Caption;PhotoName.ToolTip=photo.Info;}
                    foreach(Window window in OwnedWindows) if(window is GalleryWindow g) g.RefreshCategories();
                }
                if(works.Length>1)await Task.Delay(850,ct);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception e){if(!exiting && pending==null) Status.Text="补全作品信息 · "+e.Message;}
        finally {filling=false;}
    }

    void OpenLikes(object sender,RoutedEventArgs e)=>OpenFolder(Library.Likes);
    void OpenBin(object sender,RoutedEventArgs e)=>OpenFolder(Library.Bin);
    void OpenRoot(object sender,RoutedEventArgs e)=>OpenFolder(Library.Root);
    internal static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});
    }
    void SaveIndex()=>Storage.Write(Library.Index,string.Join(Environment.NewLine,photos.Where(p=>p.Badge=="本地").Select(p=>p.FullPath)));
    void SyncLikes()
    {
        var mirrored=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in photos.Where(p=>!p.InLikes))
        {
            p.RefreshLike();
            if(p.IsLiked) mirrored.Add(p.CopyPath);
        }
        foreach(var p in photos.Where(p=>p.InLikes && (!File.Exists(p.FullPath)||mirrored.Contains(p.FullPath))).ToArray())
            Forget(p);
        Add(Directory.EnumerateFiles(Library.Likes).Where(f=>!mirrored.Contains(f)),false);
        if(scope==Likes)SyncStrip();
        RefreshCounts();
    }
    internal void Forget(Photo p){ known.Remove(p.FullPath);photos.Remove(p);InvalidateRows(); }
    void RefreshCounts()
    {
        if(!IsInitialized)return;
        // The strip reports both units: single pictures and the sets they belong to.
        var sets=Rows();
        var row=CurrentSet;
        Count.Text=$"{Photos.Items.Count} 张  ·  {sets.Count} 套";
        SetLabel.Text=row?.Title??(sets.Count==0?"暂无套图":"未选择套图");
        SetLabel.ToolTip=row?.Hint??"当前套图（同一下载文件夹或作品号）";
        SetCount.Text=row==null?$"{sets.Count} 套":$"{row.Count} 张";
        SetBack.IsEnabled=SetForward.IsEnabled=sets.Count>0;
        NoPhotos.Visibility=Photos.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        NoPhotosText.Text=scope==Likes?"还没有喜爱的图片":"这个文件夹暂无图片";
        LikedOnly.Content="♥  喜爱  "+photos.Count(p=>p.IsLiked);
        LikedOnly.Background=scope==Likes?Brush("#492D41"):Brush("Transparent");
        bool liked=Current?.IsLiked==true;
        LikeButton.Content=liked?"♥  已喜爱":"♡  喜爱";
        LikeButton.Foreground=Brush(liked?"#FF9EC1":"#DEDCE9");
        LikeButton.IsEnabled=Current!=null && !managing;
        RemoveButton.IsEnabled=Current is {Sample:false} && !managing;
    }
    void ShowGallery(object sender,RoutedEventArgs e)=>OpenGallery(0);
    void ToggleImportMenu(object sender,RoutedEventArgs e)=>ImportMenu.IsOpen=!ImportMenu.IsOpen;
    void ToggleFolderMenu(object sender,RoutedEventArgs e)=>FolderMenu.IsOpen=!FolderMenu.IsOpen;
    void FocusUrl(object sender,RoutedEventArgs e){ImportMenu.IsOpen=false;Url.Focus();}
    void OpenGallery(int filter)
    {
        if(managing)return;
        SyncLikes();
        if(!IsChecking && photos.Any(p=>p.Downloaded && p.Metadata==null)) _=FillCatalog();
        var dialog=new GalleryWindow(this,photos,filter);
        editDepth++;
        try {dialog.ShowDialog();}
        finally {editDepth--;}
        if(dialog.Chosen is {} p && known.ContainsKey(p.FullPath)) Select(p);
        else if(Current==null && At(0) is {} first) Select(first);
    }
    async void TogglePhoto(object sender,RoutedEventArgs e)
    {
        if(Current is not {} p || managing)return;
        int idx=Photos.SelectedIndex;
        bool liked=p.IsLiked;
        await ChangeLibrary([p],liked?ActionKind.Unlike:ActionKind.Like,this);
        if(prefs.NextAfterLike && !liked && p.IsLiked && Current==p && At(idx+1) is {} next) Select(next);
    }
    async void TrashPhoto(object sender,RoutedEventArgs e)
    {
        if(Current is {} p && !p.Sample) await ChangeLibrary([p],ActionKind.Remove,this);
    }
    internal enum ActionKind {Like,Unlike,Remove}
    internal async Task<string> ChangeLibrary(IEnumerable<Photo> input,ActionKind action,Window owner)
    {
        if(managing)return "正在处理图片…";
        var selected=input.Distinct().Where(p=>action switch{
            ActionKind.Like=>!p.IsLiked,ActionKind.Unlike=>p.IsLiked,_=>!p.Sample
        }).ToArray();
        if(selected.Length==0)return "没有需要处理的图片。";
        if(action==ActionKind.Remove)
        {
            string prompt=$"确定从图库移除这 {selected.Length} 张图片吗？\n\n下载原图和喜爱副本将移到“最近删除”，可在图库管理中恢复。\n外部导入的文件只移除图库记录，原文件保留。";
            if(MessageBox.Show(owner,prompt,"移除图片",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return "已取消。";
        }
        int pos=Photos.SelectedIndex;
        managing=true;RefreshCounts();
        var errors=new List<string>();
        try
        {
            foreach(var p in selected)
            {
                try
                {
                    await Task.Run(()=>{
                        if(action==ActionKind.Like) Storage.Like(p);
                        else Storage.Archive(p,action==ActionKind.Unlike);
                    });
                    p.RefreshLike();
                    if(action==ActionKind.Remove || p.InLikes && action==ActionKind.Unlike) Forget(p);
                }
                catch(Exception ex){errors.Add(ex.Message);}
            }
            if(action==ActionKind.Remove) SaveIndex();
            if(scope==Likes || action==ActionKind.Remove)SyncStrip(pos);
        }
        finally {managing=false;RefreshCounts();}
        string label=action switch { ActionKind.Like=>"已加入喜爱", ActionKind.Unlike=>"已取消喜爱", _=>"已移到最近删除" };
        Status.Text=$"{label}  {selected.Length-errors.Count} 张"+(errors.Count>0?$"   ·   {errors.Count} 张失败，{errors[0]}":"");
        return Status.Text;
    }
    internal async Task<string> RestoreItems(Removed[] entries)
    {
        if(managing)return "请等待上一项操作结束";
        managing=true;
        var restored=new List<string>();
        var errors=new List<string>();
        try
        {
            foreach(var entry in entries)
            {
                try { restored.Add(await Task.Run(()=>Storage.Restore(entry))); }
                catch(Exception ex){errors.Add(ex.Message);}
            }
            if(restored.Count>0) {Add(restored,false);SaveIndex();SyncLikes();SyncStrip();}
        }
        finally{managing=false;RefreshCounts();}
        return $"已恢复 {restored.Count} 张"+(errors.Count==0?"":" · "+errors[0]);
    }
    void Shortcuts(object sender,KeyEventArgs e)
    {
        if(e.OriginalSource is TextBox || managing || Picker.IsOpen)return;
        var ctrl=Keyboard.Modifiers==ModifierKeys.Control;
        if(e.IsRepeat && (e.Key==Key.F || e.Key==Key.Delete))return;
        if(ctrl && e.Key==Key.G) ShowGallery(sender,e);
        else if(ctrl && e.Key==Key.OemComma) Settings(sender,e);
        else if(Keyboard.Modifiers==ModifierKeys.None && e.Key==Key.F) TogglePhoto(sender,e);
        else if(Keyboard.Modifiers==ModifierKeys.None && e.Key==Key.Delete) TrashPhoto(sender,e);
        else if(Keyboard.Modifiers==ModifierKeys.None && e.Key is Key.Left or Key.Right && Photos.Items.Count>0 && e.OriginalSource is not Slider)
            ArrowStep(e.Key==Key.Left?-1:1);
        else return;
        e.Handled=true;
    }
}
