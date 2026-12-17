// Parity 23. The only candidates are the isolated Edge page and our new Calc document.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task SheetSource(bool preview,bool cancel=false,bool switchSheet=false)
        {
            Require(job==null && decision==null && prefs.Provider=="local","Unexpected sheet request state.");
            SelectMode(preview?"preview":"background");
            input.Text=L("将表格 B1 和 B2 的和写入浏览器的标题",
                "Put the sum of spreadsheet cells B1 and B2 into Title in the browser");
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // The source chooser is distinct from the later write approval.
            for(int i=0;i<500 && job!=null && decision==null;i++) {
                feed.UpdateLayout();
                var buttons=Elements(feed).OfType<Button>().ToArray();
                var sources=buttons.Where(b=>AutomationProperties.GetAutomationId(b).StartsWith("Sheet source ")).ToArray();
                if(sources.Length==0) { await Task.Delay(20); continue; }
                var source=calc.Window;
                string notice=LabNotices();
                Require(sources.Length==1 && sources[0].IsEnabled &&
                    AutomationProperties.GetAutomationId(sources[0])=="Sheet source "+source.Handle &&
                    AutomationProperties.GetHelpText(sources[0])==source.Title+"  ·  "+source.Pid &&
                    notice.Contains(L("选择来源后才在本机读取这些单元格","Select a source to read these cells locally")+"  ·  B1, B2") &&
                    !notice.Contains("B1 = ") && !notice.Contains("B2 = ") && !notice.Contains(L("合计","Total")+"  "),
                    "Wrong source or premature disclosure / "+notice);
                var next=cancel?buttons.Single(b=>b.Content as string==L("取消","Cancel")):sources[0];
                if(switchSheet)await calc.Fixture("switch");
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();
                feed.UpdateLayout();
                if(cancel) Require(job==null && decision==null && overlay==null &&
                    LabNotices().Contains(L("已取消。","Canceled.")) && !LabNotices().Contains("B1 = "),
                    "Canceled source selection reached review / "+LabNotices());
                if(switchSheet) {
                    Require(job==null && decision==null && !LabNotices().Contains("B1 = ") &&
                        LabNotices().Contains(L("表格或目标已变化","The sheet or destination changed")),
                        "Stale source was used / "+LabNotices());
                    await calc.Fixture("return");
                }
                return;
            }
            throw new Exception("Expected a fresh selection of the linked sheet / "+LabNotices());
        }

        async Task SheetReview(Shot before,bool preview=false)
        {
            await SheetSource(preview);
            var title=One(before,"field",L("标题","Title"));
            string heading=preview?L("仅预览，未写入。","Preview only. Nothing written."):
                L("用合计替换目标字段？","Replace this field with the total?");
            string source=L("来源窗口","Source window")+"  "+calc.Window.Title+"  ·  "+calc.Window.Pid;
            string sheet=L("工作表","Sheet")+"  ";
            var details=Elements(feed).OfType<TextBlock>().Select(b=>b.Text.Replace("\r","").Split('\n'))
                .SingleOrDefault(lines=>lines.Length==6 && lines[0]==source);
            Require((preview?job==null && decision==null:job!=null && decision!=null) &&
                LabNotices().Contains(heading) && details!=null &&
                details[1].StartsWith(sheet) && !string.IsNullOrWhiteSpace(details[1].Substring(sheet.Length)) &&
                details[2]==L("合计","Total")+"  12" &&
                details[3]==L("目标窗口","Destination window")+"  "+before.Target.Title+"  ·  "+before.Target.Pid &&
                details[4]==L("替换字段","Replace field")+"  #"+title.Id+"  "+title.Name+"  ←  12" &&
                details[5]=="B1 = 7  ·  B2 = 5","Incomplete sheet review / "+LabNotices());
            await CheckHighlight(before,title);
        }

        async Task SheetAnswer(string expected,bool cancel=false)
        {
            await LabConsent(L("确认执行","Run once"),cancel);
            Require(job==null && decision==null && overlay==null && LabNotices().Contains(expected),
                "Wrong sheet outcome / "+LabNotices());
        }

        async Task ChangeLabTitle(Shot before,string value)
        {
            Require(SameFixture(before),"Refusing to change a different page.");
            var step=new Step { Op="set",Id=One(before,"field",L("标题","Title")).Id,Text=value };
            var receipt=await Task.Run(()=>Desktop.Execute(before,step,false,CancellationToken.None));
            Require(receipt.Verified,"Could not stage the destination change.");
        }

        async Task<Shot> InspectSheetForm(string title="",string log="",string cells="7|5||")
        {
            Require(await calc.Fixture("inspect")==cells,"Unexpected Calc values or B3 formula.");
            return await InspectLab(title,"",log);
        }

        internal async Task SheetBrowser(Shot first)
        {
            var edge=target;
            var candidates=availableWindows;
            Require(calc==null && SameFixture(first),"Expected only the dedicated Edge fixture.");
            ExceptionDispatchInfo failure=null;
            Task cleanup;
            try {
                await OpenCalc();
                Require(calc!=null && calc.Alive && calc.Owns(target),"Linked Calc unavailable / "+LabNotices());
                await calc.Fixture("reset");
                var source=calc.Window;
                Select(edge);
                availableWindows=()=>new List<Target>{edge,source};
                await InspectSheetForm();

                await SheetSource(false,true);
                await SheetSource(false,false,true);
                Require(await calc.Fixture("count")=="0","Cells were read without a current selection.");
                var clean=await InspectSheetForm();
                await SheetReview(clean,true);
                clean=await InspectSheetForm();
                await SheetReview(clean);
                await SheetAnswer(L("已取消。","Canceled."),true);
                clean=await InspectSheetForm();

                await SheetReview(clean);
                await calc.Fixture("change");
                await SheetAnswer(L("表格已变化","Sheet changed"));
                await InspectSheetForm("","","8|5||");
                await calc.Fixture("reset");

                clean=await InspectSheetForm();
                await SheetReview(clean);
                await ChangeLabTitle(clean,"Beta");
                await SheetAnswer(L("表格或目标已变化","The sheet or destination changed"));
                var changed=await InspectSheetForm("Beta"," subject");
                await ChangeLabTitle(changed,"");

                // The two fixture edits above must be followed by exactly one real input event.
                clean=await InspectSheetForm(""," subject subject");
                labTimer.Restart();
                await SheetReview(clean);
                firstReview=labTimer.ElapsedMilliseconds;
                await SheetAnswer(L("已写入合计并读回核对。","Total written and verified."));
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(500);
                await InspectSheetForm("12"," subject subject subject");
                Require(approvals==3 && cancellations==1 && job==null && decision==null && previous==null,
                    "Unexpected sheet approval sequence or retained proposal.");
            } catch(Exception ex) {
                failure=ExceptionDispatchInfo.Capture(ex);
            } finally {
                availableWindows=candidates;
                if(job!=null) Stop();
                // C# 5 requires awaiting this task outside the finally block.
                cleanup=CloseSheetLab();
            }
            await cleanup;
            if(failure!=null) failure.Throw();
        }
    }
}
