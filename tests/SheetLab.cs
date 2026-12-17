using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class CalcLink
    {
        internal async Task<string> Fixture(string op)
        {
            if(op=="close") {
                helper.StandardInput.Close();
                if(!await Task.Run(()=>helper.WaitForExit(15000)) || helper.ExitCode!=0 ||
                    Desktop.CalcExists(Window))throw new Exception("Fixture did not close.");
                return "";
            }
            return (await Exchange(new{op="test-"+op},CancellationToken.None)).formula;
        }
    }

    internal sealed partial class Cockpit
    {
        internal async Task SheetLab()
        {
            await OpenCalc();
            Require(calc!=null && calc.Owns(target),"Missing Calc / "+LabNotices());
            System.Runtime.ExceptionServices.ExceptionDispatchInfo error=null;
            try { await SheetWorkflow(); }
            catch(Exception ex) {
                Console.Error.WriteLine(LabNotices());
                error=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            if(job!=null)Stop();
            await CloseSheetLab();
            if(error!=null)error.Throw();
        }

        internal async Task CloseSheetLab()
        {
            if(calc==null)return;
            try { await calc.Fixture("close"); }
            finally { calc.Dispose();calc=null; }
        }

        async Task SheetWorkflow()
        {
            string text=L("在 B3 用公式计算 B1 和 B2 的和","In B3, use a formula to add B1 and B2");
            string button=L("确认执行","Run once");
            const string empty="7|5||";
            Require(await calc.Fixture("reset")==empty,"Incorrect initial numbers.");
            await calc.Fixture("delay-view");
            using(var stop=new CancellationTokenSource()) {
                var view=calc.View(stop.Token);
                stop.Cancel();
                try { await view;throw new Exception("Read ignored cancellation."); }
                catch(OperationCanceledException) {}
            }
            Require(calc.Alive && await calc.Fixture("inspect")==empty,"Read cancellation lost the session.");
            SheetRequest sum;
            Require(SheetRequest.Recognize(text,out sum) && sum!=null,"Missing request.");
            var current=await calc.View(CancellationToken.None);
            var ticket=await calc.Read(sum,current.Surface,CancellationToken.None);
            await calc.Verify(ticket,CancellationToken.None);
            await calc.Fixture("delay-write");
            using(var stop=new CancellationTokenSource()) {
                var writing=calc.Write(ticket,stop.Token);
                stop.Cancel();
                try { await writing;throw new Exception("Write ignored cancellation."); }
                catch(OperationCanceledException) {}
            }
            Require(await calc.Fixture("inspect")==empty,"Stopped write reached Calc.");
            SelectMode("preview");
            await SendLab(text);
            Require(job==null && decision==null && LabNotices().Contains("=B1+B2") &&
                LabNotices().Contains("12") && await calc.Fixture("inspect")==empty,"Preview failed.");
            SelectMode("background");
            await SendLab(text);
            await LabConsent(button,true);
            Require(await calc.Fixture("inspect")==empty,"Cancellation wrote a formula.");
            foreach(var change in new[]{"change","fill","rename"}) {
                await SendLab(text);
                Require(decision!=null,"Missing review.");
                var expected=await calc.Fixture(change);
                await LabConsent(button);
                Require(job==null && decision==null && await calc.Fixture("inspect")==expected,
                    "Stale approval changed "+change);
                await calc.Fixture("reset");
            }
            foreach(var change in new[]{"text","expression","hidden","merged","covered"}) {
                var expected=await calc.Fixture(change);
                await SendLab(text);
                Require(job==null && decision==null && await calc.Fixture("inspect")==expected,
                    "Should refuse "+change);
                await calc.Fixture("reset");
            }
            labTimer.Restart();
            await SendLab(text);
            firstReview=labTimer.ElapsedMilliseconds;
            feed.UpdateLayout();
            Require(decision!=null && LabNotices().Contains("=B1+B2") && LabNotices().Contains("12"),
                "Missing formula review.");
            await LabConsent(button);
            Require(job==null && decision==null && LabNotices().Contains(L("已写入公式并核对结果","Formula written and verified")) &&
                await calc.Fixture("inspect")=="7|5|=B1+B2|12","Formula was not verified.");
            elapsed=labTimer.ElapsedMilliseconds;
            await SendLab(text);
            Require(job==null && decision==null && await calc.Fixture("inspect")=="7|5|=B1+B2|12",
                "Occupied cell accepted.");
            Require(await calc.Fixture("change")=="8|5|=B1+B2|13","Failed recalculation.");
            events="B3=12 then 13";
            await calc.Fixture("reset");
            await calc.Fixture("range");
            string range=L("在 B3 对 D1:K8 求和","Sum D1:K8 into B3");
            Require(SheetRequest.Recognize(range,out sum) && sum!=null && sum.Cells.Length==64,"Expected 64 cells.");
            await SendLab(range);
            await LabConsent(button);
            Require(await calc.Fixture("inspect")=="7|5|"+sum.Formula+"|64","Incorrect range total.");
        }
    }
}
