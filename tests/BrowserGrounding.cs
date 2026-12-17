// Bind only a fresh Edge profile or a dedicated WPF canvas child. All captures
// go through the production privacy guard. No input is dispatched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static void ArtworkMetadata(Shot shot)
        {
            var f=Frames.GetOrCreateValue(shot);
            var doc=shot.Nodes.SingleOrDefault(n=>n.Role=="document");
            Console.WriteLine("Artwork guard incomplete={0}, excluded={1}, panes={2}, images={3}, docEditable={4}, docClipped={5}, verified={6}",
                f.Incomplete,f.NoArtwork,f.Panes.Count,f.DocumentImages.Count,doc!=null && doc.Editable,
                doc!=null && doc.ValueClipped,BrowserCompositor(shot.Target,f.Panes));
            foreach(var n in shot.Nodes.Where(n=>f.DocumentImages.Contains(n.Id)))
                Console.WriteLine("Intersecting roles: "+string.Join(",",shot.Nodes.Where(o=>o!=n &&
                    n.X<o.X+o.W && n.X+n.W>o.X && n.Y<o.Y+o.H && n.Y+n.H>o.Y).Select(o=>o.Role)));
        }
    }
    static class BrowserGrounding
    {
        static readonly string RunId=Guid.NewGuid().ToString("N");
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle,int kind);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr handle,int relation);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr handle,StringBuilder name,int size);
        [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access,bool inherit,int tid);
        [DllImport("kernel32.dll")] static extern uint GetProcessIdOfThread(IntPtr thread);
        [DllImport("kernel32.dll")] static extern int GetThreadDescription(IntPtr thread,out IntPtr description);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        // A thread marker is a diagnostic hint, not proof of a trusted GPU process.
        // Never print thread descriptions, command lines or executable paths.
        static string GpuHint(Process process)
        {
            bool incomplete=false;
            foreach(ProcessThread thread in process.Threads) {
                var h=OpenThread(0x0800,false,thread.Id); // THREAD_QUERY_LIMITED_INFORMATION
                if(h==IntPtr.Zero) { incomplete=true; continue; }
                IntPtr value=IntPtr.Zero;
                try {
                    if(GetProcessIdOfThread(h)!=process.Id || GetThreadDescription(h,out value)<0) {
                        incomplete=true;
                        continue;
                    }
                    if(value!=IntPtr.Zero && Marshal.PtrToStringUni(value)=="CrGpuMain") return "yes";
                } finally {
                    if(value!=IntPtr.Zero) LocalFree(value);
                    CloseHandle(h);
                }
            }
            return incomplete?"unknown":"no";
        }

        // Inspect only the process IDs reported by this fixture's UIA tree.
        // An ancestry match is diagnostic metadata, never evidence of image safety.
        static string Owner(int pid,Target target)
        {
            if(pid==target.Pid) return "fixture";
            if(pid<=0) return "no PID ("+pid+")";
            try {
                using(var process=Process.GetProcessById(pid)) {
                    var name=process.ProcessName;
                    if(process.StartTime.ToUniversalTime().Ticks<target.Born) return name+" (predates fixture)";
                    for(int depth=0;depth<12 && pid>0;depth++) {
                        using(var query=new ManagementObjectSearcher(
                            "SELECT ParentProcessId FROM Win32_Process WHERE ProcessId="+pid))
                        using(var rows=query.Get()) {
                            var p=rows.Cast<ManagementObject>().SingleOrDefault();
                            if(p==null) return name+" (parent unavailable)";
                            pid=Convert.ToInt32(p["ParentProcessId"]);
                        }
                        if(pid==target.Pid) {
                            using(var parent=Process.GetProcessById(target.Pid)) {
                                if(parent.StartTime.ToUniversalTime().Ticks!=target.Born) return "fixture changed";
                                bool same=string.Equals(process.MainModule.FileName,parent.MainModule.FileName,
                                    StringComparison.OrdinalIgnoreCase);
                                return name+" (fixture descendant, direct="+(depth==0)+", same exe="+same+
                                    ", CrGpuMain="+(same && depth==0?GpuHint(process):"unchecked")+")";
                            }
                        }
                    }
                    return name+" (separate process)";
                }
            } catch (Exception ex) { return "unknown ("+ex.GetType().Name+")"; }
        }

        static void TraceWindow(AutomationElement e,Target target,string path)
        {
            var c=e.Cached;
            var h=new IntPtr(c.NativeWindowHandle);
            var b=c.BoundingRectangle;
            Console.WriteLine("UIA {0} {1}, PID source={2}, offscreen={3}, bounds={4}x{5}",
                path,c.ControlType.ProgrammaticName,Owner(c.ProcessId,target),c.IsOffscreen,b.Width,b.Height);
            if(h==IntPtr.Zero) { Console.WriteLine("  No native handle"); return; }
            int pid;
            if(GetWindowThreadProcessId(h,out pid)==0) { Console.WriteLine("  Native handle expired"); return; }
            var cls=new StringBuilder(256);
            GetClassName(h,cls,cls.Capacity);
            Console.WriteLine("  HWND class={0}, visible={1}, owner={2}, same root={3}, direct child={4}, UIA PID match={5}",
                cls,IsWindowVisible(h),Owner(pid,target),GetAncestor(h,2).ToInt64()==target.Handle,
                GetAncestor(h,1).ToInt64()==target.Handle,pid==c.ProcessId);
        }

        // Metadata only. Never query names, values or descendants of a foreign
        // process or a password control when diagnosing a withheld image.
        static void Inspect(AutomationElement e,Target target,int depth,string path,ref int visited)
        {
            if (++visited>3500 || depth>60) { Console.WriteLine("Tree limit"); return; }
            var c=e.Cached;
            if(c.IsPassword) { Console.WriteLine("Withheld password branch"); return; }
            if(depth==0 || c.ProcessId!=target.Pid || (c.ControlType==ControlType.Document && !c.IsOffscreen))
                TraceWindow(e,target,path);
            if(c.ProcessId!=target.Pid) return;
            if (e.CachedChildren==null) return;
            int index=0;
            foreach (AutomationElement child in e.CachedChildren)
                if (visited<=3500) Inspect(child,target,depth+1,path+"/"+(++index),ref visited);
        }

        static void Diagnose(Shot shot)
        {
            var target=shot.Target;
            if (!Desktop.Current(target)) throw new Exception("Fixture closed.");
            var docs=shot.Nodes.Where(n=>n.Role=="document").ToList();
            var shapes=shot.Nodes.Where(n=>n.Name=="图形" || n.Name=="Shapes").ToList();
            Console.WriteLine("Visible fixture controls: documents={0}, canvases={1} (window-relative pixels)",
                docs.Count,shapes.Count);
            foreach(var n in docs.Concat(shapes))
                Console.WriteLine("  {0}: x={1} y={2} width={3} height={4}",n.Role,n.X,n.Y,n.W,n.H);
            Console.WriteLine("Opt-in artwork candidates: {0}",Desktop.ArtworkChoices(shot,CancellationToken.None).Count);
            Desktop.ArtworkMetadata(shot);
            var hwnd=new IntPtr(target.Handle);
            var seen=new HashSet<IntPtr>();
            int foreign=0, visible=0;
            // Only native siblings directly below the test root, never grandchildren.
            for(var h=GetWindow(hwnd,5);h!=IntPtr.Zero;h=GetWindow(h,2)) {
                if(!seen.Add(h) || seen.Count>128 || GetAncestor(h,1)!=hwnd)
                    throw new Exception("Fixture child windows changed.");
                int pid;
                if(GetWindowThreadProcessId(h,out pid)==0) throw new Exception("Fixture child disappeared.");
                if(pid!=target.Pid) foreign++;
                if(IsWindowVisible(h)) visible++;
            }
            Console.WriteLine("Native direct children={0}, visible={1}, foreign PID={2}",seen.Count,visible,foreign);
            var r=new CacheRequest { TreeScope=TreeScope.Subtree, TreeFilter=Automation.ControlViewCondition };
            r.Add(AutomationElement.ProcessIdProperty);
            r.Add(AutomationElement.IsPasswordProperty);
            r.Add(AutomationElement.IsOffscreenProperty);
            r.Add(AutomationElement.ControlTypeProperty);
            r.Add(AutomationElement.BoundingRectangleProperty);
            r.Add(AutomationElement.NativeWindowHandleProperty);
            var root=AutomationElement.FromHandle(hwnd);
            int visited=0;
            Inspect(root.GetUpdatedCache(r),target,0,"root",ref visited);
            Console.WriteLine("Visited {0} metadata nodes",visited);
        }

        static bool Bound(Shot shot,string url)
        {
            if(url==null) return shot.Target.Title=="AirPilot Canvas "+RunId &&
                shot.Nodes.Count(n=>n.Role=="text" && n.Name=="Clicks: 0")==1;
            return shot.Target.Title.Contains(RunId) &&
                shot.Nodes.Count(n=>n.Role=="document" && n.Name=="AirPilot Lab "+RunId && n.Value==url)==1 &&
                shot.Nodes.Count(n=>n.Role=="text" && n.Name=="Events")==1;
        }

        static IEnumerable<GeometryDrawing> Strokes(DrawingGroup group)
        {
            foreach(var d in group.Children) {
                var shape=d as GeometryDrawing;
                if(shape!=null && shape.Pen!=null && shape.Geometry is RectangleGeometry) yield return shape;
                if(d is DrawingGroup) foreach(var item in Strokes((DrawingGroup)d)) yield return item;
            }
        }

        static Rect Render(Shot shot,Step step,string caption)
        {
            var overlay=new Overlay(shot,step,caption,3500);
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(40) };
            var clock=Stopwatch.StartNew();
            Rect result=Rect.Empty;
            timer.Tick+=delegate {
                if(clock.ElapsedMilliseconds>2200 || !overlay.IsVisible) { frame.Continue=false; return; }
                var drawing=VisualTreeHelper.GetDrawing(overlay);
                if(drawing==null) return;
                foreach(var shape in Strokes(drawing)) {
                    var r=shape.Geometry.Bounds;
                    var a=overlay.PointToScreen(r.TopLeft);
                    var b=overlay.PointToScreen(r.BottomRight);
                    result=new Rect(a,b);
                    result.Offset(-shot.Left,-shot.Top);
                    frame.Continue=false;
                    return;
                }
            };
            try { overlay.Show(); timer.Start(); Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); if(overlay.IsVisible) overlay.Close(); }
            if(result.IsEmpty || Math.Abs(result.Left-step.X)>1 || Math.Abs(result.Top-step.Y)>1 ||
                Math.Abs(result.Right-step.X2)>1 || Math.Abs(result.Bottom-step.Y2)>1)
                throw new Exception("Rendered annotation differs from the physical-pixel plan.");
            return result;
        }

        static void Exercise(Process edge,string url,string language,int port,bool inspect)
        {
            Shot initial=null;
            for(int i=0;i<60;i++) {
                Thread.Sleep(150);
                edge.Refresh();
                if(edge.HasExited) break;
                if(!edge.MainWindowTitle.Contains(RunId)) continue;
                var target=new Target { Pid=edge.Id, Born=edge.StartTime.ToUniversalTime().Ticks,
                    Handle=edge.MainWindowHandle.ToInt64(), Name=edge.ProcessName, Title=edge.MainWindowTitle };
                if (!Desktop.Current(target)) continue;
                var scene=Desktop.Capture(target,false,CancellationToken.None);
                if (Bound(scene,url)) { initial=scene; break; }
            }
            if(initial==null) throw new Exception("Dedicated Edge fixture unavailable.");
            Console.WriteLine("{0} window={1}x{2} controls={3} protected={4}",language,initial.Width,initial.Height,
                initial.Nodes.Count,initial.Sensitive);
            if(inspect) Diagnose(initial);
            if(inspect) {
                // Read metadata again after browser startup. This diagnostic
                // path never requests an image, even when the second scan clears.
                Thread.Sleep(2500);
                var settled=Desktop.Capture(initial.Target,false,CancellationToken.None);
                if(!Bound(settled,url)) throw new Exception("Fixture changed during inspection.");
                Console.WriteLine("After startup: controls={0}, protected={1}",settled.Nodes.Count,settled.Sensitive);
                Diagnose(settled);
                return;
            }
            if(initial.Sensitive) throw new Exception("UNSUPPORTED: protected image. No model request.");
            var shot=Desktop.Capture(initial.Target,true,CancellationToken.None);
            if(!Bound(shot,url) || shot.Surface!=initial.Surface || shot.Sensitive || shot.Jpeg==null)
                throw new Exception("UNSUPPORTED: image unavailable or page changed. No model request.");
            var canvas=shot.Nodes.Single(n=>n.Name==(language=="zh"?"图形":"Shapes"));
            var c=Planner.Defaults("compatible");
            c.Model="airpilot-vision"; c.Endpoint="http://127.0.0.1:"+port+"/v1"; c.SendImage=true;
            string request=language=="zh"?"圈出绿色三角形":"Circle the green triangle";
            var watch=Stopwatch.StartNew();
            var step=Planner.NextAsync(c,shot,request,"","guide",null,CancellationToken.None).GetAwaiter().GetResult();
            if(step.Op!="highlight" || step.Id!=0 || Rules.Writes(step)) throw new Exception("Unexpected operation.");
            // Independent geometry from the HTML canvas, scaled into UIA physical pixels.
            var fresh=Desktop.Capture(initial.Target,true,CancellationToken.None);
            if(!Bound(fresh,url) || !Desktop.SameMark(shot,fresh,step)) throw new Exception("Target changed.");
            var box=Render(shot,step,request);
            double sx=canvas.W/220.0, sy=canvas.H/140.0;
            if(!box.Contains(canvas.X+160*sx,canvas.Y+80*sy) || box.Contains(canvas.X+50*sx,canvas.Y+70*sy))
                throw new Exception("The annotation missed the triangle or included the blue circle.");
            var after=Desktop.Capture(initial.Target,false,CancellationToken.None);
            if(!Bound(after,url) || !Rules.StillBound(shot,after,step)) throw new Exception("Page or events changed.");
            Console.WriteLine("PASS {0} box={1}, canvas={2},{3} {4}x{5}, events=0 ({6} ms)",
                language,box,canvas.X,canvas.Y,canvas.W,canvas.H,watch.ElapsedMilliseconds);
        }

        // A separate image-capable control fixture. Its result is reported
        // independently from Edge, which can contain other processes' panes.
        static int CanvasWindow(string id,string language)
        {
            var app=new Application();
            var window=new Window { Title="AirPilot Canvas "+id, Width=660,Height=405,ShowActivated=false,
                WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.White };
            var group=new DrawingGroup();
            using(var d=group.Open()) {
                d.DrawRectangle(Brushes.White,null,new Rect(0,0,220,140));
                d.DrawEllipse(Brushes.RoyalBlue,null,new Point(50,70),38,38);
                d.DrawGeometry(Brushes.Green,null,Geometry.Parse("M160 20 L115 110 L205 110 Z"));
            }
            var image=new Image { Width=220,Height=140,Source=new DrawingImage(group),
                HorizontalAlignment=language=="zh"?HorizontalAlignment.Left:HorizontalAlignment.Right,
                Margin=new Thickness(45,0,45,0) };
            AutomationProperties.SetName(image,language=="zh"?"图形":"Shapes");
            var log=new TextBlock { Text="Clicks: 0",Margin=new Thickness(24),VerticalAlignment=VerticalAlignment.Bottom };
            window.PreviewMouseDown+=delegate { log.Text="Click detected"; };
            var grid=new Grid(); grid.Children.Add(image); grid.Children.Add(log); window.Content=grid;
            var timeout=new DispatcherTimer { Interval=TimeSpan.FromSeconds(115) };
            timeout.Tick+=delegate { window.Close(); };
            timeout.Start();
            return app.Run(window);
        }

        static void CloseFixture(Process child)
        {
            if(!child.HasExited) child.CloseMainWindow();
            if(!child.WaitForExit(5000)) { child.Kill(); child.WaitForExit(3000); }
        }

        [STAThread]
        static int Main(string[] args)
        {
            if(args[0]=="--canvas") return CanvasWindow(args[1],args[2]);
            if(args[0]=="--fixture") {
                using(var child=Process.Start(new ProcessStartInfo(typeof(BrowserGrounding).Assembly.Location,
                    "--canvas "+RunId+" "+args[1]) { UseShellExecute=false,CreateNoWindow=true })) {
                    try { Exercise(child,null,args[1],int.Parse(args[2]),false); return 0; }
                    catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
                    finally { CloseFixture(child); }
                }
            }
            bool inspect=bool.Parse(args[4]);
            bool software=bool.Parse(args[6]);
            if(software && !inspect) throw new ArgumentException("Software comparison requires metadata-only mode.");
            var root=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            var dir=new DirectoryInfo(Path.Combine(root.FullName,RunId));
            if(dir.Exists || dir.Name!=RunId || dir.Parent.FullName!=root.FullName.TrimEnd(Path.DirectorySeparatorChar))
                throw new Exception("Unsafe or existing Edge profile directory.");
            string url=new Uri(args[1]).AbsoluteUri+"?lang="+args[2]+"&id=A&run="+RunId;
            dir.Create();
            try {
                using(var proxy=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                    proxy.ExclusiveAddressUse=true;
                    proxy.Bind(new IPEndPoint(IPAddress.Loopback,0));
                    var start=new ProcessStartInfo(args[0],"--user-data-dir=\""+dir.FullName+"\" "+
                        "--no-first-run --no-default-browser-check --disable-sync --disable-background-mode "+
                        "--disable-background-networking --disable-component-update --disable-extensions "+
                        "--disable-default-apps --disable-search-engine-choice-screen --force-renderer-accessibility "+
                        (software?"--disable-gpu ":"")+
                        "--proxy-server=http://"+proxy.LocalEndPoint+" --window-size=1240,800 "+
                        (bool.Parse(args[5])?"--app=":"--new-window ")+"\""+url+"\"")
                        { UseShellExecute=false };
                    using(var edge=Process.Start(start)) {
                        try { Exercise(edge,url,args[2],int.Parse(args[3]),inspect); }
                        finally { CloseFixture(edge); }
                    }
                }
                return 0;
            } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally {
                for(int i=0;i<25 && Directory.Exists(dir.FullName);i++) {
                    try { Directory.Delete(dir.FullName,true); }
                    catch(IOException) { if(i==24)throw; Thread.Sleep(200); }
                    catch(UnauthorizedAccessException) { if(i==24)throw; Thread.Sleep(200); }
                }
            }
        }
    }
}
