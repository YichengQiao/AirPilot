using System;
using System.Reflection;
using System.Windows;
using System.Windows.Media;

namespace AirPilot
{
#if AIRPILOT_TRAIL_LAYOUT_TESTS
    static class Desktop
    {
        public static void GuideOverlay(IntPtr hwnd,bool on) { throw new Exception("No desktop"); }
        public static bool Bounds(Target t,out int x,out int y,out int w,out int h) { throw new Exception("No desktop"); }
    }
    static class Ui
    {
        public static FontFamily Font { get { throw new Exception("No fonts"); } }
        public static SolidColorBrush B(string color) { throw new Exception("No brushes"); }
    }
#endif

    static class TrailLayoutTests
    {
        static int checks,failures;
        static void Check(bool ok,string reason)
        {
            checks++;
            if(!ok) { failures++; if(failures<12)Console.WriteLine("FAIL "+reason); }
        }
        static double Distance(Point p,Rect box)
        {
            return (p-new Point(Math.Max(box.Left,Math.Min(box.Right,p.X)),
                Math.Max(box.Top,Math.Min(box.Bottom,p.Y)))).Length;
        }
        static void Validate(TrailLayout plan,int index,double w,double h,Rect[] avoids,bool labels,bool arrow)
        {
            var frame=new Rect(0,0,w,h);
            for(int i=0;i<plan.Badges.Length;i++) {
                Rect tag=plan.Badges[i];
                if(labels)Check(!tag.IsEmpty,"missing number "+i+" for step "+index);
                if(tag.IsEmpty)continue;
                Check(frame.Contains(Rect.Inflate(tag,2,2)),"number outside window");
                for(int j=0;j<plan.Badges.Length;j++) {
                    Check(!Rect.Inflate(tag,2,2).IntersectsWith(plan.Boxes[j]),"number obstructs a target");
                    if(i!=j && !plan.Badges[j].IsEmpty)Check(!tag.IntersectsWith(plan.Badges[j]),"two numbers collide");
                }
                foreach(var other in avoids)Check(!Rect.Inflate(tag,2,2).IntersectsWith(other),"number obscures an unrelated label");
            }
            var line=plan.Arrow;
            if(index+1==plan.Boxes.Length)Check(line.Length==0,"final step points to another control");
            else if(arrow)Check(line.Length>=2,"missing safe arrow at "+index);
            if(line.Length==0)return;
            Check(Math.Abs(Distance(line[0],plan.Boxes[index])-8)<.01,"wrong starting control");
            Check(Math.Abs(Distance(line[line.Length-1],plan.Boxes[index+1])-8)<.01,"wrong destination");
            for(int i=0;i<plan.Boxes.Length;i++) {
                if(i!=index)Check(Distance(line[0],plan.Boxes[i])>8,"start nearer a different target");
                if(i!=index+1)Check(Distance(line[line.Length-1],plan.Boxes[i])>8,"arrowhead nearer a different target");
            }
            var tip=line[line.Length-1];
            var back=line[line.Length-2]-tip;
            back.Normalize();
            var cross=new Vector(-back.Y,back.X);
            var head=new Rect(tip-cross*5,tip+back*10+cross*5);
            Check(frame.Contains(head),"clipped arrowhead");
            foreach(var r in avoids)Check(!head.IntersectsWith(r),"arrowhead covers other content");
            for(int i=1;i<line.Length;i++) {
                var segment=new Rect(line[i-1],line[i]);
                Check((segment.Width==0 || segment.Height==0) && frame.Contains(segment),"nonorthogonal or clipped route");
                Check((line[i]-line[i-1]).Length>=(i==line.Length-1?12:6),"segment too short for arrowhead");
                foreach(var r in plan.Boxes)Check(!segment.IntersectsWith(Rect.Inflate(r,5,5)),"route crosses a control");
                foreach(var r in plan.Badges)if(!r.IsEmpty)
                    Check(!segment.IntersectsWith(Rect.Inflate(r,2,2)),"route crosses a number");
                foreach(var r in avoids)Check(!segment.IntersectsWith(Rect.Inflate(r,2,2)),"route crosses readable content");
            }
        }
        static TrailLayout Build(double w,double h,Rect[] boxes,int current,Rect[] other=null,bool labels=true,bool arrow=true)
        {
            var avoid=other??new Rect[0];
            var layout=new TrailLayout(w,h,boxes,avoid,current,1,1);
            Validate(layout,current,w,h,avoid,labels,arrow);
            return layout;
        }
        static void Standard()
        {
            var practice=new[]{
                new Rect(46,146,379,29),new Rect(46,228,379,89),
                new Rect(35,343,95,20),new Rect(349,378,90,38)
            };
            var text=new[]{new Rect(35,113,403,19),new Rect(35,194,403,19),new Rect(36,388,100,19)};
            for(int i=0;i<practice.Length;i++) {
                var layout=Build(475,530,practice,i,text);
                Check(layout.Badges[i].Width>=30,"active practice badge lacks step count");
            }
            for(int count=2;count<=6;count++) {
                var rows=new Rect[count];
                for(int i=0;i<count;i++)rows[i]=new Rect(130,70+i*85,310,34);
                for(int i=0;i<count;i++) {
                    var forward=Build(630,630,rows,i);
                    if(i+1<count)Check(forward.Arrow.Length==2,"straight path took a detour");
                }
                Array.Reverse(rows);
                Build(630,630,rows,0);
            }
            var across=new[]{new Rect(60,105,90,38),new Rect(280,105,100,38)};
            Build(500,330,across,0);
            Array.Reverse(across);Build(500,330,across,0);
            var obstacle=new Rect(195,50,86,190);
            var routed=Build(510,320,new[]{new Rect(56,125,85,38),new Rect(340,125,85,38),obstacle},0);
            Check(routed.Arrow.Length>=3,"route did not skirt the intervening control");
            var detour=Build(510,320,new[]{new Rect(56,125,85,38),new Rect(340,125,85,38)},0,new[]{obstacle});
            Check(detour.Arrow.Length>=3,"route could not skirt a non-target control");
            var blocked=Build(500,330,across,0,new[]{new Rect(198,0,25,330)},false,false);
            Check(blocked.Arrow.Length==0,"route crossed an impassable strip");
            Build(390,290,new[]{new Rect(0,0,85,42),new Rect(310,251,80,39)},0);
            var packed=Build(180,80,new[]{new Rect(0,0,90,80),new Rect(90,0,90,80)},0,null,false,false);
            Check(packed.Badges[0].IsEmpty && packed.Badges[1].IsEmpty && packed.Arrow.Length==0,
                "no-space fallback covered target text");
        }
        static void Dpi()
        {
            foreach(double dx in new[]{1,1.25,1.5,2,2.5})foreach(double dy in new[]{dx,2.5}) {
                var scene=new Shot{Left=-3840,Top=-870,Width=(int)(800*dx),Height=(int)(600*dy)};
                var fields=new[]{new Node{Id=6,X=(int)(80*dx),Y=(int)(120*dy),W=(int)(240*dx),H=(int)(40*dy)},
                    new Node{Id=47,X=(int)(440*dx),Y=(int)(320*dy),W=(int)(160*dx),H=(int)(40*dy)}};
                var pixels=TrailLayout.Pixels(scene.Width,scene.Height,fields,0);
                double sx,sy;
                Check(Overlay.TryScale(scene,new Point(scene.Left,scene.Top),new Size(800,600),new DpiScale(dx,dy),
                    out sx,out sy),"exact physical window rejected");
                var plan=new TrailLayout(800,600,pixels,new Rect[0],0,sx,sy);
                Check(plan.Boxes[0]==new Rect(80,120,240,40) && plan.Boxes[1]==new Rect(440,320,160,40),
                    "physical origin or monitor scale shifted the controls");
                Validate(plan,0,800,600,new Rect[0],true,true);
                Check(!Overlay.TryScale(scene,new Point(scene.Left+1,scene.Top),new Size(800,600),new DpiScale(dx,dy),
                    out sx,out sy),"stale origin accepted");
                Check(!Overlay.TryScale(scene,new Point(scene.Left,scene.Top),new Size(804,600),new DpiScale(dx,dy),
                    out sx,out sy),"stale DPI layout accepted");
            }
        }
        static void PracticeAt250()
        {
            // Measured from the 1188x1325 practice note. WPF reports the
            // entire status column and checkbox row, including unused space.
            var boxes=new[]{new Rect(100,366,988,73),new Rect(100,572,988,223),new Rect(930,936,185,95)};
            var other=new[]{new Rect(73,285,1042,46),new Rect(73,491,1042,46),new Rect(73,851,1042,46),
                new Rect(73,960,857,47),new Rect(73,1078,1042,76),new Rect(990,966,65,41)};
            var avoid=Array.ConvertAll(other,r=>new Rect(r.X/2.5,r.Y/2.5,r.Width/2.5,r.Height/2.5));
            for(int current=0;current<3;current++) {
                var layout=new TrailLayout(475.2,530,boxes,other,current,.4,.4);
                Validate(layout,current,475.2,530,avoid,true,true);
                Check(layout.Badges[current].Width>=21,"practice count unavailable at step "+current);
                Check(!layout.Badges[2].IsEmpty && layout.Badges[2].Left>=layout.Boxes[2].Right,
                    "last control missed its unobstructed gutter");
            }
            // The gutter is only usable when empty, even if the obstruction
            // touches a target or is too narrow to be another button.
            Array.Resize(ref other,other.Length+1);
            other[other.Length-1]=new Rect(1115,936,36,95);
            var occupied=new TrailLayout(475.2,530,boxes,other,2,.4,.4);
            Check(occupied.Badges[2].IsEmpty,"tight badge obscured adjacent content");
        }
        static void Detached()
        {
            var scene=new Shot { Width=540,Height=300,Jpeg=new byte[100] };
            var nodes=new[]{new Node { X=24,Y=40,W=100,H=30,Name="private label",Value="private value",Role="field" },
                new Node { X=348,Y=192,W=90,H=30,Name="other",Role="button" }};
            scene.Nodes.AddRange(nodes);
            scene.Nodes.Add(new Node { Role="text",X=24,Y=42,W=98,H=19 });
            scene.Nodes.Add(new Node { Role="text",X=112,Y=160,W=91,H=20,Value="private" });
            scene.Nodes.Add(new Node { Role="document",W=540,H=300 });
            var boxes=TrailLayout.Pixels(540,300,nodes,1);
            var avoid=TrailLayout.Obstacles(scene,boxes);
            Check(avoid.Length==1 && avoid[0]==new Rect(112,160,91,20),"wrong non-target geometry");
            nodes[0].Id=73;nodes[0].Name="new";nodes[0].Value="changed";
            Check(TrailLayout.Same(boxes,TrailLayout.Pixels(540,300,nodes,0)),"content treated as layout");
            nodes[0].Y+=5;scene.Nodes.Clear();
            Check(boxes[0].Top==40 && !TrailLayout.Same(boxes,TrailLayout.Pixels(540,300,nodes,0)),
                "retained live node or lost geometry change");
            foreach(var field in typeof(Overlay).GetFields(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
                if(field.Name.StartsWith("trail",StringComparison.Ordinal))
                    Check(field.FieldType==typeof(Rect[]),"renderer held source data");
        }
        static void Invalid()
        {
            var a=new Node{W=12,H=16};var b=new Node{X=40,W=22,H=10};
            foreach(var list in new[]{null,new Node[0],new[]{a},new Node[7],new[]{a,a},new[]{a,null},
                new[]{a,new Node{X=-1,H=1,W=1}},new[]{a,new Node{X=int.MaxValue,H=1,W=8}},
                new[]{b,new Node{Y=70,W=20,H=42}},new[]{b,new Node{Y=18,W=25}}}) {
                bool bad=false;
                try { TrailLayout.Pixels(100,100,list,0); }catch(ArgumentException) { bad=true; }
                Check(bad,"invalid geometry admitted");
            }
            foreach(int index in new[]{-1,2,int.MaxValue}) {
                bool bad=false;
                try { TrailLayout.Pixels(100,100,new[]{a,b},index); }catch(ArgumentException) { bad=true; }
                Check(bad,"invalid sequence index");
            }
        }
        static int Main()
        {
            Standard();Dpi();PracticeAt250();Detached();Invalid();
            Console.WriteLine("{0} trail geometry and retention checks, {1} failures",checks,failures);
            return failures==0?0:1;
        }
    }
}
