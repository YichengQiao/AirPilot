// Build illustrations and a deterministic storyboard from the desktop test's
// window renders. This program does not capture the user's desktop.
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;
using System.Globalization;
using AirPilot;
using Path = System.IO.Path;

internal static class Showcase
{
    const int W=1140,H=746;
    static string folder;
    static string lang;
    static bool zh;
    static Brush B(string hex) { return Ui.B(hex); }
    static void Text(DrawingContext d, string text, int x, int y, double size, string color, bool bold=false, string font=null)
    {
        var face = new Typeface(font==null ? Ui.Font : new FontFamily(font), FontStyles.Normal,
            bold?FontWeights.SemiBold:FontWeights.Normal, FontStretches.Normal);
        var ft=new FormattedText(text,CultureInfo.InvariantCulture, FlowDirection.LeftToRight,face,size,B(color),1);
        d.DrawText(ft,new Point(x,y));
    }
    static RenderTargetBitmap Render(int width,int height, Action<DrawingContext> action)
    {
        var vis=new DrawingVisual();
        using(var dc=vis.RenderOpen()) {
            RenderOptions.SetBitmapScalingMode(vis,BitmapScalingMode.HighQuality);
            action(dc);
        }
        var img=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        img.Render(vis);return img;
    }
    static void Png(BitmapSource img, string file)
    {
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(img));
        using(var stream=File.Create(file)) encoder.Save(stream);
    }
    static BitmapImage Asset(string filename)
    {
        var file=Path.Combine(folder,filename);
        if(!File.Exists(file))throw new FileNotFoundException(file);
        return new BitmapImage(new Uri(file));
    }
    static void Stars(DrawingContext dc,int count,int width,int height)
    {
        var rng=new Random(708);
        for(int i=0;i<count;i++) {
            int x=rng.Next(width),y=rng.Next(height);
            double size=.25+rng.NextDouble()*1.05;
            dc.DrawEllipse(B(i%4==1?"#D2FFFFFF":"#80DAE7FF"),null,new Point(x,y),size,size);
            if(i%45==0) {
                var pen=new Pen(B("#D3D1FBFF"),1);
                dc.DrawLine(pen,new Point(x-4,y),new Point(x+4,y));
                dc.DrawLine(pen,new Point(x,y-4),new Point(x,y+4));
            }
        }
    }
    static void Hills(DrawingContext dc,string path,Brush fill)
    { dc.DrawGeometry(fill,null,Geometry.Parse(path)); }
    static void Banner()
    {
        Png(Render(1536,442,dc=>{
            dc.PushClip(new RectangleGeometry(new Rect(0,0,1536,442),33,33));
            var sky=Ui.Gradient("#141936","#625DAD",70);
            dc.DrawRectangle(sky,null,new Rect(0,0,1536,442));
            dc.DrawEllipse(new RadialGradientBrush(Ui.C("#FFFEBF99"),Ui.C("#00F188C7")),null,new Point(1280,370),790,390);
            Stars(dc,335,1536,310);
            dc.DrawEllipse(Ui.Gradient("#FFFBE9","#FFC1A2",90),null,new Point(1310,313),76,76);
            Hills(dc,"M0,300 115,268 198,300 378,295 486,318 613,281 661,269 750,306 790,304 892,332 935,306 1037,278 1096,296 1171,305 1287,339 1320,320 1358,318 1478,244 1536,225 1536,442 0,442 Z",Ui.Gradient("#6F70BA","#BD8EAB",20));
            Hills(dc,"M0,340 160,324 267,359 414,342 485,307 572,327 631,354 758,371 861,336 909,332 971,304 1022,309 1097,330 1154,351 1228,340 1341,363 1438,311 1507,296 1536,284 1536,442 0,442 Z",Ui.Gradient("#44477D","#7769A3",10));
            Hills(dc,"M0,360 125,342 202,357 267,336 353,349 443,324 567,370 681,383 730,360 884,395 978,375 1113,383 1227,401 1364,373 1431,335 1493,331 1536,305 1536,442 0,442 Z",Ui.Gradient("#2F345E","#474477",0));
            Hills(dc,"M0,336 132,360 272,395 355,375 468,406 504,396 663,421 776,400 836,409 1004,427 1190,410 1310,407 1421,364 1536,342 1536,442 0,442 Z",B("#222747"));
            dc.DrawRectangle(Ui.Gradient("#EE101528","#00131732",0),null,new Rect(0,0,1120,442));
            var trail = new Pen(B("#DBF4F5FF"),3.5) { DashStyle = new DashStyle(new double[]{4,5},0),
                DashCap=PenLineCap.Round };
            dc.DrawGeometry(null,trail,Geometry.Parse("M 719,324 C 858,232 943,335 915,213 C 887,152 807,254 918,257 C 988,259 1056,209 1110,167"));
            dc.PushTransform(new RotateTransform(14,1163,115));
            dc.DrawImage(Ui.Logo(150).Source,new Rect(1085,40,166,166));dc.Pop();
            dc.DrawImage(Ui.Logo(62).Source,new Rect(85,78,48,48));
            Text(dc,"W I N D O W S     /     O P E N   S O U R C E",148,91,20,"#C7EDEA",true);
            Text(dc,"AirPilot",72,106,142,"#FFFFFF",true,"Segoe UI Variable Display, Segoe UI");
            Text(dc,zh?"说出下一步，亲眼看它完成。":"Say the next step. Watch it happen.",87,300,zh?37:36,"#E9E8FF");
            dc.Pop();
        }),"docs/media/airpilot-"+lang+".png");
    }
    static void Shadow(DrawingContext dc,Rect rect,double radius)
    {
        for(int i=12;i>0;i--) {
            var b=rect; b.Inflate(i,i);b.Y+=4;
            dc.DrawRoundedRectangle(B("#08030413"),null,b,radius+i,radius+i);
        }
    }
    static Rect Place(DrawingContext dc,ImageSource img,double x,double y,double width,double height,int radius)
    {
        var rect=new Rect(x,y,width,height); Shadow(dc,rect,radius);
        dc.PushClip(new RectangleGeometry(rect,radius,radius));dc.DrawImage(img,rect);dc.Pop();
        return rect;
    }
    static RenderTargetBitmap Compose(string key,string caption,int index,int count)
    {
        var ui=Asset(key+".png"); var note=Asset(key+"-app.jpg");
        bool hasOverlay=File.Exists(Path.Combine(folder,key+"-overlay.png"));
        return Render(W,H,dc=>{
            dc.DrawRectangle(Ui.Gradient("#242647","#141627",52),null,new Rect(0,0,W,H));
            dc.DrawEllipse(new RadialGradientBrush(Ui.C("#81544EA2"),Ui.C("#00363663")),null,new Point(0,H),950,950);
            dc.DrawEllipse(new RadialGradientBrush(Ui.C("#6646748D"),Ui.C("#0013153D")),null,new Point(W,0),630,760);
            Stars(dc,105,W,H);
            dc.DrawImage(Ui.Logo(34).Source,new Rect(53,33,36,36));
            Text(dc,"AirPilot",100,30,28,"#FEFEFF",true);
            Text(dc,"/",222,33,25,"#9393BA");
            Text(dc,caption,251,34,23,"#E1DFFB",true);
            Text(dc,zh?"本地演示    /    0"+index:"ON DEVICE    /    0"+index,898,39,17,"#94ECDF",true,"Cascadia Mono, Consolas");
            var r=Place(dc,note,52,113,514,574,13);
            if(hasOverlay) dc.DrawImage(Asset(key+"-overlay.png"),r);
            Place(dc,ui,622,91,465,605,24);
            double stride=1040.0/count;
            for(int i=0;i<count;i++)
                dc.DrawRoundedRectangle(B(i<index?"#91F5DA":"#584F7B"),null,new Rect(53+i*stride,719,stride-9,4),2,2);
        });
    }
    static void Story(bool walkthrough)
    {
        string[] keys={"ready","preview","review","result","notes","guide","approve-save","saved"};
        string[] captions=zh?new[]{"在练习窗口输入指令","预览将要更改的控件","确认本次写入","读回并核对标题","改写标题，补充备注","指引模式标出保存按钮","切回后台模式，确认保存","在便笺中查看保存结果"}:
            new[]{"Give a command","Preview the target","Approve one change","Read the title back","Revise the title and add a note","Point to Save in Guide","Approve Save in Background","Check the result in the note"};
        if(walkthrough) {
            keys=new[]{"walkthrough-plan","walkthrough-mid","walkthrough-save"};
            captions=zh?new[]{"按屏幕上的编号填写标题","标题匹配后，指引移到备注","核对完成后，由你决定是否保存"}:
                new[]{"Enter the title yourself","The guide moves to Notes","You decide whether to save"};
        }
        string frames=Path.GetFullPath((walkthrough?".build/walkthrough-":".build/movie-")+lang);
        Directory.CreateDirectory(frames);
        var gif=new GifBitmapEncoder();
        for(int i=0;i<keys.Length;i++){
            var image=Compose(keys[i],captions[i],i+1,keys.Length);
            var meta=new BitmapMetadata("gif");
            meta.SetQuery("/grctlext/Delay",(ushort)(i==2?230:180));
            meta.SetQuery("/grctlext/Disposal",(byte)1);
            gif.Frames.Add(BitmapFrame.Create(image,null,meta,null));
            string file=Path.Combine(frames,"scene-"+i+".png");
            Png(image,file);
            if(!walkthrough)for(int j=0;j<8;j++) File.Copy(file,Path.Combine(frames,"f"+(i*8+j).ToString("000")+".png"),true);
        }
        using(var ms=new MemoryStream()){
            gif.Save(ms); var bytes=ms.ToArray();
            int header=13+((bytes[10]&128)!=0?3*(2<<(bytes[10]&7)):0);
            // Windows Imaging Component can drop metadata on quantization.
            // Allocate 2 seconds in the graphic control extension of every slide.
            int count=0;
            for(int i=header;i+8<bytes.Length;i++) {
                if(bytes[i]==33 && bytes[i+1]==249 && bytes[i+2]==4 && bytes[i+7]==0 && bytes[i+8]==44) {
                    bytes[i+4]=200;bytes[i+5]=0;count++;
                }
            }
            if(count!=keys.Length)throw new InvalidDataException("Unexpected GIF structure");
            byte[] loop={33,255,11,78,69,84,83,67,65,80,69,50,46,48,3,1,0,0,0};
            using(var file=File.Create((walkthrough?"docs/media/walkthrough-":"docs/media/demo-")+lang+".gif")){
                file.Write(bytes,0,header);file.Write(loop,0,loop.Length);file.Write(bytes,header,bytes.Length-header);
            }
        }
    }
    [STAThread]
    public static void Main(string[] args)
    {
        bool walkthrough=Array.IndexOf(args,"--walkthrough")>=0;
        Directory.CreateDirectory("docs/media");
        foreach(string current in new[]{"zh","en"}) {
            lang=current;zh=lang=="zh";folder=Path.GetFullPath(".build/shots-"+lang);
            if(!walkthrough)Banner();
            Story(walkthrough);
        }
    }
}
