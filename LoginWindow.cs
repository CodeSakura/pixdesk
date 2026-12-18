using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;

namespace PixDesk;

// Dedicated private WebView. Never open the user's browser profile or persist a session token.
internal sealed class LoginWindow : Window
{
    readonly WebView2 web = new(){CreationProperties=new CoreWebView2CreationProperties {
        UserDataFolder=Path.Combine(Library.Data,"Login"),
        IsInPrivateModeEnabled=true
    }};
    readonly Button done=new(){Content="我已登录，继续",Padding=new Thickness(16,7,16,7),IsEnabled=false};
    public string? Session { get; private set; }
    public LoginWindow()
    {
        Title="PixDesk  ·  登录 Pixiv";
        Icon=Application.Current.MainWindow.Icon;
        Width=820; Height=Math.Min(800,SystemParameters.WorkArea.Height-40);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel();
        var footer=new DockPanel {Margin=new Thickness(12)};
        DockPanel.SetDock(done,Dock.Right);
        footer.Children.Add(done);
        footer.Children.Add(new TextBlock {Text="请在 Pixiv 官方页面登录。登录状态只用于本次运行。",VerticalAlignment=VerticalAlignment.Center});
        DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
        panel.Children.Add(web);
        Content=panel;
        Closed+=(_,_)=>web.Dispose();
        Loaded+=async (_,_)=>{
            try
            {
                await web.EnsureCoreWebView2Async();
                if(!IsVisible) return;
                web.CoreWebView2.Settings.IsPasswordAutosaveEnabled=false;
                web.CoreWebView2.Settings.IsGeneralAutofillEnabled=false;
                web.CoreWebView2.Settings.AreDevToolsEnabled=false;
                web.Source=new Uri("https://accounts.pixiv.net/login?lang=zh");
                done.IsEnabled=true;
            }
            catch(Exception ex){ if(IsVisible) {MessageBox.Show(this,ex.Message,"登录页面加载失败"); Close();} }
        };
        done.Click+=async (_,_)=>{
            var cookies=await web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.pixiv.net/");
            if(!IsVisible) return;
            var token=cookies.FirstOrDefault(c=>c.Name=="PHPSESSID" && c.Value.Contains('_'))?.Value;
            if(string.IsNullOrWhiteSpace(token)) {MessageBox.Show(this,"暂未检测到登录状态。请完成登录后再点击继续。");return;}
            Session=token;
            DialogResult=true;
        };
    }
}
