// Uses real Edge UI Automation, with two local pages in a brand-new profile.
// Each mutating step is a named background action. No mouse, keys, model or screenshots.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AirPilot;

static class EdgeTests
{
    static readonly string Marker = "AirPilot-" + Guid.NewGuid().ToString("N");
    static readonly string Folder = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Marker));
    static readonly CancellationToken Live = CancellationToken.None;
    static readonly string Label = Marker + " Title";
    static readonly Stopwatch Timer = new Stopwatch();

    static string Form(string id)
    {
        string path = Path.Combine(Folder, id + ".html");
        File.WriteAllText(path, "<!doctype html><meta charset=utf-8>" +
            "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'\">" +
            "<title>" + Marker + "</title><h1>" + id + "</h1>" +
            "<input autocomplete=off aria-label='" + Label + "' value='Monday sync'>", Encoding.UTF8);
        return new Uri(path).AbsoluteUri;
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Passed(string name)
    {
        Console.WriteLine("OK {0} ({1} ms)",name,Timer.ElapsedMilliseconds);
        Timer.Restart();
    }

    static Node Field(Shot s)
    {
        return s.Nodes.Single(n=>n.Name==Label && n.Role=="field" && n.Editable && n.Enabled);
    }

    static Node[] Tabs(Shot s)
    {
        // Edge may append accessibility status text after a tab is selected.
        // Require exactly two tabs and our unique title on each. Read also
        // requires the exact file URL, document title and synthetic edit.
        var tabs=s.Nodes.Where(n=>n.Role=="tabitem").ToArray();
        return tabs.Length==2 && tabs.All(n=>n.Enabled && n.Name.StartsWith(Marker,StringComparison.Ordinal) &&
            (n.Name.Length==Marker.Length || !char.IsLetterOrDigit(n.Name[Marker.Length]))) ? tabs : new Node[0];
    }

    // Never enumerate other windows. Require the fresh process, exact local document
    // URL and unguessable accessible name before resolving a writable control.
    static Shot Read(Target t, string url)
    {
        for (int i=0;i<40;i++) {
            Shot s;
            try { s=Desktop.Capture(t,false,Live); }
            catch (InvalidOperationException ex) {
                // UIA can return a transient, incomplete cache during a tab switch.
                // Retry only the read and only for errors from the UIA cache parser.
                if (!(ex.InnerException is IndexOutOfRangeException) ||
                    ex.InnerException.Source!="UIAutomationClient" || i==39) throw;
                Thread.Sleep(100);
                continue;
            }
            if (s.Target.Title.Contains(Marker) && Tabs(s).Length==2 &&
                s.Nodes.Count(n=>n.Role=="document" && n.Name==Marker && n.Value==url)==1 &&
                s.Nodes.Any(n=>n.Name==Label && n.Editable)) {
                Field(s);
                return s;
            }
            if (i==15 || i==39) {
                Console.WriteLine("Wait: title={0}, tabs={1}, document={2}, field={3}",s.Target.Title.Contains(Marker),
                    string.Join(",",s.Nodes.Where(n=>n.Role=="tabitem").Select(n=>n.Name.Contains(Marker)?"named-"+n.Name.Length:"other")),
                    string.Join(",",s.Nodes.Where(n=>n.Role=="document").Select(n=>n.Value==url?"matched":n.Value.Contains(Marker)?"fixture":"external")),
                    s.Nodes.Count(n=>n.Name==Label && n.Editable));
            }
            Thread.Sleep(100);
        }
        throw new Exception("Cannot identify the two tabs, file URL and editable fixture.");
    }

    static Step Edit(Shot shot, string command, Step previous, string expected)
    {
        var step=Local.Parse(shot,command,previous);
        Rules.Validate(shot,step);
        Check(step.Op=="set" && step.Text==expected && Rules.Bound(shot,step)==Field(shot),
            "Edit must resolve to the fixture field only.");
        return step;
    }

    static void Stale(Shot shot, Step step)
    {
        try { Desktop.Execute(shot,step,false,Live); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Stale write was accepted.");
    }

    static void Exercise(Process edge, string first, string other)
    {
        Target target = null;
        for (int i=0; i<80; i++) {
            Thread.Sleep(150);
            edge.Refresh();
            if (edge.HasExited) throw new Exception("Dedicated Edge process exited.");
            if (!edge.MainWindowTitle.Contains(Marker)) continue;
            target = new Target { Pid=edge.Id, Born=edge.StartTime.ToUniversalTime().Ticks,
                Handle=edge.MainWindowHandle.ToInt64(), Title=edge.MainWindowTitle, Name=edge.ProcessName };
            if (Desktop.Current(target)) break;
        }
        if (target == null || !Desktop.Current(target)) throw new Exception("Isolated window unavailable.");
        Read(target,first);
        Timer.Restart();
        var start=Read(target,first);
        var edit=Edit(start,"在"+Label+"填入周五例会",null,"周五例会");
        var stale=Edit(start,"Fill "+Label+" with Blocked",null,"Blocked");
        Check(Field(start).Value=="Monday sync" && Field(Read(target,first)).Value=="Monday sync","Preview changed the field.");
        Passed("Local preview unchanged");
        bool cancelled=false;
        try { Desktop.Execute(start,edit,false,new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled=true; }
        Check(cancelled && Field(Read(target,first)).Value=="Monday sync","Cancellation failed.");
        Passed("Cancelled write");
        var receipt=Desktop.Execute(start,edit,false,Live);
        var changed=Read(target,first);
        Check(receipt.Verified && Field(changed).Value==edit.Text,"Chinese write mismatch.");
        Passed("Chinese background write and read-back");
        Stale(start,stale);
        Check(Field(Read(target,first)).Value==edit.Text,"Old value overwritten.");
        Passed("Stale value refused");
        var previous=Desktop.FollowUp(start,edit,receipt);
        var correction=Edit(changed,"Change to Monday sync",previous,"Monday sync");
        var corrected=Desktop.Execute(changed,correction,false,Live);
        var beforeSwitch=Read(target,first);
        Check(corrected.Verified && Field(beforeSwitch).Value==correction.Text,"Follow-up mismatch.");
        Passed("English follow-up and read-back");
        Check(Local.Parse(beforeSwitch,"改成不可写入",previous)==null,"Follow-up ignored a changed value.");
        Passed("Follow-up after value change refused");
        var context=Desktop.FollowUp(changed,correction,corrected);
        var pending=Edit(beforeSwitch,"改成不可写入",context,"不可写入");
        var select=new Step { Op="click",Id=Tabs(beforeSwitch)[1].Id };
        Desktop.Execute(beforeSwitch,select,false,Live);
        Thread.Sleep(200); // UIA tab selection returns before Edge publishes the new document.
        var afterSwitch=Read(target,other);
        Check(beforeSwitch.Target.Title==afterSwitch.Target.Title &&
            Field(afterSwitch).Id==Field(beforeSwitch).Id && Field(afterSwitch).Value==Field(beforeSwitch).Value,
            "Tabs must have identical titles, local field IDs and values.");
        Passed("Switched same-title tabs via accessibility");
        Stale(beforeSwitch,pending);
        Check(Field(Read(target,other)).Value==correction.Text,"Other tab changed.");
        Passed("Stale tab write refused");
        Check(Local.Parse(afterSwitch,"改成不可写入",context)==null,"Cross-tab follow-up accepted.");
        Passed("Cross-tab follow-up refused");
        var delayed=Edit(afterSwitch,"Fill "+Label+" with Blocked",null,"Blocked");
        Check(edge.CloseMainWindow() && edge.WaitForExit(5000) && !Desktop.Current(target),
            "Dedicated browser did not close.");
        Stale(afterSwitch,delayed);
        Passed("Closed-window write refused");
    }

    static void Run(string exe, EndPoint proxy)
    {
        var run = new DirectoryInfo(Folder);
        Check(run.Parent.FullName==new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).FullName.TrimEnd(Path.DirectorySeparatorChar)
            && run.Name==Marker && !run.Exists,"Unsafe or existing fixture folder.");
        Directory.CreateDirectory(Folder);
        try {
            string first=Form("First"),other=Form("Other");
            var start = new ProcessStartInfo(exe,
                "--user-data-dir=\"" + Path.Combine(Folder,"profile") + "\" --no-first-run --no-default-browser-check " +
                "--disable-sync --disable-background-networking --disable-background-mode --disable-component-update " +
                "--disable-extensions --disable-default-apps --disable-search-engine-choice-screen " +
                "--proxy-server=http://" + proxy + " --force-renderer-accessibility --new-window " +
                "\"" + first + "\" \"" + other + "\"") { UseShellExecute=false };
            using (var edge = Process.Start(start)) {
                try { Exercise(edge,first,other); }
                finally {
                    if (!edge.HasExited) edge.CloseMainWindow();
                    if (!edge.WaitForExit(5000)) {
                        edge.Kill();
                        edge.WaitForExit(3000);
                    }
                }
            }
        } finally {
            for (int i=0;i<25 && Directory.Exists(Folder);i++) {
                try { Directory.Delete(Folder,true); }
                catch (IOException) { if (i==24) throw; Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { if (i==24) throw; Thread.Sleep(200); }
            }
        }
    }

    [STAThread]
    static int Main()
    {
        string exe = new[] {Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles}
            .Select(root=>Path.Combine(Environment.GetFolderPath(root),@"Microsoft\Edge\Application\msedge.exe"))
            .FirstOrDefault(File.Exists);
        if (exe==null) { Console.WriteLine("SKIP Edge not installed"); return 0; }
        Console.WriteLine("Edge " + FileVersionInfo.GetVersionInfo(exe).ProductVersion);
        try {
            // Reserve an unused loopback TCP port without listening. Browser requests
            // to the proxy fail locally. The fixtures themselves only use file: URLs.
            using (var sink=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                sink.ExclusiveAddressUse=true;
                sink.Bind(new IPEndPoint(IPAddress.Loopback,0));
                Run(exe,sink.LocalEndPoint);
            }
            Console.WriteLine("PASS Edge offline workflow");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
