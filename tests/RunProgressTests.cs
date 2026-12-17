using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    static class RunProgressTests
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }

        static void Reject(Action attempt)
        {
            try { attempt(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("An incomplete or repeated step was accepted.");
        }

        static void BeforeAndAfter()
        {
            var run = new RunProgress(3);
            Reject(() => run.Begin(1));
            Reject(run.Sending);
            run.Begin(0);
            Check(!run.Uncertain && run.Verified == 0 && run.Summary(true).Contains("所有步骤均未执行") &&
                run.Summary(false).Contains("No steps ran"), "Canceled before dispatch");
            Check(!run.Finish(true), "An already matching field counted as a write");
            Reject(() => run.Begin(0));
            run.Begin(1);
            Check(run.Verified == 1 && !run.Uncertain && run.Summary(true).Contains("剩余 2 步未执行") &&
                run.Summary(false).Contains("remaining 2 steps did not run"), "Canceled before the next write");
            run.Sending();
            Check(run.Finish(true), "Verified write was not recorded");
            run.Begin(2);
            run.Sending();
            run.Finish(true);
            Check(run.Verified == 3 && !run.Uncertain && run.Summary(true) == "共 3 步，已核验 3 步。" &&
                run.Summary(false) == "Verified 3 of 3 steps.", "Stop after a verified final receipt");
            Reject(() => run.Finish(true));
        }

        static void Unverified()
        {
            var run = new RunProgress(3);
            run.Begin(0);
            run.Sending();
            run.Finish(true);
            run.Begin(1);
            run.Sending();
            Check(!run.Finish(false), "An unverified send counted as a verified write");
            string zh = run.Summary(true), en = run.Summary(false);
            Check(run.Verified == 1 && run.Uncertain && zh.Contains("已核验 1 步") && zh.Contains("第 2 步已发出") &&
                zh.Contains("结果未核实") && zh.Contains("不要重复执行") && zh.Contains("剩余 1 步未执行") &&
                en.Contains("Verified 1 of 3") && en.Contains("Step 2 was sent") && en.Contains("unverified") &&
                en.Contains("Do not repeat") && en.Contains("last step did not run"), "Unverified middle step");
            Reject(() => run.Begin(1));
            Reject(() => run.Begin(2));
            Reject(run.Sending);
            Reject(() => run.Finish(true));
            Check(run.Summary(false) == en, "An uncertain outcome changed after a rejected retry");
        }

        static void InFlight()
        {
            var run = new RunProgress(1);
            run.Begin(0);
            Check(run.Summary(true) == "此步未执行。" && run.Summary(false) == "The step did not run.",
                "An unissued single action needs a clear outcome");
            using (var sent = new ManualResetEventSlim())
            using (var resume = new ManualResetEventSlim()) {
                var worker = Task.Run(delegate {
                    run.Sending();
                    sent.Set();
                    if (!resume.Wait(5000)) throw new Exception("Missing reader");
                    run.Finish(true);
                });
                try {
                    Check(sent.Wait(5000), "Missing worker");
                    Parallel.For(0, 100, i => {
                        run.Sending();
                        string zh = run.Summary(true), en = run.Summary(false);
                        Check(run.Uncertain && run.Verified == 0 && zh.Contains("可能已发出") &&
                            zh.Contains("不要重复执行") && !zh.Contains("未执行") &&
                            en.Contains("may have been sent") && en.Contains("Do not repeat") &&
                            !en.Contains("No steps ran"), "Concurrent dispatch did not preserve uncertainty");
                    });
                } finally { resume.Set(); worker.GetAwaiter().GetResult(); }
            }
            Check(!run.Uncertain && run.Verified == 1 && run.Summary(false) == "Step verified.",
                "A verified receipt was lost after an in-flight summary");
        }

        static int Main()
        {
            try {
                BeforeAndAfter();
                Unverified();
                InFlight();
                Console.WriteLine("Run progress, concurrent reads and bilingual summaries passed.");
                return 0;
            } catch (Exception ex) {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
    }
}
