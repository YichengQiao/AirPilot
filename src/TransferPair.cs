using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // The current command may read the two chosen windows locally.
        // It grants no right to send, change windows or reuse an earlier card.
        sealed class PairCopyLease
        {
            internal ListeningPair Pair;
            internal long Draft;
            internal Func<bool> Current;

            internal void Check(CancellationToken stop,CopyOffer offer)
            {
                stop.ThrowIfCancellationRequested();
                if(!Current() || (offer!=null && !offer.Current))throw new OperationCanceledException(stop);
                Desktop.CheckCopySource(Pair.Here);
                Desktop.CheckCopySource(Pair.There);
                stop.ThrowIfCancellationRequested();
                if(!Current() || (offer!=null && !offer.Current))throw new OperationCanceledException(stop);
            }
        }

        PairCopyLease BindCopyPair(ListeningPair pair,int sound,int phrase)
        {
            if(pair==null || windowPair!=pair || !ListeningForCommands || !SameWindowChoice(target,pair.Here) ||
                pair.There==null || pair.Here.Handle==pair.There.Handle || picker || quitting || input.Text.Length!=0 ||
                (mode!="background" && mode!="guide" && mode!="preview"))return null;
            var here=target;
            var route=commandRoute;
            var selectedMode=mode;
            int selection=selectionGeneration,sequence=dispatchSequence;
            long draft=Interlocked.Read(ref draftChangedAt);
            // Also called at the native send boundary. No dispatcher objects
            // or UI control properties may be accessed by this predicate.
            return new PairCopyLease { Pair=pair,Draft=draft,Current=()=>
                Volatile.Read(ref windowPair)==pair && Volatile.Read(ref target)==here &&
                Volatile.Read(ref commandRoute)==route && Volatile.Read(ref mode)==selectedMode &&
                Volatile.Read(ref selectionGeneration)==selection && Volatile.Read(ref dispatchSequence)==sequence &&
                voiceGeneration==pair.Generation && Volatile.Read(ref recording) && Volatile.Read(ref live) &&
                !Volatile.Read(ref quitting) && !Volatile.Read(ref picker) &&
                Interlocked.Read(ref draftChangedAt)==draft && voice.OnsetVersion==sound && voice.CommandSession(phrase) };
        }

        async Task DispatchPairedCopy(string request,Task<Desktop.SpeechView> heard,SpokenTurn spoken)
        {
            int sound=voice.OnsetVersion,phrase=spoken==null?0:spoken.Phrase;
            if(spoken!=null && !voice.CommandSession(phrase))return;
            var pair=windowPair;
            if(spoken==null && PendingSpeech)EndListeningViews();
            previous=null;
            lastTyped="";
            TakeChoices();
            ++selectionGeneration;
            ++dispatchSequence;
            CancelTask();
            input.Clear();
            if(pair!=null)pair.Field=null;
            TransferRequest direction;
            // Never turn an inferred correction or a split utterance into
            // permission to read the other window.
            string raw=spoken==null?request:spoken.Transcript;
            if(!TransferRequest.Recognize(raw,out direction) || direction==null || !direction.Paired ||
                (spoken!=null && (spoken.Parts!=null || heard==null))) {
                bool editable=spoken!=null && spoken.Parts==null && pair!=null && ListeningForCommands &&
                    voice.CommandSession(phrase) && SpokenCommand.CanEdit(raw);
                if(editable) {
                    ShowWindowPair();
                    Notice(raw);
                }
                Notice(L("请单独说出来源字段、配对窗口和目标字段，也可以键入完整指令。",
                    "Name both fields and the paired window in one request. You can also type the full command."),true);
                if(editable)OfferTranscriptEdit(raw,phrase);
                return;
            }
            if(pair==null || !ListeningForCommands) {
                Notice(L("请先配对两个窗口，再发出复制指令。","Pair two windows first, then repeat the copy request."),true);
                return;
            }
            var lease=BindCopyPair(pair,sound,phrase);
            if(lease==null) {
                Notice(L("请在配对窗口中使用预览或后台模式。","Use Preview or Background in the paired windows."),true);
                return;
            }
            for(int wait=0;wait<160 && job!=null;wait++) {
                await Task.Delay(25);
                if(!lease.Current())return;
            }
            if(!lease.Current())return;
            if(job!=null || decision!=null || takeover.Armed || LiveInputActive) {
                Notice(L("请先结束上一步操作。","Finish the previous task first."),true);
                return;
            }
            ShowWindowPair();
            Notice(raw);
            using(var owner=new CancellationTokenSource(TimeSpan.FromMinutes(2))) {
                job=spokenReviewJob=owner;
                Refresh();
                try {
                    var onset=heard==null?null:await heard;
                    if(heard!=null && onset==null) {
                        Notice(L("开口时未能核实所选窗口，请重新说一次。",
                            "Could not verify the window when speech began. Please repeat."),true);
                        return;
                    }
                    await ReviewPairedCopy(direction,lease,onset,owner.Token,null);
                } catch(OperationCanceledException) { previous=null;ReportInterruption(false); }
                catch(Exception e) { Notice(Short(e.Message,380),true); }
                finally {
                    if(spokenReviewJob==owner)spokenReviewJob=null;
                    job=null;
                    Refresh();
                    if(IsActive)input.Focus();
                }
            }
        }

        async Task ReviewPairedCopy(TransferRequest request,PairCopyLease lease,Desktop.SpeechView onset,
            CancellationToken stop,CopyOffer revision)
        {
            var pair=lease.Pair;
            try {
                lease.Check(stop,revision);
                status.Text=L("正在核对配对窗口和字段…","Checking the paired windows and fields…");
                var from=await Snapshot(pair.Here,false,stop,true,()=>lease.Check(stop,revision));
                lease.Check(stop,revision);
                var field=NamedTransferField(from,request.Source,true);
                string stamp=Desktop.ChoiceStamp(from);
                if(field==null || !Desktop.PairedPageReady(from) || !Desktop.PairedControl(from,field,true) ||
                    !DictationLine.VisibleLine(field.Name,180) || !Desktop.ReviewableCopyText(field.Value) ||
                    (onset!=null && !onset.SameChoices(stamp)) || (revision!=null && stamp!=revision.SourceStamp)) {
                    Notice(L("来源已变化，未复制。","Source changed. Nothing copied."),true);
                    return;
                }
                lease.Check(stop,revision);
                var to=await Snapshot(pair.There,false,stop,true,()=>lease.Check(stop,revision));
                lease.Check(stop,revision);
                var dest=NamedTransferField(to,request.Destination,false);
                if(dest==null || !Desktop.PairedPageReady(to) || !Desktop.PairedControl(to,dest) ||
                    !DictationLine.VisibleLine(dest.Name,180) ||
                    (revision!=null && Desktop.ChoiceStamp(to)!=revision.DestinationStamp)) {
                    Notice(L("无法核实配对窗口和唯一目标字段，未复制。",
                        "Could not verify the paired window and a unique destination. Nothing copied."),true);
                    return;
                }
                status.Text=revision==null?L("仅限本机 · 请核对复制方向","Local copy · check both windows"):
                    L("已更改目标字段 · 请重新确认","Destination revised · review again");
                await ReviewTransfer(from,field,to,dest,TransferKind.Replace,mode,stop,false,request,revision,lease);
            } catch(InvalidOperationException) {
                if(windowPair!=pair)return;
                try { Desktop.CheckCopySource(pair.Here);Desktop.CheckCopySource(pair.There); }
                catch(InvalidOperationException) {
                    ForgetWindowPair();
                    Refresh();
                    Notice(L("窗口已变化，配对已解除。请重新选择窗口。",
                        "A window changed. Pairing ended. Choose the windows again."),true);
                    return;
                }
                throw;
            }
        }

        // This is a read-only guard, never an implicit second attempt. Check
        // both trees after any blocking provider calls, then the lease again.
        static bool PairedCopyAtSend(PairCopyLease lease,CopyOffer offer,Shot from,Node field,CancellationToken stop)
        {
            lease.Check(stop,offer);
            var fresh=Desktop.CaptureCopySource(offer.From,stop);
            if(!Desktop.PairedPageReady(fresh) || Desktop.ChoiceStamp(fresh)!=offer.SourceStamp ||
                !Desktop.SameTransferSource(from,field,fresh))return false;
            lease.Check(stop,offer);
            var to=Desktop.CaptureCopySource(offer.To,stop);
            if(!Desktop.PairedPageReady(to) || Desktop.ChoiceStamp(to)!=offer.DestinationStamp)return false;
            lease.Check(stop,offer);
            return true;
        }
    }
}
