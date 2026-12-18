using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace AirPilot
{
    internal sealed partial class Overlay : Window
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int style);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr z, int x, int y, int cx, int cy, uint flags);
        readonly Shot shot;
        readonly Step step;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        string label;
        DateTime end;
        internal bool SpeechHint { get; private set; }
        internal int HintSerial { get; private set; }
        internal long HintPaintedAt { get; private set; }
        internal long EditPaintedAt { get; private set; }
        internal long FollowingPaintedAt { get; private set; }
        internal bool Numbered { get; private set; }
        internal long NumberedPaintedAt { get; private set; }
        internal bool Following { get; private set; }
        internal bool Picture { get; private set; }
        internal bool Painted { get; private set; }
        int clickSeconds;
        string clickCue;
        internal int PaintedSeconds { get; private set; }
        internal bool CountingDown { get { return clickSeconds>0; } }
        internal void CountBeforeClick(int seconds,string cue=null)
        {
            if(step.Op!="click" || seconds<0 || seconds>3)throw new InvalidOperationException();
            clickSeconds=seconds;
            clickCue=cue;
            PaintedSeconds=0;
            InvalidateVisual();
        }
        internal bool InPlace { get { return IsVisible && TargetInPlace(); } }
        static Shot Outline(Shot scene)
        {
            // A following layer retains only a screen rectangle. Don't pin a
            // page, image or field value in the window or its event handlers.
            var t=scene.Target;
            return new Shot { Target=new Target { Pid=t.Pid,Handle=t.Handle,Born=t.Born,Name=t.Name },
                Left=scene.Left,Top=scene.Top,Width=scene.Width,Height=scene.Height };
        }
        internal static Overlay Follow(Shot scene,Node n,string caption,int duration)
        {
            var box=Outline(scene);
            box.Nodes.Add(new Node { Id=1,X=n.X,Y=n.Y,W=n.W,H=n.H });
            return new Overlay(box,new Step { Op="highlight",Id=1 },caption,duration) { Following=true };
        }
        internal static Overlay FieldHint(Shot scene,Node n,string caption,int serial)
        {
            // Keep only the outline when a provisional label can become the
            // final one. The dispatcher separately owns the identity digests.
            var layer=Follow(scene,n,caption,2600);
            layer.Following=false;
            layer.SpeechHint=true;
            layer.HintSerial=serial;
            return layer;
        }
        internal void FollowField(string caption,int duration)
        {
            if(!SpeechHint || HintSerial==0 || !Painted || !InPlace)
                throw new InvalidOperationException("The field marker is no longer visible.");
            SpeechHint=false;
            Following=true;
            HintSerial=0;
            label=caption;
            end=DateTime.UtcNow.AddMilliseconds(duration);
            InvalidateVisual();
        }
        internal static Overlay TrackPicture(Shot scene,int x,int y,System.Drawing.Rectangle region,string label,int duration)
        {
            var layer=new Overlay(Outline(scene),new Step { Op="highlight" },label,duration) { Picture=true };
            layer.PlacePicture(x,y,region);
            return layer;
        }
        internal void PlacePicture(int x,int y,System.Drawing.Rectangle region)
        {
            if(!Picture || x<0 || y<0 || region.X<0 || region.Y<0 || region.Width<2 || region.Height<2 ||
                (long)region.X+region.Width+x>shot.Width || (long)region.Y+region.Height+y>shot.Height)
                throw new InvalidOperationException("Outside the approved picture.");
            // Repaint one click-through layer, without recreating the HWND.
            step.X=x+region.Left; step.Y=y+region.Top;
            step.X2=x+region.Right-1; step.Y2=y+region.Bottom-1;
            Painted=false;
            InvalidateVisual();
        }
        internal static Overlay Choices(Shot scene,int[] ids,int duration)
        {
            // Only the boxes are needed by the renderer. Keep the original UIA
            // tree, field values and any image out of the numbered overlay.
            var boxes=Outline(scene);
            for(int i=0;i<Math.Min(ids.Length,12);i++) {
                var n=Rules.Bound(scene,new Step {Id=ids[i]});
                boxes.Nodes.Add(new Node {Id=i+1,X=n.X,Y=n.Y,W=n.W,H=n.H});
            }
            return new Overlay(boxes,new Step(),"",duration) { Numbered=true };
        }
        // A temporary speech pointer only needs a rectangle for drawing and
        // identity digests for invalidation. Do not retain the UIA tree,
        // page title or field contents. This identity never leaves the layer.
        GuideAnchor pointer;
        internal static Overlay SpeechPointer(Shot scene,Node node,string caption)
        {
            var identity=GuideAnchor.Create(scene,node.Id);
            if(identity==null || !identity.Unchanged(scene,node))return null;
            var box=Outline(scene);
            box.Nodes.Add(new Node { Id=node.Id,X=node.X,Y=node.Y,W=node.W,H=node.H });
            return new Overlay(box,new Step { Op="point",Id=node.Id },caption,2600) {
                SpeechHint=true,pointer=identity
            };
        }
        internal Node SpeechTarget(Shot now)
        {
            if(pointer==null || !SpeechHint || Following || HintSerial!=0)return null;
            var n=pointer.Resolve(now);
            return n!=null && n.Id==step.Id && pointer.SamePlacement(now,n) && pointer.Unchanged(now,n)?n:null;
        }
        internal bool StillPointsTo(Shot now)
        {
            if(pointer!=null)return SpeechTarget(now)!=null;
            return now!=null && Rules.StillBound(shot,now,step);
        }
        internal bool SameSpeechPointer(Shot now,int id,string caption)
        {
            return SpeechHint && !Following && HintSerial==0 && step.Op=="point" && step.Id==id &&
                label==caption && Painted && InPlace && StillPointsTo(now);
        }
        internal void RefreshPointer(int milliseconds) { end=DateTime.UtcNow.AddMilliseconds(milliseconds); }
        public Overlay(Shot s, Step a, string caption, int ms)
        {
            shot = s; step = a; label = caption; end = DateTime.UtcNow.AddMilliseconds(ms);
            Title = "AirPilot pointer"; WindowStyle = WindowStyle.None; AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize; ShowActivated = false; Topmost = true; ShowInTaskbar = false;
            Background = Brushes.Transparent; IsHitTestVisible = false; Focusable = false;
            Width = 1; Height = 1;
            IntPtr registered=IntPtr.Zero;
            SourceInitialized += delegate {
                var h = new WindowInteropHelper(this).Handle;
                SetWindowLong(h,-20,GetWindowLong(h,-20) | 0x20 | 0x80 | 0x08000000);
                Desktop.GuideOverlay(registered=h,true);
                SetWindowPos(h,new IntPtr(-1),s.Left,s.Top,s.Width,s.Height,0x10);
            };
            DpiChanged += delegate { Painted=false; QueuePlacement(); };
            ContentRendered += delegate { QueuePlacement(); };
            timer.Tick += delegate { if (DateTime.UtcNow > end || !TargetInPlace()) Close(); };
            timer.Start(); Closed += delegate { timer.Stop(); Desktop.GuideOverlay(registered,false); };
        }

        // WPF applies the suggested WM_DPICHANGED rectangle after the event.
        // Its logical size came from the old monitor. Restore the exact UIA
        // pixel rectangle after layout, and only while this window is current.
        bool placementQueued;
        void QueuePlacement()
        {
            if(placementQueued)return;
            placementQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                placementQueued=false;
                if(!IsVisible || !TargetInPlace())return;
                var h=new WindowInteropHelper(this).Handle;
                if(h==IntPtr.Zero || !SetWindowPos(h,IntPtr.Zero,shot.Left,shot.Top,shot.Width,shot.Height,0x14)) {
                    Close();return;
                }
                InvalidateVisual();
            }));
        }

        bool TargetInPlace()
        {
            int x,y,w,h;
            return Desktop.Bounds(shot.Target,out x,out y,out w,out h) &&
                x==shot.Left && y==shot.Top && w==shot.Width && h==shot.Height;
        }

        // SetWindowPos takes physical desktop pixels. A PMv2 window can briefly
        // retain its old WPF layout as it moves to a different DPI. Never stretch
        // the approved frame to fit that transient surface.
        internal static bool TryScale(Shot frame, Point origin, Size layout, DpiScale dpi,
            out double sx, out double sy)
        {
            sx = sy = 0;
            if (origin.X!=frame.Left || origin.Y!=frame.Top || frame.Width<=0 || frame.Height<=0 ||
                Math.Abs(layout.Width*dpi.DpiScaleX-frame.Width)>1 ||
                Math.Abs(layout.Height*dpi.DpiScaleY-frame.Height)>1) return false;
            // A one-pixel layout rounding difference must not accumulate
            // into a one-pixel pointer offset at the far edge.
            sx = 1/dpi.DpiScaleX;
            sy = 1/dpi.DpiScaleY;
            return true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            Painted=false;
            PaintedSeconds=0;
            base.OnRender(dc);
            if (ActualWidth < 20 || ActualHeight < 20 || !IsVisible || !TargetInPlace()) return;
            double sx, sy;
            var dpi = VisualTreeHelper.GetDpi(this);
            if (!TryScale(shot,PointToScreen(new Point()),RenderSize,dpi,out sx,out sy)) return;
            if(IsTrail) {
                DrawTrail(dc,dpi,sx,sy);
                Painted=true;
                return;
            }
            if(Numbered) {
                DrawChoices(dc,dpi,sx,sy);
                if(NumberedPaintedAt==0)NumberedPaintedAt=System.Diagnostics.Stopwatch.GetTimestamp();
                Painted=true;
                return;
            }
            Node n = Rules.Bound(shot,step);
            double x = n == null ? step.X : n.X, y = n == null ? step.Y : n.Y;
            if (x < 0 || y < 0) { x=shot.Width/2; y=shot.Height/2; }
            var accent = Ui.B("#6754FF");
            var pen = new Pen(accent,3) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round };
            Rect r;
            if (step.Op == "arrow" || step.Op == "drag") {
                var p = new Point(x*sx,y*sy); var q = new Point(step.X2*sx,step.Y2*sy);
                Vector u = p-q;
                if (u.Length < 1) return;
                u.Normalize();
                Vector v = new Vector(u.Y,-u.X);
                dc.DrawLine(new Pen(Brushes.White,6),p,q);
                dc.DrawLine(pen,p,q); dc.DrawLine(pen,q,q+u*17+v*9); dc.DrawLine(pen,q,q+u*17-v*9);
                r = new Rect(q,new Size(1,1));
            } else {
                if (n!=null) r = new Rect(x*sx-4,y*sy-4,n.W*sx+8,n.H*sy+8);
                else if(step.Op=="highlight" && step.X2>=0 && step.Y2>=0)
                    r = new Rect(new Point(x*sx,y*sy),new Point(step.X2*sx,step.Y2*sy));
                else r = new Rect(x*sx-17,y*sy-17,34,34);
                dc.DrawRoundedRectangle(null,new Pen(Brushes.White,5),r,9,9);
                dc.DrawRoundedRectangle(Ui.B("#206754FF"),pen,r,9,9);
            }
            string caption=CountingDown ? clickCue+"   "+label : label;
            var text = new FormattedText(caption,System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,new Typeface(Ui.Font,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),
                13,Brushes.White,dpi.PixelsPerDip);
            text.MaxTextWidth = Math.Max(20, Math.Min(335,ActualWidth-40)); text.MaxLineCount = 2;
            var box = new Rect(Math.Max(4,Math.Min(ActualWidth-text.Width-30,r.Left)),
                Math.Max(2,Math.Min(ActualHeight-text.Height-18,r.Top>text.Height+26?r.Top-text.Height-23:r.Bottom+9)),
                text.Width+24,text.Height+14);
            dc.DrawRoundedRectangle(accent,null,box,9,9);
            dc.DrawText(text,new Point(box.Left+12,box.Top+7));
            if(CountingDown) {
                double width=box.Width-24;
                dc.DrawRoundedRectangle(Ui.B("#55FFFFFF"),null,new Rect(box.Left+12,box.Bottom-5,width,2),1,1);
                dc.DrawRoundedRectangle(Brushes.White,null,new Rect(box.Left+12,box.Bottom-5,width*clickSeconds/3,2),1,1);
                PaintedSeconds=clickSeconds;
            }
            if(step.Op=="set" && EditPaintedAt==0)EditPaintedAt=System.Diagnostics.Stopwatch.GetTimestamp();
            if(HintSerial!=0 || Following) {
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                if(HintPaintedAt==0)HintPaintedAt=now;
                if(Following && FollowingPaintedAt==0)FollowingPaintedAt=now;
            }
            Painted=true;
        }

        void DrawChoices(DrawingContext dc,DpiScale dpi,double sx,double sy)
        {
            var accent=Ui.B("#5845ED");
            var line=new Pen(accent,2.5);
            var white=new Pen(Brushes.White,5);
            var type=new Typeface(Ui.Font,FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
            foreach(var field in shot.Nodes) {
                var box=new Rect(field.X*sx-2,field.Y*sy-2,field.W*sx+4,field.H*sy+4);
                dc.DrawRoundedRectangle(null,white,box,7,7);
                dc.DrawRoundedRectangle(Ui.B("#185845ED"),line,box,7,7);
            }
            foreach(var field in shot.Nodes) {
                var text=new FormattedText(field.Id.ToString(),System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,type,13,Brushes.White,dpi.PixelsPerDip);
                var badge=new Point(Math.Max(13,Math.Min(ActualWidth-13,field.X*sx+5)),
                    Math.Max(13,Math.Min(ActualHeight-13,field.Y*sy-2)));
                dc.DrawEllipse(accent,new Pen(Brushes.White,2),badge,11.5,11.5);
                dc.DrawText(text,new Point(badge.X-text.Width/2,badge.Y-text.Height/2));
            }
        }
    }
}
