using System.Runtime.InteropServices;

namespace PixDesk;

internal record Display(string Id, int Number, int X, int Y, int W, int H)
{
    public string Label => $"显示器 {Number}";
    public string Resolution => $"{W} × {H}";
    public string Kind => X == 0 && Y == 0 ? "主屏" : W < H ? "竖屏" : "横屏";
    public bool Portrait => W < H;
    public double Ratio => (double)W / H;
}

internal static class Screens
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rectangle { public int L, T, R, B; }

    // IDesktopWallpaper, shobjidl_core.h. Keep the native vtable order.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string file);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string id, out Rectangle rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int pos);
        void GetPosition(out int pos);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size;
        public Rectangle Rect, Active;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string Name;
    }
    delegate bool EnumProc(IntPtr mon, IntPtr hdc, IntPtr r, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumProc callback, IntPtr param);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo info);
    static IDesktopWallpaper Open() => (IDesktopWallpaper)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), true)!)!;

    public static List<Display> Read()
    {
        var screens = new List<Display>();
        var numbers = new Dictionary<(int,int), int>();
        EnumDisplayMonitors(0, 0, (m, _, _, _) => {
            var info = new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(m, ref info) && int.TryParse(new string(info.Name.Where(char.IsDigit).ToArray()), out var number))
                numbers[(info.Rect.L, info.Rect.T)] = number;
            return true;
        }, 0);
        var api = Open();
        try
        {
            api.GetMonitorDevicePathCount(out uint count);
            for (uint i=0; i<count; i++)
            {
                api.GetMonitorDevicePathAt(i, out string id);
                if (string.IsNullOrWhiteSpace(id) || api.GetMonitorRECT(id, out var r) != 0 || r.R<=r.L || r.B<=r.T) continue;
                screens.Add(new(id, numbers.GetValueOrDefault((r.L,r.T),(int)i+1), r.L,r.T,r.R-r.L,r.B-r.T));
            }
        }
        finally { Marshal.ReleaseComObject(api); }
        return screens.OrderBy(x=>x.X).ThenBy(x=>x.Y).ToList();
    }
    public static string CurrentWallpaper(Display screen)
    {
        var api=Open();
        try {api.GetWallpaper(screen.Id,out var path); return path??"";}
        finally {Marshal.ReleaseComObject(api);}
    }
    public static void Apply(Display screen, string file)
    {
        if(MainWindow.PrivacyBlocked)throw new InvalidOperationException("远程隐私保护中，已阻止更换壁纸。");
        SetDesktop(screen,file);
    }
    internal static void SetDesktop(Display screen,string file)
    {
        if (!Read().Contains(screen)) throw new InvalidOperationException("显示器配置已更改，请刷新后重新选择。");
        var api = Open();
        try
        {
            api.GetPosition(out int position);
            if (position == 5) throw new InvalidOperationException("Windows 正在使用跨屏壁纸，请先在个性化里将适应方式改成“填充”。");
            api.SetWallpaper(screen.Id, Path.GetFullPath(file));
            api.GetWallpaper(screen.Id, out string result);
            if (!string.Equals(result, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("系统未确认壁纸更新，请检查 Windows 背景设置。");
        }
        finally { Marshal.ReleaseComObject(api); }
    }
}
