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
    readonly MainWindow host;
    readonly ObservableCollection<Photo> photos;
    const int Limit=48;
    int filter,page;
    bool internalUpdate,busy;
    internal Photo? Chosen {get;private set;}
    string ArtistKey=>(Authors.SelectedItem as Option)?.Key??"";
    string WorkKey=>(Titles.SelectedItem as Option)?.Key??"";
    IEnumerable<Photo> Group=>photos.Where(p=>filter!=1 || p.IsLiked);
    IEnumerable<Photo> ByArtist=>Group.Where(p=>ArtistKey=="" || ArtistKey==(p.Metadata?.UserId??p.Badge));
    internal GalleryWindow(MainWindow main,ObservableCollection<Photo> items,int start)
    {
        photos=items;host=main;Owner=main;
        InitializeComponent();
        Resources.MergedDictionaries.Add(main.Resources);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-30);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-30);
        Closing+=(_,e)=>e.Cancel=busy;
        Closed+=(_,_)=>Cards.ItemsSource=null;
        internalUpdate=true; Sort.SelectedIndex=0; internalUpdate=false;
        Filter(start);
    }
    void FilterAll(object sender,RoutedEventArgs e)=>Filter(0);
    void FilterLiked(object sender,RoutedEventArgs e)=>Filter(1);
    void FilterBin(object sender,RoutedEventArgs e)=>Filter(2);
    void Filter(int value)
    {
        filter=value;page=0;
        internalUpdate=true;
        Search.Clear(); Authors.SelectedIndex=Titles.SelectedIndex=-1;
        internalUpdate=false;
        All.Background=Tone(0);Favorites.Background=Tone(1);Bin.Background=Tone(2);
        Authors.IsEnabled=Titles.IsEnabled=Sort.IsEnabled=value!=2;
        foreach(var c in new[]{Love,Unlove,Remove,ToEditor})c.Visibility=value==2?Visibility.Collapsed:Visibility.Visible;
        Undo.Visibility=value==2?Visibility.Visible:Visibility.Collapsed;
        Cards.ItemTemplate=(DataTemplate)Resources[value==2?"RemovedItem":"ImageItem"];
        RefreshCategories();
    }
    Brush Tone(int i)=>new SolidColorBrush(i==filter?Color.FromRgb(68,58,104):Color.FromRgb(39,40,51));
    internal void RefreshCategories()
    {
        internalUpdate=true;
        string old=ArtistKey;
        var options=Group.GroupBy(p=>p.Metadata?.UserId??p.Badge).Select(g=>new Option(g.Key,$"{g.First().Metadata?.ArtistLabel??g.Key}  ({g.Count()})")).OrderBy(x=>x.Label).ToList();
        options.Insert(0,new("","全部画师"));
        Authors.ItemsSource=options; Authors.SelectedItem=options.FirstOrDefault(o=>o.Key==old)??options[0];
        RefreshWorks();
        internalUpdate=false;
        Render();
    }
    void RefreshWorks()
    {
        string old=WorkKey;
        var works=ByArtist.Where(p=>p.WorkId!="").GroupBy(p=>p.WorkId).Select(g=>new Option(g.Key,$"{g.First().Metadata?.WorkLabel??g.Key}  ({g.Count()})")).OrderBy(x=>x.Label).ToList();
        works.Insert(0,new("","全部作品"));
        Titles.ItemsSource=works; Titles.SelectedItem=works.FirstOrDefault(o=>o.Key==old)??works[0];
    }
    void ChangeArtist(object sender,RoutedEventArgs e)
    {
        if(internalUpdate || !IsInitialized)return;
        internalUpdate=true;Titles.SelectedIndex=-1;RefreshWorks();internalUpdate=false;page=0;Render();
    }
    void ChangeWork(object sender,RoutedEventArgs e){if(!internalUpdate && IsInitialized){page=0;Render();}}
    void Query(object sender,RoutedEventArgs e){if(IsInitialized){Help.Visibility=Search.Text==""?Visibility.Visible:Visibility.Collapsed;ChangeWork(sender,e);}}
    void PageBack(object sender,RoutedEventArgs e){page--;Render();}
    void PageNext(object sender,RoutedEventArgs e){page++;Render();}
    void Render()
    {
        string query=Search.Text.Trim();
        bool Matches(string s)=>s.Contains(query,StringComparison.OrdinalIgnoreCase);
        object[] all;
        if(filter==2)all=Storage.History().Where(r=>Matches(r.Name)).ToArray();
        else
        {
            var matches=ByArtist.Where(p=>(WorkKey==""||p.WorkId==WorkKey) && Matches($"{p.Artist} {p.Metadata?.UserId} {p.Title} {p.Name}"));
            if(Sort.SelectedIndex==0) matches=matches.OrderBy(p=>p.Artist).ThenBy(p=>p.Title).ThenBy(p=>p.WorkId).ThenBy(p=>p.Page);
            if(Sort.SelectedIndex==2) matches=matches.OrderBy(p=>p.Name);
            all=matches.ToArray();
        }
        int total=Math.Max(1,(all.Length+Limit-1)/Limit);
        page=Math.Clamp(page,0,total-1);PageLabel.Text=$"{page+1} / {total}";
        Back.IsEnabled=page>0;Forward.IsEnabled=page+1<total;
        var slice=all.Skip(page*Limit).Take(Limit).ToArray();
        Cards.ItemsSource=slice;
        if(slice.Length>0) Cards.ScrollIntoView(slice[0]);
        Stats.Text=filter==2?"恢复时保留同名文件，不覆盖":$"{Group.Where(p=>p.Metadata!=null).Select(p=>p.Metadata!.UserId).Distinct().Count()} 位画师   ·   {Group.Select(p=>p.WorkId).Where(id=>id!="").Distinct().Count()} 个投稿";
        Summary.Text=$"{all.Length} 张   ·   Ctrl 多选，Shift 连选"+(filter==2?"":"，双击图片进入取景");
        Empty.Text=all.Length>0?"":filter==2?"最近删除为空":filter==1 && !Group.Any()?"点击图片上的爱心，将它加入喜爱":"未找到匹配的图片";
        UpdateSelection();
    }
    void Selected(object sender,RoutedEventArgs e)=>UpdateSelection();
    void UpdateSelection()
    {
        int n=Cards.SelectedItems.Count;
        Love.IsEnabled=Unlove.IsEnabled=Remove.IsEnabled=Undo.IsEnabled=n>0;
        ToEditor.IsEnabled=n==1;
        Note.Text=n==0?"":$"已选 {n} 张";
    }
    void ToggleAll(object sender,RoutedEventArgs e){if(Cards.SelectedItems.Count==Cards.Items.Count)Cards.UnselectAll();else Cards.SelectAll();}
    void Choose(object sender,RoutedEventArgs e){if(Cards.SelectedItem is Photo p){ Chosen=p;Close(); }}
    void Edit(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is not DependencyObject obj || ItemsControl.ContainerFromElement(Cards,obj) is not ListBoxItem row)return;
        if(row.DataContext is Photo p && !busy){Chosen=p;Close();}
    }
    void Folder(object sender,RoutedEventArgs e)
    {
        if(filter==2){OpenFolder(Library.Bin);return;}
        if(filter==1){OpenFolder(Library.Likes);return;}
        if(Cards.SelectedItem is Photo p){OpenFolder(Path.GetDirectoryName(p.FullPath)!);return;}
        OpenFolder(Library.Downloads);
    }
    async void Heart(object sender,RoutedEventArgs e)
    {
        if(((Button)sender).DataContext is Photo p) await Change(p.IsLiked?ActionKind.Unlike:ActionKind.Like,[p]);
    }
    async void AddLiked(object sender,RoutedEventArgs e)=>await Change(ActionKind.Like);
    async void DropLiked(object sender,RoutedEventArgs e)=>await Change(ActionKind.Unlike);
    async void RemoveSelected(object sender,RoutedEventArgs e)=>await Change(ActionKind.Remove);
    async Task Change(ActionKind action,Photo[]? input=null)
    {
        if(busy)return;
        var batch=input??Cards.SelectedItems.OfType<Photo>().ToArray();
        if(batch.Length==0)return;
        await Run(()=>host.ChangeLibrary(batch,action,this));
    }
    async Task Run(Func<Task<string>> operation)
    {
        busy=true;IsEnabled=false;Note.Text="正在处理…";
        try
        {
            var msg=await operation();
            RefreshCategories();Note.Text=msg;
        }
        finally{IsEnabled=true;busy=false;}
    }
    async void Restore(object sender,RoutedEventArgs e)
    {
        var batch=Cards.SelectedItems.OfType<Removed>().ToArray();
        if(!busy && batch.Length>0) await Run(()=>host.RestoreItems(batch));
    }
    async void Keys(object sender,KeyEventArgs e)
    {
        if(busy || e.OriginalSource is TextBox || e.IsRepeat)return;
        if(e.Key==Key.Delete && filter!=2){e.Handled=true;await Change(ActionKind.Remove);}
        if(e.Key==Key.F && filter!=2){e.Handled=true;await Change(Cards.SelectedItems.OfType<Photo>().All(p=>p.IsLiked)? ActionKind.Unlike:ActionKind.Like);}
        if(e.Key==Key.Enter && Cards.SelectedItems.Count==1 && filter!=2){e.Handled=true;Choose(sender,e);}
    }
}
