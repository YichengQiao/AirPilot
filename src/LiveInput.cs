using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Task liveInputFlight;
        bool LiveInputActive { get { return scrolling!=null || dictation!=null || toggling!=null; } }
        // A typed command can arrive while a canceled native input call is
        // still unwinding. Keep the draft visible. Only an explicit submit
        // can start a new task, and it cannot inherit the old approval.
        sealed class LiveDraft
        {
            internal Target Window;
            internal string Surface, Mode;
            internal bool CheckResult;
            internal int Selection, Sequence;
        }
        LiveDraft liveDraft,retiringDraft;
        CancellationTokenSource liveSubmit;
        string dictationSurface;

        void CancelLiveSubmit()
        {
            var owner=liveSubmit;
            liveSubmit=null;
            if(owner!=null)owner.Cancel();
        }

        LiveDraft InterruptedInput()
        {
            return new LiveDraft { Window=target,Mode=mode,Sequence=dispatchSequence,
                CheckResult=(dictation!=null && dictation.Writing) ||
                    (toggling!=null && toggling.Intent.Claimed && !toggling.Verified),
                Selection=selectionGeneration,Surface=scrolling!=null?scrolling.Region.Scene.Surface:
                    toggling!=null?toggling.Scene.Surface:dictationSurface };
        }

        void EditDuringLiveInput()
        {
            // Even changing a draft back to its original text withdraws Send.
            CancelLiveSubmit();
            if(input.Text.Length==0) { liveDraft=null;return; }
            if(liveDraft!=null)return;
            if(!LiveInputActive) {
                // A real key can interrupt on the hook before WPF receives
                // the character. A native call may still be blocked then.
                liveDraft=retiringDraft;
                return;
            }
            liveDraft=InterruptedInput();
            previous=null;
            takeover.Interrupt();
            CancelTask();
            if(recording)CloseLiveAudio();
            status.Text=L("已中断语音操作 · 按 Enter 发送新指令","Voice action interrupted · Enter to send a new command");
        }

        bool SameLiveDraft(LiveDraft draft)
        {
            return liveDraft==draft && !quitting && !picker && target!=null && target==draft.Window &&
                selectionGeneration==draft.Selection && dispatchSequence==draft.Sequence && mode==draft.Mode;
        }

        async void SubmitAfterLiveInput()
        {
            var draft=liveDraft;
            if(draft==null || liveSubmit!=null)return;
            if(Local.StopWord(input.Text.Trim())) { Stop();return; }
            if(!SameLiveDraft(draft)) {
                liveDraft=null;
                Notice(L("目标已变化，请重新核对草稿。","Target changed. Check the draft again."),true);
                return;
            }
            using(var owner=new CancellationTokenSource(6000)) {
                liveSubmit=owner;
                var token=owner.Token;
                var retiring=job;
                status.Text=L("正在结束语音操作 · 修改草稿可取消发送","Finishing voice action · edit to cancel sending");
                RefreshSend();
                try {
                    // CloseLiveAudio advances the recording generation on
                    // normal teardown. Pin the task, target and page instead.
                    while(job!=null || LiveInputActive || takeover.Armed || !voice.CaptureReleased ||
                        (liveInputFlight!=null && !liveInputFlight.IsCompleted)) {
                        if(!SameLiveDraft(draft) || (job!=null && job!=retiring))return;
                        await Task.Delay(20,token);
                    }
                    if(recording || !SameLiveDraft(draft))return;
                    if(draft.CheckResult) {
                        draft.CheckResult=false;
                        Notice(L("上次写入尚未核实，已保留草稿。请检查结果后再发送。",
                            "Previous edit unverified. Check the result before resending the draft."),true);
                        return;
                    }
                    var scene=await Snapshot(draft.Window,false,token);
                    token.ThrowIfCancellationRequested();
                    if(liveSubmit!=owner || !SameLiveDraft(draft) || job!=null || recording)return;
                    if(string.IsNullOrEmpty(draft.Surface) || scene.Surface!=draft.Surface) {
                        liveDraft=null;
                        Notice(L("窗口或标签页已变化，未发送。请核对草稿。",
                            "Window or tab changed. Check the draft before sending."),true);
                        return;
                    }
                    liveSubmit=null;
                    liveDraft=null;
                    previous=null;
                    Submit(true);
                } catch(OperationCanceledException) {
                    if(liveSubmit==owner)Notice(L("上一步仍在结束，草稿已保留。","Still stopping. The draft was kept."),true);
                } catch(Exception e) {
                    if(liveSubmit==owner)Notice(Short(e.Message,380),true);
                } finally {
                    if(liveSubmit==owner)liveSubmit=null;
                    if(!quitting)RefreshSend();
                }
            }
        }

        void CheckLiveTarget(Target chosen,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(target!=chosen || !takeover.Armed || overlay==null || !overlay.InPlace || !overlay.Painted ||
                input.Text.Length!=0 || quitting)throw new OperationCanceledException(stop);
        }
        void CloseLiveAudio()
        {
            ForgetWindowPair();
            recording=heldMic=live=false;
            voiceGeneration++;
            voice.Cancel();
            EndListeningViews();
        }

        // A canceled COM operation may return later. Keep a single native
        // operation in flight and retire its result without retrying the edit.
        async Task<T> LiveInputWork<T>(Func<CancellationToken,T> action,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(liveInputFlight!=null && !liveInputFlight.IsCompleted)
                throw new InvalidOperationException(L("上次语音操作仍在结束。","The previous voice action is still ending."));
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                timeout.CancelAfter(6000);
                var token=timeout.Token;
                var work=Task.Run(()=>action(token),token);
                liveInputFlight=work;
                try {
                    var limit=Task.Delay(Timeout.Infinite,token);
                    if(await Task.WhenAny(work,limit)!=work || token.IsCancellationRequested) {
                        if(LiveInputActive && !work.IsCompleted)
                            retiringDraft=liveDraft??InterruptedInput();
                        RetireLiveInputWork(work);
                        takeover.Interrupt();
                        throw new OperationCanceledException(stop);
                    }
                    var value=await work;
                    stop.ThrowIfCancellationRequested();
                    return value;
                } finally {
                    timeout.Cancel();
                    if(work.IsCompleted && liveInputFlight==work) { liveInputFlight=null;retiringDraft=null; }
                }
            }
        }
        async void RetireLiveInputWork(Task work)
        {
            try { await work; } catch(Exception) {}
            finally { if(liveInputFlight==work) { liveInputFlight=null;retiringDraft=null; } }
        }

    }
}
