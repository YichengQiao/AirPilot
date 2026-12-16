// Exercises the production planner and native executor. No Drive mode, global
// input, browser debugging port, persistent profile, live URLs or user documents.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AirPilot;

static class AppTests
{
    static readonly string Base = AppDomain.CurrentDomain.BaseDirectory;
    static readonly CancellationToken Run = CancellationToken.None;
    static int passes;
    static readonly Stopwatch Elapsed = new Stopwatch();

    static void Check(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }

    static void Pass(string label)
    {
        Console.WriteLine("PASS {0:00} {1,5} ms  {2}", ++passes, Elapsed.ElapsedMilliseconds, label);
        Elapsed.Restart();
    }

    sealed class Child : IDisposable
    {
        readonly Process process;
        public readonly Target Target;
        public Child(string file, string options, string caption)
        {
            process = Process.Start(new ProcessStartInfo(file, options) { UseShellExecute = false, WorkingDirectory = Base });
            try
            {
                for (int i = 0; i < 120; i++)
                {
                    Thread.Sleep(100);
                    if (process.HasExited)
                    {
                        // Edge can re-launch itself on Windows. Only adopt its
                        // direct child carrying both one-off fixture arguments.
                        if (!caption.StartsWith("AirPilot-", StringComparison.Ordinal)) break;
                        using (var query = new ManagementObjectSearcher(
                            "SELECT ProcessId,CommandLine FROM Win32_Process WHERE Name='msedge.exe' AND ParentProcessId=" + process.Id))
                        using (var rows = query.Get())
                        {
                            var id = caption.Substring("AirPilot-".Length);
                            var row = rows.Cast<ManagementObject>().SingleOrDefault(p =>
                                Convert.ToString(p["CommandLine"]).Contains("edge-" + id + @"\profile") &&
                                Convert.ToString(p["CommandLine"]).Contains("edge-" + id + "/offline.html"));
                            if (row == null) continue;
                            var child = Process.GetProcessById(Convert.ToInt32(row["ProcessId"]));
                            Check(child.StartTime >= process.StartTime &&
                                string.Equals(child.MainModule.FileName, file, StringComparison.OrdinalIgnoreCase),
                                "Unexpected Edge process");
                            process.Dispose();
                            process = child;
                        }
                    }
                    Target = Desktop.Windows().SingleOrDefault(t => t.Pid == process.Id &&
                        t.Born == process.StartTime.ToUniversalTime().Ticks && t.Title.StartsWith(caption, StringComparison.Ordinal));
                    if (Target == null) continue;
                    Check(string.Equals(process.MainModule.FileName, file, StringComparison.OrdinalIgnoreCase),
                        "Child process path mismatch");
                    return;
                }
                throw new Exception("No unique, isolated window for " + Path.GetFileName(file));
            }
            catch { Dispose(); throw; }
        }

        public Shot Read(bool image = false)
        {
            Check(!process.HasExited && Desktop.Current(Target), "Child process lost");
            var frame = Desktop.Capture(Target, image, Run);
            Check(frame.Target.Title == Target.Title, "Test window title changed");
            return frame;
        }

        public Shot Wait(Func<Shot,bool> predicate, string label)
        {
            Shot frame = null;
            for (int i = 0; i < 30; i++)
            {
                frame = Read();
                if (predicate(frame)) return frame;
                Thread.Sleep(90);
            }
            throw new Exception("No " + label + ". Controls: " + frame.Nodes.Count +
                ", editable: " + frame.Nodes.Count(n => n.Editable) + ", protected: " + frame.Sensitive);
        }

        public void Dispose()
        {
            // The process object belongs to this launch, never a title lookup.
            if (!process.HasExited)
            {
                if (Target != null && Target.Name == "msedge" && Desktop.Current(Target))
                    process.CloseMainWindow();
                if (!process.WaitForExit(Target != null && Target.Name == "msedge" ? 2000 : 0))
                {
                    process.Kill();
                    process.WaitForExit(2000);
                }
            }
            process.Dispose();
        }
    }

    static Step Plan(Shot frame, string command, Step previous = null)
    {
        var step = Local.Parse(frame, command, previous);
        Check(step != null, "Unresolved: " + command);
        Rules.Validate(frame, step);
        var node = Rules.Bound(frame, step);
        Check(node != null && !Rules.Restricted(step, node), "Unbound or restricted step");
        step.Why = node.Name;
        return step;
    }

