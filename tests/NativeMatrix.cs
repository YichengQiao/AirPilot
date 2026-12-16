// This harness only addresses windows created by this executable. The child
// reports changes independently of the planner's and executor's return codes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AirPilot;

class NativeMatrix
{
    const string Caption = "AirPilot · Regression fixture";
    const string Masked = "private-test-canary";
    static readonly CancellationToken Run = CancellationToken.None;

    sealed class FormUnderTest : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    class Table : ListBox
    {
        public string Log;
        protected override void WndProc(ref Message m)
        {
            int first = m.Msg == 0x20a ? TopIndex : -1;
            base.WndProc(ref m);
            if (first >= 0)
                File.AppendAllText(Log, "wheel " + first + " " + TopIndex + " " +
                    (short)(m.WParam.ToInt64() >> 16) + "\n");
        }
    }

    static void Window(string log, bool protectedForm)
    {
        Application.EnableVisualStyles();
        var form = new FormUnderTest { Text = Caption, ClientSize = new Size(460,450),
            FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false, Left = protectedForm ? 12 : 40, Top = 12 };
        var notes = new TextBox { AccessibleName = "Notes", Left = 16, Top = 12, Width = 428, Height = 48, Multiline = true };
        var title = new TextBox { AccessibleName = "标题", Left = 16, Top = 66, Width = 428 };
        var include = new CheckBox { AccessibleName = "Include", Text = "Include", Left = 16, Top = 100 };
        var pin = new CheckBox { AccessibleName = "置顶", Text = "置顶", Left = 130, Top = 100 };
        var apply = new Button { AccessibleName = "Apply", Text = "Apply", Left = 16, Top = 131 };
        var verify = new Button { AccessibleName = "校验", Text = "校验", Left = 130, Top = 131 };
        var table = new Table { AccessibleName = "Rows", Log = log, Left = 16, Top = 178, Width = 428, Height = 260 };
        for (int i = 0; i < 300; i++) table.Items.Add("Offline row " + i);
        form.Controls.AddRange(new Control[] { notes, title, include, pin, apply, verify, table });
        if (protectedForm)
        {
            var password = new TextBox { AccessibleName = "Do not expose", Left = 221, Top = 130, Width = 210,
                UseSystemPasswordChar = true, Text = Masked };
            password.TextChanged += delegate { File.AppendAllText(log, "password touched\n"); };
            form.Controls.Add(password);
        }
        Action<string> emit = line => File.AppendAllText(log, line + "\n");
        notes.TextChanged += delegate { emit("notes " + Encode(notes.Text)); };
        title.TextChanged += delegate { emit("title " + Encode(title.Text)); };
        include.CheckedChanged += delegate { emit("include " + include.Checked); };
        pin.CheckedChanged += delegate { emit("pin " + pin.Checked); };
        apply.Click += delegate { emit("applied"); };
        verify.Click += delegate { emit("checked"); };
        var drift = new System.Windows.Forms.Timer { Interval = 50 };
        drift.Tick += delegate {
            if (!File.Exists(log + ".shift")) return;
            drift.Stop();
            if (form.ActiveControl != notes) return;
            form.ActiveControl = title;
            if (form.ActiveControl == title) File.WriteAllText(log + ".moved", "Notes to title");
        };
        var deadline = new System.Windows.Forms.Timer { Interval = 600000 };
        deadline.Tick += delegate { form.Close(); };
        form.Shown += delegate {
            table.TopIndex = 120;
            form.ActiveControl = notes;
            emit("ready");
            drift.Start();
            deadline.Start();
        };
        Application.Run(form);
    }

