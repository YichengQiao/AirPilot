using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // The gap between two approved steps is the only time a spoken
        // correction may refer to a verified write in an unfinished run.
        // No text, plan, screen capture or input authority crosses the gap.
        sealed class VerifiedRevision
        {
            internal int Id,Phrase,Sequence,Generation;
            internal GuideAnchor Anchor;
            internal Desktop.SpeechView Original;
        }

        readonly object revisionGate=new object();
        CancellationTokenSource revisionOwner;
        VerifiedRevision offeredRevision,heardRevision;
        // Only the isolated lab implements these timing probes.
        partial void OnBackgroundBoundary(RunProgress progress,bool afterReadback);

        // Prepare only digests on the dispatcher. The native worker publishes
        // them when the target actually echoes the write, before the UI can
        // start a new snapshot or wait for the next step.
        VerifiedRevision PrepareRevision(Shot scene,LocalSequence group,int index,Step step)
        {
            if(!live || !recording || mode!="background" || group.Foreground || !group.Approved ||
                index+1>=group.Count || step.Op!="set" || !Desktop.TrailCandidate(scene,step.Id) ||
                !group.Matches(scene,index))return null;
            var field=Rules.Bound(scene,step);
            if(GuideReply.Bind(step,field)==null)return null;
            string hash;
            var anchor=GuideAnchor.ExpectedEdit(scene,field,step.Text,out hash);
            return anchor==null?null:new VerifiedRevision { Id=step.Id,Sequence=dispatchSequence,
                Generation=voiceGeneration,Anchor=anchor,Original=new Desktop.SpeechView(scene,field,hash) };
        }

        // The audio thread and the very last native dispatch check share this
        // lock. Never hold it during a UIA call, Cancel or a dispatcher wait.
        void BeginBackgroundSend(CancellationTokenSource owner,RunProgress progress,int approvalSound)
        {
            OnBackgroundBoundary(progress,false);
            lock(revisionGate) {
                if(!takeover.Owns(owner) || owner.IsCancellationRequested || voice.OnsetVersion!=approvalSound)
                    throw new OperationCanceledException(owner.Token);
                revisionOwner=null;
                offeredRevision=null;
                progress.Sending();
            }
        }

        Receipt BackgroundStep(Shot scene,Step step,Func<Shot,bool> guard,CancellationTokenSource owner,
            RunProgress progress,VerifiedRevision next,int approvalSound)
        {
            Func<bool> editAllowed=null;
            if(step.Op=="set" || step.Op=="append")
                editAllowed=()=>voice.OnsetVersion==approvalSound && takeover.Owns(owner);
            var result=Desktop.Execute(scene,step,false,owner.Token,guard,null,
                ()=>BeginBackgroundSend(owner,progress,approvalSound),editAllowed);
            lock(revisionGate) {
                // Already-matching fields retire the previous offer too.
                bool sent=progress.Finish(result.Verified);
                bool publish=sent && next!=null && takeover.Owns(owner) && !owner.IsCancellationRequested;
                revisionOwner=publish?owner:null;
                offeredRevision=publish?next:null;
            }
            OnBackgroundBoundary(progress,true);
            return result;
        }

        void EndRevisionOffer(CancellationTokenSource owner)
        {
            lock(revisionGate) {
                if(revisionOwner==owner) {
                    revisionOwner=null;
                    offeredRevision=null;
                }
            }
        }

        bool CountFinalClick(LocalSequence group,int index)
        {
            return live && recording && !group.Foreground && mode=="background" &&
                group.EndsInButton && index+1==group.Count;
        }

        async Task BeforeFinalClick(Target chosen,int count,Func<Shot,bool> guard,CancellationToken stop)
        {
            var layer=overlay;
            string prefix=count+" / "+count+"   ";
            for(int seconds=3;seconds>0;seconds--) {
                stop.ThrowIfCancellationRequested();
                if(!takeover.Armed)throw new OperationCanceledException(stop);
                if(layer==null || layer!=overlay || !layer.InPlace)throw CountdownLost();
                layer.CountBeforeClick(seconds,seconds+L(" 秒 · 开口可停","s · Speak to stop"));
                status.Text=prefix+seconds+L(" 秒后点击 · 开口可停","s to click · Speak to stop");
                // WPF can still be arranging the layer on another display.
                // Count a full second starting with the actual rendered label.
                for(int i=0;i<50 && layer==overlay && layer.PaintedSeconds!=seconds;i++)
                    await Task.Delay(20,stop);
                if(layer!=overlay || !layer.InPlace || layer.PaintedSeconds!=seconds)throw CountdownLost();
                var tick=Task.Delay(1000,stop);
                if(seconds>1) {
                    // Layout can change inside a stationary window. Sample
                    // once per tick, sharing the delay with the native read.
                    await Task.Delay(500,stop);
                    if(!takeover.Armed)throw new OperationCanceledException(stop);
                    var fresh=await Snapshot(chosen,false,stop);
                    if(!await Task.Run(()=>guard(fresh),stop)) {
                        EndRevisionOffer(job);
                        throw new InvalidOperationException(L("窗口或控件已变化，请重新预览。","Target changed. Preview again."));
                    }
                }
                await tick;
                if(layer!=overlay || !layer.InPlace || !layer.Painted || layer.PaintedSeconds!=seconds)
                    throw CountdownLost();
            }
            layer.CountBeforeClick(0);
            status.Text=prefix+L("正在核对按钮…","Checking button…");
        }

        Exception CountdownLost()
        {
            return new InvalidOperationException(L("按钮标注已移动或未能显示，已停止点击。",
                "The button marker moved or could not be displayed. Click canceled."));
        }

        // Called under the audio session lock. Only detach the current lease
        // and pair a verified field with this onset. Cancellation runs outside
        // both locks and can finish the old job before SpeechBegan runs.
        Action RevokeForSpeech(int phrase)
        {
            lock(revisionGate) {
                CancellationTokenSource owner;
                var cancel=takeover.Revoke(out owner);
                heardRevision=null;
                if(owner!=null && owner==revisionOwner && !owner.IsCancellationRequested && offeredRevision!=null) {
                    heardRevision=offeredRevision;
                    heardRevision.Phrase=phrase;
                    offeredRevision=null;
                    revisionOwner=null;
                }
                return cancel;
            }
        }

        VerifiedRevision TakeRevision(int phrase)
        {
            lock(revisionGate) {
                var found=heardRevision;
                heardRevision=null;
                return found!=null && found.Phrase==phrase && found.Generation==voiceGeneration &&
                    found.Sequence==dispatchSequence && mode=="background" ? found:null;
            }
        }

        void ClearRevisions()
        {
            lock(revisionGate) {
                revisionOwner=null;
                offeredRevision=heardRevision=null;
            }
        }
    }
}
