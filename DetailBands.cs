using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PixDesk;

internal readonly partial record struct Expansion
{
    // Only the two missing strips need inference. Keep the native scale where possible.
    internal record Tile(string Id,bool First,Int32Rect Target,Int32Rect Read,int Depth,int Length,int Bleed,int Overlap);
    internal List<Tile> Tiles()
    {
        var tiles=new List<Tile>();
        int along=Vertical?W:H, across=Vertical?H:W;
        int before=Vertical?Y:X, after=across-before-(Vertical?Source.H:Source.W);
        const int depth=704, margin=96;
        double scale=Math.Min(1,Math.Min(6144.0/along,320.0/Math.Max(1,Math.Max(before,after))));
        int length=Math.Clamp((int)Math.Round(along*scale/8)*8,768,1536);
        int span=Math.Min(along,(int)Math.Round(length/scale));
        int count=1+(int)Math.Ceiling((along-span)/(span*.88));
        foreach(bool first in new[]{true,false})
        {
            int border=first?before:after;
            if(border<=0)continue;
            int size=Math.Clamp((int)Math.Round(border*scale),1,320);
            int from=first?margin:depth-margin-size, start=first?0:across-border;
            var read=Vertical?new Int32Rect(0,from,length,size):new Int32Rect(from,0,size,length);
            int prevEnd=0;
            for(int i=0;i<count;i++)
            {
                int pos=count==1?0:(int)Math.Round((double)(along-span)*i/(count-1));
                var dest=Vertical?new Int32Rect(pos,start,span,border):new Int32Rect(start,pos,border,span);
                tiles.Add(new($"edge{tiles.Count}",first,dest,read,depth,length,margin+size,prevEnd-pos));
                prevEnd=pos+span;
            }
        }
        return tiles;
    }

    // Estimate the direction of strong lines entering the seam. Search on a narrow
    // slice of known pixels; a few isolated texture edges should not steer the fill.
    double Slope(BitmapSource src,int seam,Tile tile)
    {
        const int depth=42;
        int span=tile.Length;
        var strip=Vertical?new Int32Rect(0,tile.First?seam:seam-depth,span,depth)
                          :new Int32Rect(tile.First?seam:seam-depth,0,depth,span);
        byte[] lum=new byte[span*depth];
        new FormatConvertedBitmap(src,PixelFormats.Gray8,null,0).CopyPixels(strip,lum,strip.Width,0);
        bool vertical=Vertical;
        int Value(int s,int d)
        {
            int n=tile.First?d:depth-1-d;
            return lum[vertical?n*span+s:s*depth+n];
        }
        double best=0,slope=0,average=0;
        for(int n=-30;n<=30;n++)
        {
            double r=n*.02, score=0;
            for(int s=30;s<span-30;s++)
            {
                if(Math.Abs(Value(s-2,0)-Value(s+2,0))<28)continue;
                int sum=0;
                for(int d=1;d<depth;d+=2)
                {
                    int y=s+(int)Math.Round(d*r);
                    sum+=Value(y+2,d)-Value(y-2,d);
                }
                double g=Math.Max(0,Math.Abs(sum)/21.0-25);
                score+=g*g;
            }
            if(score>best){best=score;slope=r;}
            average+=score/61;
        }
        if(best<4500 || best<average*2.2)return 0;
        return tile.First?slope:-slope;
    }

    internal void PrepareDetail(string file,string dir,List<Tile> tiles,CancellationToken token,bool narrow=false)
    {
        var input=Library.Decode(file,Source,Math.Min(10000,Math.Max(Source.W,Source.H)));
        foreach(var t in tiles)
        {
            token.ThrowIfCancellationRequested();
            int a=Vertical?t.Target.X:t.Target.Y, span=Vertical?t.Target.Width:t.Target.Height;
            int width=Vertical?t.Length:t.Depth,height=Vertical?t.Depth:t.Length;
            int seam=t.First?t.Bleed:t.Depth-t.Bleed;
            double k=(double)t.Length/span, size=k*(Vertical?Source.H:Source.W);
            double pos=t.First?seam:seam-size;
            var box=Vertical?new Rect(-a*k,pos,W*k,size):new Rect(pos,-a*k,size,H*k);
            var reference=new DrawingVisual();
            using(var dc=reference.RenderOpen())dc.DrawImage(input,box);
            var original=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            original.Render(reference);
            double slope=Slope(original,seam,t);
            var v=new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(v,BitmapScalingMode.HighQuality);
            using(var dc=v.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Gray,null,new Rect(0,0,width,height));
                // Four-channel models can reproduce subjects reflected deep in the guide.
                double stretch=narrow?Math.Max(5.0,t.Bleed/32.0):1.5, offset=1+stretch;
                var matrix=Vertical?new Matrix(1,0,-offset*slope,-stretch,offset*slope*seam,offset*seam)
                                   :new Matrix(-stretch,-offset*slope,0,1,offset*seam,offset*slope*seam);
                dc.PushTransform(new MatrixTransform(matrix));
                dc.DrawImage(input,box);dc.Pop();
                dc.DrawImage(input,box);
            }
            var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            target.Render(v);
            Png(target,Path.Combine(dir,t.Id+".png"));
            var mask=new byte[width*height];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)
            {
                int q=Vertical?y:x;
                if(t.First?q<seam+8:q>=seam-8)mask[y*width+x]=255;
            }
            Png(BitmapSource.Create(width,height,96,96,PixelFormats.Gray8,null,mask,width),Path.Combine(dir,t.Id+"-mask.png"));
        }
    }

    void CopyBand(byte[] pixels,Tile tile,BitmapSource image)
    {
        var rect=tile.Target;
        int stride=rect.Width*4;
        var data=new byte[stride*rect.Height];
        image.CopyPixels(data,stride,0);
        RestoreLineContrast(data,rect.Width,rect.Height);
        int overlap=tile.Overlap;
        int across=Vertical?rect.Height:rect.Width;
        int origin=(rect.Y*W+rect.X)*4;
        int step=Vertical?4:W*4, localStep=Vertical?4:stride;
        int normal=Vertical?W*4:4, localNormal=Vertical?stride:4;
        // Join neighboring predictions where their pixels agree most. A long
        // crossfade would double straight lines or cut through a fingertip.
        int cut=0,fade=Math.Min(16,overlap/6);
        if(overlap>0)
        {
            double best=double.MaxValue;
            for(int p=overlap/6;p<overlap-overlap/6;p+=3)
            {
                double error=0;
                for(int j=-fade;j<=fade;j+=3)
                for(int n=0;n<across;n+=3)
                {
                    int i=origin+(p+j)*step+n*normal,k=(p+j)*localStep+n*localNormal;
                    for(int c=0;c<3;c++)error+=Math.Abs(pixels[i+c]-data[k+c]);
                }
                if(error<best){best=error;cut=p;}
            }
        }
        for(int s=Math.Max(0,cut-fade);s<(Vertical?rect.Width:rect.Height);s++)
        {
            double k=fade==0?1:Math.Min(1,(double)(s-cut+fade)/(2*fade));
            for(int n=0;n<across;n++)
            {
                int dest=origin+s*step+n*normal,src=s*localStep+n*localNormal;
                for(int c=0;c<4;c++)pixels[dest+c]=(byte)Math.Round(pixels[dest+c]*(1-k)+data[src+c]*k);
            }
        }
    }

    // Recover contrast lost to the VAE, confined to generated samples. Limit
    // the correction to local extrema so it cannot add bright edge halos.
    internal static void RestoreLineContrast(byte[] data,int width,int height)
    {
        var source=(byte[])data.Clone();
        int row=width*4;
        for(int y=1;y<height-1;y++)
        for(int x=1;x<width-1;x++)
        for(int c=0;c<3;c++)
        {
            int i=y*row+x*4+c, mid=source[i];
            int a=source[i-row],b=source[i+row],d=source[i-4],e=source[i+4];
            double residual=mid-(a+b+d+e)*.25;
            if(Math.Abs(residual)<2)continue;
            int low=Math.Min(mid,Math.Min(Math.Min(a,b),Math.Min(d,e)));
            int high=Math.Max(mid,Math.Max(Math.Max(a,b),Math.Max(d,e)));
            data[i]=(byte)Math.Clamp(mid+(int)Math.Clamp(Math.Round(residual*.65),-8,8),low,high);
        }
    }
}
