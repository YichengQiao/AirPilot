using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;

namespace AirPilot
{
    static class VisualTrackerTests
    {
        static int checks,failures;
        static readonly ImageCodecInfo Encoder=ImageCodecInfo.GetImageEncoders().Single(e=>e.FormatID==ImageFormat.Jpeg.Guid);
        static void Check(bool ok,string reason)
        {
            checks++;
            if(!ok) { failures++; Console.WriteLine("FAIL "+reason); }
        }
        static byte[] Image(Action<Graphics> draw,int quality=75,int width=550,int height=350)
        {
            using(var bitmap=new Bitmap(width,height,PixelFormat.Format32bppRgb))
            using(var g=Graphics.FromImage(bitmap))
            using(var bytes=new MemoryStream())
            using(var settings=new EncoderParameters(1)) {
                g.Clear(Color.White);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                draw(g);
                settings.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)quality);
                bitmap.Save(bytes,Encoder,settings);
                return bytes.ToArray();
            }
        }
        static void Triangle(Graphics g,int x,int y,int side=225,Brush ink=null)
        {
            g.FillPolygon(ink??Brushes.Green,new[] {new Point(x+side/2,y),new Point(x,y+side),new Point(x+side,y+side)});
        }
        static byte[] Lab(int tx,int ty,int cx,int cy,int quality=75)
        {
            return Image(g=>{
                g.FillEllipse(Brushes.RoyalBlue,cx,cy,190,190);
                Triangle(g,tx,ty);
            },quality);
        }
        static byte[] Canvas(int tx,int ty,int cx,int cy)
        {
            using(var canvas=new Bitmap(220,140))
            using(var g=Graphics.FromImage(canvas)) {
                g.Clear(Color.White);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                Triangle(g,tx,ty,90);
                g.FillEllipse(Brushes.RoyalBlue,cx,cy,76,76);
                return Image(output=>{
                    output.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    output.DrawImage(canvas,new Rectangle(0,0,550,350),0,0,220,140,GraphicsUnit.Pixel);
                });
            }
        }
        static void Pattern(Graphics g,int x,int y)
        {
            var random=new Random(777);
            g.FillRectangle(Brushes.Navy,x,y,110,76);
            for(int i=0;i<70;i++) {
                Brush b=new[]{Brushes.Violet,Brushes.Yellow,Brushes.LightCyan,Brushes.Indigo}[random.Next(4)];
                g.FillRectangle(b,x+random.Next(99),y+random.Next(64),random.Next(2,12),random.Next(3,12));
            }
        }
        static void Match(VisualTracker tracker,byte[] image,Rectangle expected,string reason,int tolerance=1)
        {
            var found=Rectangle.Empty;
            bool ok=tracker!=null && tracker.Locate(image,out found);
            Check(ok && found.Size==expected.Size && Math.Abs(found.X-expected.X)<=tolerance &&
                Math.Abs(found.Y-expected.Y)<=tolerance,reason+" expected "+expected+" found "+found);
        }
        static void Reject(VisualTracker tracker,byte[] image,string reason)
        {
            Rectangle found;
            Check(tracker!=null && !tracker.Locate(image,out found) && found==Rectangle.Empty,reason);
        }
        static void Timing(VisualTracker tracker,byte[] img,int count,string name)
        {
            if(tracker==null)return;
            Rectangle found;
            var watch=Stopwatch.StartNew();
            for(int i=0;i<count;i++) {
                if(!tracker.Locate(img,out found)) {Check(false,name+" timing match");return;}
            }
            Console.WriteLine("{0} mean {1:0.0} ms over {2} frames, including JPEG decode and uniqueness scan",
                name,watch.Elapsed.TotalMilliseconds/count,count);
        }
        static void Shapes()
        {
            var first=Lab(288,50,30,80);
            var shifted=Lab(14,96,324,81,83);
            var a=VisualTracker.Create(first,new Rectangle(288,50,225,225));
            var b=VisualTracker.Create(first,new Rectangle(30,80,190,190));
            Check(a!=null && b!=null,"lab initialization");
            Match(a,first,new Rectangle(288,50,225,225),"initial frame",0);
            Match(a,shifted,new Rectangle(14,96,225,225),"horizontal swap, both objects moved");
            Match(b,shifted,new Rectangle(324,81,190,190),"second object moved");
            var loose=VisualTracker.Create(first,new Rectangle(293,43,214,240));
            Match(loose,shifted,new Rectangle(19,89,214,240),"inexact initial box");
            for(int i=0;i<15;i++) {
                int x=3+(i*199)%315,y=(i*37)%119;
                var next=Image(g=>Triangle(g,x,y),65+i*2);
                Match(a,next,new Rectangle(x,y,225,225),"unchanged template "+i);
            }
            Match(a,first,new Rectangle(288,50,225,225),"no drift on return",0);
            Reject(a,Image(g=>g.FillEllipse(Brushes.RoyalBlue,104,80,190,190)),"missing triangle");
            Reject(a,Image(g=>g.FillEllipse(Brushes.Green,88,57,225,225)),"wrong shape");
            Reject(a,Image(g=>Triangle(g,88,57,225,Brushes.RoyalBlue)),"wrong color");
            Reject(a,Image(g=>{Triangle(g,8,80);Triangle(g,310,30);}),"two equally plausible triangles");
            Reject(a,Image(g=>{Triangle(g,18,60);Triangle(g,277,30,225,Brushes.ForestGreen);}),"near duplicate color");
            Reject(a,Image(g=>{Triangle(g,18,60);Triangle(g,277,30,218);}),"near duplicate size");
            Reject(a,Image(g=>{Triangle(g,55,45);g.FillRectangle(Brushes.White,116,151,95,83);}),"center occlusion");
            Reject(a,Image(g=>{Triangle(g,55,45);g.FillRectangle(Brushes.Crimson,145,44,92,230);}),"stripe occlusion");
            Reject(a,Image(g=>Triangle(g,55,45,205)),"smaller shape");
            Reject(a,Image(g=>Triangle(g,55,45,238)),"larger shape");
            Reject(a,Image(g=>Triangle(g,55,45,218)),"3 percent resize");
            Reject(b,Image(g=>g.FillEllipse(Brushes.RoyalBlue,12,40,185,185)),"3 percent circle resize");
            Reject(a,Image(g=>Triangle(g,55,45),75,551,350),"resized canvas");
            var twins=Image(g=>{Triangle(g,8,80);Triangle(g,310,30);});
            Check(VisualTracker.Create(twins,new Rectangle(8,80,225,225))==null,"ambiguous first frame");
            var canvas=Canvas(115,20,12,32);
            var interpolated=VisualTracker.Create(canvas,new Rectangle(291,45,219,232));
            Match(interpolated,Canvas(12,37,128,5),new Rectangle(34,88,219,232),"250 percent canvas, half pixel shift");
            Match(interpolated,Canvas(117,12,28,61),new Rectangle(296,25,219,232),"250 percent canvas, moving neighbor");
            var small=Image(g=>Triangle(g,115,20,90),75,220,140);
            var mini=VisualTracker.Create(small,new Rectangle(115,20,90,90));
            Match(mini,Image(g=>Triangle(g,7,35,90),75,220,140),new Rectangle(7,35,90,90),"100 percent canvas");
            Reject(mini,Image(g=>{Triangle(g,3,20,90); Triangle(g,121,31,90);},75,220,140),"small twins");
            Match(a,Image(g=>Triangle(g,0,0)),new Rectangle(0,0,225,225),"top left boundary");
            Match(a,Image(g=>Triangle(g,325,125)),new Rectangle(325,125,225,225),"bottom right boundary");
            Reject(a,Image(g=>Triangle(g,390,154)),"clipped shape");
            Timing(a,shifted,12,"550x350");
        }
        static void Texture()
        {
            var first=Image(g=>Pattern(g,40,61));
            var tracker=VisualTracker.Create(first,new Rectangle(40,61,110,76));
            Check(tracker!=null,"textured initialization");
            for(int i=0;i<8;i++)
                Match(tracker,Image(g=>Pattern(g,233+i,80+7*i),70+i*3),new Rectangle(233+i,80+7*i,110,76),
                    "texture at JPEG phase "+i);
            Reject(tracker,Image(g=>{Pattern(g,5,8);Pattern(g,406,230);}),"two textured patches");
            Reject(tracker,Image(g=>{Pattern(g,205,80);g.FillRectangle(Brushes.Black,228,80,60,64);}),"hidden texture");
            var plain=Image(g=>g.FillRectangle(Brushes.DarkOrange,80,36,80,105));
            var block=VisualTracker.Create(plain,new Rectangle(80,36,80,105));
            Match(block,Image(g=>g.FillRectangle(Brushes.DarkOrange,440,160,80,105)),new Rectangle(440,160,80,105),
                "flat fill with informative perimeter");
            var large=Image(g=>Pattern(g,57,212),75,2000,2000);
            var distant=VisualTracker.Create(large,new Rectangle(57,212,110,76));
            var moved=Image(g=>Pattern(g,1820,1823),80,2000,2000);
            Match(distant,moved,new Rectangle(1820,1823,110,76),"4M pixel translation");
            Timing(distant,moved,3,"2000x2000");
            bool canceled=false;
            using(var source=new CancellationTokenSource()) {
                source.CancelAfter(2);
                try { Rectangle unused; distant.Locate(moved,out unused,source.Token); }
                catch(OperationCanceledException) { canceled=true; }
            }
            Check(canceled,"mid-frame cancellation");
            var wide=Image(g=>g.FillRectangle(Brushes.Firebrick,20,120,1427,1371),75,1600,1600);
            var broad=VisualTracker.Create(wide,new Rectangle(20,120,1427,1371));
            Match(broad,Image(g=>g.FillRectangle(Brushes.Firebrick,93,16,1427,1371),75,1600,1600),
                new Rectangle(93,16,1427,1371),"large rectangle boundary");
            var repetitive=Image(g=>{
                for(int y=0;y<350;y+=16)for(int x=0;x<550;x+=16)
                    g.FillRectangle(Brushes.Black,x,y,8,8);
            });
            Check(VisualTracker.Create(repetitive,new Rectangle(32,32,128,96))==null,"periodic texture");
        }
        static void Invalid()
        {
            var box=new Rectangle(43,54,110,76);
            var image=Image(g=>Pattern(g,43,54));
            var tracker=VisualTracker.Create(image,box);
            foreach(var bytes in new[] {null,new byte[0],new byte[]{255,216,255,217},
                image.Take(image.Length/2).ToArray(),new byte[1024],Image(g=>{}),
                Image(g=>g.Clear(Color.Gold)),Image(g=>g.FillRectangle(Brushes.Black,0,0,100,350)),
                Image(g=>Pattern(g,43,54),75,4097,180),Image(g=>Pattern(g,43,54),75,2001,2000)}) {
                Check(VisualTracker.Create(bytes,box)==null,"invalid, uniform or uninformative frame");
                Reject(tracker,bytes,"invalid or missing image");
            }
            foreach(var bad in new[]{Rectangle.Empty,new Rectangle(-1,10,100,100),new Rectangle(1,1,8,8),
                new Rectangle(500,170,100,100),new Rectangle(1,1,int.MaxValue,100),new Rectangle(1,1,-5,100)})
                Check(VisualTracker.Create(image,bad)==null,"invalid template geometry "+bad);
            var stop=new CancellationToken(true);
            bool create=false,locate=false;
            try { VisualTracker.Create(image,box,stop); } catch(OperationCanceledException) { create=true; }
            try { Rectangle unused;tracker.Locate(image,out unused,stop); } catch(OperationCanceledException) { locate=true; }
            Check(create && locate,"pre-cancellation");
        }
        static int Main()
        {
            Shapes(); Texture(); Invalid();
            Console.WriteLine("{0} checks, {1} failures",checks,failures);
            return failures==0?0:1;
        }
    }
}
