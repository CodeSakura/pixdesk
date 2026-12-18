using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace PixDesk;

public partial class MainWindow
{
    private record Scope(string Key,string Kind,string Label,int Count,string Hint);
    const string All="all", Likes="liked", Downloads="pixiv", Imports="local";
    static string FolderKey(string dir)=>"dir:"+Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
    static string DirectoryOf(Photo p)=>Path.GetDirectoryName(p.FullPath)!;
    static readonly StringComparer PathOrder=StringComparer.OrdinalIgnoreCase;
    static string LastView=>Path.Combine(Library.Data,"filmstrip.txt");
    string scope=All, beforeLikes=All;
    List<Scope> choices=[];
    ListCollectionView strip=null!;
    List<LibraryRow>? rows;
    int rowsStamp=-1;
    string? stepFrame;
    bool changingView;
    Photo? At(int index)=>index>=0 && index<Photos.Items.Count?Photos.Items[index] as Photo:null;

    // 套图 rows of the current scope, rebuilt only when the strip membership changes.
    List<LibraryRow> Rows()
    {
        if(strip==null) return [];
        if(rows==null || rowsStamp!=photos.Count)
        {
            rows=LibraryRows.Build(strip.Cast<Photo>(),false).ToList();
            rowsStamp=photos.Count;
        }
        return rows??[];
    }
    void InvalidateRows(){rows=null;rowsStamp=-1;}
    LibraryRow? CurrentSet=>Current is {} photo?Rows().FirstOrDefault(r=>r.Files.Contains(photo)):null;
    void PreviousSet(object sender,RoutedEventArgs e)=>StepSet(-1);
    void NextSet(object sender,RoutedEventArgs e)=>StepSet(1);
    // Step through the sets of the filter the user is browsing. Stepping narrows the strip
    // to one set, so the direction is kept against the filter it started from.
    void StepSet(int delta)
    {
        string frame=stepFrame??scope;
        var sets=LibraryRows.Build(photos.Where(p=>MatchesScope(frame,p)),false);
        if(sets.Length==0)return;
        int at=Current is {} photo?Array.FindIndex(sets,r=>r.Files.Any(p=>PathOrder.Equals(p.FullPath,photo.FullPath))):-1;
        var target=at<0?sets[delta>0?0:sets.Length-1]:sets[Math.Clamp(at+delta,0,sets.Length-1)];
        SwitchTo(SetScope(target),target.Files[0],fallback:false);
        stepFrame=frame;
    }
    static string SetScope(LibraryRow row)=>
        row.Key.StartsWith("work:",StringComparison.Ordinal)?"post:"+row.Files[0].WorkId:
        row.Key.StartsWith("like:",StringComparison.Ordinal)?Likes:
        FolderKey(Path.GetDirectoryName(row.Cover.FullPath)!);

    bool MatchesScope(string key,Photo p)
    {
        return key switch {
            All=>true, Likes=>p.IsLiked, Downloads=>p.Downloaded,
            Imports=>!p.Sample && !p.InLikes && !p.Downloaded,
            _ when key.StartsWith("artist:")=>p.Downloaded && p.Metadata?.UserId==key[7..],
            _ when key.StartsWith("post:")=>p.Downloaded && p.WorkId==key[5..],
            _ when key.StartsWith("like:")=>p.InLikes,
            _=>key.StartsWith("dir:") && PathOrder.Equals(key[4..],DirectoryOf(p))
        };
    }
    bool VisibleInStrip(object value)=>MatchesScope(scope,(Photo)value);

