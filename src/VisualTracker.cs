using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AirPilot
{
    // Translation only, for an already authorized image annotation. Never use a
    // match as evidence of an input target. No frame replaces the first template.
    internal sealed class VisualTracker
    {
        struct Pixel
        {
            internal int Offset,Color;
        }
        struct Edge
        {
            internal int Offset,Axis,NearA,NearB,FarA,FarB,Contrast,Strength;
            internal int MinX,MinY,MaxX,MaxY;
        }
        readonly Size size,box;
        readonly Pixel[] grid;
        readonly Edge[] edges,gates;
        readonly int radius;

        // Reject oversized JPEGs before asking GDI+ to allocate a bitmap.
        // This path consumes only the JPEGs produced by the local cropper.
        static bool Dimensions(byte[] b,out Size size)
        {
            size=Size.Empty;
            if(b==null || b.Length<12 || b.Length>16*1024*1024 || b[0]!=255 || b[1]!=216 ||
                b[b.Length-2]!=255 || b[b.Length-1]!=217)return false;
            int i=2;
            while(i+4<b.Length && b[i++]==255) {
                while(i<b.Length && b[i]==255)i++;
                if(i+3>b.Length)return false;
                int marker=b[i++],length=b[i]*256+b[i+1];
                if(length<2 || length>b.Length-i || marker==218)return false;
                if(marker==192 || marker==193 || marker==194) {
                    if(length<11 || b[i+2]!=8)return false;
                    int w=b[i+5]*256+b[i+6],h=b[i+3]*256+b[i+4];
                    if(w<1 || h<1 || w>4096 || h>4096 || w*h>4000000)return false;
                    size=new Size(w,h);
                    return true;
                }
                i+=length;
            }
            return false;
        }

        static int[] Decode(byte[] jpeg,Size expected,CancellationToken stop)
        {
            try {
                using(var stream=new MemoryStream(jpeg,false))
                using(var image=new Bitmap(stream)) {
                    if(image.Size!=expected || image.RawFormat.Guid!=ImageFormat.Jpeg.Guid)return null;
                    stop.ThrowIfCancellationRequested();
                    int w=expected.Width,h=expected.Height;
                    var data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                    try {
                        var rgb=new int[w*h];
                        for(int y=0;y<h;y++)
                            Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),rgb,y*w,w);
                        return rgb;
                    } finally { image.UnlockBits(data); }
                }
            } catch(ArgumentException) { return null; }
            catch(ExternalException) { return null; }
            catch(OutOfMemoryException) { return null; } // GDI+ can report invalid data this way.
        }

        internal static VisualTracker Create(byte[] jpeg,Rectangle initial)
        {
            return Create(jpeg,initial,CancellationToken.None);
        }
        internal static VisualTracker Create(byte[] jpeg,Rectangle initial,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Size size;
            if(!Dimensions(jpeg,out size) || initial.X<0 || initial.Y<0 || initial.Width<16 || initial.Height<16 ||
                initial.X>size.Width-initial.Width || initial.Y>size.Height-initial.Height)return null;
            var frame=Decode(jpeg,size,stop);
            if(frame==null)return null;
            try {
                stop.ThrowIfCancellationRequested();
                var tracker=new VisualTracker(frame,size,initial,stop);
                Rectangle first;
                return tracker.Search(frame,out first,stop) && first==initial?tracker:null;
            } finally { Array.Clear(frame,0,frame.Length); }
        }

        internal bool Locate(byte[] jpeg,out Rectangle found)
        {
            return Locate(jpeg,out found,CancellationToken.None);
        }
        internal bool Locate(byte[] jpeg,out Rectangle found,CancellationToken stop)
        {
            found=Rectangle.Empty;
            stop.ThrowIfCancellationRequested();
            Size current;
            if(!Dimensions(jpeg,out current) || current!=size)return false;
            var frame=Decode(jpeg,size,stop);
            if(frame==null)return false;
            try { return Search(frame,out found,stop); }
            finally { Array.Clear(frame,0,frame.Length); }
        }

        static int Difference(int a,int b)
        {
            return Math.Abs((a&255)-(b&255))+Math.Abs(((a>>8)&255)-((b>>8)&255))+
                Math.Abs(((a>>16)&255)-((b>>16)&255));
        }

        // Take one strong transition per spatial bin. The outer pair tolerates
        // JPEG phase differences, the inner pair detects shifts of the contour.
        // A small margin allows for a model box slightly inside the object.
        VisualTracker(int[] frame,Size size,Rectangle r,CancellationToken stop)
        {
            this.size=size;
            box=r.Size;
            int origin=r.Top*size.Width+r.Left;
            int side=Math.Min(r.Width,r.Height);
            radius=Math.Min(12,Math.Max(3,side/16));
            var region=r;
            region.Inflate(Math.Min(20,side/9),Math.Min(20,side/9));
            region.Intersect(new Rectangle(0,0,size.Width,size.Height));
            const int bins=14;
            var peaks=new Edge[bins*bins];
            int stride=Math.Max(1,side/320);
            for(int y=region.Top;y<region.Bottom;y++) {
                stop.ThrowIfCancellationRequested();
                int row=(y-region.Top)*bins/region.Height*bins;
                // Do not stride across both axes at once. On a large, sharp
                // rectangle that can skip every transition on the perimeter.
                int step=(y-region.Top)%stride==0?1:stride;
                for(int x=region.Left;x<region.Right;x+=step) {
                    int bin=row+(x-region.Left)*bins/region.Width;
                    int p=y*size.Width+x;
                    for(int dir=0;dir<2;dir++) {
                        int dx=dir==0?radius:0,dy=dir==0?0:radius;
                        if(x<dx || x+dx>=size.Width || y<dy || y+dy>=size.Height)continue;
                        int axis=dir==0?1:size.Width;
                        int near=Difference(frame[p-axis],frame[p+axis]);
                        if(near<68)continue;
                        int delta=radius*axis,far=Difference(frame[p-delta],frame[p+delta]);
                        if(far<115 || near+far<=peaks[bin].Strength)continue;
                        peaks[bin]=new Edge { Offset=p-origin,Axis=axis,Strength=near+far,Contrast=far,
                            NearA=frame[p-axis],NearB=frame[p+axis],FarA=frame[p-delta],FarB=frame[p+delta],
                            MinX=x-r.X-dx,MaxX=x-r.X+dx,MinY=y-r.Y-dy,MaxY=y-r.Y+dy };
                    }
                }
            }
            var samples=new List<Pixel>();
            int nx=Math.Min(48,r.Width),ny=Math.Min(48,r.Height);
            for(int j=0;j<ny;j++)for(int i=0;i<nx;i++) {
                int offset=(2*j+1)*r.Height/(2*ny)*size.Width+(2*i+1)*r.Width/(2*nx);
                samples.Add(new Pixel { Offset=offset,Color=frame[origin+offset] });
            }
            grid=samples.ToArray();
            var list=new List<Edge>();
            int minX=bins,minY=bins,maxX=0,maxY=0;
            for(int i=0;i<peaks.Length;i++)if(peaks[i].Strength>0) {
                list.Add(peaks[i]);
                minX=Math.Min(minX,i%bins); maxX=Math.Max(maxX,i%bins);
                minY=Math.Min(minY,i/bins); maxY=Math.Max(maxY,i/bins);
            }
            // A featureless region or one straight boundary cannot anchor both axes.
            edges=maxX-minX<5 || maxY-minY<5?new Edge[0]:list.ToArray();
            gates=new Edge[Math.Min(12,edges.Length)];
            for(int i=0;i<gates.Length;i++)gates[i]=edges[i*edges.Length/gates.Length];
        }

        // Cheap full-image scan. Require agreement of spatially distributed
        // pairs before spending time on an entire patch. No motion prior.
        bool Candidate(int[] rgb,int start,int x,int y)
        {
            int count=gates.Length,miss=0,seen=0;
            for(int i=0;i<count;i++) {
                if(x+gates[i].MinX<0 || x+gates[i].MaxX>=size.Width ||
                    y+gates[i].MinY<0 || y+gates[i].MaxY>=size.Height)continue;
                seen++;
                int p=start+gates[i].Offset,d=gates[i].Axis*radius;
                int a=rgb[p-d],b=rgb[p+d];
                // A flat pair costs at least the full original contrast.
                if((a==b || Difference(a,gates[i].FarA)+Difference(b,gates[i].FarB)>
                    Math.Min(180,gates[i].Contrast*2/3)) && ++miss>count/4)return false;
            }
            return seen>=count/2 && miss*4<=seen;
        }

        // Keep a wider uncertainty test for plausible duplicates than for the
        // winning match. A slightly recolored or partially hidden twin is unsafe.
        bool Plausible(int[] rgb,int start,int x,int y,out int score)
        {
            score=int.MaxValue;
            int far=0,fine=0,contrast=0,near=0,seen=0,displaced=0;
            foreach(var e in edges) {
                if(x+e.MinX<0 || x+e.MaxX>=size.Width || y+e.MinY<0 || y+e.MaxY>=size.Height)continue;
                int p=start+e.Offset,d=e.Axis*radius;
                int broad=Difference(rgb[p-d],e.FarA)+Difference(rgb[p+d],e.FarB);
                int detail=Difference(rgb[p-e.Axis],e.NearA)+Difference(rgb[p+e.Axis],e.NearB);
                if(detail>Math.Max(115,(e.Strength-e.Contrast)*4/5))displaced++;
                far+=broad; fine+=detail; contrast+=e.Contrast; near+=e.Strength-e.Contrast; seen++;
            }
            if(seen*2<edges.Length || far*2>contrast)return false;
            int error=0,outliers=0;
            foreach(var p in grid) {
                int d=Difference(rgb[start+p.Offset],p.Color);
                error+=Math.Min(d,255);
                if(d>105 && ++outliers*100>grid.Length*14)return false;
            }
            if(error>grid.Length*75)return false;
            // With fractional DPI translation the nearest integer shifts every
            // antialiased edge a little. Resizing displaces entire edge segments.
            if(error<=grid.Length*40 && outliers*100<=grid.Length*5 &&
                fine*100<=near*50 && displaced*100<=seen*10 && far*100<=contrast*22)
                score=error*100/grid.Length+fine*1000/near+far*1000/contrast;
            return true;
        }

        bool Search(int[] rgb,out Rectangle found,CancellationToken stop)
        {
            found=Rectangle.Empty;
            stop.ThrowIfCancellationRequested();
            if(edges.Length<8)return false;
            int best=int.MaxValue,candidates=0,minX=size.Width,minY=size.Height,maxX=0,maxY=0;
            int neighborhood=Math.Max(6,Math.Min(box.Width,box.Height)/6);
            var result=Rectangle.Empty;
            for(int y=0;y<=size.Height-box.Height;y++) {
                stop.ThrowIfCancellationRequested();
                int row=y*size.Width;
                for(int x=0;x<=size.Width-box.Width;x++) {
                    if(!Candidate(rgb,row+x,x,y))continue;
                    // Stop on repetitive or excessively costly input.
                    if(++candidates>4096)return false;
                    int score;
                    if(!Plausible(rgb,row+x,x,y,out score))continue;
                    minX=Math.Min(minX,x); maxX=Math.Max(maxX,x);
                    minY=Math.Min(minY,y); maxY=Math.Max(maxY,y);
                    if(maxX-minX>neighborhood || maxY-minY>neighborhood)return false;
                    if(score<best) {
                        best=score;
                        result=new Rectangle(x,y,box.Width,box.Height);
                    }
                }
            }
            stop.ThrowIfCancellationRequested();
            found=result;
            return best!=int.MaxValue;
        }
    }
}
