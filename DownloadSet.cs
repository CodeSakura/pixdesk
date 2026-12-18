using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PixDesk;

internal sealed record DownloadSet(string Folder,Photo[] Files)
{
    public Photo Cover=>Files[0];
    public int Count=>Files.Length;
    public string Name=>Path.GetFileName(Folder);
    public string Artist=>Path.GetFileName(Path.GetDirectoryName(Folder))!;
    public static bool Eligible(Photo p)
    {
        if(!p.Downloaded || p.WorkId.Length==0)return false;
        var dir=Path.GetDirectoryName(p.FullPath)!;
        var parent=Path.GetDirectoryName(dir);
        return parent!=null && string.Equals(Path.GetDirectoryName(parent),Library.Downloads,StringComparison.OrdinalIgnoreCase)
            && (Path.GetFileName(dir).EndsWith($" [{p.WorkId}]",StringComparison.Ordinal)
                || Path.GetFileName(parent)=="待补全" && Path.GetFileName(dir)==p.WorkId);
    }
    public static IEnumerable<DownloadSet> Group(IEnumerable<Photo> source)=>
        source.GroupBy(p=>Path.GetDirectoryName(p.FullPath)!,StringComparer.OrdinalIgnoreCase)
              .Select(g=>new DownloadSet(g.Key,g.OrderBy(p=>p.Page).ToArray()));

    internal void Validate()
    {
        if(Count==0 || Files.Any(p=>!Eligible(p) || !string.Equals(Path.GetDirectoryName(p.FullPath),Folder,StringComparison.OrdinalIgnoreCase)
            || !System.Text.RegularExpressions.Regex.IsMatch(p.Name,@"^[0-9]+_p[0-9]+\.[a-zA-Z]+$") || !Library.IsPhoto(p.Name)))
            throw new IOException("只允许删除下载的作品文件夹");
        foreach(var dir in new[]{Library.Downloads,Path.GetDirectoryName(Folder)!,Folder})
            if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))throw new IOException("跳过目录链接");
        var expected=Files.Select(p=>p.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var path in Directory.EnumerateFileSystemEntries(Folder))
            if(!expected.Remove(path) || (File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new IOException("含其他文件、子目录或链接");
        if(expected.Count!=0)throw new IOException("文件夹内容已变化");
    }

    internal void Erase()
    {
        Validate();
        foreach(var p in Files)File.Delete(p.FullPath);
        Directory.Delete(Folder,false);
    }
}

public partial class MainWindow
{
    internal async Task<string> DeleteDownloads(DownloadSet[] batch,bool erase,Window owner)
    {
        if(pending!=null || managing)return "请等待下载或文件操作结束";
        int pos=Math.Max(0,Photos.SelectedIndex);
        var hwnd=new WindowInteropHelper(owner).Handle;
        managing=true;
        try
        {
            var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=new Thread(()=>{
                try
                {
                    var ready=new List<string>();
                    string issue="";
                    foreach(var set in batch)
                    {
                        try
                        {
                            if(erase)set.Erase();
                            else {set.Validate();ready.Add(set.Folder);}
                        }
                        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                        { if(issue=="")issue=set.Name+" · "+ex.Message; }
                    }
                    if(ready.Count>0)WindowsRecycle.Move(ready,hwnd);
                    done.SetResult(issue);
                }
                catch(Exception ex){done.SetResult(ex.Message);}
            }){IsBackground=true};
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            var reason=await done.Task;
            var removed=batch.SelectMany(x=>x.Files).Where(p=>!File.Exists(p.FullPath)).ToArray();
            foreach(var p in removed)Forget(p);
            SyncLikes();
            SyncStrip(pos);
            int count=batch.Count(x=>!Directory.Exists(x.Folder));
            string msg=$"已{(erase?"永久删除":"移到回收站")} {count} 套 · {removed.Length} 张";
            if(count<batch.Length)msg+=$"，{batch.Length-count} 套未完成";
            if(reason!="")msg+=" · "+reason;
            return Status.Text=msg;
        }
        finally{managing=false;RefreshCounts();}
    }
}

// Use a single Windows shell operation for the batch. Request recycling explicitly
// and keep shell warnings enabled when a volume cannot recycle an item.
internal static class WindowsRecycle
{
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {}
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(); void Unadvise(); void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties();
        void SetOwnerWindow(IntPtr handle);
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem(IShellItem item,IntPtr sink);
        void DeleteItems(); void NewItem(); void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem item);
    internal static void Move(List<string> folders,IntPtr owner)
    {
        var cls=Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!;
        var op=(IFileOperation)Activator.CreateInstance(cls)!;
        try
        {
            const uint recycleOnDelete=0x80000, warnPermanent=0x4000, noConfirmation=0x10;
            op.SetOperationFlags(recycleOnDelete|warnPermanent|noConfirmation);
            op.SetOwnerWindow(owner);
            var iid=typeof(IShellItem).GUID;
            foreach(var folder in folders)
            {
                SHCreateItemFromParsingName(folder,IntPtr.Zero,ref iid,out var item);
                try{op.DeleteItem(item,IntPtr.Zero);}
                finally{Marshal.ReleaseComObject(item);}
            }
            op.PerformOperations();
            op.GetAnyOperationsAborted(out bool cancelled);
            if(cancelled)throw new IOException("操作已取消或部分未完成");
        }
        finally{Marshal.ReleaseComObject(op);}
    }
}
