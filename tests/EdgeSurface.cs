// Metadata only. No screenshot, model request or input.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access,bool inherit,int tid);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr thread,uint milliseconds);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SetThreadDescription(IntPtr thread,string name);

        internal static bool GpuHintRegression()
        {
            // Exercise the real OS lookup solely inside the test process.
            // A hint must expire on a rename, another owner or thread exit.
            int tid=0;
            bool ok=false;
            IntPtr held=IntPtr.Zero;
            using(var own=Process.GetCurrentProcess()) {
                if(!EdgeSurface.SameSession(own.Id,own.Id) || EdgeSurface.SameSession(own.Id,-1))return false;
                var test=new Thread(()=>{
                    tid=GetCurrentThreadId();
                    var thread=GetCurrentThread();
                    if(SetThreadDescription(thread,"CrGpuMain")<0 ||
                        !EdgeSurface.GpuThread(own.Id) || !EdgeSurface.GpuThread(own.Id) ||
                        EdgeSurface.LiveGpuThread(-1,tid) || SetThreadDescription(thread,"Renamed")<0 ||
                        EdgeSurface.GpuThread(own.Id) || SetThreadDescription(thread,"CrGpuMain")<0)return;
                    ok=EdgeSurface.GpuThread(own.Id);
                    held=OpenThread(0x100800,false,tid);
                });
                test.Start();test.Join();
                // Keep the terminated object alive so a stale ID cannot pass
                // just because the OS already discarded its thread object.
                if(held==IntPtr.Zero)return false;
                try {
                    return ok && WaitForSingleObject(held,2000)==0 &&
                        !EdgeSurface.LiveGpuThread(own.Id,tid) && !EdgeSurface.GpuThread(own.Id);
                } finally { CloseHandle(held); }
            }
        }

        internal static bool FragmentRegression()
        {
            int[] host={42,92,4,0,0,765}, expected={42,92,4,5,1,18}, relative={3,5,1,18};
            if(!EdgeProvider.Matches(92,host,expected,relative) ||
                EdgeProvider.Matches(93,host,expected,relative) ||
                EdgeProvider.Matches(92,null,expected,relative) ||
                EdgeProvider.Matches(92,host,null,relative) ||
                EdgeProvider.Matches(92,host,expected,null))return false;
            for(int i=0;i<expected.Length;i++) {
                var other=(int[])expected.Clone();
                other[i]++;
                if(EdgeProvider.Matches(92,host,other,relative) ||
                    EdgeProvider.Matches(92,host,expected.Take(i).ToArray(),relative))return false;
            }
            for(int i=0;i<relative.Length;i++) {
                var other=(int[])relative.Clone();
                other[i]++;
                if(EdgeProvider.Matches(92,host,expected,other) ||
                    EdgeProvider.Matches(92,host,expected,relative.Take(i).ToArray()))return false;
            }
            return true;
        }

        internal static bool GuideBoundsRegression()
        {
            var window=new NativeRect { Left=-1900,Top=-25,Right=500,Bottom=1500 };
            var child=new NativeRect { Left=-1884,Top=-25,Right=572,Bottom=1533 };
            var marker=new NativeRect { Left=-1884,Top=-25,Right=500,Bottom=1500 };
            if(SurfaceBounds(window,child,null) || !SurfaceBounds(window,child,marker))return false;
            marker.Right++;
            if(SurfaceBounds(window,child,marker))return false;
            marker.Right--;marker.Left--;
            if(SurfaceBounds(window,child,marker))return false;
            marker.Left++;marker.Top=marker.Bottom;
            if(SurfaceBounds(window,child,marker))return false;
            child.Right=500;child.Bottom=1500;
            return SurfaceBounds(window,child,null);
        }
    }

    static class EdgeSurfaceTests
    {
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, int kind);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int kind);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        static int passed;
        static void Check(bool ok, string note)
        {
            if (!ok) throw new Exception(note);
            passed++;
        }

        static void Reject(Target target, string reason, params Tuple<int,long>[] panes)
        {
            Check(!Desktop.BrowserCompositor(target, panes), "Accepted " + reason);
        }

        static void Offline()
        {
            Check(Desktop.GpuHintRegression(),"Stale or mismatched GPU thread or session accepted");
            Check(Desktop.FragmentRegression(),"Renderer, document or node mismatch accepted");
            Check(Desktop.GuideBoundsRegression(),"Guide clipping widened a whole-window approval");
            Check(Desktop.DriveOrigin("https://example.test:8443/private?query=x#target")=="https://example.test:8443","Origin");
            Check(Desktop.DriveOrigin("https://example.test:443/path")=="https://example.test","Default port");
            Check(Desktop.DriveOrigin("file:///C:/fixtures/lab.html?private")=="file://","Local file");
            Check(Desktop.DriveOrigin("https://例子.test")=="https://xn--fsqu00a.test","IDN");
            foreach(string url in new[]{null,"","https://name@host.test/","file://share/path","edge://settings","about:blank","data:text/plain,hi"})
                Check(Desktop.DriveOrigin(url)==null,"Unsafe or missing origin");
            var invalid = new Target { Name = "msedge", Born = 1, Handle = -1, Pid = -1 };
            Check(!Desktop.BrowserCompositor(null, null), "Missing arguments");
            Check(!Desktop.BrowserCompositor(invalid, null), "Missing panes");
            Reject(invalid, "empty list");
            Reject(invalid, "unknown window", Tuple.Create(1, 1L));
            Reject(invalid, "unidentified process", Tuple.Create(0, 0L));
            Reject(invalid, "missing pane", new Tuple<int,long>[] { null });
            Reject(invalid, "two different panes", Tuple.Create(1, 1L), Tuple.Create(1, 2L));
            var root = new IntPtr(10);
            var popup = new IntPtr(11);
            var independent = new IntPtr(12);
            Check(Desktop.EdgeOwnedPopup(root, popup, root, root), "Missed a direct owner");
            Check(Desktop.EdgeOwnedPopup(root, popup, root, IntPtr.Zero), "Missed the direct owner during a root change");
            Check(Desktop.EdgeOwnedPopup(root, popup, independent, root), "Missed a nested owner");
            Check(!Desktop.EdgeOwnedPopup(root, root, IntPtr.Zero, root), "Root treated as its own popup");
            Check(!Desktop.EdgeOwnedPopup(root, independent, IntPtr.Zero, independent), "Independent window treated as a popup");
            Console.WriteLine("PASS {0} renderer, compositor and popup checks", passed);
        }

        static void Read(AutomationElement element, int browser, List<Tuple<int,long>> panes, ref int visited)
        {
            if (++visited > 3500) throw new Exception("Incomplete metadata");
            var c = element.Cached;
            if (c.IsPassword) throw new Exception("Protected control");
            if (c.ProcessId != browser)
            {
                if (c.ControlType != ControlType.Pane) throw new Exception("Foreign non-pane");
                panes.Add(Tuple.Create(c.ProcessId, (long)c.NativeWindowHandle));
                return;
            }
            if (element.CachedChildren == null) return;
            foreach (AutomationElement child in element.CachedChildren) Read(child, browser, panes, ref visited);
        }

        static void Probe(Target t, bool noTranslation)
        {
            var shot = Desktop.Capture(t, false, CancellationToken.None);
            Check(shot.Sensitive && shot.Jpeg == null, "Normal window protection changed");
            Check(shot.Nodes.Count(n => n.Role == "document") == 1, "Expected one visible document");
            var request = new CacheRequest { TreeScope = TreeScope.Subtree, TreeFilter = Automation.ControlViewCondition };
            request.Add(AutomationElement.ProcessIdProperty);
            request.Add(AutomationElement.NativeWindowHandleProperty);
            request.Add(AutomationElement.ControlTypeProperty);
            request.Add(AutomationElement.IsPasswordProperty);
            var root = new IntPtr(t.Handle);
            var panes = new List<Tuple<int,long>>();
            int visited = 0;
            Read(AutomationElement.FromHandle(root).GetUpdatedCache(request), t.Pid, panes, ref visited);
            var local = panes.Single(p => GetAncestor(new IntPtr(p.Item2), 2) == root);
            bool visiblePopup = false;
            foreach (var p in panes.Where(p => p != local))
            {
                var other = GetAncestor(new IntPtr(p.Item2), 2);
                bool owned = GetWindow(other, 4) != IntPtr.Zero;
                bool sameOwner = GetAncestor(other, 3) == root;
                Console.WriteLine("Second root owned={0}, root owner is target={1}, same GPU PID={2}",
                    owned, sameOwner, p.Item1 == local.Item1);
                visiblePopup |= IsWindowVisible(other) && (sameOwner || GetWindow(other, 4) == root);
            }
            var watch = Stopwatch.StartNew();
            bool classified = Desktop.BrowserCompositor(t, panes);
            Console.WriteLine("UIA panes={0}, compositor={1}, whole-window protected={2}, {3} ms",
                panes.Count, classified, shot.Sensitive, watch.ElapsedMilliseconds);
            if (panes.Count == 1) Check(classified, "Verified Edge GPU child unavailable");
            else Check(!classified, "Multiple panes admitted");
            // Simulate a stale UIA inventory missing a newly opened popup.
            // The independent HWND check must still reject the remaining pane.
            if (visiblePopup) Reject(t, "visible popup omitted from the UIA cache", local);
            if (noTranslation) Check(panes.Count == 1 && classified, "Expected a single verified renderer without translation UI");
            Check(!Desktop.BrowserCompositor(t, null), "Missing pane inventory accepted");
            Reject(t, "null list entry", new Tuple<int,long>[] { null });
            Reject(t, "empty list");
            Reject(t, "missing PID", Tuple.Create(0, local.Item2));
            Reject(t, "missing HWND", Tuple.Create(local.Item1, 0L));
            Reject(t, "main process as compositor", Tuple.Create(t.Pid, local.Item2));
            Reject(t, "forged window PID", Tuple.Create(Process.GetCurrentProcess().Id, local.Item2));
            Reject(t, "root window as compositor", Tuple.Create(local.Item1, t.Handle));
            Reject(t, "duplicate pane", local, local);
            Reject(t, "excess panes", local, local, local);
            Reject(t, "mismatched GPU processes", local, Tuple.Create(t.Pid, t.Handle));
            Reject(new Target { Pid=t.Pid, Handle=t.Handle, Born=t.Born+1, Name=t.Name }, "other process run", local);
            Reject(new Target { Pid=t.Pid, Handle=t.Handle, Born=t.Born, Name="other" }, "wrong browser", local);
            foreach (var p in panes.Where(p => p != local)) Reject(t, "other root only", p);
            var after = Desktop.Capture(t, false, CancellationToken.None);
            Check(after.Sensitive && after.Jpeg == null, "Compositor result changed general capture policy");
            Console.WriteLine("PASS {0} live ownership checks", passed);
        }

        static void Live(string[] args)
        {
            string token = Guid.NewGuid().ToString("N");
            var parent = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            var dir = new DirectoryInfo(Path.Combine(parent.FullName, token));
            if (dir.Exists || dir.Name != token || dir.Parent.FullName != parent.FullName.TrimEnd(Path.DirectorySeparatorChar))
                throw new Exception("Unsafe fixture path");
            string url = new Uri(args[1]).AbsoluteUri + "?lang=" + args[2] + "&id=A&run=" + token;
            dir.Create();
            try
            {
                using (var proxy = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    proxy.ExclusiveAddressUse = true;
                    proxy.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    var start = new ProcessStartInfo(args[0], "--user-data-dir=\"" + dir.FullName + "\" " +
                        "--no-first-run --no-default-browser-check --disable-sync --disable-background-mode " +
                        "--disable-background-networking --disable-component-update --disable-extensions " +
                        "--disable-default-apps --disable-search-engine-choice-screen --force-renderer-accessibility " +
                        (bool.Parse(args[4]) ? "--disable-features=msEdgeTranslate " : "") +
                        "--proxy-server=http://" + proxy.LocalEndPoint + " --window-size=1240,800 " +
                        (bool.Parse(args[3]) ? "--app=" : "--new-window ") + "\"" + url + "\"") { UseShellExecute=false };
                    using (var browser = Process.Start(start))
                    try
                    {
                        for (int i=0; i<60; i++)
                        {
                            Thread.Sleep(150);
                            browser.Refresh();
                            if (browser.HasExited) break;
                            if (!browser.MainWindowTitle.Contains(token)) continue;
                            Thread.Sleep(1800);
                            browser.Refresh();
                            if (!browser.MainWindowTitle.Contains(token)) break;
                            var t = new Target { Handle=browser.MainWindowHandle.ToInt64(), Pid=browser.Id,
                                Born=browser.StartTime.ToUniversalTime().Ticks, Name=browser.ProcessName };
                            if (!Desktop.Current(t)) break;
                            Console.WriteLine("Dedicated Edge {0}, app={1}, noTranslation={2}", args[2], args[3], args[4]);
                            Probe(t, bool.Parse(args[4]));
                            return;
                        }
                        throw new Exception("Dedicated Edge window unavailable");
                    }
                    finally
                    {
                        if (!browser.HasExited) browser.CloseMainWindow();
                        if (!browser.WaitForExit(5000)) { browser.Kill(); browser.WaitForExit(3000); }
                    }
                }
            }
            finally
            {
                for (int i=0; i<25 && Directory.Exists(dir.FullName); i++)
                {
                    try { Directory.Delete(dir.FullName, true); }
                    catch (IOException) { if (i==24) throw; Thread.Sleep(200); }
                    catch (UnauthorizedAccessException) { if (i==24) throw; Thread.Sleep(200); }
                }
            }
        }

        [STAThread] static int Main(string[] args)
        {
            try { if (args.Length == 0) Offline(); else Live(args); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
