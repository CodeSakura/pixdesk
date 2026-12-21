using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PixDesk;

internal readonly partial record struct Expansion(Dimensions Source,int W,int H,int X,int Y)
{
    public bool Vertical=>H>Source.H;
    public double Added=>1-(double)Source.W*Source.H/((long)W*H);
    public Int32Rect Center=>new(X,Y,Source.W,Source.H);
    // Share of the final canvas that has to be painted. Informational: any ratio is allowed.
    internal static double Coverage(Dimensions d,Display screen)
    {
        long a=(long)d.W*screen.H,b=(long)d.H*screen.W;
        return 1-(double)Math.Min(a,b)/Math.Max(a,b);
    }
    public static string? Unavailable(Dimensions d,Display screen)
    {
        if(Math.Round(d.H*screen.Ratio)<=d.W && Math.Round(d.W/screen.Ratio)<=d.H)
            return "原图已符合屏幕比例，无需扩图。";
        return null;
    }
    public static Expansion Plan(Dimensions d,Display screen,double anchor)
    {
        if(Unavailable(d,screen) is {} message)throw new InvalidOperationException(message);
        int w=Math.Max(d.W,(int)Math.Round(d.H*screen.Ratio));
        int h=Math.Max(d.H,(int)Math.Round(d.W/screen.Ratio));
        if(w>65535 || h>65535 || (long)w*h>64_000_000)
            throw new InvalidOperationException("扩图画布超过 6400 万像素或单边 65535 像素，请换用较小的图片。");
        anchor=Math.Clamp(anchor,0,1);
        return new(d,w,h,(int)Math.Round((w-d.W)*anchor),(int)Math.Round((h-d.H)*anchor));
    }
    // Diffusion may place a frame at the outermost pixels. Generate a disposable
    // margin on the extended sides only, then sample the requested canvas inside it.
    const int Margin=64;
    int PadStart=>(Vertical?Y:X)>0?Margin:0;
    int PadEnd=>(Vertical?Y+Source.H<H:X+Source.W<W)?Margin:0;
    Dimensions ModelSize
    {
        get
        {
            double k=Math.Min(1408.0/Math.Max(W,H),Math.Sqrt(960.0*960/W/H));
            return new(Math.Max(256,(int)Math.Round(W*k/8)*8),Math.Max(256,(int)Math.Round(H*k/8)*8));
        }
    }
    Dimensions Padded=>Vertical?new(ModelSize.W,ModelSize.H+PadStart+PadEnd):new(ModelSize.W+PadStart+PadEnd,ModelSize.H);
    static void Png(BitmapSource image,string name,System.Collections.ObjectModel.ReadOnlyCollection<ColorContext>? profile=null)
    {
        using var f=File.Create(name);
        var png=new PngBitmapEncoder();
        png.Frames.Add(profile==null?BitmapFrame.Create(image):BitmapFrame.Create(image,null,null,profile));
        png.Save(f);
    }
    public void Prepare(string file,string dir,bool narrow=false)
    {
        var m=Padded;
        int start=Vertical?Y:X, original=Vertical?Source.H:Source.W;
        int total=Vertical?H:W, axis=Vertical?ModelSize.H:ModelSize.W;
        int a=PadStart+(int)Math.Round(start*(double)axis/total);
        int b=PadStart+(int)Math.Round((start+original)*(double)axis/total);
        if(b-a<64)throw new InvalidOperationException("原图与屏幕比例相差过大，无法可靠扩图。");
        var data=Library.Decode(file,Source,Math.Max(m.W,m.H));
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
        using(var dc=visual.RenderOpen())
        {
            // Seed the diffusion latents with local colors instead of a flat gray band.
            // A slightly stretched reflection is only an input to denoising.
            var bounds=Vertical?new Rect(0,a,m.W,b-a):new Rect(a,0,b-a,m.H);
            foreach(int edge in new[]{a,b})
            {
                if(edge<=0 || edge>=axis+PadStart+PadEnd)continue;
                double scale=narrow?-6:-2;
                dc.PushTransform(Vertical?new ScaleTransform(1,scale,0,edge):new ScaleTransform(scale,1,edge,0));
                dc.DrawImage(data,bounds);
                dc.Pop();
            }
            dc.DrawImage(data,bounds);
        }
        var canvas=new RenderTargetBitmap(m.W,m.H,96,96,PixelFormats.Pbgra32);
        canvas.Render(visual);
        Png(canvas,Path.Combine(dir,"canvas.png"));
        // A small overlap gives the model context at the seam. It is discarded on composition.
        int overlap=Math.Min(16,(b-a)/8);
        if(start>0)a+=overlap;
        if(start+original<total)b-=overlap;
        byte[] mask=new byte[m.W*m.H];
        for(int y=0;y<m.H;y++)for(int x=0;x<m.W;x++)
        {
            int t=Vertical?y:x;
            if(t<a || t>=b)mask[y*m.W+x]=255;
        }
        Png(BitmapSource.Create(m.W,m.H,96,96,PixelFormats.Gray8,null,mask,m.W),Path.Combine(dir,"mask.png"));
    }

    // Read unpremultiplied samples without applying a display color transform.
    static BitmapSource Raw(Stream stream,out BitmapFrame frame)
    {
        frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
        if(frame.Format.BitsPerPixel>32 || frame.Format==PixelFormats.Gray16 || frame.Format==PixelFormats.Bgr101010)
            throw new InvalidOperationException("暂不支持高位深原图，避免降低原图精度。");
        return frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
    }
    static byte[] ReadBlock(BitmapSource image,Int32Rect rect,byte[]? output,int stride,int offset,CancellationToken token)
    {
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int bytes=rect.Width*4;
        byte[] buf=new byte[bytes*32];
        for(int i=0;i<rect.Height;i+=32)
        {
            token.ThrowIfCancellationRequested();
            int lines=Math.Min(32,rect.Height-i);
            image.CopyPixels(new Int32Rect(rect.X,rect.Y+i,rect.Width,lines),buf,bytes,0);
            sha.AppendData(buf,0,lines*bytes);
            if(output!=null)
                for(int j=0;j<lines;j++)Buffer.BlockCopy(buf,j*bytes,output,offset+(i+j)*stride,bytes);
        }
        return sha.GetHashAndReset();
    }

    public void Composite(string file,string prediction,string destination,CancellationToken token,List<Tile>? tiles=null)
    {
        using var input=File.OpenRead(file);
        var source=Raw(input,out var frame);
        if(Source!=new Dimensions(source.PixelWidth,source.PixelHeight))throw new IOException("原图尺寸已改变。");
        if(frame.Format==PixelFormats.Cmyk32)throw new InvalidOperationException("暂不支持 CMYK 原图。");
        var profile=frame.ColorContexts;
        if(profile is not {Count:>0} || !HasRgbProfile(profile[0]))profile=null;
        BitmapSource LoadArea(string path,Int32Rect area,int w,int h)
        {
            BitmapSource image=new CroppedBitmap(Library.Load(path),area);
            if(profile!=null)image=new ColorConvertedBitmap(image,new ColorContext(PixelFormats.Bgr24),profile[0],PixelFormats.Bgra32);
            image=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
            if(area.Width==w && area.Height==h)return image;
            return new TransformedBitmap(image,new ScaleTransform((double)w/area.Width,(double)h/area.Height));
        }
        int stride=W*4;
        var pixels=new byte[stride*H];
        if(tiles==null)
        {
            var m=ModelSize;
            if(Library.SizeOf(prediction)!=Padded)throw new InvalidDataException("模型返回的画布尺寸异常。");
            LoadArea(prediction,new Int32Rect(Vertical?0:PadStart,Vertical?PadStart:0,m.W,m.H),W,H).CopyPixels(pixels,stride,0);
        }
        else
        {
            foreach(var tile in tiles)
            {
                token.ThrowIfCancellationRequested();
                var path=Path.Combine(prediction,tile.Id+"-out.png");
                if(Library.SizeOf(path)!=(Vertical?new Dimensions(tile.Length,tile.Depth):new Dimensions(tile.Depth,tile.Length)))
                    throw new InvalidDataException("局部补画尺寸异常。");
                CopyBand(pixels,tile,LoadArea(path,tile.Read,tile.Target.Width,tile.Target.Height));
            }
        }
        token.ThrowIfCancellationRequested();
        byte[] expected=ReadBlock(source,new Int32Rect(0,0,Source.W,Source.H),pixels,stride,Y*stride+X*4,token);
        BlendOutside(pixels);
        token.ThrowIfCancellationRequested();
        var output=BitmapSource.Create(W,H,96,96,PixelFormats.Bgra32,null,pixels,stride);
        Png(output,destination,profile);
        using var check=File.OpenRead(destination);
        var actual=ReadBlock(Raw(check,out _),Center,null,0,0,token);
        if(!actual.AsSpan().SequenceEqual(expected))throw new IOException("原图区像素校验失败，已拒绝此结果。");
    }

    static bool HasRgbProfile(ColorContext profile)
    {
        using var stream=profile.OpenProfileStream();
        Span<byte> header=stackalloc byte[20];
        stream.ReadExactly(header);
        return header[16..].SequenceEqual("RGB "u8);
    }

    // Fade color discontinuities away from the join, never into the original.
    void BlendOutside(byte[] pixels)
    {
        int along=Vertical?W:H, step=Vertical?W*4:4, cross=Vertical?4:W*4;
        int begin=Vertical?Y:X, end=begin+(Vertical?Source.H:Source.W);
        int radius=Math.Clamp(along/140,8,28);
        void Edge(int row,int count,int dir)
        {
            if(count<=0)return;
            int fade=Math.Min(count,radius);
            // Spread low frequency color differences; decay fine detail at the
            // boundary, so a single source pixel cannot leave a long streak.
            var residual=new double[along*3];
            var next=new double[along*3];
            for(int t=0;t<along;t++)
            {
                int p=row*step+t*cross;
                if(pixels[p+3]!=255)continue;
                for(int c=0;c<3;c++)
                    residual[3*t+c]=pixels[p+c]-pixels[p+c+dir*step];
            }
            for(int j=0;j<fade;j++)
            {
                double k=Math.Pow(1-j/(double)radius,2);
                for(int t=0;t<along;t++)
                for(int c=0;c<3;c++)
                {
                    int a=t*3+c, i=(row+dir*(j+1))*step+t*cross+c;
                    pixels[i]=(byte)Math.Clamp((int)Math.Round(pixels[i]+residual[a]*k),0,255);
                    next[a]=(residual[t>0?a-3:a]+2*residual[a]+residual[t+1<along?a+3:a])*.25;
                }
                (residual,next)=(next,residual);
            }
        }
        Edge(begin,begin,-1);
        Edge(end-1,(Vertical?H:W)-end,1);
    }
}

