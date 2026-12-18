using System;
using System.Diagnostics;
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

        // The confirmation shows the original value. Inspect each line
        // without changing CRLFs, blank lines or valid joined emoji.
        internal static bool ReviewableCopyText(string value)
        {
            if(string.IsNullOrWhiteSpace(value) || value.Length>512)return false;
            foreach(var line in value.Split('\r','\n'))
                if(line.Trim(' ').Length!=0 && !DictationLine.VisibleLine(line,512))return false;
            return true;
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

        internal static bool SameTransferDestination(Shot to,Step step,Shot fresh)
        {
            return SameSurface(to,fresh) && Rules.StillBound(to,fresh,step) &&
                SameReference(Reference(to,step.Id),Reference(fresh,step.Id));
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

        // A one-time destination is not a switch. The listener, future
        // commands and cancellation all remain bound to the selected source.
        async Task CopyToWindow(Shot scene,TransferRequest request,string actionMode,CancellationToken stop,
            Desktop.SpeechView onset)
        {
            var field=NamedTransferField(scene,request.Source,true);
            bool changed;
            if(field==null || !DictationLine.VisibleLine(field.Name,180) || !Desktop.ReviewableCopyText(field.Value) ||
                !DictationLine.VisibleLine(WindowLabel(scene.Target.Title),510) ||
                (onset!=null && (!onset.SameWindow(scene) || !onset.Known(field,out changed) || changed))) {
                Notice(L("无法核实唯一且未变化的来源字段，未读取其他窗口。",
                    "No unique, unchanged source. No other window was read."),true);
                return;
            }
            var candidates=await Task.Run(availableWindows,stop);
            stop.ThrowIfCancellationRequested();
            var windows=candidates.Select(WindowChoice).Where(t=>t!=null && t.Handle!=scene.Target.Handle).ToList();
            if(windows.Count==0) {
                Notice(L("未找到可用的目标窗口。","No eligible destination window."),true);return;
            }
            status.Text=L("选择一次性写入的窗口","Choose a one-time destination");
            var choice=await TransferChoice(L("选择目标窗口后才读取其字段。后续指令仍在原窗口执行。",
                "Only the window you choose will be read. Later commands stay in the original window.")+
                "\n"+field.Name+"  →  "+request.Destination,windows,t=>WindowScope(t),t=>"Destination window "+t.Handle,stop);
            if(choice==null)return;
            // Recheck the source before opening the other tree. Both reads
            // bind the caption before and after the provider returns.
            var fresh=await Snapshot(scene.Target,false,stop,true);
            if(!Desktop.SameTransferSource(scene,field,fresh) ||
                NamedTransferField(fresh,request.Source,true)!=Rules.Bound(fresh,new Step {Id=field.Id})) {
                Notice(L("来源已变化，未复制。","Source changed. Nothing copied."),true);return;
            }
            Shot to;
            try { to=await Snapshot(choice,false,stop,true); }
            catch(InvalidOperationException) {
                Notice(L("无法核实所选目标窗口，未复制。","Could not verify the selected destination. Nothing copied."),true);
                return;
            }
            var dest=NamedTransferField(to,request.Destination,false);
            if(dest==null || !DictationLine.VisibleLine(dest.Name,180)) {
                Notice(L("无法核实唯一可写的目标字段，未复制。","No unique writable destination. Nothing copied."),true);
                return;
            }
            status.Text=L("仅限本机 · 请核对复制方向","Local copy · check both windows");
            await ReviewTransfer(scene,field,to,dest,TransferKind.Replace,actionMode,stop,false,request);
        }

        // All entry points share the same approval and revalidation boundary.
        // Natural-language requests stay inside the dispatcher's existing job.
        async Task ReviewTransfer(Shot from,Node field,Shot to,Node dest,TransferKind kind,string actionMode,
            CancellationToken stop,bool changedField=false,TransferRequest direction=null,CopyOffer revision=null,
            PairCopyLease paired=null)
        {
            stop.ThrowIfCancellationRequested();
            if(paired!=null)paired.Check(stop,revision);
            Step step=null;
            if(!changedField)step=Desktop.PlanTransfer(from,field,to,dest,kind);
            else if(from==to && kind==TransferKind.Replace && Desktop.CompleteControlTree(from) &&
                Desktop.TransferField(from,field,true) && Desktop.TransferField(to,dest,false) &&
                field.Id!=dest.Id && field.RuntimeKey!=dest.RuntimeKey)
                step=new Step { Op="set", Id=dest.Id, Text=field.Value };
            bool outbound=direction!=null && direction.Outbound;
            var selected=outbound?from.Target:to.Target;
            if(step==null || target==null || target.Handle!=selected.Handle ||
                target.Pid!=selected.Pid || target.Born!=selected.Born ||
                (outbound && (changedField || kind!=TransferKind.Replace || target.Title!=selected.Title))) {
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
                        paired!=null?L("仅预览。切到后台后重新发出配对复制指令。","Preview only. Switch to Background and repeat the paired copy."):
                        outbound?L("仅预览。切到后台后重新选择目标以写入。","Preview only. Switch to Background and choose the destination again."):
                        L("仅预览。切到后台后重新选择来源以写入。","Preview only. Switch to Background and select the source again to write."));return;
                }
                if(changedField)status.Text=L("发现新值 · 请确认","New value · review");
                string question=changedField?L("用新值替换「"+dest.Name+"」？","Replace "+dest.Name+" with the new value?"):
                    kind==TransferKind.Replace ? L("替换目标字段？","Replace the destination field?") :
                    action+L("到目标字段？","?");
                question+=outbound?"\n"+L("从 ","From ")+WindowId(from.Target)+" · "+field.Name+
                    "\n"+L("到 ","To ")+WindowId(to.Target)+" · "+dest.Name:"\n"+WindowId(to.Target);
                int reviewSound=voice.OnsetVersion;
                CopyOffer offer=null;
                if(outbound) {
                    offer=new CopyOffer { From=from.Target,To=to.Target,Source=direction.Source,
                        SourceStamp=Desktop.ChoiceStamp(from),DestinationStamp=Desktop.ChoiceStamp(to),
                        Generation=voiceGeneration,Sequence=dispatchSequence,Sound=reviewSound,
                        Expires=revision==null?Stopwatch.GetTimestamp()+60L*Stopwatch.Frequency:revision.Expires };
                    if(paired!=null) {
                        paired.Check(stop,offer);
                        offer.Pair=paired.Pair;
                        offer.Draft=paired.Draft;
                    }
                    // Suggest only an actual, unique alternative on this form.
                    foreach(var name in new[]{L("标题","Title"),L("备注","Notes")}) {
                        var other=NamedTransferField(to,name,false);
                        if(other==null || other==dest)continue;
                        question+="\n"+L("可改口或键入「改填"+name+"」","Say or type “Use "+name+" instead”");
                        break;
                    }
                    copyOffer=offer;
                }
                try {
                    if(!await Ask(question,details,L("确认执行","Run once"),stop,offer:offer)) {
                        Notice(L("已取消。","Canceled."));return;
                    }
                } finally { if(outbound)copyOffer=null; }
                Unmark();
                if(paired!=null)paired.Check(stop,offer);
                Action checkRead=paired==null?null:(Action)(()=>paired.Check(stop,offer));
                var fresh=await Snapshot(from.Target,false,stop,true,checkRead);
                if(paired!=null)paired.Check(stop,offer);
                Func<Shot,bool> sourceMatches=now=>
                    (paired==null || (Desktop.PairedPageReady(now) && Desktop.ChoiceStamp(now)==offer.SourceStamp)) &&
                    (revision==null || Desktop.ChoiceStamp(now)==revision.SourceStamp) &&
                    Desktop.SameTransferSource(from,field,now) && (direction==null ||
                    NamedTransferField(now,direction.Source,true)==Rules.Bound(now,new Step {Id=field.Id}));
                if(!sourceMatches(fresh)) {
                    Notice(L("来源已变化，未复制。","Source changed. Nothing copied."),true);return;
                }
                Func<Shot,bool> guard=null;
                if(direction!=null)guard=now=>{
                    var targetField=NamedTransferField(now,direction.Destination,false);
                    return targetField!=null && targetField==Rules.Bound(now,step) &&
                        (paired==null || (paired.Current() && offer.Current && Desktop.PairedPageReady(now) &&
                            Desktop.PairedControl(now,targetField) && Desktop.ChoiceStamp(now)==offer.DestinationStamp)) &&
                        (revision==null || Desktop.ChoiceStamp(now)==revision.DestinationStamp);
                };
                if(changedField) {
                    guard=now=>Desktop.CompleteControlTree(now) && Desktop.SameTransferSource(from,field,now) &&
                        WatchedField(now,field.Name)==Rules.Bound(now,new Step { Id=field.Id }) &&
                        WatchedField(now,dest.Name)==Rules.Bound(now,step);
                    if(!guard(fresh) || !Rules.StillBound(to,fresh,step)) {
                        Notice(L("字段已变化，未写入。","A field changed. Nothing copied."),true);return;
                    }
                }
                // An onset reaches the capture thread before the dispatcher
                // can cancel this job. Recheck at the native send boundary.
                Func<bool> editAllowed=null;
                bool sourceChanged=false;
                if(paired!=null)editAllowed=()=>PairedCopyAtSend(paired,offer,from,field,stop);
                else if(outbound) {
                    // Binding the destination may block after the first source
                    // check. Inspect both approved windows again, never a picker
                    // or a replacement. This predicate can run more than once.
                    Func<bool> current=()=>!stop.IsCancellationRequested && voice.OnsetVersion==reviewSound && offer.Current;
                    editAllowed=()=>{
                        if(!current())return false;
                        Desktop.CheckCopySource(offer.To);
                        if(!current())return false;
                        var origin=Desktop.CaptureCopySource(offer.From,stop);
                        if(!current())return false;
                        if(!sourceMatches(origin)) { sourceChanged=true;return false; }
                        var destination=Desktop.CaptureCopySource(offer.To,stop);
                        if(!current())return false;
                        if(!Desktop.SameTransferDestination(to,step,destination) || !guard(destination))
                            throw new InvalidOperationException(L("目标已变化，未复制。","Destination changed. Nothing copied."));
                        Desktop.CheckCopySource(offer.From);
                        Desktop.CheckCopySource(offer.To);
                        return current();
                    };
                }
                Receipt receipt;
                try {
                    receipt=await Task.Run(()=>Desktop.Execute(to,step,false,stop,guard,editAllowed:editAllowed,
                        pinCaption:outbound),stop);
                } catch(OperationCanceledException) {
                    if(!sourceChanged || stop.IsCancellationRequested)throw;
                    Notice(L("来源已变化，未复制。","Source changed. Nothing copied."),true);return;
                }
                stop.ThrowIfCancellationRequested();
                if(changedField)previous=Desktop.FollowUp(to,step,receipt);
                Notice(receipt.Verified?L("已写入并读回核对。","Copied and verified."):
                    L("无法核实结果，请检查目标。","Unverified. Check the destination."),!receipt.Verified);
            } finally { if(!changedField || actionMode=="background" || stop.IsCancellationRequested)Unmark(); }
        }
    }
}
