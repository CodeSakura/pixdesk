using Microsoft.Win32;

namespace PixDesk;

/// Opt-in "start with Windows". The entry points at the executable that is running now,
/// which for this install is the stable current\PixDesk.exe pointer, so promoting a new
/// build does not invalidate it. Started with --tray it goes straight to the tray icon.
internal static class Startup
{
    internal const string Value="PixDesk";
    internal const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static string Command=>$"\"{Environment.ProcessPath}\" --tray";
    internal static string? Entry(string key=RunKey)
    {
        using var run=Registry.CurrentUser.OpenSubKey(key);
        return run?.GetValue(Value) as string;
    }
    internal static bool Enabled(string key=RunKey)=>!string.IsNullOrWhiteSpace(Entry(key));
    internal static void Enable(string key=RunKey)
    {
        using var run=Registry.CurrentUser.CreateSubKey(key,true)??throw new IOException("无法写入开机启动项。");
        run.SetValue(Value,Command,RegistryValueKind.String);
    }
    internal static void Disable(string key=RunKey)
    {
        using var run=Registry.CurrentUser.OpenSubKey(key,true);
        run?.DeleteValue(Value,false);
    }
}
