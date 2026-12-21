using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PixDesk;

public partial class MainWindow
{
    // Explorer gets /select,"path"; the sandbox records the request instead of launching it,
    // so the whole path (button, template menu, gallery menu) can be verified without
    // opening a single Explorer window on the user's desktop.
    internal async Task CheckReveal(TextWriter log,Action<string,Window?> snapshot)
    {
        Checks.Require(PixDesk.Reveal.Arguments(@"C:\a b\c.png")=="/select,\"C:\\a b\\c.png\"","explorer argument shape");
        Select(photos[0]);
        await Task.Delay(150);
        PixDesk.Reveal.Last=null;
        RevealButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Checks.Require(PixDesk.Reveal.Last==photos[0].FullPath,"header button reveals the current picture: "+PixDesk.Reveal.Last);
        // The strip menu belongs to each thumbnail, so it must use that picture, not the selection.
        int other=Photos.Items.Count>1 && Photos.SelectedIndex==0?1:0;
        var stripPhoto=(Photo)Photos.Items[other];
        var stripMenu=MenuOf(Photos.ItemContainerGenerator.ContainerFromIndex(other));
        Checks.Require(stripMenu!=null && stripMenu.Items.Count==2 &&
            (string)((MenuItem)stripMenu.Items[0]).Header=="在资源管理器中显示","strip context menu");
        // WPF hands the item's data context to the menu when it opens; do that here.
        Checks.Require(((FrameworkElement)Photos.ItemContainerGenerator.ContainerFromIndex(other)!).DataContext==stripPhoto,"strip menu belongs to its thumbnail");
        stripMenu!.DataContext=stripPhoto;
        PixDesk.Reveal.Last=null;
        ((MenuItem)stripMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Checks.Require(PixDesk.Reveal.Last==stripPhoto.FullPath,"strip menu reveals its own picture: "+PixDesk.Reveal.Last);
        // The gallery carries the same entries: a set row reveals its folder, a card its file.
        var gallery=new GalleryWindow(this,photos,0){Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual};
        gallery.Show();
        await Task.Delay(350);
        var row=(LibraryRow)gallery.Cards.Items[0];
        var setMenu=MenuOf(gallery.Cards.ItemContainerGenerator.ContainerFromIndex(0));
        Checks.Require(setMenu!=null && (string)((MenuItem)setMenu.Items[0]).Header=="在资源管理器中显示这个文件夹","set row menu");
        setMenu!.DataContext=row;
        PixDesk.Reveal.Last=null;
        ((MenuItem)setMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Checks.Require(PixDesk.Reveal.Last==Path.GetDirectoryName(row.Cover.FullPath),"set menu reveals the folder: "+PixDesk.Reveal.Last);
        gallery.OpenRow(row);
        await Task.Delay(250);
        var card=(Photo)gallery.Cards.Items[0];
        var cardMenu=MenuOf(gallery.Cards.ItemContainerGenerator.ContainerFromIndex(0));
        Checks.Require(cardMenu!=null && (string)((MenuItem)cardMenu.Items[0]).Header=="在资源管理器中显示","card menu");
        cardMenu!.DataContext=card;
        PixDesk.Reveal.Last=null;
        ((MenuItem)cardMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Checks.Require(PixDesk.Reveal.Last==card.FullPath,"card menu reveals the picture: "+PixDesk.Reveal.Last);
        snapshot("reveal",gallery);
        gallery.Close();
        PixDesk.Reveal.Last=null;
        log.WriteLine("PASS show in Explorer: header button, strip menu, set row and card menus");
    }
    static ContextMenu? MenuOf(DependencyObject? container)
    {
        if(container==null)return null;
        if(container is FrameworkElement {ContextMenu:{} menu})return menu;
        int count=VisualTreeHelper.GetChildrenCount(container);
        for(int i=0;i<count;i++)
            if(MenuOf(VisualTreeHelper.GetChild(container,i)) is {} found)return found;
        return null;
    }
}
