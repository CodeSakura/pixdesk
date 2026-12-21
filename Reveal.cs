using System.Diagnostics;

namespace PixDesk;

/// "Show in Explorer" for one picture or folder: Explorer gets /select,"path", which opens
/// the containing folder with that item highlighted. While the self-check runs in its sandbox
/// the request is only recorded, so no Explorer window is ever launched by a test.
internal static class Reveal
{
    internal static string? Last;
    internal static string Arguments(string path)=>$"/select,\"{path}\"";
    internal static void Show(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        Last=path;
        if(Library.Sandbox!=null)return;
        string target=path;
        if(!File.Exists(target) && !Directory.Exists(target))
        {
            string? parent=Directory.Exists(target)?target:Path.GetDirectoryName(target);
            if(parent==null || !Directory.Exists(parent))throw new InvalidOperationException("这个位置已经不在了。");
            target=parent;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe",Arguments(target)){UseShellExecute=true});
        }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException("无法打开资源管理器 · "+ex.Message);
        }
    }
}
