// Integration tests on an interactive Windows desktop. The only target is a
// newly launched copy of this executable. No model, credentials, or network.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using AirPilot;

class NativeSmoke
{
    const string Title = "AirPilot · Native integration test";
    static readonly CancellationToken Live = CancellationToken.None;

    sealed class Rows : ListBox
    {
        public string Log;
        protected override void WndProc(ref Message message)
        {
            int start = message.Msg == 0x20a ? TopIndex : -1;
            base.WndProc(ref message);
            if (start >= 0)
                File.AppendAllText(Log, "wheel " + start + " " + TopIndex + "\n");
        }
    }

    static void Fixture(string log, bool secure, bool dense)
    {
        Application.EnableVisualStyles();
        var form = new Form { Text = Title, ClientSize = new Size(420, 350),
                              StartPosition = FormStartPosition.CenterScreen };
        form.SuspendLayout();
        var field = new TextBox { AccessibleName = "Notes", Width = 370, Left = 20, Top = 15 };
        var button = new Button { AccessibleName = "Apply", Text = "Apply", Left = 20, Top = 55, Height = 35 };
        var check = new CheckBox { AccessibleName = "Include", Text = "Include", Left = 120, Top = 60 };
        button.Click += delegate { File.AppendAllText(log, "applied " + field.Text + "\n"); };
        var list = new Rows { Log = log, AccessibleName = "Rows", Left = 20, Width = 370, Top = 140, Height = 190 };
        for (int i = 0; i < 80; i++) list.Items.Add("Row " + i);
        if (dense)
        {
            for (int i = 0; i < 456; i++)
                form.Controls.Add(new Label { Text = "A", Left = i % 24 * 17, Top = i / 24 * 15,
                    Width = 16, Height = 14 });
            form.Controls.Add(new TextBox { AccessibleName = "API key", Text = "sample-only",
                Top = 300, Left = 20, Width = 370 });
        }
        else form.Controls.AddRange(new Control[] { field, button, check, list });
        if (secure) form.Controls.Add(new TextBox { AccessibleName = "Never list this", UseSystemPasswordChar = true,
            Text = "test-only-no-secret", Top = 100, Left = 20, Width = 370 });
        form.ResumeLayout();
        var timer = new System.Windows.Forms.Timer { Interval = 40 };
        var uptime = Stopwatch.StartNew();
        timer.Tick += delegate {
            if (uptime.Elapsed.TotalSeconds > 45) form.Close();
        };
        form.Shown += delegate {
            if (!dense) { list.TopIndex = 24; field.Focus(); }
            File.AppendAllText(log, "ready\n");
            timer.Start();
        };
        Application.Run(form);
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("OK  " + label);
    }

    static void Refuses(Action action, string label)
    {
        bool rejected = false;
        try { action(); }
        catch (InvalidOperationException) { rejected = true; }
        catch (OperationCanceledException) { rejected = true; }
        Check(rejected, label);
    }

    static Node Find(Shot s, string name) { return s.Nodes.Single(n => n.Name == name); }

