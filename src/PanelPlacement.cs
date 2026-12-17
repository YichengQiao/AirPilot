using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        [DllImport("user32.dll",EntryPoint="GetWindowRect")]
        static extern bool PanelBounds(IntPtr h,out PanelRect rect);
        [DllImport("user32.dll",EntryPoint="SetWindowPos")]
        static extern bool PlacePanel(IntPtr h,IntPtr order,int x,int y,int w,int height,uint flags);
        [StructLayout(LayoutKind.Sequential)]
        struct PanelRect { public int Left,Top,Right,Bottom; }

        const double ExpandedHeight=613;

        // Keep the desktop origin in physical pixels. Only the requested
        // height and the small work-area allowance are WPF dimensions.
        internal static Rectangle ExpandedPanel(Rectangle work,Rectangle panel,double scale)
        {
            if(work.Width<=0 || work.Height<=0 || panel.Width<=0 || panel.Height<=0 ||
                !(scale>0) || double.IsInfinity(scale))return panel;
            int height=Math.Max(1,Math.Min((int)Math.Ceiling(ExpandedHeight*scale),
                work.Height-(int)Math.Ceiling(4*scale)));
            int x=panel.Left;
            if(panel.Width<=work.Width)x=Math.Max(work.Left,Math.Min(x,work.Right-panel.Width));
            int y=Math.Max(work.Top,Math.Min(panel.Top,work.Bottom-height));
            return new Rectangle(x,y,panel.Width,height);
        }

        // Only on a compact-to-full transition. Move this HWND before it
        // grows, so its new footprint cannot select a neighbouring monitor.
        // There is no location listener to pull a manually dragged panel back.
        void ExpandPanel()
        {
            var hwnd=new WindowInteropHelper(this).Handle;
            PanelRect r;
            if(hwnd==IntPtr.Zero || !IsVisible || WindowState!=System.Windows.WindowState.Normal ||
                !PanelBounds(hwnd,out r)) {
                Height=ExpandedHeight;
                return;
            }
            var current=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
            var scale=VisualTreeHelper.GetDpi(this).DpiScaleY;
            var next=ExpandedPanel(Screen.FromHandle(hwnd).WorkingArea,current,scale);
            if(next.Location!=current.Location)
                PlacePanel(hwnd,IntPtr.Zero,next.Left,next.Top,0,0,0x15); // no size, z-order or activation
            Height=Math.Min(ExpandedHeight,next.Height/scale);
        }

        // Use physical pixels on this panel's own monitor, preserving negative
        // desktop coordinates. A failed fit must not exempt it from occlusion.
        internal static Rectangle Beside(Rectangle work,Rectangle panel,Rectangle target,int gap)
        {
            if(work.Width<panel.Width || work.Height<panel.Height || panel.Width<=0 || panel.Height<=0 ||
                target.Width<=0 || target.Height<=0 || !panel.IntersectsWith(target))return panel;
            int x=Math.Max(work.Left,Math.Min(work.Right-panel.Width,panel.Left));
            int y=Math.Max(work.Top,Math.Min(work.Bottom-panel.Height,panel.Top));
            for(int padding=Math.Max(0,gap);;padding=0) {
                var candidates=new [] {
                    new Point(target.Left-padding-panel.Width,y), new Point(target.Right+padding,y),
                    new Point(x,target.Top-padding-panel.Height), new Point(x,target.Bottom+padding)
                };
                var best=panel;
                double nearest=double.MaxValue;
                foreach(var location in candidates) {
                    var next=new Rectangle(location,panel.Size);
                    if(!work.Contains(next) || next.IntersectsWith(target))continue;
                    double dx=(double)location.X-panel.X,dy=(double)location.Y-panel.Y;
                    if(dx*dx+dy*dy<nearest) { nearest=dx*dx+dy*dy;best=next; }
                }
                if(best!=panel || padding==0)return best;
            }
        }

        // Once per explicit request, before the first confirmation appears.
        // Never move the selected application, activate a window or change z order.
        void MakeRoom(Shot scene,Node item)
        {
            if(!IsVisible || WindowState!=System.Windows.WindowState.Normal || item==null ||
                item.X<0 || item.Y<0 || item.W<=0 || item.H<=0 || item.X>scene.Width-item.W ||
                item.Y>scene.Height-item.H)return;
            IntPtr panel=new WindowInteropHelper(this).Handle;
            PanelRect r;
            if(panel==IntPtr.Zero || !PanelBounds(panel,out r))return;
            var current=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
            var area=new Rectangle(scene.Left+item.X,scene.Top+item.Y,item.W,item.H);
            if(!current.IntersectsWith(area))return;
            var next=Beside(Screen.FromHandle(panel).WorkingArea,current,area,
                (int)Math.Ceiling(10*VisualTreeHelper.GetDpi(this).DpiScaleX));
            if(next!=current)PlacePanel(panel,IntPtr.Zero,next.X,next.Y,0,0,0x15);
        }

        // A wide scroll region may leave room only above or below it.
        // Keep the brand, active task, review controls and stop status visible.
        bool PanelCoversScrollArea(Shot scene,Node item)
        {
            PanelRect r;
            return IsVisible && PanelBounds(new WindowInteropHelper(this).Handle,out r) &&
                Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom).IntersectsWith(
                    new Rectangle(scene.Left+item.X,scene.Top+item.Y,item.W,item.H));
        }

        Action PlaceScrollPanel(Shot scene,Node item)
        {
            double height=Height,top=Top,left=Left;
            var oldModes=modes.Root.Visibility;
            var oldTarget=targetPanel.Visibility;
            var oldPrompt=prompt.Visibility;
            modes.Root.Visibility=targetPanel.Visibility=prompt.Visibility=System.Windows.Visibility.Collapsed;
            Height=Math.Min(Height,348);
            UpdateLayout();
            MakeRoom(scene,item);
            return delegate {
                modes.Root.Visibility=oldModes;
                targetPanel.Visibility=oldTarget;
                prompt.Visibility=oldPrompt;
                Height=height;
                Left=left;Top=top;
            };
        }
    }
}
