using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal CalcLink calc;

        void DisconnectCalc()
        {
            if(calc==null || recording || job!=null || quitting)return;
            var link=calc;
            calc=null;
            link.Dispose();
            Select(link.Owns(target)?null:target);
            Notice(L("已断开关联。表格仍在 Calc 中，请自行保存。",
                "Sheet disconnected. The workbook remains open in Calc. Save it there."));
        }

        internal async Task OpenCalc()
        {
            if (job!=null || recording || quitting) return;
            int generation=++selectionGeneration;
            HidePicker(); Unmark(); previous=null;
            Target next=null;
            CalcLink opening=null;
            var source=new CancellationTokenSource(TimeSpan.FromMinutes(1));
            job=source; Refresh();
            try {
                if (calc==null || !calc.Alive) {
                    if (calc!=null) { calc.Dispose(); calc=null; }
                    if (!CalcLink.Available) {
                        Notice(L("未找到可用的 LibreOffice Calc。","LibreOffice Calc is unavailable."),true);
                        return;
                    }
                    status.Text=L("正在新建关联表格…","Opening a linked sheet…");
                    opening=await CalcLink.Open(source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    if (quitting || generation!=selectionGeneration) return;
                    calc=opening; opening=null;
                }
                if (!calc.Alive || !Desktop.Current(calc.Window)) {
                    Notice(L("请先还原关联的 Calc 窗口。","Restore the linked Calc window first."),true);
                    return;
                }
                next=calc.Window;
            } catch (OperationCanceledException) { Notice(L("已停止。","Stopped.")); }
            catch (Exception e) { Notice(Short(e.Message,380),true); }
            finally {
                job=null; source.Dispose(); Refresh();
                if (opening!=null) opening.Dispose();
            }
            if (next==null || quitting || generation!=selectionGeneration) return;
            Select(next); Reveal();
        }

        bool SheetTarget(Target chosen, CalcLink link)
        {
            return !quitting && link!=null && link==calc && link.Alive && chosen!=null && target!=null &&
                target.Pid==chosen.Pid && target.Born==chosen.Born && target.Handle==chosen.Handle && Desktop.Current(chosen);
        }

        async Task<bool> SheetFieldUnchanged(Shot to,Step step,CancellationToken stop)
        {
            var now=await Snapshot(to.Target,false,stop);
            return Rules.StillBound(to,now,step) && Desktop.TransferField(now,Rules.Bound(now,step),false);
        }

        // Dispatch before any generic snapshot. An attached document is never
        // enumerated as an ordinary UIA tree or passed to the planner here.
        internal async Task<bool> TrySheetRequest(Target chosen, string request, string actionMode,
            CancellationToken stop, Desktop.SpeechView onset)
        {
            SheetRequest sum;
            var link=calc;
            bool linked=link!=null && chosen!=null && link.Owns(chosen);
            if (!SheetRequest.Recognize(request,out sum) && !linked) return false;
            stop.ThrowIfCancellationRequested();
            previous=null;
            if (sum==null) {
                Notice(L("请指定同一张表中的 2 到 64 个数值单元格或一个连续范围，以及空白目标单元格或表单字段。例如「在 B3 用公式计算 B1 和 B2 的和」。",
                    "Specify 2 to 64 numeric cells or one range on the same sheet, plus a blank cell or named form field. Try “Sum A1:A5 into A6”."),true);
                return true;
            }
            if (actionMode!="preview" && actionMode!="guide" && actionMode!="background") {
                Notice(L("表格不支持接管。请使用预览、指引或后台模式。",
                    "Drive is unavailable for sheets. Choose Preview, Guide or Background."),true);
                return true;
            }
            if (link==null || !link.Alive) {
                Notice(L("请先在窗口菜单选择「新建关联表格」。",
                    "Choose New linked sheet from the window menu first."),true);
                return true;
            }
            if (!SheetTarget(chosen,link) || sum.IsFormula!=linked) {
                Notice(sum.IsFormula ? L("请先选择已关联的 Calc 窗口。","Select the linked Calc window first.") :
                    L("请先选择包含目标字段的窗口。","Select the window containing the destination field first."),true);
                return true;
            }

            Shot to=null, view=null;
            string sourceTitle=null;
            if (sum.IsFormula) {
                view=await link.View(stop);
                stop.ThrowIfCancellationRequested();
                if (onset!=null && !onset.SameWindow(view)) { SheetChanged(); return true; }
            } else {
                to=await Snapshot(chosen,false,stop);
                if (onset!=null && !onset.SameWindow(to)) { SheetChanged(); return true; }
                chosen.Title=to.Target.Title;
                targetName.Text=chosen.Title;
                var windows=await Task.Run(availableWindows,stop);
                stop.ThrowIfCancellationRequested();
                var sources=windows.Where(w=>w.Handle!=chosen.Handle && link.Owns(w)).ToList();
                if (sources.Count!=1 || !SheetTarget(chosen,link)) {
                    Notice(L("请还原已关联的 Calc 窗口。","Restore the linked Calc window."),true);
                    return true;
                }
                status.Text=L("等待选择来源表格","Choose the source sheet");
                sourceTitle=sources[0].Title;
                view=await link.View(stop);
                stop.ThrowIfCancellationRequested();
                if (view.Target.Title!=sourceTitle) { SheetChanged(); return true; }
                var selected=await TransferChoice(L("选择来源后才在本机读取这些单元格","Select a source to read these cells locally")+
                    "  ·  "+string.Join(", ",sum.Cells)+"\n"+L("工作表","Sheet")+"  "+view.SheetName,
                    sources,w=>w.Title+"  ·  "+w.Pid,w=>"Sheet source "+w.Handle,stop);
                if (selected==null) return true;
                if (!link.Owns(selected) || !SheetTarget(chosen,link)) { SheetChanged(); return true; }
                // The source title can change while the chooser is open. Verify
                // the lightweight window identity before reading any cell.
                var current=await link.View(stop);
                stop.ThrowIfCancellationRequested();
                if (current.Target.Title!=sourceTitle || !link.Owns(current.Target) || current.Surface!=view.Surface) {
                    SheetChanged(); return true;
                }
            }

            status.Text=L("正在本机核对单元格…","Checking cells locally…");
            var approved=await link.Read(sum,view.Surface,stop);
            stop.ThrowIfCancellationRequested();
            string total;
            if (!SheetTarget(chosen,link) || approved==null || approved.Request!=sum ||
                string.IsNullOrEmpty(approved.Identity) || string.IsNullOrWhiteSpace(approved.Sheet) ||
                (view!=null && view.Surface!=approved.Identity) || (to!=null && sourceTitle!=approved.Title) ||
                !sum.TryTotal(approved.Values,out total) || total!=approved.Total) {
                SheetChanged(); return true;
            }
            if (sum.IsFormula) { chosen.Title=approved.Title; targetName.Text=approved.Title; }
            var cells=sum.Cells;
            string details=L("来源窗口","Source window")+"  "+approved.Title+"  ·  "+link.Window.Pid+
                "\n"+L("工作表","Sheet")+"  "+approved.Sheet+
                "\n"+L("合计","Total")+"  "+total;
            Step step=null;
            if (sum.IsFormula) {
                details+="\n"+L("写入空单元格","Write to empty cell")+"  "+sum.Destination+"  ←  "+sum.Formula;
            } else {
                var dest=await TransferFieldChoice(to,sum.Field,false,stop);
                if (dest==null) return true;
                step=new Step { Op="set", Id=dest.Id, Text=total };
                if (string.IsNullOrWhiteSpace(dest.Name) || !Desktop.TransferField(to,dest,false) ||
                    (onset!=null && !onset.Unchanged(to,step))) { SheetChanged(); return true; }
                Rules.Validate(to,step);
                if (!await SheetFieldUnchanged(to,step,stop)) { SheetChanged(); return true; }
                details+="\n"+L("目标窗口","Destination window")+"  "+to.Target.Title+"  ·  "+to.Target.Pid+
                    "\n"+L("替换字段","Replace field")+"  #"+dest.Id+"  "+dest.Name+"  ←  "+total;
            }
            details+="\n"+string.Join("  ·  ",cells.Select((cell,i)=>cell+" = "+approved.Values[i]));

            stop.ThrowIfCancellationRequested();
            if (actionMode!="background") {
                Notice(details);
                Notice(L("仅预览，未写入。","Preview only. Nothing written."));
                if (to!=null) Mark(to,step,Rules.Bound(to,step).Name,8500);
                return true;
            }
            status.Text=L("请核对来源和写入位置","Review the source and destination");
            bool accepted;
            try {
                if (to!=null) Mark(to,step,L("替换字段","Replace field")+"  #"+step.Id,60000);
                accepted=await Ask(sum.IsFormula ? L("在关联表格中写入公式？","Write a formula in the linked sheet?") :
                    L("用合计替换目标字段？","Replace this field with the total?"),
                    details,L("确认执行","Run once"),stop);
            } finally { Unmark(); }
            if (!accepted) { Notice(L("已取消。","Canceled.")); return true; }
            stop.ThrowIfCancellationRequested();
            if (!SheetTarget(chosen,link)) { SheetChanged(); return true; }
            status.Text=L("正在复核来源和目标…","Rechecking the source and destination…");
            if (to!=null && !await SheetFieldUnchanged(to,step,stop)) { SheetChanged(); return true; }
            await link.Verify(approved,stop);
            stop.ThrowIfCancellationRequested();
            if (!SheetTarget(chosen,link)) { SheetChanged(); return true; }
            if (sum.IsFormula) {
                await link.Write(approved,stop);
                Notice(L("已写入公式并核对结果。","Formula written and verified."));
            } else {
                var receipt=await Task.Run(()=>Desktop.Execute(to,step,false,stop,
                    now=>Desktop.TransferField(now,Rules.Bound(now,step),false)),stop);
                Notice(receipt.Verified ? L("已写入合计并读回核对。","Total written and verified.") :
                    L("未能核实结果，请检查目标字段。","Unverified. Check the destination field."),!receipt.Verified);
            }
            return true;
        }

        void SheetChanged()
        {
            Notice(L("表格或目标已变化，未写入。请重新核对。",
                "The sheet or destination changed. Nothing written. Review again."),true);
        }
    }
}