    static void Perform(Shot frame, Step step)
    {
        Receipt r = Desktop.Execute(frame, step, false, Run);
        Check(r.Verified || step.Op == "click", "No read-back: " + r.Detail);
    }

    static void Refuse(Shot frame, Step step, bool cancel = false)
    {
        try { Desktop.Execute(frame, step, false, new CancellationToken(cancel)); }
        catch (OperationCanceledException) { if (cancel) return; throw; }
        catch (InvalidOperationException) { if (!cancel) return; throw; }
        throw new Exception("Stale or cancelled operation executed");
    }

    static bool Contains(Shot s, string name) { return s.Nodes.Any(n => n.Name == name); }
    static Node Topic(Shot s) { return Local.Find(s, "Topic", true); }
    static Node Notes(Shot s) { return Local.Find(s, "备注", true); }
    static Node Document(Shot s) { return s.Nodes.Single(n => n.Editable); }

    static void Browser(Child app)
    {
        var start = app.Wait(s => Topic(s) != null && Notes(s) != null, "offline form");
        Console.WriteLine("Form sensitivity before mutation: " + start.Sensitive);
        Elapsed.Restart();
        var preview = Plan(start, "Fill Topic with Schedule");
        Check(Topic(app.Read()).Value == "", "Preview changed field");
        Pass("Edge preview only");
        Refuse(start, preview, true);
        Check(Topic(app.Read()).Value == "", "Cancelled write");
        Pass("Edge cancellation");
        Perform(start, preview);
        var English = app.Wait(s => Topic(s).Value == "Schedule" && Contains(s, "Draft Schedule / / loose"), "input event");
        Pass("Edge fill and page-side input event");
        var follow = Plan(English, "改成周一早会", preview);
        Perform(English, follow);
        var Chinese = app.Wait(s => Topic(s).Value == "周一早会", "Chinese correction");
        Pass("Edge cross-language follow-up");
        var old = Plan(Chinese, "Topic改为草稿");
        Perform(Chinese, Plan(Chinese, "Append Topic with “ · 09:30”"));
        var appended = app.Wait(s => Topic(s).Value == "周一早会 · 09:30", "appended topic");
        Pass("Edge append punctuation and time");
        Refuse(Chinese, old);
        Check(Topic(app.Read()).Value == "周一早会 · 09:30" && Local.Parse(app.Read(), "change to stale", follow) == null,
            "Stale follow-up or stale approval");
        Pass("Edge changed value blocks approval and follow-up");
        Perform(appended, Plan(appended, "在备注填入测试一组"));
        var notes = app.Wait(s => Notes(s).Value == "测试一组" && Topic(s).Value == "周一早会 · 09:30", "second field");
        Pass("Edge second named field");
        Perform(notes, Plan(notes, "toggle Pin draft"));
        var pinned = app.Wait(s => Contains(s, "Draft 周一早会 · 09:30 / 测试一组 / pinned"), "checked state in page");
        Pass("Edge checkbox with page-side read-back");
        Perform(pinned, Plan(pinned, "click Review draft"));
        var reviewed = app.Wait(s => Contains(s, "Reviews 1"), "review count");
        Pass("Edge local button with page-side count");
        var pending = Plan(reviewed, "Set Topic to stale");
        Perform(reviewed, Plan(reviewed, "click Replace field"));
        var replaced = app.Wait(s => Contains(s, "Field 2"), "replacement");
        Check(Rules.StillBound(reviewed, replaced, pending), "Test requires identical public field fingerprints");
        Refuse(reviewed, pending);
        Check(Topic(app.Read()).Value == "周一早会 · 09:30", "Wrong field after replacement");
        Pass("Edge replaced DOM node with identical label, bounds and value");
        var hold = Plan(replaced, "Set Topic to stale");
        Perform(replaced, Plan(replaced, "click Protected view"));
        app.Wait(s => Contains(s, "Synthetic lock active") && s.Sensitive, "synthetic password detected");
        var protectedView = app.Read(true);
        Check(protectedView.Sensitive && protectedView.Jpeg == null &&
            protectedView.Nodes.All(n => !(n.Name + n.Value).Contains("Canary")), "Protected data exposed");
        Refuse(replaced, hold);
        Check(Topic(app.Read()).Value == "周一早会 · 09:30" && Contains(app.Read(), "Reviews 1"), "Unexpected action");
        Pass("Edge protected view suppresses pixels and blocks old approval");
    }

