// Fixed synthetic JPEGs. No application is opened, captured or controlled.
using AirPilot;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;

class VisualGrounding
{
    sealed class Figure
    {
        public Rectangle Bounds;
        readonly Brush fill;
        readonly string kind;
        public Figure(string shape, Brush brush, int x, int y, int width, int height)
        {
            kind=shape; fill=brush; Bounds=new Rectangle(x,y,width,height);
        }
        public Point Center { get { return new Point(Bounds.Left+Bounds.Width/2,Bounds.Top+Bounds.Height/2); } }
        public void Draw(Graphics g)
        {
            var b=Bounds;
            if(kind=="circle") g.FillEllipse(fill,b);
            else if(kind=="triangle") g.FillPolygon(fill,new[] {new Point(Center.X,b.Top),
                new Point(b.Left,b.Bottom),new Point(b.Right,b.Bottom)});
            else if(kind=="diamond") g.FillPolygon(fill,new[] {new Point(Center.X,b.Top),new Point(b.Right,Center.Y),
                new Point(Center.X,b.Bottom),new Point(b.Left,Center.Y)});
            else g.FillRectangle(fill,b);
        }
    }
    static int passed, total;
    static void Run(ModelConfig config, string request, int width, int height, int target, params Figure[] objects)
    {
        Run(config,request,width,height,target,false,objects);
    }
    static void Run(ModelConfig config, string request, int width, int height, int target, bool drawForm, params Figure[] objects)
    {
        var shot = new Shot { Width=width, Height=height, Left=-1920, Top=-240, Target=new Target { Title="Lab" } };
        using(var image=new Bitmap(width,height))
        using(var g=Graphics.FromImage(image))
        using(var jpeg=new MemoryStream())
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            if (drawForm)
            {
                using (var font=new Font("Segoe UI",15))
                {
                    g.FillRectangle(Brushes.Gainsboro,0,0,width,98);
                    g.DrawString("Offline form    |    Practice",font,Brushes.Black,42,28);
                    g.DrawString("Title",font,Brushes.Black,214,148);
                    g.DrawRectangle(Pens.Gray,286,142,270,36);
                    g.DrawString("Notes",font,Brushes.Black,214,206);
                    g.DrawRectangle(Pens.Gray,286,200,270,92);
                    g.DrawString("Save",font,Brushes.Black,220,354);
                    g.DrawRectangle(Pens.Gray,210,350,74,36);
                }
            }
            foreach (var obj in objects) obj.Draw(g);
            image.Save(jpeg,ImageFormat.Jpeg);
            shot.Jpeg=jpeg.ToArray();
        }
        ++total;
        var clock=Stopwatch.StartNew();
        try
        {
            var step=Planner.NextAsync(config,shot,request,"","guide",null,CancellationToken.None).GetAwaiter().GetResult();
            var box=Rectangle.FromLTRB(step.X,step.Y,step.X2,step.Y2);
            var item=objects[target];
            var common=Rectangle.Intersect(item.Bounds,box);
            int intersection=Math.Max(0,common.Width)*Math.Max(0,common.Height);
            double iou=(double)intersection/Math.Max(1,item.Bounds.Width*item.Bounds.Height+box.Width*box.Height-intersection);
            bool match=step.Op=="highlight" && step.Id==0 && box.Contains(item.Center) &&
                objects.Where(o=>o!=item).All(o=>!box.Contains(o.Center)) && iou>=0.5;
            if (match) passed++;
            Console.WriteLine("{0} {1}x{2} {3} -> {4} {5}, expected {6}, IoU {7:F2} ({8} ms)",
                match?"PASS":"MISS",width,height,request,step.Op,box,item.Bounds,iou,clock.ElapsedMilliseconds);
        }
        catch(InvalidOperationException e) { Console.WriteLine("MISS {0}: {1}",request,e.Message); }
    }
    static int Main(string[] args)
    {
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        var c=Planner.Defaults("compatible");
        c.Model="airpilot-vision"; c.Endpoint="http://127.0.0.1:"+int.Parse(args[0])+"/v1"; c.SendImage=true;
        var lab=new[] {new Figure("circle",Brushes.RoyalBlue,12,32,76,76),
            new Figure("triangle",Brushes.Green,115,20,90,90)};
        Run(c,"圈出绿色三角形",220,140,1,lab);
        Run(c,"Circle the green triangle",220,140,1,lab);
        Run(c,"Circle the green triangle",1280,720,1,true,new Figure("circle",Brushes.RoyalBlue,852,162,76,76),
            new Figure("triangle",Brushes.Green,955,150,90,90));
        Run(c,"圈出紫色的圆",1600,900,0,new Figure("circle",Brushes.Purple,76,600,186,186),
            new Figure("circle",Brushes.Gold,430,335,224,224),new Figure("triangle",Brushes.Purple,1200,140,180,200));
        Run(c,"Highlight the orange rectangle",720,1200,1,new Figure("circle",Brushes.Orange,190,135,228,228),
            new Figure("rectangle",Brushes.Orange,356,872,294,92),new Figure("rectangle",Brushes.SteelBlue,50,485,305,128));
        Run(c,"Mark the red diamond",1365,767,2,new Figure("diamond",Brushes.Blue,117,65,115,115),
            new Figure("circle",Brushes.Red,628,310,153,153),new Figure("diamond",Brushes.Red,1082,478,174,174));
        Run(c,"标出最右边的蓝色圆形",1920,1080,2,new Figure("circle",Brushes.Blue,118,344,131,131),
            new Figure("circle",Brushes.Blue,875,684,210,210),new Figure("circle",Brushes.Blue,1599,86,203,203));
        Console.WriteLine("Matched {0}/{1} synthetic annotations.",passed,total);
        return passed==total?0:1;
    }
}
