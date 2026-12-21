using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PixDesk;

internal enum RemoteState { Local, UU, Rdp, Unknown }
internal static class RemoteProbe
{
    const string Nv="nvml.dll";
    [StructLayout(LayoutKind.Sequential)]
    struct Session {public uint Id,Pid,Vgpu,Codec,Width,Height,Fps,Latency;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)]static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)]static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)]static extern int nvmlDeviceGetCount_v2(out uint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)]static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Nv)]static extern int nvmlDeviceGetEncoderSessions(IntPtr device,ref uint count,[Out] Session[] sessions);

    internal static RemoteState Read()
    {
        try
        {
            if(System.Windows.Forms.SystemInformation.TerminalServerSession)return RemoteState.Rdp;
            var pids=new HashSet<uint>();
            foreach(var proc in Process.GetProcessesByName("GameViewerServer"))
                using(proc)pids.Add((uint)proc.Id);
            if(pids.Count==0)return RemoteState.Local;
            if(nvmlInit_v2()!=0)return RemoteState.Unknown;
            try
            {
                if(nvmlDeviceGetCount_v2(out uint devices)!=0 || devices==0)return RemoteState.Unknown;
                var sessions=new Session[64];
                for(uint i=0;i<devices;i++)
                {
                    uint n=(uint)sessions.Length;
                    if(nvmlDeviceGetHandleByIndex_v2(i,out var gpu)!=0 || nvmlDeviceGetEncoderSessions(gpu,ref n,sessions)!=0)
                        return RemoteState.Unknown;
                    for(int j=0;j<n;j++)if(pids.Contains(sessions[j].Pid))return RemoteState.UU;
                }
                return RemoteState.Local;
            }
            finally {nvmlShutdown();}
        }
        catch(Exception){return RemoteState.Unknown;}
    }
}

internal sealed class PrivacyGuard
{
    public static string DefaultImage
    {
        get
        {
            var config=Path.Combine(Library.Data,"privacy-source.txt");
            try
            {
                if(File.Exists(config))
                {
                    var path=File.ReadAllText(config).Trim();
                    if(Path.IsPathFullyQualified(path))return path;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            return Path.Combine(Library.Root,"privacy.jpg");
        }
    }
    static string Journal=>Path.Combine(Library.Data,"protected-screens.json");
    static string Cache=>Path.Combine(Library.Data,"privacy.jpg");
    internal static string Image=>File.Exists(Cache)?Cache:DefaultImage;
    internal static void CacheImage()
    {
        if(!File.Exists(DefaultImage)){if(File.Exists(Cache))return;throw new IOException("找不到隐私图片 "+DefaultImage);}
        Library.SizeOf(DefaultImage);
        File.Copy(DefaultImage,Cache+".tmp",true);
        File.Move(Cache+".tmp",Cache,true);
    }
    readonly Dictionary<string,string> previous=File.Exists(Journal)
        ?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Journal))??new():new();
    internal bool Protected=>previous.Count>0 || covering;
    bool covering;
    long? localSince;
    internal bool NeedCover(bool enabled,bool force,RemoteState state,long now)
    {
        if(enabled && (force || state!=RemoteState.Local)){localSince=null;return true;}
        if(!enabled || !Protected)return false;
        localSince??=now;
        return now-localSince<15000;
    }
    void Save()=>Storage.Write(Journal,JsonSerializer.Serialize(previous));
    internal void Change(bool cover,IEnumerable<Display> displays,Func<Display,string> get,Action<Display,string> apply,string image)
    {
        covering=cover;
        string? error=null;
        foreach(var d in displays)
        {
            try
            {
                var current=get(d);
                bool ours=string.Equals(current,image,StringComparison.OrdinalIgnoreCase);
                if(cover)
                {
                    if(ours)continue;
                    if(!previous.ContainsKey(d.Id))
                    {
                        previous[d.Id]=current;
                        try{Save();}catch{previous.Remove(d.Id);throw;}
                    }
                    apply(d,image);
                }
                else if(previous.TryGetValue(d.Id,out var prior))
                {
                    if(ours && File.Exists(prior))apply(d,prior);
                    previous.Remove(d.Id);
                    Save();
                }
            }
            catch(Exception ex){error=d.Label+" · "+ex.Message;}
        }
        if(error!=null)throw new IOException(error);
    }
    internal void Desktop(bool cover)
    {
        if(Library.Sandbox!=null)throw new InvalidOperationException();
        Change(cover,Screens.Read(),Screens.CurrentWallpaper,Screens.SetDesktop,Image);
    }
}

public partial class MainWindow
{
    readonly PrivacyGuard privacy=new();
    bool probing;
    long nextCheck;
    internal static bool PrivacyBlocked {get;private set;}
    async void WatchPrivacy()
    {
        if(probing || exiting || IsChecking)return;
        if(!prefs.RemotePrivacy && !privacy.Protected){PrivacyBlocked=false;return;}
        probing=true;
        try
        {
            var state=prefs.RemotePrivacy?await Task.Run(RemoteProbe.Read):RemoteState.Local;
            if(exiting)return;
            bool cover=privacy.NeedCover(prefs.RemotePrivacy,prefs.AlwaysPrivate,state,Environment.TickCount64);
            bool changed=cover!=PrivacyBlocked;
            PrivacyBlocked=cover;
            if(cover)
            {
                foreach(var job in active.Values)job.Cancel();
                if(changed || !privacy.Protected || Environment.TickCount64>=nextCheck)
                {
                    privacy.Desktop(true);
                    nextCheck=Environment.TickCount64+3000;
                }
                if(changed || Status.Text.Length==0)Status.Text=state==RemoteState.Unknown?"远程状态未知 · 已启用隐私壁纸":"隐私壁纸 · 已暂停换图";
            }
            else if(privacy.Protected)
            {
                privacy.Desktop(false);
                foreach(var screen in Connected)if(prefs.For(screen).Enabled)prefs.For(screen).Reset();
                Status.Text="远程保护结束 · 已恢复桌面";
            }
            UpdateButtons();
        }
        catch(Exception ex){PrivacyBlocked=true;Status.Text="隐私保护异常 · "+ex.Message;}
        finally {probing=false;}
    }
}
