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
            if(args.Contains("--check")) File.WriteAllText("check-error.txt",ex.ToString());
            else MessageBox.Show(ex.Message,"PixDesk 启动失败");
            return 1;
        }
    }
}
