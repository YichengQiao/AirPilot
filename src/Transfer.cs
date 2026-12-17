using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal enum TransferKind { Replace, Append, NewLine }

    public static partial class Desktop
    {
        // Walk omits password fields and only hashes values it actually read.
        // A protected sibling prevents image sharing, not a local transfer of
        // a separately named field with a complete, verified value.
        internal static bool TransferField(Shot shot, Node node, bool reading, bool allowBlankSource=false)
        {
            if (node == null || !node.Enabled || node.Id <= 0 || !shot.Nodes.Contains(node) ||
                string.IsNullOrEmpty(node.RuntimeKey) || string.IsNullOrEmpty(node.ValueHash) ||
                node.ValueClipped || node.Value == null || node.Value.Length > 512 || node.Value.IndexOf('\0') >= 0 ||
                (reading ? !allowBlankSource && string.IsNullOrWhiteSpace(node.Value) : !node.Editable)) return false;
            if (shot.Sensitive && (node.Role != "field" || string.IsNullOrWhiteSpace(node.Name))) return false;
            if (node.Role != "field" && (!node.Editable || (node.Role != "document" && node.Role != "combobox"))) return false;
            Uri address;
            if (node.Role == "document" && Uri.TryCreate(node.Value, UriKind.Absolute, out address)) return false;
            if (ProtectedTransferLabel(node.Name)) return false;
            return node.ValueHash == Convert.ToBase64String(Digest(node.Value));
        }

        internal static bool ProtectedTransferLabel(string label)
        {
            string name=label??"";
            return SecretLabel.IsMatch(name) || Rules.Restricted(new Step {Op="set"},new Node {Name=name}) ||
                Regex.IsMatch(name,@"地址和搜索栏|地址栏|网址栏|\b(?:address(?: and search)? bar|location bar)\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static Step PlanTransfer(Shot from, Node field, Shot to, Node dest, TransferKind kind)
        {
            if (from.Target.Handle == to.Target.Handle || !TransferField(from, field, true) ||
                !TransferField(to, dest, false)) return null;
            // Classic EDIT reports an intermediate empty value when replacing
            // all text. Append just the approved suffix at the verified end.
            string text = field.Value;
            if (kind == TransferKind.NewLine && dest.Value.Length > 0 && !dest.Value.EndsWith("\n") && !dest.Value.EndsWith("\r") &&
                !field.Value.StartsWith("\n") && !field.Value.StartsWith("\r"))
                text = Environment.NewLine + text;
            return new Step { Op=kind == TransferKind.Replace ? "set" : "append", Id=dest.Id, Text=text };
        }

        internal static bool SameTransferSource(Shot from, Node field, Shot fresh)
        {
            var step = new Step { Id=field.Id };
            return SameSurface(from, fresh) && Rules.StillBound(from, fresh, step) &&
                TransferField(fresh, Rules.Bound(fresh, step), true) &&
                SameReference(Reference(from, field.Id), Reference(fresh, field.Id));
        }

        internal static bool CompleteControlTree(Shot shot)
        {
            Frame frame;
            return Frames.TryGetValue(shot,out frame) && !frame.Incomplete;
        }
    }

    internal sealed partial class Cockpit
    {
        // A second window is authorized for a single local read. It never joins
        // the planner's context and its contents never go through the clipboard.
        async void ChooseSource()
        {
            if (target==null || job!=null || recording) return;
            Popup(L("选择来源窗口","Choose the source window"));
            int generation=selectionGeneration;
            pop.Children.Add(Ui.Wrap(L("只在本机读取所选窗口的短文本。可复制只读字段，密码和截断的值除外。写入前需确认。",
                "Copy short text on this PC, including read-only fields. Passwords and clipped values are excluded. Review before writing."),12).Margin(0,0,0,10));
            try {
                var windows=await Task.Run(availableWindows);
                if (!picker || generation!=selectionGeneration || job!=null || recording) return;
                foreach(var item in windows.Where(w=>w.Handle!=target.Handle)) {
                    var source=item;
                    ExampleMenu("\uE737",WindowTitle(source),()=>ChooseField(source),Short(source.Name,14)+" · "+source.Pid);
                }
            } catch(Exception e) { if(generation==selectionGeneration) { HidePicker(); Notice(e.Message,true); } }
        }

        async void ChooseField(Target source)
        {
            if (job!=null || recording || target==null || target.Handle==source.Handle) return;
            Popup(L("选择来源字段","Choose a source field"));
            int generation=selectionGeneration;
            try {
                var from=await Snapshot(source,false,CancellationToken.None,true);
                if (!picker || generation!=selectionGeneration) return;
                var fields=from.Nodes.Where(n=>Desktop.TransferField(from,n,true)).ToList();
                if(from.Target.Title!=source.Title || fields.Count==0) {
                    pop.Children.Add(Ui.Wrap(L("来源已变化或没有可复制的短文本。请选择其他窗口。",
                        "The source changed or has no eligible text. Choose another window.")));return;
                }
                foreach(var item in fields) {
                    var field=item;
                    ExampleMenu("\uE8C8","#"+field.Id+"  "+field.Name,()=>ChooseDestination(from,field),Short(field.Value,16));
                }
            } catch(Exception e) { if(generation==selectionGeneration) { HidePicker(); Notice(e.Message,true); } }
        }

        async void ChooseDestination(Shot from,Node field)
        {
            if(job!=null || recording || target==null) return;
            Popup(L("选择写入字段","Choose a destination field"));
            int generation=selectionGeneration;
            try {
                var to=await Snapshot(target,false,CancellationToken.None);
                if (!picker || generation!=selectionGeneration) return;
                pop.Children.Add(Ui.Wrap(WindowTitle(to.Target),13,Ui.Violet).Margin(0,0,0,8));
                var fields=to.Nodes.Where(n=>Desktop.TransferField(to,n,false)).ToList();
                if(fields.Count==0) pop.Children.Add(Ui.Wrap(L("没有可填写的字段。","No writable fields.")));
                foreach(var item in fields) {
                    var dest=item;
                    string label="#"+dest.Id+"  "+dest.Name;
                    string replace=L("替换","Replace"), append=L("另起一行追加","Append on a new line");
                    var actions=Ui.Row(
                        Ui.Btn(replace,async ()=>await Transfer(from,field,to,dest),Ui.Panel,Ui.Ink,33,10,label+" · "+replace),
                        Ui.Btn(append,async ()=>await Transfer(from,field,to,dest,true),Ui.Panel,Ui.Mint,33,10,label+" · "+append).Margin(6,0,0,0));
                    pop.Children.Add(Ui.LineUp(null,actions,Ui.Txt(label).Margin(0,0,6,0)).Margin(0,2,0,4));
                }
            } catch(Exception e) { if(generation==selectionGeneration) { HidePicker(); Notice(e.Message,true); } }
        }

        internal async Task Transfer(Shot from,Node field,Shot to,Node dest,bool newLine=false)
        {
            if(job!=null || recording || target==null || target.Handle!=to.Target.Handle ||
                target.Pid!=to.Target.Pid || target.Born!=to.Target.Born) return;
            HidePicker(); Unmark(); previous=null;
            var source=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            job=source; Refresh();
            try {
                BeginFeed(L("跨窗口复制 · 仅本机","Copy across windows · on device"));
                await ReviewTransfer(from,field,to,dest,newLine?TransferKind.NewLine:TransferKind.Replace,mode,source.Token);
            } catch(OperationCanceledException) { Notice(L("已停止。","Stopped."),true); }
            catch(Exception e) { Notice(e.Message,true); }
            finally { job=null; source.Dispose(); Refresh(); }
        }

        // Both entry points share the same approval and revalidation boundary.
        // Natural-language requests stay inside the dispatcher's existing job.
        async Task ReviewTransfer(Shot from,Node field,Shot to,Node dest,TransferKind kind,string actionMode,
            CancellationToken stop,bool changedField=false,TransferRequest direction=null)
        {
            stop.ThrowIfCancellationRequested();
            Step step=null;
            if(!changedField)step=Desktop.PlanTransfer(from,field,to,dest,kind);
            else if(from==to && kind==TransferKind.Replace && Desktop.CompleteControlTree(from) &&
                Desktop.TransferField(from,field,true) && Desktop.TransferField(to,dest,false) &&
                field.Id!=dest.Id && field.RuntimeKey!=dest.RuntimeKey)
                step=new Step { Op="set", Id=dest.Id, Text=field.Value };
            if(step==null || target==null || target.Handle!=to.Target.Handle ||
                target.Pid!=to.Target.Pid || target.Born!=to.Target.Born) {
                Notice(L("字段不可用，请重新选择。","Field unavailable. Select it again."),true);return;
            }
            try {
                Rules.Validate(to,step);
                if(changedField) {
                    var app=Ui.Txt(Short(to.Target.Name,18)+" · "+to.Target.Pid,11,Ui.Muted);
                    app.ToolTip=WindowScope(to.Target);
                    var route=Ui.Wrap(field.Name+L(" 已更新"," changed")+"   →   "+dest.Name,13,Ui.Soft);
                    feed.Children.Add(Ui.LineUp(Ui.Icon("\uE9D9",14,Ui.Mint).Margin(0,0,8,0),app,
                        route.Margin(0,0,8,0)).Margin(4,6,4,6));
                    Bottom();
                } else Notice(Short(WindowTitle(from.Target),60)+" · "+from.Target.Pid+"  #"+field.Id+"  "+field.Name+"  →  "+
                    Short(WindowTitle(to.Target),60)+" · "+to.Target.Pid+"  #"+dest.Id+"  "+dest.Name);
                string action=kind==TransferKind.NewLine?L("另起一行追加","Append on a new line"):
                    kind==TransferKind.Append?L("直接追加","Append without a line break"):L("替换","Replace");
                string result=(step.Op=="append"?dest.Value:"")+step.Text;
                string details=L("写入后的完整内容","Full result")+Environment.NewLine+result;
                if(kind==TransferKind.NewLine) details=L("请选择多行字段。单行字段可能拒绝或移除换行。",
                    "Choose a multiline field. Single-line fields may reject or remove line breaks.")+Environment.NewLine+details;
                Mark(to,step,action+" · #"+dest.Id+" "+dest.Name,actionMode=="background"?60000:6000);
                if(actionMode!="background") {
                    Notice(action+" · "+details);
                    Notice(changedField?L("仅预览。切到后台后可重新等待下一次变化。",
                        "Preview only. Use Background to watch for the next change."):
                        L("仅预览。切到后台后重新选择来源以写入。","Preview only. Switch to Background and select the source again to write."));return;
                }
                if(changedField)status.Text=L("发现新值 · 请确认","New value · review");
                string question=changedField?L("用新值替换「"+dest.Name+"」？","Replace "+dest.Name+" with the new value?"):
                    kind==TransferKind.Replace ? L("替换目标字段？","Replace the destination field?") :
                    action+L("到目标字段？","?");
                if(!await Ask(question+"\n"+WindowId(to.Target),details,
                    L("确认执行","Run once"),stop)) { Notice(L("已取消。","Canceled."));return; }
                Unmark();
                var fresh=await Snapshot(from.Target,false,stop,true);
                if(!Desktop.SameTransferSource(from,field,fresh) || (direction!=null &&
                    NamedTransferField(fresh,direction.Source,true)!=Rules.Bound(fresh,new Step {Id=field.Id}))) {
                    Notice(L("来源已变化，未复制。","Source changed. Nothing copied."),true);return;
                }
                Func<Shot,bool> guard=null;
                if(direction!=null)guard=now=>{
                    var targetField=NamedTransferField(now,direction.Destination,false);
                    return targetField!=null && targetField==Rules.Bound(now,step);
                };
                if(changedField) {
                    guard=now=>Desktop.CompleteControlTree(now) && Desktop.SameTransferSource(from,field,now) &&
                        WatchedField(now,field.Name)==Rules.Bound(now,new Step { Id=field.Id }) &&
                        WatchedField(now,dest.Name)==Rules.Bound(now,step);
                    if(!guard(fresh) || !Rules.StillBound(to,fresh,step)) {
                        Notice(L("字段已变化，未写入。","A field changed. Nothing copied."),true);return;
                    }
                }
                var receipt=await Task.Run(()=>Desktop.Execute(to,step,false,stop,guard),stop);
                stop.ThrowIfCancellationRequested();
                if(changedField)previous=Desktop.FollowUp(to,step,receipt);
                Notice(receipt.Verified?L("已写入并读回核对。","Copied and verified."):
                    L("无法核实结果，请检查目标。","Unverified. Check the destination."),!receipt.Verified);
            } finally { if(!changedField || actionMode=="background" || stop.IsCancellationRequested)Unmark(); }
        }
    }
}
