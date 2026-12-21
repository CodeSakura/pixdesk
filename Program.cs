using System.Windows;

namespace PixDesk;

class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if(args.Contains("--check")) return Checks.Run(args);
            using var running=new Mutex(true,@"Local\PixDesk.Main.02",out bool first);
            using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\PixDesk.Show.02");
            if(!first){signal.Set();return 0;}
            Library.Init();
            if(args.Contains("--privacy-now"))
            {
                var prefs=Preferences.Read();
                PrivacyGuard.CacheImage();
                prefs.RemotePrivacy=true;
                prefs.Write();
                var state=RemoteProbe.Read();
                var guard=new PrivacyGuard();
                if(state!=RemoteState.Local || prefs.AlwaysPrivate)guard.Desktop(true);
                var screens=Screens.Read();
                var covered=screens.Count(d=>string.Equals(Screens.CurrentWallpaper(d),PrivacyGuard.Image,StringComparison.OrdinalIgnoreCase));
                var paths=Catalog.Pictures(Library.Downloads).Concat(File.Exists(Library.Index)?File.ReadLines(Library.Index).Where(File.Exists):[]);
                var photos=paths.Select(f=>new Photo(f)).ToList();
                var mirrored=photos.Select(p=>p.CopyPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                photos.AddRange(Directory.EnumerateFiles(Library.Likes).Where(f=>Library.IsPhoto(f) && !mirrored.Contains(f)).Select(f=>new Photo(f)));
                PhotoIndex.Migrate(photos,prefs);
                Storage.Write(Path.Combine(Library.Data,"privacy-check.txt"),$"{state}: {covered}/{screens.Count}, liked {photos.Count(p=>p.IsLiked)}");
                return state==RemoteState.Local || covered==screens.Count?0:2;
            }
            var app=new Application();
            app.DispatcherUnhandledException+=(_,e)=>{
                MessageBox.Show(e.Exception.Message,"PixDesk",MessageBoxButton.OK,MessageBoxImage.Warning);
                e.Handled=true;
            };
            var window=new MainWindow();
            var listener=ThreadPool.RegisterWaitForSingleObject(signal,(_,_)=>app.Dispatcher.InvokeAsync(window.Reveal),null,-1,false);
            try {return app.Run(window);}
            finally {listener.Unregister(null);}
        }
        catch(Exception ex)
        {
            if(args.Contains("--privacy-now"))Storage.Write(Path.Combine(Library.Data,"privacy-check.txt"),ex.Message);
            else if(args.Contains("--check")) File.WriteAllText("check-error.txt",ex.ToString());
            else MessageBox.Show(ex.Message,"PixDesk 启动失败");
            return 1;
        }
    }
}
