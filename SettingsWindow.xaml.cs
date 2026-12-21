using System.Windows;
using Microsoft.Win32;

namespace PixDesk;
public partial class SettingsWindow : Window
{
    record Group(string Id,string Name,string Label);
    int categorySource=-1;
    readonly IReadOnlyList<Photo> photos;
    internal Playlist Plan {get;}
    public bool RemoteEnabled=>RemoteBox.IsChecked==true;
    public bool ForcePrivate=>RemoteEnabled && ForceBox.IsChecked==true;
    public bool KeepRunning=>Tray.IsChecked==true;
    public bool Battery=>BatteryBox.IsChecked==true;
    public bool Remember=>RememberBox.IsChecked==true;
    public bool Unique=>UniqueBox.IsChecked==true;
    public bool AutoNext=>AutoNextBox.IsChecked==true;
    public bool StartNow=>Immediate.IsChecked==true;
    public bool AutoStart=>StartupBox.IsChecked==true;

    internal SettingsWindow(Display screen,Preferences prefs,IReadOnlyList<Photo> photos)
    {
        this.photos=photos; Plan=prefs.For(screen).Clone();
        InitializeComponent();
        Resources.MergedDictionaries.Add(Application.Current.MainWindow.Resources);
        Theme.Attach(this);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-30);
        Screen.Text=screen.Label+"   ·   "+screen.Resolution;
        Enabled.IsChecked=Plan.Enabled;
        Order.SelectedIndex=Plan.Randomize?0:1; FitMode.SelectedIndex=Plan.Layout;
        int u=Plan.Seconds%3600==0?2:Plan.Seconds%60==0?1:0;
        Unit.SelectedIndex=u;
        Interval.Text=(Plan.Seconds/(u==2?3600:u==1?60:1)).ToString();
        Immediate.IsChecked=!Plan.Enabled;
        PrivacyPath.Text="隐私壁纸  ·  "+PrivacyGuard.DefaultImage;
        PrivacyPath.ToolTip=PrivacyGuard.DefaultImage;
        RemoteBox.IsChecked=prefs.RemotePrivacy;ForceBox.IsChecked=prefs.AlwaysPrivate;
        Tray.IsChecked=prefs.Tray; RememberBox.IsChecked=prefs.RememberCrop;
        BatteryBox.IsChecked=prefs.PauseBattery; AutoNextBox.IsChecked=prefs.NextAfterLike;
        UniqueBox.IsChecked=prefs.PreventDuplicates;
        StartupBox.IsChecked=Startup.Enabled();
        SourceBox.SelectedIndex=Plan.Source;
        Refresh();
    }
    void Update(object sender,RoutedEventArgs e){ if(IsInitialized) Refresh(); }
    void CategorySelected(object sender,RoutedEventArgs e)
    {
        if(Category.SelectedItem is not Group item)return;
        Plan.CategoryId=item.Id;
        Plan.CategoryName=item.Name;
        Counts();
    }
    void Refresh()
    {
        if(SourceBox.SelectedIndex<0)return;
        Plan.Source=SourceBox.SelectedIndex;
        bool category=Plan.Source is 4 or 5;
        Category.Visibility=category?Visibility.Visible:Visibility.Collapsed;
        PathRow.Visibility=Plan.Source==3?Visibility.Visible:Visibility.Collapsed;
        if(category && categorySource!=Plan.Source)
        {
            categorySource=Plan.Source;
            var groups=photos.Where(p=>p.Downloaded && p.Metadata!=null)
                .GroupBy(p=>Plan.Source==4?p.Metadata!.UserId:p.WorkId)
                .Select(g=>new Group(g.Key,Plan.Source==4?g.First().Artist:g.First().Title,
                    (Plan.Source==4?g.First().Metadata!.ArtistLabel:g.First().Metadata!.WorkLabel)+$"  ({g.Count()} 张)"))
                .OrderBy(g=>g.Name).ToArray();
            string old=Plan.CategoryId;
            Category.ItemsSource=groups;
            Category.SelectedItem=groups.FirstOrDefault(g=>g.Id==old)??groups.FirstOrDefault();
            if(groups.Length==0) Plan.CategoryName=Plan.CategoryId="";
        }
        Choose.Visibility=Plan.Source==3?Visibility.Visible:Visibility.Collapsed;
        Location.Text=Plan.Folder==""?"选择图片目录":Plan.Folder;
        Location.ToolTip=Location.Text;
        Immediate.IsEnabled=Enabled.IsChecked==true;
        SourceBox.ToolTip=Plan.Source switch{0=>"已标记喜爱的原图",1=>Library.Downloads,2=>"下载和导入的图片",_=>null};
        Counts();
    }
    void Counts()
    {
        try{Hint.Text=$"{Rotation.Sources(Plan,photos).Count} 张图片";}catch(Exception e){Hint.Text=e.Message;}
    }
    void Pick(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFolderDialog{Title="选择此屏的壁纸目录"};
        if(dlg.ShowDialog(this)==true){Plan.Folder=dlg.FolderName;Refresh();}
    }
    void Save(object sender,RoutedEventArgs e)
    {
        Plan.Enabled=Enabled.IsChecked==true;
        Plan.Randomize=Order.SelectedIndex==0; Plan.Layout=FitMode.SelectedIndex;
        if(!int.TryParse(Interval.Text,out int n) || n<1 || n>604800){Hint.Text="间隔请填写正整数。";return;}
        long seconds=(long)n*(Unit.SelectedIndex==2?3600:Unit.SelectedIndex==1?60:1);
        if(seconds<10 || seconds>604800){Hint.Text="间隔须在 10 秒至 7 天之间";return;}
        Plan.Seconds=(int)seconds;
        try
        {
            if(Plan.Enabled && Rotation.Sources(Plan,photos).Count==0){Hint.Text="图源为空，请换一个";return;}
        }
        catch(Exception ex){Hint.Text=ex.Message;return;}
        if(RemoteEnabled && PrivacyGuard.Image==PrivacyGuard.DefaultImage)
            try{PrivacyGuard.CacheImage();}catch(Exception ex){Hint.Text=ex.Message;return;}
        Plan.Reset(); DialogResult=true;
    }
}
