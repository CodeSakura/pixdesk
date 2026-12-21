global using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PixDesk;

internal static class Library
{
    internal static string? Sandbox { get; set; }
    static readonly string AppDataPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PixDesk");
    static readonly string PhotoPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),"PixDesk");
    public static string Data => Sandbox==null ? AppDataPath : Path.Combine(Sandbox,"Data");
    public static string Root => Sandbox==null ? PhotoPath : Path.Combine(Sandbox,"Pictures");
    public static string Likes => Path.Combine(Root,"喜爱");
    public static string Bin => Path.Combine(Root,"最近删除");
    public static string Downloads => Path.Combine(Root,"Pixiv");
    public static string Sample => Path.Combine(Data,"海风与晚霞.png");
    public static string Index => Path.Combine(Data,"library.txt");
    public static bool IsPhoto(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tiff" or ".tif";
    public static Stream Resource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new FileNotFoundException("缺少程序资源 " + name);

    public static void Init()
    {
        Directory.CreateDirectory(Data);
        PhotoIndex.Load();
        Directory.CreateDirectory(Downloads);
        Directory.CreateDirectory(Likes);
        Directory.CreateDirectory(Bin);
        if (!File.Exists(Sample))
        {
            using var stream = Resource("coast.png");
            using var target = File.Create(Sample);
            stream.CopyTo(target);
        }
    }

    public static Dimensions SizeOf(string file)
    {
        using var stream = File.OpenRead(file);
        var info = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        int w=info.PixelWidth, h=info.PixelHeight;
        if (w<=0 || h<=0 || Math.Max(w,h)>65535 || (long)w*h>160_000_000) throw new InvalidDataException("图像尺寸超出处理范围。");
        return new(w,h);
    }
    public static BitmapSource Load(string file, int maxSide=0)=>Decode(file,SizeOf(file),maxSide);
    public static BitmapSource Decode(string file,Dimensions size,int maxSide=0,Int32Rect? crop=null)
    {
        using var stream=File.OpenRead(file);
        int w=crop?.Width??size.W,h=crop?.Height??size.H;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption=BitmapCacheOption.OnLoad;
        bitmap.StreamSource=stream;
        if(crop is {} region) bitmap.SourceRect=region;
        if(maxSide>0 && Math.Max(w,h)>maxSide)
        {
            double f=(double)maxSide/Math.Max(w,h);
            bitmap.DecodePixelWidth=Math.Max(1,(int)Math.Round(w*f));
            bitmap.DecodePixelHeight=Math.Max(1,(int)Math.Round(h*f));
        }
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}

internal readonly record struct Dimensions(int W,int H)
{
    public double Ratio=>(double)W/H;
}

internal record Head(Rect Area, double Confidence);
internal record Focus(List<Head> Heads, Point Salient, bool ModelOk)
{
    public Point Anchor(double ratio, double zoom, int index = -1)
    {
        if (Heads.Count==0) return Salient;
        if (index>=0) return Center(Heads[index%Heads.Count].Area);
        var group=Heads[0].Area;
        foreach (var h in Heads.Skip(1))
        {
            var united = Rect.Union(group,h.Area);
            if (united.Width<=ratio/zoom && united.Height<=1/zoom) group=united;
        }
        return Center(group);
    }
    static Point Center(Rect r)=>new(r.Left+r.Width/2,r.Top+r.Height/2);
}

internal static class Vision
{
    static InferenceSession? modelSession;
    static float[]? tensorBuffer;
    static byte[]? pixelBuffer;
    static InferenceSession CreateModel()
    {
        using var stream = Library.Resource("head.onnx");
        var model=GC.AllocateUninitializedArray<byte>(checked((int)stream.Length));
        stream.ReadExactly(model);
        using var opts = new SessionOptions { IntraOpNumThreads=3, InterOpNumThreads=1,
            EnableCpuMemArena=false,EnableMemoryPattern=false };
        opts.AddSessionConfigEntry("session.intra_op.allow_spinning","0");
        return new InferenceSession(model,opts);
    }
    static readonly object InferenceLock = new();
    public static void Release()
    {
        lock(InferenceLock)
        {
            modelSession?.Dispose();
            modelSession=null;
            tensorBuffer=null;
            pixelBuffer=null;
        }
    }

    static byte[] Pixels(BitmapSource src,int w,int h,byte[]? storage=null)
    {
        var rgb=new FormatConvertedBitmap(src,PixelFormats.Bgr24,null,0);
        var bmp=new TransformedBitmap(rgb,new ScaleTransform((double)w/src.PixelWidth,(double)h/src.PixelHeight));
        var bytes=storage??new byte[3*w*h];
        bmp.CopyPixels(bytes,w*3,0);
        return bytes;
    }

    public static Focus Analyze(BitmapSource image, bool strict=false)
    {
        var point=Saliency(image);
        try
        {
            lock(InferenceLock) return new(Detect(image),point,true);
        }
        catch (Exception) when (!strict) { return new([],point,false); }
    }

    static List<Head> Detect(BitmapSource image)
    {
        var model=modelSession??=CreateModel();
        var input=model.InputMetadata.First();
        int size=input.Value.Dimensions[2] > 0 ? input.Value.Dimensions[2] : 640;
        double scale=(double)size/Math.Max(image.PixelWidth,image.PixelHeight);
        int w=Math.Max(1,(int)Math.Round(image.PixelWidth*scale)), h=Math.Max(1,(int)Math.Round(image.PixelHeight*scale));
        int dx=(size-w)/2,dy=(size-h)/2;
        var bgr=Pixels(image,w,h,pixelBuffer??=new byte[3*size*size]);
        var data=tensorBuffer??=new float[3*size*size];
        Array.Fill(data,114f/255);
        for(int y=0, k=0;y<h;y++)
            for(int x=0;x<w;x++,k+=3)
            {
                int i=(y+dy)*size+x+dx;
                data[i]=bgr[k+2]/255f;
                data[i+size*size]=bgr[k+1]/255f;
                data[i+size*size*2]=bgr[k]/255f;
            }
        var tensor=new DenseTensor<float>(data,new[]{1,3,size,size});
        using var outputs=model.Run(new[]{NamedOnnxValue.CreateFromTensor(input.Key,tensor)});
        var t=outputs.First().AsTensor<float>();
        bool channelsFirst=t.Dimensions[1]==5;
        if(!channelsFirst && t.Dimensions[2]!=5) throw new InvalidDataException("不支持的模型输出 "+string.Join(",",t.Dimensions.ToArray()));
        int count=t.Dimensions[channelsFirst?2:1];
        double At(int i,int j)=>channelsFirst?t[0,j,i]:t[0,i,j];
        var candidates=new List<Head>();
        for (int i=0;i<count;i++)
        {
            double conf=At(i,4);
            if(conf<.38) continue;
            double cx=(At(i,0)-dx)/w,cy=(At(i,1)-dy)/h,rw=At(i,2)/w,rh=At(i,3)/h;
            if(rw<=0 || rh<=0) continue;
            var rect=Rect.Intersect(new Rect(cx-rw/2,cy-rh/2,rw,rh),new Rect(0,0,1,1));
            if(!rect.IsEmpty && rect.Width*rect.Height>.0001) candidates.Add(new(rect,conf));
        }
        var kept=new List<Head>();
        foreach(var c in candidates.OrderByDescending(x=>x.Confidence))
        {
            if(kept.All(other=>IoU(other.Area,c.Area)<.45)) kept.Add(c);
            if(kept.Count==24) break;
        }
        return kept.OrderByDescending(x=>Math.Sqrt(x.Area.Width*x.Area.Height)*x.Confidence).ToList();
    }

    static double IoU(Rect a, Rect b)
    {
        var i=Rect.Intersect(a,b);
        if(i.IsEmpty) return 0;
        double area=i.Width*i.Height;
        return area/(a.Width*a.Height+b.Width*b.Height-area);
    }

    // For landscapes, find a local cluster of edges, saturation and luminance contrast.
    static Point Saliency(BitmapSource image)
    {
        const int n=80;
        var b=Pixels(image,n,n);
        var l=new double[n*n];
        for(int i=0;i<l.Length;i++) l[i]=.11*b[i*3]+.59*b[i*3+1]+.30*b[i*3+2];
        double mean=l.Average(),best=-1;
        var center=new Point(.5,.5);
        var sums=new double[n,n];
        for(int y=1;y<n-1;y++) for(int x=1;x<n-1;x++)
        {
            int p=y*n+x,i=3*p;
            double edge=Math.Abs(l[p-1]-l[p+1])+Math.Abs(l[p-n]-l[p+n]);
            double chroma=Math.Abs(b[i]-b[i+1])+Math.Abs(b[i+1]-b[i+2]);
            double energy=Math.Min(edge,130)+chroma*.18+Math.Abs(l[p]-mean)*.22+4;
            sums[x,y]=energy+sums[x-1,y]+sums[x,y-1]-sums[x-1,y-1];
        }
        const int r=11;
        for(int y=r;y<n-r-1;y++) for(int x=r;x<n-r-1;x++)
        {
            double total=sums[x+r,y+r]-sums[x-r,y+r]-sums[x+r,y-r]+sums[x-r,y-r];
            double d=Math.Pow((double)x/n-.5,2)+Math.Pow((double)y/n-.5,2);
            if (total*(1-d)>best) { best=total*(1-d); center=new((double)x/n,(double)y/n); }
        }
        return center;
    }
}

internal static class Framing
{
    // All editing coordinates are relative to the original image; DPI never enters the math.
    public static Rect Box(double sourceRatio, double targetRatio, double zoom, Point center)
    {
        double w=Math.Min(1,targetRatio/sourceRatio)/zoom, h=Math.Min(1,sourceRatio/targetRatio)/zoom;
        return new(Math.Clamp(center.X-w/2,0,1-w), Math.Clamp(center.Y-h/2,0,1-h),w,h);
    }

    public static Point Smart(Focus focus,double src,double target,int index=-1)
    {
        var box=Box(src,target,1,new(.5,.5));
        var pt=focus.Anchor(target/src,1,index);
        if(focus.Heads.Count>0) pt.Y+=box.Height*.15;
        return pt;
    }

    public static Int32Rect Region(BitmapSource bmp, Rect box)=>Region(new Dimensions(bmp.PixelWidth,bmp.PixelHeight),box);
    public static Int32Rect Region(Dimensions size, Rect box)
    {
        int w=size.W,h=size.H;
        int left=Math.Clamp((int)Math.Round(box.Left*w),0,w-1), top=Math.Clamp((int)Math.Round(box.Top*h),0,h-1);
        return new(left,top,Math.Clamp((int)Math.Round(box.Width*w),1,w-left),Math.Clamp((int)Math.Round(box.Height*h),1,h-top));
    }

    // Crop in original pixels before decoding. Preview resolution never limits the saved image.
    public static void ExportFile(string file,Dimensions size,Rect box,bool fit,int width,int height,string destination)
    {
        if(fit)
        {
            double scale=Math.Min((double)width/size.W,(double)height/size.H);
            int side=Math.Max(1,(int)Math.Ceiling(Math.Max(size.W,size.H)*scale));
            Export(Library.Decode(file,size,side),box,true,width,height,destination);
            return;
        }
        var area=Region(size,box);
        var cropped=Library.Decode(file,size,Math.Max(width,height),area);
        Export(cropped,new Rect(0,0,1,1),false,width,height,destination);
    }

    public static void Export(BitmapSource source,Rect box,bool fit,int width,int height,string file)
    {
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
        using(var dc=visual.RenderOpen())
        {
            var canvas=new Rect(0,0,width,height);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(20,21,28)),null,canvas);
            if(fit)
            {
                // Downsample before enlarging for a soft, low-cost backdrop.
                double ratio=(double)source.PixelWidth/source.PixelHeight;
                var bg=new CroppedBitmap(source,Region(source,Box(ratio,(double)width/height,1,new(.5,.5))));
                double k=34.0/Math.Max(bg.PixelWidth,bg.PixelHeight);
                var blur=new TransformedBitmap(bg,new ScaleTransform(k,k));
                dc.PushOpacity(.42);
                dc.DrawImage(blur,canvas);
                dc.Pop();
                double s=Math.Min((double)width/source.PixelWidth,(double)height/source.PixelHeight);
                double w=source.PixelWidth*s,h=source.PixelHeight*s;
                dc.DrawImage(source,new((width-w)/2,(height-h)/2,w,h));
            }
            else if(box==new Rect(0,0,1,1)) dc.DrawImage(source,canvas);
            else dc.DrawImage(new CroppedBitmap(source,Region(source,box)),canvas);
        }
        var rendered=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        rendered.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(rendered));
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var f=File.Create(tmp)) png.Save(f);
            File.Move(tmp,file,true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
}