internal enum ExpansionModel { Illustrious, Sdxl }

internal static class Inference
{
    internal static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PixDesk","Outpaint");
    static string Python=>Path.Combine(Root,"env","Scripts","python.exe");
    static string Model=>Path.Combine(Root,"model");
    static string IllustriousFile=>Path.Combine(Root,"illustrious","Illustrious-XL-v2.0.safetensors");
    static string ChoiceFile=>Path.Combine(Library.Data,"outpaint-model.txt");
    internal static bool HasIllustrious=>new FileInfo(IllustriousFile) is {Exists:true,Length:6938040674L};
    internal static ExpansionModel Choice
    {
        get=>Engine==nameof(ExpansionModel.Sdxl)?ExpansionModel.Sdxl:HasIllustrious?ExpansionModel.Illustrious:ExpansionModel.Sdxl;
        set=>Engine=value.ToString();
    }
    // The stored engine: a local model name or a cloud model id. Unknown values fall back
    // to the best installed local model so an old file cannot leave the window unset.
    internal static string Engine
    {
        get
        {
            try
            {
                if(File.Exists(ChoiceFile) && File.ReadAllText(ChoiceFile).Trim() is {Length:>0} stored)return stored;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            return HasIllustrious?nameof(ExpansionModel.Illustrious):nameof(ExpansionModel.Sdxl);
        }
        set=>Storage.Write(ChoiceFile,value);
    }
    internal static bool Installed=>File.Exists(Python) && File.Exists(Path.Combine(Model,"unet","diffusion_pytorch_model.fp16.safetensors"));
    internal static async Task Run(string dir,ExpansionModel engine,bool subject,string hint,IProgress<int> progress,CancellationToken ct,List<Expansion.Tile>? tiles=null,string? prompt=null)
    {
        if(!Installed)throw new InvalidOperationException("本地扩图模型未安装完整，请检查 PixDesk 的 Outpaint 目录。");
        if(engine==ExpansionModel.Illustrious && !HasIllustrious)
            throw new InvalidOperationException("Illustrious XL 权重缺失或不完整，请重新安装或选择 SDXL。");
        string? checkpoint=engine==ExpansionModel.Illustrious?IllustriousFile:null;
        using var worker=new StreamReader(Library.Resource("inference.py"));
        var start=new ProcessStartInfo(Python)
        {
            WorkingDirectory=dir, CreateNoWindow=true, UseShellExecute=false, RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false)
        };
        start.ArgumentList.Add("-I");start.ArgumentList.Add("-u");start.ArgumentList.Add("-c");start.ArgumentList.Add(worker.ReadToEnd());
        using var p=new Process {StartInfo=start};
        p.OutputDataReceived+=(_,e)=>{if(int.TryParse(e.Data,out var value)) progress.Report(value);};
        ct.ThrowIfCancellationRequested();
        p.Start();
        using var kill=ct.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}});
        var error=p.StandardError.ReadToEndAsync();
        p.BeginOutputReadLine();
        try
        {
            var hints=hint.Split('|',2,StringSplitOptions.TrimEntries);
            var regions=tiles?.Select(t=>new{id=t.Id,hint=hints[t.First || hints.Length==1?0:1]});
            await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new {model=Model,checkpoint,subject,hint=tiles==null?hint:"",prompt=prompt??"",tiles=regions}));
            p.StandardInput.Close();
            await p.WaitForExitAsync();
        }
        finally
        {
            if(!p.HasExited) {p.Kill(true);await p.WaitForExitAsync();}
        }
        ct.ThrowIfCancellationRequested();
        string log=await error;
        if(p.ExitCode!=0)
        {
            if(log.Contains("NO_CUDA"))throw new InvalidOperationException("未检测到可用的 NVIDIA CUDA 显卡。");
            if(log.Contains("CUDA_MEMORY") || log.Contains("out of memory",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("显存不足，请关闭占用显卡的其他程序后重试。");
            string detail=log.Split('\n',StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()??"";
            throw new InvalidOperationException("扩图未完成 · "+detail[..Math.Min(130,detail.Length)]);
        }
    }
}
