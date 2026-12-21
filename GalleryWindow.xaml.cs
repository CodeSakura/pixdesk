using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using static PixDesk.MainWindow;

namespace PixDesk;
public partial class GalleryWindow : Window
{
    record Option(string Key,string Label);
    record Nav(int Value,string Label,string Count);
    enum View { Sets=0,Likes=1,Local=2,Bin=3 }
    readonly MainWindow host;
    readonly ObservableCollection<Photo> photos;
    const int Limit=48;
    View view;
    LibraryRow? open;
    int page;
    bool internalUpdate,busy;
    LibraryRow[] rows=[];
    Removed[] bin=[];
    internal Photo? Chosen {get;private set;}
    string ArtistKey=>(Authors.SelectedItem as Option)?.Key??"";
    bool Layer=>open!=null;
    IEnumerable<Photo> Downloads=>photos.Where(p=>p.Downloaded);
    IEnumerable<Photo> Liked=>photos.Where(p=>p.IsLiked);
    IEnumerable<Photo> Imports=>photos.Where(p=>!p.Downloaded && !p.InLikes && !p.Sample);
    internal GalleryWindow(MainWindow main,ObservableCollection<Photo> items,int start)
    {
        photos=items;host=main;Owner=main;
        InitializeComponent();
        Resources.MergedDictionaries.Add(main.Resources);
        Theme.Attach(this);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-30);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-30);
        Closing+=(_,e)=>e.Cancel=busy;
        Closed+=(_,_)=>Cards.ItemsSource=null;
        SetView((View)start);
    }

    // ---- views ----------------------------------------------------------

    void ChangeView(object sender,RoutedEventArgs e)
    {
        if(internalUpdate || Views.SelectedItem is not Nav nav)return;
        SetView((View)nav.Value);
    }
    void SetView(View next)
    {
        view=next;open=null;page=0;
        RefreshCategories();
    }
    // Sort means different things in the row list and inside one set.
    void SyncSort()
    {
        var wanted=Layer?new[]{"按页码","按文件名"}:new[]{"画师 → 作品","张数","最新加入"};
        if(Sort.Items.Count==wanted.Length && Sort.Items.Count>0 && Equals((string)Sort.Items[0],wanted[0]))return;
        internalUpdate=true;Sort.ItemsSource=wanted;Sort.SelectedIndex=0;internalUpdate=false;
    }
    internal void RefreshCategories()
    {
        internalUpdate=true;
        string old=ArtistKey;
        var nav=new List<Nav>();
        foreach(var (value,label) in new[]{(View.Sets,"全部套图"),(View.Likes,"♥  喜爱"),(View.Local,"本地导入"),(View.Bin,"最近删除")})
            nav.Add(new((int)value,label,Count(value)));
        Views.ItemsSource=nav;
        Views.SelectedIndex=(int)view;
        var options=Source().GroupBy(p=>p.Metadata?.UserId??p.Badge)
            .Select(g=>new Option(g.Key,$"{g.First().Metadata?.ArtistLabel??g.Key}  ({g.Count()})")).OrderBy(x=>x.Label).ToList();
        options.Insert(0,new("","全部画师"));
        Authors.ItemsSource=options;
        Authors.SelectedItem=options.FirstOrDefault(o=>o.Key==old)??options[0];
        internalUpdate=false;
        Render();
    }
    // Cheap counts for the sidebar; the current view is grouped when it renders.
    string Count(View target)=>target switch
    {
        View.Sets=>Downloads.Where(p=>p.WorkId!="").Select(p=>p.WorkId).Distinct().Count()
            +Downloads.Where(p=>p.WorkId=="").Select(p=>Path.GetDirectoryName(p.FullPath)).Distinct().Count()+" 套",
        View.Likes=>Liked.Count()+" 张",
        View.Local=>Imports.Select(p=>Path.GetDirectoryName(p.FullPath)).Distinct().Count()+" 组",
        _=>Storage.History().Count+" 项"
    };
    IEnumerable<Photo> Source()=>view switch
    {
        View.Likes=>Liked,
        View.Local=>Imports,
        View.Sets=>Downloads,
        _=>[]
    };
    string ViewName=>view switch{View.Likes=>"喜爱",View.Local=>"本地导入",View.Bin=>"最近删除",_=>"全部套图"};
    // Everything the current view offers before browsing into one set.
    LibraryRow[] Build()
    {
        var source=Source();
        if(ArtistKey!="") source=source.Where(p=>(p.Metadata?.UserId??p.Badge)==ArtistKey);
        return LibraryRows.Build(source,view==View.Sets);
    }

    // ---- rendering ------------------------------------------------------

    void Render()
    {
        string query=Search.Text.Trim();
        bool Match(string s)=>s.Contains(query,StringComparison.OrdinalIgnoreCase);
        bool MatchPhoto(Photo p)=>Match($"{p.Artist} {p.Metadata?.UserId} {p.Title} {p.Name} {p.WorkId} {string.Join(" ",PhotoIndex.Get(p.FullPath).Tags??[])}");
        bool Searchable=query.Length>0;
        Cards.ItemsSource=null;
        ViewTitle.Text=Layer?ViewName+"   ›   "+open!.Title:ViewName;
        SyncSort();
        Back.Visibility=Layer?Visibility.Visible:Visibility.Collapsed;
        RowsBar.Visibility=!Layer && view!=View.Bin?Visibility.Visible:Visibility.Collapsed;
        PhotoBar.Visibility=Layer?Visibility.Visible:Visibility.Collapsed;
        BinBar.Visibility=!Layer && view==View.Bin?Visibility.Visible:Visibility.Collapsed;
        RecycleSets.Visibility=EraseSets.Visibility=view==View.Sets && !Layer?Visibility.Visible:Visibility.Collapsed;
        RowsLove.Visibility=view==View.Sets?Visibility.Collapsed:Visibility.Visible;
        RowsLove.Content=view==View.Local?"移出图库":"取消喜爱";
        Authors.IsEnabled=Sort.IsEnabled=!Layer && view!=View.Bin;
        if(view==View.Bin)
        {
            bin=Storage.History().Where(r=>!Searchable || Match(r.Name)).ToArray();
            Cards.ItemTemplate=(DataTemplate)Resources["RemovedItem"];
            Show(bin);
            Crumb.Text="最近删除";
            Summary.Text=$"{bin.Length} 项";
            Stats.Text=$"{bin.Length} 项\n恢复不覆盖同名文件";
            Empty.Text=bin.Length==0?"最近删除为空":"";
            return;
        }
        if(Layer)
        {
            // Follow the live collection: a photo removed through this window may be gone
            // from the library while the row still holds the old array, and a re-added file
            // has a fresh Photo instance for the same path.
            var live=photos.ToDictionary(p=>p.FullPath,p=>p,StringComparer.OrdinalIgnoreCase);
            var files=open!.Files.Where(p=>live.ContainsKey(p.FullPath))
                .Select(p=>live[p.FullPath])
                .Where(p=>!Searchable || MatchPhoto(p));
            files=Sort.SelectedIndex==1
                ?files.OrderBy(p=>p.Name,StringComparer.OrdinalIgnoreCase)
                :files.OrderBy(p=>p.Page).ThenBy(p=>p.Name,StringComparer.OrdinalIgnoreCase);
            var list=files.ToArray();
            Cards.ItemTemplate=(DataTemplate)Resources["ImageItem"];
            Show(list);
            Crumb.Text=open.Title+"   ·   "+open.Artist+"   ·   "+list.Length+" 张";
            Summary.Text=$"{list.Length} 张";
            Stats.Text=open.Artist+"\n"+open.Title+"\n● "+list.Length+" 张  ·  ♥ "+list.Count(p=>p.IsLiked);
            Empty.Text=list.Length==0?"这个套图里没有匹配的图片":"";
            return;
        }
        rows=Build();
        if(Searchable) rows=rows.Where(r=>Match(r.Title)||Match(r.Artist)||Match(r.Hint)||r.Files.Any(MatchPhoto)).ToArray();
        rows=Sort.SelectedIndex switch
        {
            1=>rows.OrderByDescending(r=>r.Count).ThenBy(r=>r.Artist,StringComparer.OrdinalIgnoreCase).ToArray(),
            2=>rows.OrderByDescending(r=>r.Files.Max(p=>File.GetLastWriteTimeUtc(p.FullPath))).ToArray(),
            _=>rows
        };
        Cards.ItemTemplate=(DataTemplate)Resources["SetItem"];
        Show(rows);
        int total=rows.Sum(r=>r.Count),likes=rows.Sum(r=>r.Likes);
        Crumb.Text=view switch{View.Likes=>"喜爱  ·  按套图分组",View.Local=>"本地导入  ·  按文件夹分组",_=>"全部套图  ·  按下载文件夹分组"};
        Summary.Text=$"{rows.Length} 套  ·  {total} 张"+(Searchable||ArtistKey!=""?"  ·  已筛选":"");
        Stats.Text=$"{rows.Length} 套  ·  {total} 张\n{likes} 张已喜爱\n双击套图查看单张";
        Empty.Text=rows.Length!=0?"":view switch
        {
            View.Likes=>"还没有喜爱的图片",
            View.Local=>Searchable?"没有匹配的文件夹":"还没有导入的图片",
            _=>Searchable?"没有匹配的套图":"还没有下载的套图"
        };
    }
    // Rows paginate; the image grid inside one set and the recycle bin list their content whole.
    void Show<T>(T[] all)
    {
        object[] slice;
        int total;
        if(typeof(T)==typeof(LibraryRow))
        {
            total=Math.Max(1,(all.Length+Limit-1)/Limit);
            page=Math.Clamp(page,0,total-1);
            slice=all.Skip(page*Limit).Take(Limit).Cast<object>().ToArray();
        }
        else {total=1;page=0;slice=all.Cast<object>().ToArray();}
        PageLabel.Text=$"{page+1} / {total}";
        Prev.IsEnabled=page>0;Next.IsEnabled=page+1<total;
        Prev.Visibility=Next.Visibility=PageLabel.Visibility=total>1?Visibility.Visible:Visibility.Collapsed;
        Cards.ItemsPanel=(ItemsPanelTemplate)Resources[typeof(T)==typeof(LibraryRow)?"Rows":"Tiles"];
        Cards.SelectionMode=typeof(T)==typeof(LibraryRow)?SelectionMode.Multiple:SelectionMode.Extended;
        Cards.ItemsSource=slice;
        if(slice.Length>0) Cards.ScrollIntoView(slice[0]);
        UpdateSelection();
    }
    // ---- navigation -----------------------------------------------------

    internal void OpenRow(LibraryRow row)
    {
        if(busy || row.Files.Length==0)return;
        open=row;page=0;
        Render();
    }
    void GoBack(object sender,RoutedEventArgs e)
    {
        if(open==null)return;
        open=null;page=0;
        Render();
    }
    void PageBack(object sender,RoutedEventArgs e){page--;Render();}
    void PageNext(object sender,RoutedEventArgs e){page++;Render();}
    void Query(object sender,RoutedEventArgs e){if(IsInitialized){Help.Visibility=Search.Text==""?Visibility.Visible:Visibility.Collapsed;page=0;Changed();}}
    void ChangeArtist(object sender,RoutedEventArgs e){if(!internalUpdate && IsInitialized){page=0;Changed();}}
    void ChangeWork(object sender,RoutedEventArgs e){if(!internalUpdate && IsInitialized){page=0;Changed();}}
    void Changed()=>Render();

    // ---- selection and actions -----------------------------------------

    void Selected(object sender,RoutedEventArgs e)=>UpdateSelection();
    void UpdateSelection()
    {
        int n=Cards.SelectedItems.Count;
        if(view==View.Bin)
        {
            Undo.IsEnabled=SelectPageBin.IsEnabled=n>0;
            BinNote.Text=n==0?"":$"已选 {n} 项";
            return;
        }
        if(Layer)
        {
            Love.IsEnabled=Unlove.IsEnabled=Remove.IsEnabled=n>0;
            ToEditor.IsEnabled=n==1;
            ToEditor.Opacity=n==1?1:0.42;
            Note.Text=n==0?"":$"已选 {n} 张";
            return;
        }
        var chosen=Cards.SelectedItems.OfType<LibraryRow>().ToArray();
        bool deletable=chosen.Any(r=>r.Deletable);
        OpenCurrent.IsEnabled=n>0;
        OpenSet.IsEnabled=n>0;
        RecycleSets.IsEnabled=EraseSets.IsEnabled=n>0 && view==View.Sets;
        RowsLove.IsEnabled=n>0 && (view==View.Local || chosen.Any(r=>r.Likes>0));
        int files=chosen.Sum(r=>r.Count),likes=chosen.Sum(r=>r.Likes);
        RowsNote.Text=chosen.Length==0?string.Empty:
            $"已选 {chosen.Length} 套  ·  {files} 张"+(likes>0?$"  ·  ♥ {likes}":"")+
            (view==View.Sets && !deletable?"  ·  本地导入不能整组删除":"");
    }
    void ToggleAll(object sender,RoutedEventArgs e){if(Cards.SelectedItems.Count==Cards.Items.Count)Cards.UnselectAll();else Cards.SelectAll();}
    void Choose(object sender,RoutedEventArgs e){if(Cards.SelectedItem is Photo p){Chosen=p;Close();}}
    void Edit(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is not DependencyObject obj || ItemsControl.ContainerFromElement(Cards,obj) is not ListBoxItem row)return;
        if(!Layer && row.DataContext is LibraryRow set && !busy)OpenRow(set);
        else if(Layer && row.DataContext is Photo p && !busy){Chosen=p;Close();}
    }
    void OpenSelected(object sender,RoutedEventArgs e)
    {
        if(Layer && open!=null){OpenFolder(Path.GetDirectoryName(open.Cover.FullPath)!);return;}
        if(view==View.Bin){OpenFolder(Cards.SelectedItem is Removed r?Path.GetDirectoryName(r.Source)!:Library.Root);return;}
        var sets=Cards.SelectedItems.OfType<LibraryRow>().ToArray();
        foreach(var row in sets.Take(4))OpenFolder(Path.GetDirectoryName(row.Cover.FullPath)!);
        if(sets.Length==0)OpenFolder(view switch{View.Likes=>Library.Root,View.Local=>Library.Root,_=>Library.Downloads});
    }
    void Root(object sender,RoutedEventArgs e)=>OpenFolder(view switch{View.Likes=>Library.Root,View.Local=>Library.Root,View.Bin=>Library.Bin,_=>Library.Downloads});
    // Show one picture, one set folder or one recycle entry in Explorer with it selected.
    void RevealCard(object sender,RoutedEventArgs e)
    {
        var photo=(sender as FrameworkElement)?.DataContext as Photo ?? Cards.SelectedItem as Photo;
        if(photo==null)return;
        try {PixDesk.Reveal.Show(photo.FullPath);Report(photo.Name);}
        catch(Exception ex){Report(ex.Message);}
    }
    void RevealCardFolder(object sender,RoutedEventArgs e)
    {
        var photo=(sender as FrameworkElement)?.DataContext as Photo ?? Cards.SelectedItem as Photo;
        if(photo==null)return;
        OpenFolder(Path.GetDirectoryName(photo.FullPath)!);
    }
    void RevealSet(object sender,RoutedEventArgs e)
    {
        var row=(sender as FrameworkElement)?.DataContext as LibraryRow ?? Cards.SelectedItem as LibraryRow;
        if(row==null)return;
        try {PixDesk.Reveal.Show(Path.GetDirectoryName(row.Cover.FullPath)!);Report(row.Title);}
        catch(Exception ex){Report(ex.Message);}
    }
    void RevealRemoved(object sender,RoutedEventArgs e)
    {
        var item=(sender as FrameworkElement)?.DataContext as Removed ?? Cards.SelectedItem as Removed;
        if(item==null)return;
        try {PixDesk.Reveal.Show(item.Source);Report(item.Name);}
        catch(Exception ex){Report(ex.Message);}
    }
    void RevealCurrent()
    {
        string? path=open!=null?open.Cover.FullPath:Cards.SelectedItem switch
        {
            Photo photo=>photo.FullPath,
            LibraryRow row=>Path.GetDirectoryName(row.Cover.FullPath),
            Removed item=>item.Source,
            _=>null
        };
        if(path==null)return;
        try {PixDesk.Reveal.Show(path);Report(Path.GetFileName(path));}
        catch(Exception ex){Report(ex.Message);}
    }
    void Report(string message)
    {
        if(Layer)Note.Text=message; else RowsNote.Text=message;
    }
    async void Heart(object sender,RoutedEventArgs e)
    {
        if(((Button)sender).DataContext is Photo p) await Change(p.IsLiked?ActionKind.Unlike:ActionKind.Like,[p]);
    }
    async void AddLiked(object sender,RoutedEventArgs e)=>await Change(ActionKind.Like);
    // Row-level "取消喜爱" in the liked view, "移出图库" for local folders.
    async void RowAction(object sender,RoutedEventArgs e)
    {
        var picked=Cards.SelectedItems.OfType<LibraryRow>().ToArray();
        var batch=picked.SelectMany(r=>r.Files).Distinct().ToArray();
        if(batch.Length==0)return;
        await Change(view==View.Local?ActionKind.Remove:ActionKind.Unlike,batch);
    }
    async void DropLiked(object sender,RoutedEventArgs e)=>await Change(ActionKind.Unlike);
    async void RemoveSelected(object sender,RoutedEventArgs e)=>await Change(ActionKind.Remove);
    async Task Change(ActionKind action,Photo[]? input=null)
    {
        if(busy)return;
        var batch=(input??Cards.SelectedItems.OfType<Photo>().ToArray()).Where(p=>action switch{
            ActionKind.Like=>!p.IsLiked,ActionKind.Unlike=>p.IsLiked,_=>!p.Sample}).Distinct().ToArray();
        if(batch.Length==0)
        {
            if(Layer)Note.Text="没有需要处理的图片。"; else RowsNote.Text="没有需要处理的图片。";
            return;
        }
        await Run(()=>host.ChangeLibrary(batch,action,this));
    }
    async Task Run(Func<Task<string>> operation)
    {
        busy=true;IsEnabled=false;
        try
        {
            var message=await operation();
            // A set whose files are gone can no longer be browsed.
            if(open!=null && open.Files.All(p=>!File.Exists(p.FullPath))) open=null;
            RefreshCategories();
            if(Layer)Note.Text=message; else RowsNote.Text=message;
        }
        finally{IsEnabled=true;busy=false;}
    }
    async void RecycleSelected(object sender,RoutedEventArgs e)=>await DeleteSets(false);
    async void EraseSelected(object sender,RoutedEventArgs e)=>await DeleteSets(true);
    async Task DeleteSets(bool erase)
    {
        if(busy || Layer || view!=View.Sets)return;
        var picked=Cards.SelectedItems.OfType<LibraryRow>().ToArray();
        var batch=picked.Where(r=>r.Deletable).ToArray();
        if(batch.Length==0)
        {
            RowsNote.Text=picked.Length==0?"请先勾选套图。":"只删除 PixDesk 下载的作品文件夹，本地导入请用「移出图库」。";
            return;
        }
        // Check the folder contents before asking: the same guard the delete itself uses,
        // so the user sees why a set is skipped instead of reading an error afterwards.
        var blocked=new List<string>();
        batch=batch.Where(row=>{
            try { row.Set!.Validate(); return true; }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                blocked.Add($"{row.Title}：{ex.Message}");
                return false;
            }
        }).ToArray();
        if(batch.Length==0)
        {
            RowsNote.Text="选中的套图文件夹不能删除 · "+blocked[0];
            MessageBox.Show(this,"这些文件夹不能删除：\n\n"+string.Join("\n",blocked.Take(8)),
                "已跳过",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        string action=erase?"永久删除":"移到 Windows 回收站";
        string names=string.Join("\n",batch.Take(6).Select(x=>x.Artist+" / "+x.Title));
        if(batch.Length>6)names+=$"\n…另有 {batch.Length-6} 套";
        string skipped=batch.Length<picked.Length?$"\n（{picked.Length-batch.Length} 套会跳过：{blocked.FirstOrDefault()??"不是下载文件夹"}）":"";
        string prompt=$"将选中的 {batch.Length} 个套图文件夹（共 {batch.Sum(x=>x.Count)} 张）{action}？{skipped}\n\n{names}\n\n文件夹内已标喜爱的原图也将一并删除。"+
            (erase?"永久删除后无法恢复！":"可从 Windows 回收站还原。");
        if(MessageBox.Show(this,prompt,action,MessageBoxButton.YesNo,erase?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await Run(()=>host.DeleteDownloads(batch.Select(r=>r.Set!).ToArray(),erase,this));
    }
    async void Restore(object sender,RoutedEventArgs e)
    {
        var batch=Cards.SelectedItems.OfType<Removed>().ToArray();
        if(!busy && batch.Length>0) await Run(()=>host.RestoreItems(batch));
    }
    async void Keys(object sender,KeyEventArgs e)
    {
        if(busy || e.OriginalSource is TextBox || e.IsRepeat)return;
        if(e.Key==Key.E && Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;RevealCurrent();return;}
        if(e.Key==Key.Escape && Layer){e.Handled=true;GoBack(sender,e);return;}
        if(view==View.Bin)return;
        if(!Layer)
        {
            if(e.Key==Key.Enter && Cards.SelectedItems.Count==1 && Cards.SelectedItem is LibraryRow row){e.Handled=true;OpenRow(row);}
            else if(e.Key==Key.Delete && view==View.Sets){e.Handled=true;await DeleteSets(false);}
            return;
        }
        if(e.Key==Key.Delete){e.Handled=true;await Change(ActionKind.Remove);}
        if(e.Key==Key.F){e.Handled=true;await Change(Cards.SelectedItems.OfType<Photo>().All(p=>p.IsLiked)?ActionKind.Unlike:ActionKind.Like);}
        if(e.Key==Key.Enter && Cards.SelectedItems.Count==1){e.Handled=true;Choose(sender,e);}
    }
}
