// Only the synthetic Edge fixture created by BrowserLab may move. No display
// setting, user window, keyboard state, pointer or microphone is involved.
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Screen=System.Windows.Forms.Screen;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        void ReportDisplayLayer()
        {
            if(!measureDisplay || overlay==null || !overlay.IsVisible)return;
            var h=new WindowInteropHelper(overlay).Handle;
            PanelRect r;
            if(!PanelBounds(h,out r))return;
            var scale=VisualTreeHelper.GetDpi(overlay);
            var origin=overlay.PointToScreen(new Point());
            Console.WriteLine("Layer hwndDpi={0} wpfDpi={1} rect={2},{3},{4},{5} origin={6},{7} render={8}x{9} placed={10} painted={11}",
                LabWindowDpi(h),scale.PixelsPerInchX,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,origin.X,origin.Y,
                overlay.RenderSize.Width*scale.DpiScaleX,overlay.RenderSize.Height*scale.DpiScaleY,overlay.InPlace,overlay.Painted);
        }

        internal string labMonitor;
        // Hint the start display for a fresh profile. Do not start on the
        // primary desktop and wait for a covered renderer before moving it.
        // MoveFixture still checks the actual screen, DPI and physical bounds.
        internal string FixturePosition()
        {
            if(labMonitor=="auto")return "";
            var screen=LabScreen(labMonitor=="primary");
            var area=screen.WorkingArea;
            // Edge scales both the origin and the size from logical units.
            // Passing physical negative X directly puts the window off-screen.
            double scale=LabDpi(screen)/96.0;
            int x=(int)Math.Ceiling(area.Left/scale)+24,y=(int)Math.Ceiling(area.Top/scale)+24;
            return " --window-position="+x+","+y;
        }

        bool measureDisplay;
        int displayMarks;
        double worstDisplayError;
        long firstMoveAt;

        [DllImport("user32.dll",EntryPoint="GetDpiForWindow")]
        static extern uint LabWindowDpi(IntPtr hwnd);
        [DllImport("user32.dll",EntryPoint="MonitorFromRect")]
        static extern IntPtr DisplayForLab(ref PanelRect bounds,uint flags);
        [DllImport("shcore.dll",EntryPoint="GetDpiForMonitor")]
        static extern int DisplayScaleForLab(IntPtr monitor,int type,out uint x,out uint y);

        static Screen LabScreen(bool primary)
        {
            var screen=Screen.AllScreens.Where(m=>m.Primary==primary).OrderBy(m=>m.Bounds.Left)
                .ThenBy(m=>m.Bounds.Top).FirstOrDefault();
            Require(screen!=null,"This display case needs two connected monitors.");
            return screen;
        }

        static uint LabDpi(Screen screen)
        {
            var b=screen.Bounds;
            var box=new PanelRect {Left=b.Left,Top=b.Top,Right=b.Right,Bottom=b.Bottom};
            uint x,y;
            var monitor=DisplayForLab(ref box,0);
            Require(monitor!=IntPtr.Zero,"Monitor unavailable.");
            Require(DisplayScaleForLab(monitor,0,out x,out y)==0 && x==y && x>0,"Unsupported monitor DPI.");
            return x;
        }

        bool PanelFits(IntPtr hwnd,Screen monitor)
        {
            PanelRect r;
            var work=monitor.WorkingArea;
            if(!PanelBounds(hwnd,out r) || !work.Contains(System.Drawing.Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom)) ||
                Screen.FromHandle(hwnd).DeviceName!=monitor.DeviceName || LabWindowDpi(hwnd)!=LabDpi(monitor) ||
                Math.Abs(VisualTreeHelper.GetDpi(this).PixelsPerInchX-LabDpi(monitor))>0.1)return false;
            foreach(FrameworkElement child in new FrameworkElement[]{mini,input,mic,handsFree,send,stopLabel}) {
                if(!child.IsVisible || child.ActualWidth<1 || child.ActualHeight<1)return false;
                var tl=child.PointToScreen(new Point());
                var br=child.PointToScreen(new Point(child.ActualWidth,child.ActualHeight));
                if(tl.X<r.Left || tl.Y<r.Top || br.X>r.Right || br.Y>r.Bottom)return false;
            }
            return true;
        }

        internal async Task DisplayPanelLab(bool primaryOnly)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && job==null && target==null &&
                !recording && !live,"Isolated panel only.");
            var hwnd=new WindowInteropHelper(this).Handle;
            using(var owner=System.Diagnostics.Process.GetCurrentProcess())FixtureDesktop.CheckWindow(hwnd,owner.Id);
            Require(!primaryOnly || FixtureDesktop.PrivateWorker,"Primary panel check needs the separate desktop.");
            Require(hwnd!=IntPtr.Zero && (primaryOnly || LabDpi(LabScreen(true))!=LabDpi(LabScreen(false))),
                "Two different display scales are required.");
            labTimer.Start();
            foreach(bool primary in primaryOnly?new[]{true}:new[]{false,true}) {
                var screen=LabScreen(primary);
                var work=screen.WorkingArea;
                if(!compact)mini.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(compact && PlaceGuideLab(hwnd,IntPtr.Zero,work.Left+20,work.Top+20,0,0,0x15),
                    "Could not place the private compact panel.");
                await GuideWait(()=>PanelFits(hwnd,screen),"Compact panel controls are outside the work area.");
                await Task.Delay(180);
                PanelRect small;
                Require(PanelBounds(hwnd,out small),"Could not measure the compact panel.");
                int x=work.Right-(small.Right-small.Left)-6,y=work.Bottom-(small.Bottom-small.Top)-6;
                Require(PlaceGuideLab(hwnd,IntPtr.Zero,x,y,0,0,0x15),"Could not place panel in bottom corner.");
                await Task.Delay(120);
                Require(PanelFits(hwnd,screen) && PanelBounds(hwnd,out small) && Math.Abs(small.Top-y)<=1 &&
                    Math.Abs(small.Left-x)<=1,"Compact panel left the requested corner.");
                mini.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Task.Delay(320);
                PanelRect full;
                Require(PanelBounds(hwnd,out full),"Could not measure the expanded panel.");
                Console.WriteLine("Panel primary={0} dpi={1} origin={2},{3} smallBottom={4} fullBottom={5} workBottom={6}",
                    primary,LabWindowDpi(hwnd),full.Left,full.Top,small.Bottom,full.Bottom,work.Bottom);
                Require(!compact && PanelFits(hwnd,screen) && full.Top<small.Top && full.Bottom-full.Top>small.Bottom-small.Top &&
                    Math.Abs(full.Left-x)<=2 && work.Bottom-full.Bottom<=12,"Expansion lost a visible prompt, microphone or stop hint.");
                Compact(false);
                await Task.Delay(150);
                PanelRect again;
                Require(PanelBounds(hwnd,out again) && again.Top==full.Top && again.Left==full.Left && PanelFits(hwnd,screen),
                    "A second expand moved an already visible panel.");
            }
            Require(!recording && !live && target==null && decision==null && job==null,"Panel changed session state.");
            events="Panel only";elapsed=labTimer.ElapsedMilliseconds;
        }

        // Keep the selected display. Only an untouched synthetic page may
        // move to a different corner. Never repeat a request after a failure.
        async Task<Shot> PlaceSpeechFixture(Shot initial,bool primary,int id)
        {
            var page=initial;
            for(int corner=0;corner<4;corner++) {
                Require(!recording && job==null && !labTimer.IsRunning && SameFixture(page),
                    "Cannot move an active speech test.");
                page=await MoveFixture(page,primary,corner);
                Node field=id>=1201 || id==507 ? One(page,"field",L("备注","Notes")) :
                    id==415 ? One(page,"field",L("标题","Title")) : One(page,"button",L("保存","Save"));
                if(await Task.Run(()=>Desktop.GuideVisible(page,field.Id,System.Threading.CancellationToken.None)))
                    return page;
            }
            throw new InvalidOperationException("No visible speech fixture before the first request.");
        }

        async Task<Shot> MoveFixture(Shot before,bool primary,int corner=0)
        {
            var screen=LabScreen(primary);
            var area=screen.WorkingArea;
            uint dpi=LabDpi(screen);
            int margin=(int)Math.Ceiling(10*dpi/96.0);
            int width=Math.Min(area.Width-2*margin,(int)(1240*dpi/96));
            int height=Math.Min(area.Height-2*margin,(int)(800*dpi/96));
            Require(width>=900*dpi/96 && height>=680*dpi/96,"Display too small for this fixture.");
            int left=(corner&1)==0?area.Left+margin:area.Right-margin-width;
            int top=(corner&2)==0?area.Top+margin:area.Bottom-margin-height;
            var hwnd=new IntPtr(before.Target.Handle);
            // WM_DPICHANGED can apply a recommended size on the first move.
            // Re-check this exact private target before any size correction.
            for(int i=0;i<2;i++) {
                Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(before) &&
                    Desktop.Current(before.Target) && target.Handle==hwnd.ToInt64() &&
                    labRun.Length==32 && labUrl.Contains("&run="+labRun),"Outside isolated display fixture.");
                Require(PlaceGuideLab(hwnd,IntPtr.Zero,left,top,width,height,0x14),"Fixture move failed.");
                if(i==0)firstMoveAt=labTimer.ElapsedMilliseconds;
                await Task.Delay(160);
                int x,y,w,h;
                if(Desktop.Bounds(before.Target,out x,out y,out w,out h) && LabWindowDpi(hwnd)==dpi &&
                    Math.Abs(x-left)<=2 && Math.Abs(y-top)<=2 && Math.Abs(w-width)<=2 && Math.Abs(h-height)<=2)break;
            }
            await WaitForFixture(target);
            var next=await InspectLab("","","");
            Require(next.Surface==before.Surface && Desktop.Current(next.Target) && LabWindowDpi(hwnd)==dpi &&
                area.Contains(new System.Drawing.Rectangle(next.Left,next.Top,next.Width,next.Height)) &&
                Screen.FromHandle(hwnd).DeviceName==screen.DeviceName,"Fixture moved off the selected monitor.");
            Console.WriteLine("Fixture primary={0} dpi={1} bounds={2},{3},{4},{5}",primary,dpi,
                next.Left,next.Top,next.Width,next.Height);
            return next;
        }

        void RecordDisplayMark(Shot s,double dx,double dy)
        {
            var layer=new WindowInteropHelper(overlay).Handle;
            var page=new IntPtr(s.Target.Handle);
            var dpi=LabWindowDpi(page);
            var scale=VisualTreeHelper.GetDpi(overlay);
            PanelRect r;
            Require(PanelBounds(layer,out r) && r.Left==s.Left && r.Top==s.Top && r.Right-r.Left==s.Width &&
                r.Bottom-r.Top==s.Height,"Layer did not cover the exact physical window bounds.");
            Console.WriteLine("Layer pageDpi={0} hwndDpi={1} wpfDpi={2}x{3} sameScreen={4} placed={5} painted={6}",
                dpi,LabWindowDpi(layer),scale.PixelsPerInchX,scale.PixelsPerInchY,
                Screen.FromHandle(layer).DeviceName==Screen.FromHandle(page).DeviceName,overlay.InPlace,overlay.Painted);
            Require(dpi!=0 && LabWindowDpi(layer)==dpi && Math.Abs(scale.PixelsPerInchX-dpi)<0.1 &&
                Math.Abs(scale.PixelsPerInchY-dpi)<0.1 && overlay.InPlace && overlay.Painted &&
                Screen.FromHandle(layer).DeviceName==Screen.FromHandle(page).DeviceName,
                "Mark and window landed on different surfaces.");
            displayMarks++;
            worstDisplayError=Math.Max(worstDisplayError,Math.Max(dx,dy));
            Console.WriteLine("Display mark dpi={0} dx={1} dy={2}",dpi,dx,dy);
        }

        async Task DisplayLab(Shot initial,int id)
        {
            Require(Preferences.Isolated && demo && shortcuts==null && SameFixture(initial),"Isolated display run required.");
            bool startPrimary=labMonitor=="auto"?id%2==1:labMonitor=="primary";
            uint a=LabDpi(LabScreen(startPrimary)),b=LabDpi(LabScreen(!startPrimary));
            Require(a!=b,"Mixed display checks require two different scale factors.");
            var scene=await MoveFixture(initial,startPrimary);
            measureDisplay=true;
            string name=L("标题","Title");
            string reply=L("在这里填入 Orchid","Type Orchid here");
            var labels=new[]{name,L("备注","Notes"),L("保存","Save")};
            if(id==1001 || id==1002) {
                SelectMode("guide");
                var n=One(scene,"field",name);
                if(id==1001) {
                    await SendLab(L("高亮标题","Highlight Title"));
                    await VerifyGuide(scene,n);
                } else {
                    await SendLab(L("依次标注标题、备注和保存","Show me Title, Notes and Save in order"));
                    await CheckTrail(scene,0,labels);
                }
                var first=tracking;
                var sequence=trail;
                for(int i=0;i<2;i++) {
                    var old=overlay;
                    long start=labTimer.ElapsedMilliseconds;
                    scene=await MoveFixture(scene,i==1?startPrimary:!startPrimary);
                    var after=One(scene,"field",name);
                    Require(after.RuntimeKey==n.RuntimeKey,"Fixture field identity changed.");
                    if(id==1001) {
                        await GuideWait(()=>CurrentGuide()==first && overlay!=old && first.Anchor.SamePlacement(scene,after),
                            "Guide did not reacquire its field on the other display.");
                        await VerifyGuide(scene,after);
                    } else {
                        await GuideWait(()=>CurrentTrail()==sequence && overlay!=old,
                            "Walkthrough did not resume on the other display.");
                        await CheckTrail(scene,i,labels);
                    }
                    Require(!old.IsVisible && job==null && decision==null && !takeover.Armed,
                        "A stale layer or action survived migration.");
                    Console.WriteLine("Crossing {0} verified at {1} ms",i+1,labTimer.ElapsedMilliseconds-start);
                    if(id==1002) { await SendLab(L("下一步","Next step"));await CheckTrail(scene,i+1,labels); }
                }
                if(id==1001) {
                    await SendLab(reply);
                    await GuideReview(name,"Orchid");
                    await ApproveLabText(name,"Orchid","","","");
                    Require(approvals==1 && previous!=null && previous.RuntimeKey==n.RuntimeKey,"Wrong reviewed target.");
                    await InspectLab("Orchid",""," subject");
                } else {
                    Stop();await InspectLab("","","");
                }
            } else if(id==1003) {
                await StartSafetyRequest(false);
                await MoveFixture(scene,!startPrimary);
                await Review("set",name,"Alpha");
                SafetyRefused(L("窗口或控件已变化，请重新预览。","Target changed. Preview again."));
                await Task.Delay(1000);
                await InspectLab("","","");
            } else if(id==1004) {
                await SendLab(L("点击检查","Click Check"));
                var button=(await CheckChoices(scene)).Last;
                var old=overlay;
                foreach(var item in scene.Nodes.Where(n=>n.Role=="button" && n.Name==L("检查","Check")))
                    await CheckHighlight(scene,item);
                Require(displayMarks==2 && old!=null && old.Numbered,"Missing choice outlines.");
                await MoveFixture(scene,!startPrimary);
                await GuideWait(()=>!old.IsVisible,"Old numbered layer still visible.");
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await WaitLab();
                Require(choicesPending==null && job==null && decision==null && !takeover.Armed,
                    "A moved numbered choice could still be used.");
                await InspectLab("","","");
            } else {
                Require(prefs.Bilingual,"This display check requires both local voice services.");
                await SpokenGuide(scene,id,!startPrimary);
            }
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Display results startDpi={0} otherDpi={1} marks={2} maxError={3}",a,b,displayMarks,
                displayMarks==0?"NA":worstDisplayError.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