    List<Scope> BuildScopes()
    {
        var downloaded=photos.Where(p=>p.Downloaded).ToList();
        var local=photos.Where(p=>!p.Downloaded && !p.InLikes && !p.Sample).ToList();
        var list=new List<Scope> {
            new(All,"全部","全部文件夹",photos.Count,"显示所有图片"),
            new(Likes,"收藏","我的喜爱",photos.Count(p=>p.IsLiked),Library.Likes),
            new(Downloads,"下载","Pixiv 下载",downloaded.Count,Library.Downloads)
        };
        if(local.Count>0)list.Add(new(Imports,"导入","本地导入",local.Count,"所有导入的本地图片"));
        var dirs=local.GroupBy(DirectoryOf,PathOrder).OrderBy(g=>g.Key,PathOrder).ToList();
        var repeated=dirs.GroupBy(g=>Path.GetFileName(g.Key),PathOrder).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(PathOrder);
        foreach(var group in dirs)
        {
            string dir=group.Key;
            var label=Path.GetFileName(dir);
            if(label.Length==0)label=dir;
            if(repeated.Contains(label))
            {
                var siblings=dirs.Select(g=>g.Key).Where(path=>!PathOrder.Equals(path,dir) && PathOrder.Equals(Path.GetFileName(path),label)).ToArray();
                var suffix=label;
                string? parent=Path.GetDirectoryName(dir);
                while(!string.IsNullOrEmpty(parent) && siblings.Any(p=>p.EndsWith(Path.DirectorySeparatorChar+suffix,StringComparison.OrdinalIgnoreCase)))
                {
                    var leaf=Path.GetFileName(parent);
                    suffix=Path.Combine(leaf.Length==0?parent:leaf,suffix);
                    parent=Path.GetDirectoryName(parent);
                }
                label=suffix;
            }
            list.Add(new(FolderKey(dir),"文件夹",label,group.Count(),dir));
        }
        foreach(var g in downloaded.Where(p=>p.Metadata!=null).GroupBy(p=>p.Metadata!.UserId).OrderBy(g=>g.First().Artist))
        {
            var artist=g.First().Metadata!;
            list.Add(new("artist:"+g.Key,"画师",artist.Artist,g.Count(),artist.ArtistLabel));
        }
        // One entry per post also exposes older downloads that predate artist directories.
        foreach(var g in downloaded.Where(p=>p.WorkId!="").GroupBy(p=>p.WorkId).OrderBy(g=>g.First().Artist).ThenBy(g=>g.First().Title))
        {
            var p=g.First();
            string title=p.Metadata==null?"作品 "+p.WorkId:p.Title+"  ·  "+p.Artist;
            list.Add(new("post:"+g.Key,"作品",title,g.Count(),$"{title}   #{g.Key}\n{DirectoryOf(p)}"));
        }
        foreach(var g in downloaded.GroupBy(DirectoryOf,PathOrder))
        {
            if(g.All(p=>p.WorkId!="") && g.Select(p=>p.WorkId).Distinct().Count()==1)continue;
            list.Add(new(FolderKey(g.Key),"文件夹",Path.GetFileName(g.Key),g.Count(),g.Key));
        }
        return list;
    }
    void InitStrip()
    {
        strip=new ListCollectionView(photos){ Filter=VisibleInStrip };
        Photos.ItemsSource=strip;
        string key=All;
        try { if(File.Exists(LastView)) key=File.ReadAllText(LastView).Trim(); } catch(IOException){}
        SwitchTo(key,persist:false);
    }
    void SwitchTo(string key,Photo? select=null,int index=0,bool persist=true,bool fallback=true)
    {
        InvalidateRows();
        stepFrame=null;
        var entries=BuildScopes();
        // Stepping can land on a folder the picker does not list (built-in sample, liked
        // copies, the download root). Build the entry for it instead of dropping the filter.
        var target=entries.Find(s=>PathOrder.Equals(s.Key,key))
            ??FolderEntry(key)
            ??(fallback?entries[0]:null);
        if(target==null)return;
        if(target.Key==Likes && scope!=Likes) beforeLikes=scope;
        scope=target.Key;
        FilterLabel.Text=target.Label;
        FolderButton.ToolTip=target.Hint;
        var old=Current;
        changingView=true;
        try
        {
            using(strip.DeferRefresh())
            {
                strip.CustomSort=scope.StartsWith("post:") || scope.StartsWith("artist:") ? new PageOrder():null;
                strip.Filter=VisibleInStrip;
            }
            var next=select??old;
            if(next==null || !strip.Contains(next))
                next=strip.Count==0?null:(Photo)strip.GetItemAt(Math.Clamp(index,0,strip.Count-1));
            if(suspended)
            {
                if(parked!=next) parkedPose=null;
                parked=next;
            }
            else
            {
                Photos.SelectedItem=next;
                if(next!=null)Photos.ScrollIntoView(next);
            }
        }
        finally {changingView=false;}
        if(Current!=old || Current==null) LoadSelection();
        RefreshCounts();
        if(persist)
        {
            try {Storage.Write(LastView,scope);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ Status.Text="未记住当前文件夹 · "+e.Message; }
        }
    }
    Scope? FolderEntry(string key)
    {
        if(!key.StartsWith("dir:",StringComparison.Ordinal))return null;
        string dir=key[4..];
        var files=photos.Where(p=>PathOrder.Equals(dir,DirectoryOf(p))).ToArray();
        if(files.Length==0)return null;
        string leaf=Path.GetFileName(dir);
        return new(key,"文件夹",leaf.Length==0?dir:leaf,files.Length,dir);
    }
    sealed class PageOrder:System.Collections.IComparer
    {
        public int Compare(object? a,object? b)
        {
            var x=(Photo)a!;var y=(Photo)b!;
            int comparison=PathOrder.Compare(y.WorkId,x.WorkId);
            return comparison!=0?comparison:x.Page.CompareTo(y.Page);
        }
    }
    void SyncStrip(int? position=null)
    {
        if(strip==null)return;
        SwitchTo(scope,index:position??Math.Max(0,Photos.SelectedIndex),persist:false);
    }
    void ArrowStep(int delta)
    {
        if(Photos.Items.Count!=0 && At(Math.Clamp(Photos.SelectedIndex+delta,0,Photos.Items.Count-1)) is {} p) Select(p);
    }
    void ShowAll(object sender,RoutedEventArgs e)=>SwitchTo(All);
    void ShowLikes(object sender,RoutedEventArgs e)=>SwitchTo(scope==Likes?beforeLikes:Likes);
    void OpenPicker(object sender,RoutedEventArgs e)
    {
        if(managing)return;
        choices=BuildScopes();
        FolderSearch.Clear();FilterChoices();
        Picker.IsOpen=true;
    }
    void PickerOpened(object sender,EventArgs e)
    {
        FolderSearch.Focus();
        if(FolderList.SelectedItem!=null)FolderList.ScrollIntoView(FolderList.SelectedItem);
    }
    void PickerClosed(object sender,EventArgs e)=>FolderButton.Focus();
    void QueryFolders(object sender,TextChangedEventArgs e)=>FilterChoices();
    void FilterChoices()
    {
        string q=FolderSearch.Text.Trim();
        FolderHint.Visibility=q.Length==0?Visibility.Visible:Visibility.Collapsed;
        var shown=choices.Where(s=>q=="" || $"{s.Kind} {s.Label} {s.Hint}".Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
        FolderList.ItemsSource=shown;
        FolderList.SelectedItem=(q==""?shown.Find(s=>s.Key==scope):null)??shown.FirstOrDefault();
        NoFolders.Visibility=shown.Count==0?Visibility.Visible:Visibility.Collapsed;
    }
    void PickEntry(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(FolderList,obj) is ListBoxItem {DataContext:Scope entry})
        {
            e.Handled=true;
            Picker.IsOpen=false;SwitchTo(entry.Key);
        }
    }
    void PickerKeys(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape) Picker.IsOpen=false;
        else if(e.Key==Key.Enter && FolderList.SelectedItem is Scope entry && (FolderSearch.IsKeyboardFocusWithin || FolderList.IsKeyboardFocusWithin))
        { Picker.IsOpen=false;SwitchTo(entry.Key); }
        else if(e.Key is Key.Down or Key.Up && FolderList.Items.Count!=0)
        {
            FolderList.SelectedIndex=Math.Clamp(FolderList.SelectedIndex+(e.Key==Key.Down?1:-1),0,FolderList.Items.Count-1);
            FolderList.ScrollIntoView(FolderList.SelectedItem);
        }
        else return;
        e.Handled=true;
    }
    void PickOther(object sender,RoutedEventArgs e){Picker.IsOpen=false;ImportFolder(sender,e);}
    void BrowseFolder(string dir)
    {
        var files=Directory.EnumerateFiles(dir).Where(Library.IsPhoto).OrderBy(f=>f,PathOrder).ToArray();
        if(files.Length==0){Status.Text="此文件夹没有支持的图片。";return;}
        if(PathOrder.Equals(dir,Library.Likes)){SyncLikes();SwitchTo(Likes);return;}
        Add(files,false); SaveIndex();
        var first=known[files[0]];
        string key=first.Downloaded && first.WorkId!=""? "post:"+first.WorkId:FolderKey(dir);
        if(PathOrder.Equals(dir,Library.Downloads))key=Downloads;
        SwitchTo(key,first);
    }
}
