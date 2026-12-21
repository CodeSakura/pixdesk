using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace PixDesk;

/// The window chrome (title bar, borders) is drawn by DWM, not by WPF, so it stays white
/// until the immersive dark mode attribute is set on the HWND. Follow the Windows app theme
/// instead of hard-coding a colour, and re-apply whenever the user switches theme.
internal static class Theme
{
    const int UseImmersiveDarkMode=20;
    const int UseImmersiveDarkModeBefore20H1=19;
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);

    // Settings > Personalization > Colors > "Choose your default app mode".
    internal static bool SystemDark
    {
        get
        {
            using var personalize=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            // Missing value is treated as dark: the app surface is dark either way.
            return personalize?.GetValue("AppsUseLightTheme") is not int light || light==0;
        }
    }
    internal static void Attach(Window window)
    {
        window.SourceInitialized+=(_,_)=>Apply(window);
        if(window.IsVisible) Apply(window);
    }
    internal static void Apply(Window window)
    {
        Paint(window,SystemDark);
    }
    // Explicit state, used by the self-check to prove both directions work on this machine.
    internal static void Apply(Window window,bool dark)=>Paint(window,dark);
    static void Paint(Window window,bool dark)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==IntPtr.Zero)return;
        int value=dark?1:0;
        if(DwmSetWindowAttribute(handle,UseImmersiveDarkMode,ref value,sizeof(int))!=0)
            DwmSetWindowAttribute(handle,UseImmersiveDarkModeBefore20H1,ref value,sizeof(int));
    }
    // Read back what the window manager currently uses, for self-checks.
    internal static bool? IsDark(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==IntPtr.Zero)return null;
        int value=0;
        if(DwmGetWindowAttribute(handle,UseImmersiveDarkMode,out value,sizeof(int))!=0 &&
           DwmGetWindowAttribute(handle,UseImmersiveDarkModeBefore20H1,out value,sizeof(int))!=0)return null;
        return value!=0;
    }
}