    // InvokePattern may return before the fixture's click handler runs. Wait
    // for the log only, then keep watching briefly for a duplicate callback.
    static void CheckApply(string log, string expected)
    {
        var clock = Stopwatch.StartNew();
        long first = -1;
        while (true)
        {
            Thread.Sleep(25);
            string[] events;
            try { events = File.ReadAllLines(log).Where(line => line.StartsWith("applied ")).ToArray(); }
            catch (IOException) { if (clock.ElapsedMilliseconds >= 2200) throw; continue; }
            if (events.Length == 0)
            {
                if (clock.ElapsedMilliseconds >= 2000) throw new TimeoutException("No Apply callback within 2 seconds.");
                continue;
            }
            if (events.Length != 1) throw new Exception("Expected one Apply callback, saw " + events.Length);
            if (events[0] != "applied " + expected)
                throw new Exception("Apply received different text (UTF-8 Base64): " +
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(events[0].Substring("applied ".Length))));
            if (first < 0) first = clock.ElapsedMilliseconds;
            if (clock.ElapsedMilliseconds - first >= 200) break;
        }
        Console.WriteLine("OK  Single verified button event");
    }

    static void Exercise(Target t, string log, bool secure)
    {
        Shot start = Desktop.Capture(t, true, Live);
        Console.WriteLine("Window {0}x{1}, {2} controls, sensitive={3}", start.Width, start.Height,
            start.Nodes.Count, start.Sensitive);
        foreach (var node in start.Nodes.Take(7))
            Console.WriteLine("#{0} {1} {2} {3},{4} {5}x{6}", node.Id, node.Role, node.Name,
                node.X, node.Y, node.W, node.H);
        Check(start.Sensitive == secure, "Sensitive field detection");
        Check(!start.Nodes.Any(n => n.Name == "Never list this" || n.Value == "test-only-no-secret"), "Password redaction");
        if (secure) Check(start.Jpeg == null, "No protected window image");
        else
        {
            using (var stream = new MemoryStream(start.Jpeg))
            using (var image = Image.FromStream(stream))
                Check(image.Width == start.Width && image.Height == start.Height, "Bounded JPEG");
        }
        Node field = Find(start, "Notes");
        Check(field.Editable, "Writable text field");
        const string value = "你好，Windows！✈️ 🛫";
        Step write = new Step { Op = "set", Id = field.Id, Text = value };
        Refuses(delegate { Desktop.Execute(start, write, false, new CancellationToken(true)); }, "Cancelled write");
        Refuses(delegate { Desktop.Execute(start, new Step { Op = "keys", Text = "ctrl+a" }, false, Live); }, "No background shortcuts");
        Refuses(delegate { Desktop.Execute(start, new Step { Op = "click", X = 2, Y = 2 }, false, Live); }, "No background pointer injection");
        Check(Desktop.Execute(start, write, false, Live).Verified, "Unicode write read-back");
        Refuses(delegate { Desktop.Execute(start, write, false, Live); }, "Stale value rejected");
        var s = Desktop.Capture(t, false, Live);
        Check(Find(s, "Notes").Value == value, "Unicode survived fresh snapshot");
        Check(Desktop.Execute(s, new Step { Op = "append", Id = Find(s, "Notes").Id, Text = " OK" },
            false, Live).Verified, "Append");
        s = Desktop.Capture(t, false, Live);
        Check(Desktop.Execute(s, new Step { Op = "toggle", Id = Find(s, "Include").Id }, false, Live).Verified,
            "Checkbox read-back");
        s = Desktop.Capture(t, false, Live);
        Check(Find(s, "Notes").Value == value + " OK", "Notes unchanged after toggle");
        Desktop.Execute(s, new Step { Op = "click", Id = Find(s, "Apply").Id }, false, Live);
        CheckApply(log, value + " OK");
        if (secure) return;
        int seen = 0;
        foreach (int count in new[] { 1, -1, 3 })
        {
            s = Desktop.Capture(t, false, Live);
            var scroll = new Step { Op = "scroll", Amount = count };
            var receipt = Desktop.Execute(s, scroll, false, Live);
            Console.WriteLine(receipt.Detail);
            string[] lines = new string[0];
            for (int i = 0; i < 40 && lines.Length <= seen; i++)
            {
                Thread.Sleep(50);
                try { lines = File.ReadAllLines(log).Where(line => line.StartsWith("wheel ")).ToArray(); }
                catch (IOException) { } // owner flushing the event
            }
            Console.WriteLine("List positions: " + string.Join(", ", lines));
            Check(lines.Length == ++seen, "Single wheel message");
            var top = lines.Last().Split(' ');
            Check((int.Parse(top[2]) - int.Parse(top[1])) * count > 0, "Wheel direction " + count);
        }
    }

    static void Foreground(Target target)
    {
        var field = Desktop.Capture(target, false, Live);
        var focus = new Step { Op = "focus", Id = Find(field, "Notes").Id };
        Check(Desktop.Execute(field, focus, true, Live).Verified, "Drive focus");
        var keys = new Step { Op = "keys", Text = "ctrl+a" };
        Desktop.Execute(Desktop.Capture(target, false, Live), keys, true, Live);
        string message = "Drive 中文 123";
        var type = new Step { Op = "type", Text = message };
        Desktop.Execute(Desktop.Capture(target, false, Live), type, true, Live);
        Thread.Sleep(200);
        Check(Find(Desktop.Capture(target, false, Live), "Notes").Value == message, "Drive typed Unicode");
        var shot = Desktop.Capture(target, true, Live);
        var check = Find(shot, "Include");
        var click = new Step { Op = "click", X = check.X + 12, Y = check.Y + check.H / 2 };
        Desktop.Execute(shot, click, true, Live);
        Thread.Sleep(200);
        Check(Find(Desktop.Capture(target, false, Live), "Include").Value != check.Value, "Drive pointer");
    }

    static void Run(bool secure, bool foreground, bool dense = false)
    {
        string log = Path.GetTempFileName();
        string exe = typeof(NativeSmoke).Assembly.Location;
        using (var child = Process.Start(new ProcessStartInfo(exe,
            "--fixture " + (dense ? "dense" : secure ? "secure" : "plain") + " \"" + log + "\"") { UseShellExecute = false, CreateNoWindow = true }))
        {
            Target target = null;
            try
            {
                for (int i = 0; i < 100; i++)
                {
                    Thread.Sleep(60);
                    if (new FileInfo(log).Length > 0)
                        target = Desktop.Windows().SingleOrDefault(w => w.Pid == child.Id && w.Title == Title);
                    if (target != null) break;
                }
                Check(target != null && Desktop.Current(target), "Unique test process selected");
                long born = target.Born;
                target.Born++;
                Check(!Desktop.Current(target), "Process creation time guard");
                target.Born = born;
                if (dense)
                {
                    var shot = Desktop.Capture(target, true, Live);
                    Check(shot.Nodes.Count == 450 && shot.Sensitive && shot.Jpeg == null &&
                        shot.Nodes.All(n => n.Value != "sample-only"), "Truncated tree withholds JPEG");
                }
                else Exercise(target, log, secure);
                if (!secure && foreground) Foreground(target);
            }
            finally
            {
                if (!child.HasExited) child.CloseMainWindow();
                if (!child.WaitForExit(1500)) child.Kill();
                File.Delete(log);
            }
            Check(!Desktop.Current(target), "Closed target invalidated");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--fixture")
        {
            Fixture(args[2], args[1] == "secure", args[1] == "dense");
            return 0;
        }
        if (args.Length < 1 || args[0] != "--run") return 2;
        try { Run(false, false, true); Run(true, false); Run(false, args.Contains("--drive")); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