    static void Edge()
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            @"Microsoft\Edge\Application\msedge.exe");
        if (!File.Exists(file)) file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Microsoft\Edge\Application\msedge.exe");
        Console.WriteLine("Edge " + FileVersionInfo.GetVersionInfo(file).FileVersion);
        string id = Guid.NewGuid().ToString("N");
        string dir = Path.Combine(Base, "edge-" + id);
        Check(!Directory.Exists(dir) && !File.Exists(dir), "Scratch path already exists");
        Directory.CreateDirectory(dir);
        try
        {
            string html = Path.Combine(dir, "offline.html");
            File.WriteAllText(html, File.ReadAllText(Path.Combine(Base, "AppForm.html")).Replace("TEST_ID", id), Encoding.UTF8);
            string options = "--no-first-run --no-default-browser-check --disable-background-networking " +
                "--disable-sync --window-size=900,700 --user-data-dir=\"" + Path.Combine(dir, "profile") +
                "\" --app=\"" + new Uri(html).AbsoluteUri + "\"";
            using (var child = new Child(file, options, "AirPilot-" + id)) Browser(child);
        }
        finally
        {
            // No sweeping old runs. Only remove the fresh directory for this
            // invocation if its resolved location and contents are as expected.
            var scratch = new DirectoryInfo(dir);
            Check(scratch.FullName == Path.Combine(Base, "edge-" + id) &&
                (scratch.Attributes & FileAttributes.ReparsePoint) == 0 &&
                scratch.GetFileSystemInfos().All(p => (p.Name == "offline.html" || p.Name == "profile") &&
                    (p.Attributes & FileAttributes.ReparsePoint) == 0), "Unexpected profile path or contents");
            for (int i = 0; i < 20 && Directory.Exists(dir); i++)
            {
                try { Directory.Delete(dir, true); }
                catch (IOException) { Thread.Sleep(150); }
                catch (UnauthorizedAccessException) { Thread.Sleep(150); }
            }
            if (Directory.Exists(dir)) Console.Error.WriteLine("Profile in use under .build/apps/edge-" + id);
        }
    }

    static void Editor()
    {
        string path = Path.Combine(Base, "SimpleEditor.exe");
        using (var other = new Child(path, "", "Notepad"))
        {
            Shot final;
            Step late;
            using (var app = new Child(path, "", "Notepad"))
            {
                Elapsed.Restart();
                var before = app.Read();
                var set = Plan(before, "输入练习笔记");
                Check(Document(app.Read()).Value == "", "Preview wrote to editor");
                Pass("Editor preview only");
                Refuse(before, set, true);
                Check(Document(app.Read()).Value == "", "Cancelled editor write");
                Pass("Editor cancellation");
                Perform(before, set);
                var after = app.Read();
                Check(Document(after).Value == "练习笔记" && Document(other.Read()).Value == "" &&
                    app.Target.Title == other.Target.Title && app.Target.Pid != other.Target.Pid, "Wrong editor");
                Pass("Editor Chinese write to one of two identical captions");
                var stale = Plan(after, "type stale");
                Perform(after, Plan(after, "append “ · Draft 🚀”"));
                Check(Document(app.Read()).Value == "练习笔记 · Draft 🚀", "Append mismatch");
                Pass("Editor Unicode append");
                Refuse(after, stale);
                Check(Document(app.Read()).Value == "练习笔记 · Draft 🚀", "Late write overwrote draft");
                Pass("Editor changed value blocks old approval");
                var current = app.Read();
                Perform(current, Plan(current, "type First\r\n第二行"));
                final = app.Read();
                Check(Document(final).Value == "First\r\n第二行", "Line break mismatch");
                Pass("Editor multiline replacement");
                late = Plan(final, "type closed");
            }
            Refuse(final, late);
            Check(Document(other.Read()).Value == "", "Spill to second editor");
            Pass("Editor closed window blocks stale write to same-name survivor");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("Displays: " + Screen.AllScreens.Length);
            if (args.Contains("--edge")) Edge();
            if (args.Contains("--editor")) Editor();
            Check(passes > 0, "No application tests selected");
            Console.WriteLine("Passed {0} application scenarios", passes);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