    static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }

    static void Require(bool expected, string message)
    {
        if (!expected) throw new Exception(message);
    }

    sealed class Fixture : IDisposable
    {
        readonly Process child;
        readonly string log;
        public readonly Target Target;
        public int ClearEvents;
        public Fixture(bool secure)
        {
            log = Path.GetTempFileName();
            child = Process.Start(new ProcessStartInfo(typeof(NativeMatrix).Assembly.Location,
                "--fixture " + (secure ? "secure" : "normal") + " \"" + log + "\"")
                { UseShellExecute = false, CreateNoWindow = true });
            try
            {
                for (int i = 0; i < 120; i++)
                {
                    Thread.Sleep(50);
                    if (new FileInfo(log).Length == 0) continue;
                    Target = Desktop.Windows().SingleOrDefault(t => t.Pid == child.Id && t.Title == Caption);
                    if (Target != null && Lines().FirstOrDefault() == "ready") return;
                }
                throw new TimeoutException("Fixture did not start");
            }
            catch { Dispose(); throw; }
        }
        public string[] Lines()
        {
            for (int i = 0; ; i++)
            {
                try { return File.ReadAllLines(log); }
                catch (IOException) { if (i >= 20) throw; Thread.Sleep(10); }
            }
        }
        public void One(int previous, string expected)
        {
            string[] logs = Lines();
            for (int i = 0; i < 80 && logs.Length <= previous; i++)
            {
                Thread.Sleep(25);
                logs = Lines();
            }
            // Native multiline EDIT raises EN_CHANGE for the deletion of the
            // selected span before the second EN_CHANGE containing its replacement.
            if (expected.StartsWith("notes ") && logs.Length == previous + 2 && logs[previous] == "notes ")
            {
                previous++;
                ClearEvents++;
            }
            Require(logs.Length == previous + 1, "Expected one final event, saw " +
                (logs.Length - previous) + ": " + string.Join(", ", logs.Skip(previous)));
            string actual = logs.Last();
            if (expected.StartsWith("wheel "))
            {
                int count = int.Parse(expected.Substring(6));
                string[] parts = actual.Split(' ');
                Require(parts[0] == "wheel" && int.Parse(parts[3]) == -120 * count &&
                    (int.Parse(parts[2])-int.Parse(parts[1])) * count > 0, "Wheel mismatch: " + actual);
            }
            else Require(actual == expected, "Expected " + expected + ", got " + actual);
        }
        public Shot Read(bool image = false)
        {
            try { return Desktop.Capture(Target, image, Run); }
            catch (Exception ex)
            {
                throw new Exception("Cannot capture fixture " + child.Id + " (exited=" + child.HasExited +
                    ", current=" + Desktop.Current(Target) + ").", ex);
            }
        }
        public void ShiftActiveControl()
        {
            File.WriteAllText(log + ".shift", "move");
            for (int i = 0; i < 80 && !File.Exists(log + ".moved"); i++) Thread.Sleep(25);
            Require(File.Exists(log + ".moved"), "Fixture did not switch its active control");
        }
        public void Dispose()
        {
            if (!child.HasExited) child.CloseMainWindow();
            if (!child.WaitForExit(1000)) { child.Kill(); child.WaitForExit(); }
            child.Dispose();
            File.Delete(log);
            File.Delete(log + ".shift");
            File.Delete(log + ".moved");
        }
    }

    static readonly List<long> PreviewMs = new List<long>();
    static int completed, guides;
    static void Tasks(int round)
    {
        using (var f = new Fixture(false))
        {
            int index = 0;
            Step last = null;
            Action<string,string> act = (command, expected) =>
            {
                Console.Write("{0}.{1:00} {2} ", round, ++index, command);
                int previous = f.Lines().Length;
                var watch = Stopwatch.StartNew();
                Shot frame = f.Read();
                Step step = Local.Parse(frame, command, last);
                if (step == null) foreach (Node n in frame.Nodes)
                    Console.WriteLine("#{0} {1} '{2}' editable={3}", n.Id, n.Role, n.Name, n.Editable);
                Require(step != null && Rules.Writes(step), "Missing action");
                Rules.Validate(frame, step);
                PreviewMs.Add(watch.ElapsedMilliseconds);
                Node node = Rules.Bound(frame, step);
                Require(!Rules.Restricted(step, node), "Unexpected restricted action");
                Receipt receipt = Desktop.Execute(frame, step, false, Run);
                f.One(previous, expected);
                if (step.Op != "click" && step.Op != "scroll")
                    Require(receipt.Verified, "Unverified state");
                last = new Step { Op = step.Op, Id = step.Id, Text = step.Text, Amount = step.Amount, Why = node == null ? "" : node.Name };
                completed++;
                Console.WriteLine("OK");
            };
            act("Fill Notes with Team planning", "notes " + Encode("Team planning"));
            act("在标题填入晨间记录", "title " + Encode("晨间记录"));
            act("Append Notes with “ · 09:30”", "notes " + Encode("Team planning · 09:30"));
            act("标题追加“ · 一组”", "title " + Encode("晨间记录 · 一组"));
            act("Set Notes to 中文 English 123", "notes " + Encode("中文 English 123"));
            act("标题改为研究纪要", "title " + Encode("研究纪要"));
            var changed = f.Read();
            Rules.Bound(changed, last).Value = "Manually edited";
            Require(Local.Parse(changed, "改成实验室会议", last) == null, "Follow-up accepted a stale value");
            act("改成实验室会议", "title " + Encode("实验室会议"));
            act("change to Design Review", "title " + Encode("Design Review"));
            act("Fill Notes with 你好，世界！", "notes " + Encode("你好，世界！"));
            act("Append Notes with 🛫", "notes " + Encode("你好，世界！🛫"));
            act("请把标题设为“周五 15:00”", "title " + Encode("周五 15:00"));
            act("Fill Notes with alpha\r\nbeta", "notes " + Encode("alpha\r\nbeta"));
            int id = f.Read().Nodes.Single(n => n.Name == "Notes").Id;
            act("set #" + id + " to #42", "notes " + Encode("#42"));
            act("please append Notes with “ / done”", "notes " + Encode("#42 / done"));
            act("在标题输入框写入迭代 A", "title " + Encode("迭代 A"));
            act("将标题替换为完成", "title " + Encode("完成"));
            act("toggle Include", "include True");
            act("切换开关置顶", "pin True");
            act("切换开关Include", "include False");
            act("toggle 置顶", "pin False");
            act("click Apply", "applied");
            act("点击校验按钮", "checked");
            act("点一下Apply", "applied");
            act("please click 校验", "checked");
            act("scroll down 1", "wheel 1");
            act("向上滚动一格", "wheel -1");
            act("scroll down", "wheel 3");
            act("再来一次", "wheel 3");
            act("向上滚动三格", "wheel -3");
            act("scroll up 3 notches", "wheel -3");
            Require(index == 30, "Incorrect task count");
            int mark = f.Lines().Length;
            var scene = f.Read();
            foreach (string phrase in new[] { "高亮标题", "point at Notes" })
            {
                Step guide = Local.Parse(scene, phrase, null);
                Require(guide != null && !Rules.Writes(guide) && Rules.Bound(scene, guide).Editable, "Guide target");
                Refuses(scene, guide, Run);
                guides++;
            }
            Thread.Sleep(150);
            Console.WriteLine("Intermediate clear events: " + f.ClearEvents);
            Require(mark == 31 + f.ClearEvents && f.Lines().Length == mark, "Duplicate or unexpected action");
        }
    }

    static void Refuses(Shot shot, Step step, CancellationToken token)
    {
        try { Desktop.Execute(shot, step, false, token); }
        catch (InvalidOperationException) { return; }
        catch (OperationCanceledException) { if (token.IsCancellationRequested) return; throw; }
        throw new Exception("Expected rejection");
    }

    static int guardRounds;
    static void Boundaries()
    {
        using (var other = new Fixture(true))
        {
            for (int i = 0; i < 20; i++)
            {
                var secure = other.Read(true);
                Require(secure.Sensitive && secure.Jpeg == null &&
                    secure.Nodes.All(n => n.Name != "Do not expose" && n.Value != Masked), "Password exposed");
                Refuses(secure, new Step { Op = "scroll", Amount = 1 }, Run);
                var late = new Step { Op = "click" };
                Shot snapshot;
                using (var target = new Fixture(false))
                {
                    Require(target.Target.Title == other.Target.Title && target.Target.Name == other.Target.Name &&
                        target.Target.Handle != other.Target.Handle && target.Target.Pid != other.Target.Pid,
                        "Could not reproduce duplicate names");
                    var frame = target.Read();
                    string value = "unique " + i;
                    Step write = Local.Parse(frame, "Fill Notes with " + value, null);
                    Require(write != null, "No Notes field");
                    Refuses(frame, write, new CancellationToken(true));
                    Require(target.Lines().Length == 1, "Cancelled write changed the target");
                    // Change the form's active control after preview. The named
                    // write must still go only to Notes in this process.
                    target.ShiftActiveControl();
                    Require(Desktop.Execute(frame, write, false, Run).Verified, "Did not verify intended field");
                    target.One(1, "notes " + Encode(value));
                    Refuses(frame, Local.Parse(frame, "Fill Notes with stale", null), Run);
                    snapshot = target.Read();
                    late.Id = snapshot.Nodes.Single(n => n.Name == "Apply").Id;
                    Require(target.Lines().Length == 2 && snapshot.Nodes.Single(n => n.Name == "标题").Value == "",
                        "Stale write or focus-based spill");
                }
                Refuses(snapshot, late, Run);
                Require(other.Lines().Length == 1, "Wrong target or password mutation");
                Console.WriteLine("Guard round {0}/20 OK", ++guardRounds);
            }
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--fixture")
        {
            Window(args[2], args[1] == "secure");
            return 0;
        }
        if (args.Length != 1 || args[0] != "--run") return 2;
        try
        {
            if (!args.Contains("--guards-only")) for (int i = 1; i <= 3; i++) Tasks(i);
            Boundaries();
            if (args.Contains("--guards-only")) return 0;
            PreviewMs.Sort();
            Console.WriteLine("Task actions {0}/90, read-only checks {1}/6, guard rounds {2}/20",
                completed, guides, guardRounds);
            Console.WriteLine("Read + parse + validate P95 {0} ms", PreviewMs[(int)Math.Ceiling(PreviewMs.Count * .95)-1]);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
