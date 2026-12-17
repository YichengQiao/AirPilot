using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Overlay
    {
        // Physical window-relative rectangles only. The original shot, UIA
        // tree, labels, values and model image never belong to this layer.
        Rect[] trailPixels,trailObstacles;
        internal bool IsTrail { get; private set; }
        internal int TrailIndex { get; private set; }

        internal static Overlay Trail(Shot scene,Node[] nodes,int current,int duration)
        {
            var boxes=TrailLayout.Pixels(scene.Width,scene.Height,nodes,current);
            var obstacles=TrailLayout.Obstacles(scene,boxes);
            return new Overlay(Outline(scene),new Step(),"",duration) {
                IsTrail=true,TrailIndex=current,trailPixels=boxes,trailObstacles=obstacles
            };
        }
        internal void PlaceTrail(Node[] nodes,int current)
        {
            PlaceTrail(null,nodes,current);
        }
        internal void PlaceTrail(Shot scene,Node[] nodes,int current)
        {
            if(!IsTrail || (scene!=null && (scene.Target==null ||
                scene.Target.Handle!=shot.Target.Handle || scene.Target.Born!=shot.Target.Born ||
                scene.Target.Pid!=shot.Target.Pid || scene.Left!=shot.Left || scene.Top!=shot.Top ||
                scene.Width!=shot.Width || scene.Height!=shot.Height)))
                throw new InvalidOperationException("The guide window changed.");
            var boxes=TrailLayout.Pixels(shot.Width,shot.Height,nodes,current);
            var obstacles=scene==null?trailObstacles:TrailLayout.Obstacles(scene,boxes);
            if(current==TrailIndex && TrailLayout.Same(boxes,trailPixels) && TrailLayout.Same(obstacles,trailObstacles))return;
            trailPixels=boxes; trailObstacles=obstacles; TrailIndex=current;
            Painted=false;
            InvalidateVisual();
        }

        static Pen TrailPen(Brush color,double width)
        {
            return new Pen(color,width) { LineJoin=PenLineJoin.Round,
                StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round };
        }
        static void TrailArrow(DrawingContext dc,Point[] path,Brush accent)
        {
            if(path.Length<2)return;
            var curve=new StreamGeometry();
            using(var g=curve.Open()) {
                g.BeginFigure(path[0],false,false);
                for(int i=1;i<path.Length-1;i++) {
                    Vector a=path[i-1]-path[i],b=path[i+1]-path[i];
                    double radius=Math.Min(6,Math.Min(a.Length,b.Length)/3);
                    a.Normalize(); b.Normalize();
                    g.LineTo(path[i]+a*radius,true,true);
                    g.QuadraticBezierTo(path[i],path[i]+b*radius,true,true);
                }
                g.LineTo(path[path.Length-1],true,true);
            }
            dc.DrawGeometry(null,TrailPen(Brushes.White,5.4),curve);
            dc.DrawGeometry(null,TrailPen(accent,2.6),curve);
            dc.DrawEllipse(accent,TrailPen(Brushes.White,1.6),path[0],3.3,3.3);
            var tip=path[path.Length-1];
            var back=path[path.Length-2]-tip;
            back.Normalize();
            var cross=new Vector(-back.Y,back.X);
            var head=new StreamGeometry();
            using(var g=head.Open()) {
                g.BeginFigure(tip,true,true);
                g.LineTo(tip+back*9+cross*4.7,true,true);
                g.LineTo(tip+back*7,true,true);
                g.LineTo(tip+back*9-cross*4.7,true,true);
            }
            dc.DrawGeometry(accent,TrailPen(Brushes.White,1.4),head);
        }

        void DrawTrail(DrawingContext dc,DpiScale dpi,double sx,double sy)
        {
            var plan=new TrailLayout(shot.Width*sx,shot.Height*sy,trailPixels,trailObstacles,TrailIndex,sx,sy);
            var accent=Ui.B("#5841DF");
            var soft=Ui.B("#8277C1");
            var quiet=Ui.B("#F4F1FF");
            var type=new Typeface(Ui.Font,FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
            // Keep every target interior transparent, including when two
            // controls share a border and an outer stroke would cross it.
            var cutouts=new GeometryGroup { FillRule=FillRule.Nonzero };
            foreach(var r in plan.Boxes)cutouts.Children.Add(new RectangleGeometry(r));
            dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(RenderSize)),cutouts));
            for(int order=1;order<=plan.Boxes.Length;order++) {
                int i=(TrailIndex+order)%plan.Boxes.Length;
                bool active=i==TrailIndex;
                var outline=plan.Boxes[i];
                outline.Inflate(3,3);
                double radius=Math.Min(9,Math.Min(outline.Width,outline.Height)/3);
                dc.DrawRoundedRectangle(null,TrailPen(Brushes.White,active?5.6:4),outline,radius,radius);
                dc.DrawRoundedRectangle(null,TrailPen(active?accent:soft,active?3:1.6),outline,radius,radius);
            }
            TrailArrow(dc,plan.Arrow,accent);
            for(int i=0;i<plan.Badges.Length;i++) {
                var slot=plan.Badges[i];
                if(slot.IsEmpty)continue;
                bool active=i==TrailIndex;
                string number=(i+1).ToString(CultureInfo.InvariantCulture);
                if(active && slot.Width>=21)
                    number+=(slot.Width>=46?" / ":"/")+plan.Boxes.Length.ToString(CultureInfo.InvariantCulture);
                double fontSize=active && slot.Width==21?10.5:slot.Width<20?11:slot.Width==30?12:13;
                var text=new FormattedText(number,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                    type,fontSize,active?Brushes.White:Ui.B("#4C418B"),dpi.PixelsPerDip);
                var center=new Point(slot.X+slot.Width/2,slot.Y+slot.Height/2);
                var target=plan.Boxes[i];
                var tip=new Point(Math.Max(target.Left,Math.Min(target.Right,center.X)),
                    Math.Max(target.Top,Math.Min(target.Bottom,center.Y)));
                Vector toward=tip-center;
                toward.Normalize();
                tip-=toward*3;
                dc.DrawLine(TrailPen(Brushes.White,5),center,tip);
                dc.DrawLine(TrailPen(active?accent:soft,2.4),center,tip);
                double r=slot.Height/2;
                dc.DrawRoundedRectangle(active?accent:quiet,TrailPen(Brushes.White,4),slot,r,r);
                dc.DrawRoundedRectangle(null,TrailPen(active?accent:soft,1.3),slot,r,r);
                dc.DrawText(text,new Point(center.X-text.Width/2,center.Y-text.Height/2));
            }
            dc.Pop();
        }
    }

    // All layout below is independent of an HWND. Inputs are physical pixels,
    // output is local WPF coordinates. Never add the virtual desktop origin.
    internal sealed class TrailLayout
    {
        internal readonly Rect[] Boxes,Badges;
        internal readonly Point[] Arrow;
        readonly Rect safe;
        readonly List<Rect> blocked=new List<Rect>();
        readonly int current;
        internal static bool Same(Rect[] a,Rect[] b)
        {
            if(a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;
            return true;
        }
        internal static Rect[] Pixels(int width,int height,Node[] nodes,int current)
        {
            if(nodes==null || nodes.Length<2 || nodes.Length>6 || current<0 || current>=nodes.Length)
                throw new ArgumentException("A guide requires two to six targets and a current step.");
            var result=new Rect[nodes.Length];
            for(int i=0;i<nodes.Length;i++) {
                var n=nodes[i];
                if(n==null || n.X<0 || n.Y<0 || n.W<=0 || n.H<=0 ||
                    (long)n.X+n.W>width || (long)n.Y+n.H>height)
                    throw new ArgumentException("Target outside the guide window.");
                result[i]=new Rect(n.X,n.Y,n.W,n.H);
                for(int j=0;j<i;j++)if(result[i]==result[j])
                    throw new ArgumentException("Two targets occupy the same rectangle.");
            }
            return result;
        }
        internal static Rect[] Obstacles(Shot scene,Rect[] boxes)
        {
            var avoid=new List<Rect>();
            foreach(var n in scene.Nodes) {
                if(n==null || n.W<=0 || n.H<=0)continue;
                switch(n.Role) {
                    case "text": case "button": case "field": case "combobox": case "checkbox":
                    case "radio": case "link": case "tabitem": case "menuitem": case "image":
                    case "listitem": case "treeitem": case "spinner": case "slider": break;
                    default: continue;
                }
                var r=new Rect(n.X,n.Y,n.W,n.H);
                if(Array.IndexOf(boxes,r)>=0)continue;
                // A child caption already sits inside a transparent cutout.
                // Do not let its extra padding close off the outside gutter.
                if(n.Role=="text" && Array.Exists(boxes,box=>box.Contains(r)))continue;
                avoid.Add(r);
            }
            return avoid.ToArray();
        }
        static Rect Local(Rect r,double sx,double sy)
        {
            return new Rect(r.Left*sx,r.Top*sy,r.Width*sx,r.Height*sy);
        }
        internal TrailLayout(double width,double height,Rect[] pixels,Rect[] other,int index,double sx,double sy)
        {
            safe=new Rect(3,3,Math.Max(0,width-6),Math.Max(0,height-6));
            current=index;
            Boxes=Array.ConvertAll(pixels,r=>Local(r,sx,sy));
            Badges=new Rect[Boxes.Length];
            foreach(var r in Boxes)blocked.Add(Rect.Inflate(r,5.5,5.5));
            foreach(var r in other)blocked.Add(Rect.Inflate(Local(r,sx,sy),4.5,4.5));
            for(int j=0;j<Boxes.Length;j++) {
                int i=(current+j)%Boxes.Length;
                Badges[i]=PlaceBadge(i);
            }
            Arrow=current+1<Boxes.Length?Route():new Point[0];
        }

        bool Clear(Rect rect,int except=-1)
        {
            for(int i=0;i<blocked.Count;i++)if(i!=except && rect.IntersectsWith(blocked[i]))return false;
            return true;
        }
        Rect PlaceBadge(int index)
        {
            Rect r=Boxes[index];
            double midX=r.Left+r.Width/2,midY=r.Top+r.Height/2;
            foreach(int width in index==current?new[]{50,30,21,17}:new[]{22,18,16})
            // Shorten the leader before shrinking the number. The compact
            // slot still leaves 2 DIP clear of the control after its white rim.
            foreach(double gap in new[]{10.0,width>=22?6.0:4.0}) {
                double h=width==50?26:Math.Min(24,width);
                // At a tight edge the incoming arrow and number often share
                // one side. Leave the nearer end free for the arrowhead.
                double sideY=midY;
                if(index==current+1 && gap<10 && r.Height>=h+12) {
                    if(Boxes[current].Bottom<r.Top)sideY=r.Bottom-h/2;
                    if(Boxes[current].Top>r.Bottom)sideY=r.Top+h/2;
                }
                foreach(var center in new[]{
                    new Point(r.Left-gap-width/2.0,sideY),new Point(r.Right+gap+width/2.0,sideY),
                    new Point(Math.Max(midX,r.Right-width/2.0),r.Top-gap-h/2),
                    new Point(Math.Min(midX,r.Left+width/2.0),r.Top-gap-h/2),
                    new Point(Math.Max(midX,r.Right-width/2.0),r.Bottom+gap+h/2),
                    new Point(Math.Min(midX,r.Left+width/2.0),r.Bottom+gap+h/2),
                    new Point(midX,r.Top-gap-h/2),new Point(midX,r.Bottom+gap+h/2)}) {
                    var slot=new Rect(center.X-width/2.0,center.Y-h/2,width,h);
                    if(!safe.Contains(slot))continue;
                    var reserved=slot;
                    reserved.Union(new Point(Math.Max(r.Left,Math.Min(r.Right,center.X)),
                        Math.Max(r.Top,Math.Min(r.Bottom,center.Y))));
                    reserved.Inflate(3,3);
                    if(!Clear(reserved,index))continue;
                    blocked.Add(reserved);
                    return slot;
                }
            }
            // An unavailable label slot must not cover the application's text.
            return Rect.Empty;
        }

        struct Port
        {
            internal Point Point;
            internal Vector Normal;
            internal Port(double x,double y,int nx,int ny)
            {
                Point=new Point(x,y);Normal=new Vector(nx,ny);
            }
        }
        static List<Port> Ports(Rect r,Rect other)
        {
            var result=new List<Port>();
            double left=Math.Max(r.Left,other.Left),right=Math.Min(r.Right,other.Right);
            double top=Math.Max(r.Top,other.Top),bottom=Math.Min(r.Bottom,other.Bottom);
            if(right-left>10) {
                result.Add(new Port((left+right)/2,r.Top-8,0,-1));
                result.Add(new Port((left+right)/2,r.Bottom+8,0,1));
            }
            if(bottom-top>10) {
                result.Add(new Port(r.Left-8,(top+bottom)/2,-1,0));
                result.Add(new Port(r.Right+8,(top+bottom)/2,1,0));
            }
            foreach(double f in new[]{.5,.22,.78}) {
                if(f==.5 || r.Width>55) {
                    result.Add(new Port(r.Left+r.Width*f,r.Top-8,0,-1));
                    result.Add(new Port(r.Left+r.Width*f,r.Bottom+8,0,1));
                }
                if(f==.5 || r.Height>=32) {
                    result.Add(new Port(r.Left-8,r.Top+r.Height*f,-1,0));
                    result.Add(new Port(r.Right+8,r.Top+r.Height*f,1,0));
                }
            }
            return result;
        }

        // A port must be closer to its own frame than to any other frame.
        // Test the whole arrowhead as well as its centerline.
        bool Available(Port port,int owner,bool destination)
        {
            Point point=port.Point;
            for(int i=0;i<Boxes.Length;i++) {
                if(i!=owner && Rect.Inflate(Boxes[i],8,8).Contains(point))return false;
            }
            var axis=port.Normal;
            var across=new Vector(-axis.Y,axis.X);
            var end=destination ? new Rect(point-across*5,point+axis*10+across*5) :
                new Rect(point.X-4,point.Y-4,8,8);
            return safe.Contains(end) && Clear(end,owner);
        }
        Point[] best=new Point[0];
        double cost=double.MaxValue;
        void Consider(Port start,Port end,params Point[] route)
        {
            int last=route.Length-1;
            if(Vector.Multiply(route[1]-route[0],start.Normal)<6 ||
                Vector.Multiply(route[last-1]-route[last],end.Normal)<12)return;
            double length=14*(last-1);
            for(int i=0;i<=last;i++) {
                if(!safe.Contains(route[i]))return;
                if(i==0)continue;
                var segment=new Rect(route[i-1],route[i]);
                length+=segment.Width+segment.Height;
                if(length>=cost || segment.Width+segment.Height<6 || !Clear(segment))return;
            }
            cost=length;
            best=route;
        }
        Point[] Route()
        {
            var a=Boxes[current];
            var b=Boxes[current+1];
            var from=Ports(a,b);var to=Ports(b,a);
            from.RemoveAll(p=>!Available(p,current,false));
            to.RemoveAll(p=>!Available(p,current+1,true));
            // Also try lanes beyond any unrelated visible content between the
            // two boxes, without enumerating a route per UIA node.
            var span=Rect.Union(a,b);
            var outside=span;
            foreach(var r in blocked)if(r.IntersectsWith(span))outside.Union(r);
            foreach(var start in from)foreach(var end in to) {
                var p=start.Point;var q=end.Point;
                if(p.X==q.X || p.Y==q.Y)Consider(start,end,p,q);
                bool horizontal=start.Normal.X!=0;
                if(horizontal!=(end.Normal.X!=0)) {
                    Consider(start,end,p,horizontal?new Point(q.X,p.Y):new Point(p.X,q.Y),q);
                    continue;
                }
                double u=horizontal?p.X:p.Y,v=horizontal?q.X:q.Y;
                var candidates=new List<double>{(u+v)/2,u-16,u+16,v-16,v+16};
                candidates.Add((horizontal?outside.Left:outside.Top)-12);
                candidates.Add((horizontal?outside.Right:outside.Bottom)+12);
                // Try both sides of intervening targets. A blocked route has
                // no arrow, never a shortcut through a different control.
                foreach(var box in Boxes) {
                    candidates.Add((horizontal?box.Left:box.Top)-16);
                    candidates.Add((horizontal?box.Right:box.Bottom)+16);
                }
                foreach(double lane in candidates) {
                    if(horizontal)Consider(start,end,p,new Point(lane,p.Y),new Point(lane,q.Y),q);
                    else Consider(start,end,p,new Point(p.X,lane),new Point(q.X,lane),q);
                }
            }
            return best;
        }
    }
}
