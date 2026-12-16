using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using AirPilot;

// Run only against two separate, disposable practice forms, with a text-only model on
// 127.0.0.1. No screenshots, personal windows or credentials are used by this test.
class ModelPractice
{
    static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    static bool Run(string app, int port, string language)
    {
        string field = language == "zh" ? "备注" : "Notes";
        string title = language == "zh" ? "标题" : "Title";
        string request = language == "zh" ? "把备注字段设置为 Coffee。使用 set 操作。" :
            "Fill the Notes field with Coffee. Choose the set operation.";
        var config = Planner.Defaults("compatible");
        config.Endpoint = "http://127.0.0.1:" + port + "/v1";
        config.Model = "airpilot-test";
        config.SendImage = false;
        using (var timer = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
        using (var process = Process.Start(new ProcessStartInfo(app, "--practice " + language)
            { UseShellExecute = false }))
        {
            try
            {
                Target target = null;
                Require(process.WaitForInputIdle(5000), "Practice window did not initialize.");
                for (int i = 0; i < 50 && target == null; i++)
                {
                    Thread.Sleep(80);
                    target = Desktop.Windows().SingleOrDefault(w => w.Pid == process.Id
                        && w.Born == process.StartTime.ToUniversalTime().Ticks
                        && w.Title == "AirPilot  /  " + (language == "zh" ? "练习便笺" : "Practice note"));
                }
                Require(target != null && !process.HasExited, "Could not bind the new practice window.");
                Thread.Sleep(250);
                var shot = Desktop.Capture(target, false, timer.Token);
                Node notes = shot.Nodes.Single(n => n.Editable && n.Name == field);
                Node heading = shot.Nodes.Single(n => n.Editable && n.Name == title);
                Require(shot.Nodes.Count(n => n.Editable) == 2 && notes.Value == "" && heading.Value == ""
                    && shot.Jpeg == null && !process.HasExited, "Expected an untouched practice form.");
                Console.WriteLine("{0} · {1} controls · {2} is #{3}", language, shot.Nodes.Count, field, notes.Id);
                var watch = Stopwatch.StartNew();
                var step = Planner.NextAsync(config, shot, request, "", "background", Console.WriteLine,
                    timer.Token).GetAwaiter().GetResult();
                Console.WriteLine("{0} #{1} · {2} ms",step.Op, step.Id, watch.ElapsedMilliseconds);
                Require(step.Op == "set" && step.Id == notes.Id && step.Text == "Coffee"
                    && Desktop.Current(target) && !process.HasExited, "Refused an unexpected proposal.");
                var receipt = Desktop.Execute(shot, step, false, timer.Token);
                var after = Desktop.Capture(target, false, timer.Token);
                Require(receipt.Verified && after.Nodes.Single(n => n.Name == field && n.Editable).Value == "Coffee"
                    && after.Nodes.Single(n => n.Name == title && n.Editable).Value == "",
                    "The post-action readback did not match.");
                Console.WriteLine("Verified {0} = Coffee; {1} unchanged.", field, title);
                return true;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(language + " failed: " + e.Message);
                return false;
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(1800)) { process.Kill(); process.WaitForExit(); }
                }
            }
        }
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        int port = Int32.Parse(args[1]);
        bool ok = true;
        if (args[2] == "en" || args[2] == "both") ok &= Run(args[0], port, "en");
        if (args[2] == "zh" || args[2] == "both") ok &= Run(args[0], port, "zh");
        return ok ? 0 : 1;
    }
}
