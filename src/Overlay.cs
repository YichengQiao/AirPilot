using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace AirPilot
{
    internal sealed class Overlay : Window
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int style);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr z, int x, int y, int cx, int cy, uint flags);
        readonly Shot shot;
        readonly Step step;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        readonly string label;
        readonly DateTime end;
        public Overlay(Shot s, Step a, string caption, int ms)
        {
            shot = s; step = a; label = caption; end = DateTime.UtcNow.AddMilliseconds(ms);
            Title = "AirPilot pointer"; WindowStyle = WindowStyle.None; AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize; ShowActivated = false; Topmost = true; ShowInTaskbar = false;
            Background = Brushes.Transparent; IsHitTestVisible = false; Focusable = false;
            Width = 1; Height = 1;
            SourceInitialized += delegate {
                var h = new WindowInteropHelper(this).Handle;
                SetWindowLong(h,-20,GetWindowLong(h,-20) | 0x20 | 0x80 | 0x08000000);
                SetWindowPos(h,new IntPtr(-1),s.Left,s.Top,s.Width,s.Height,0x10);
            };
            ContentRendered += delegate {
                SetWindowPos(new WindowInteropHelper(this).Handle,new IntPtr(-1),s.Left,s.Top,s.Width,s.Height,0x10);
                InvalidateVisual();
            };
            timer.Tick += delegate {
                int x,y,w,h;
                if (DateTime.UtcNow > end || !Desktop.Bounds(s.Target,out x,out y,out w,out h) ||
                    x!=s.Left || y!=s.Top || w!=s.Width || h!=s.Height) Close();
            };
            timer.Start(); Closed += delegate { timer.Stop(); };
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth < 20 || ActualHeight < 20) return;
            double sx = ActualWidth/shot.Width, sy = ActualHeight/shot.Height;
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
            var text = new FormattedText(label,System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,new Typeface(Ui.Font,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),
                13,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            text.MaxTextWidth = Math.Max(20, Math.Min(335,ActualWidth-40)); text.MaxLineCount = 2;
            var box = new Rect(Math.Max(4,Math.Min(ActualWidth-text.Width-30,r.Left)),
                Math.Max(2,Math.Min(ActualHeight-text.Height-18,r.Top>text.Height+26?r.Top-text.Height-23:r.Bottom+9)),
                text.Width+24,text.Height+14);
            dc.DrawRoundedRectangle(accent,null,box,9,9);
            dc.DrawText(text,new Point(box.Left+12,box.Top+7));
        }
    }
}
