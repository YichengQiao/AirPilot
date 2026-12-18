// Private Edge fixture only. These cases exercise the period after a numbered
// answer has resolved to one control, including the last native tree read.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task ChoiceBoundaryLab(Shot initial,int id)
        {
            bool speech=id==528;
            Require((id==527 || speech) && FixtureDesktop.PrivateWorker && demo && Preferences.Isolated &&
                shortcuts==null && SameFixture(initial) && mode=="background" && !OfflineActionLab &&
                labSpeech!=null && labSpeech.KeepAlive && !prefs.Speak && prefs.Provider=="local" &&
                string.IsNullOrEmpty(prefs.SpeechKey) && voice.CaptureReleased && !recording && !live &&
                job==null && decision==null && !takeover.Armed && approvals==0 && cancellations==0 &&
                Desktop.CopyLabRead==null,"Expected a private, idle numbered-choice fixture.");
            var window=target;
            FixtureDesktop.CheckWindow(new IntPtr(window.Handle),window.Pid);
            var post=voice.Post;
            int starts=0;
            Action started=()=>starts++;
            voice.SpeechStarted+=started;
            try {
                if(!labTimer.IsRunning)labTimer.Start();
                if(speech) {
                    // KeepAlive supplies silence. Inject only the recognizer's
                    // onset, so neither recognition endpoint receives audio.
                    prefs.Bilingual=true;
                    prefs.SelectLocalVoice(Ui.Chinese);
                    await BeginHandsFree();
                }
                int sound=voice.OnsetVersion,generation=voiceGeneration;
                await SendLab(L("点击检查","Click Check"));
                var proof=await CheckChoices(initial);
                Require(overlay!=null && overlay.Numbered,"The two controls were not numbered.");
                await CheckHighlight(proof.Scene,proof.Options[1]);
                SwitchClick(proof.Last);
                await WaitLab();
                await CheckSelected(proof,true);
                firstReview=labTimer.ElapsedMilliseconds;
                var pending=decision;
                var lease=job.Token;
                var scene=reviewing;
                var click=proposal;
                var button=SteeringApproval();
                await GuideWait(()=>button.IsEnabled && button.IsVisible,"The selected click never became reviewable.");
                await CheckHighlight(scene,proof.Options[1]);
                string expectedLog=speech?"":" timer";
                if(!speech)await ChangeCopyCode(scene);
                var before=await InspectLab("","",expectedLog);
                Require(Desktop.CompleteControlTree(before) && Rules.StillBound(scene,before,click) &&
                    Rules.SameControl(proof.Options[1],Rules.Bound(before,click)) &&
                    (Desktop.ChoiceStamp(before)==proof.Stamp)==speech && pending==decision &&
                    !pending.Task.IsCompleted && !lease.IsCancellationRequested && proposal==click &&
                    button==SteeringApproval() && button.IsEnabled && GroupButton()==null && starts==0 &&
                    sound==voice.OnsetVersion && !PendingSpeech && !takeover.Armed,
                    "The target, approval or expected whole-page stamp changed before the race.");

                int reads=0,injecting=0;
                var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
                if(speech)voice.Post=action=>{
                    if(Thread.CurrentThread.ManagedThreadId==Volatile.Read(ref injecting) &&
                        voice.OnsetVersion==sound+1 && queued.TrySetResult(action))return;
                    post(action);
                };
                // Session first checks a fresh snapshot. The second read is
                // inside Desktop.Execute, before resolving the Invoke pattern.
                // Advance the actual audio generation there but keep the
                // dispatcher callback queued until the old task has retired.
                Desktop.CopyLabRead=t=>{
                    if(t.Handle!=window.Handle || t.Pid!=window.Pid || t.Born!=window.Born ||
                        Dispatcher.CheckAccess() || pending.Task.Status!=TaskStatus.RanToCompletion ||
                        !pending.Task.Result || lease.IsCancellationRequested)
                        throw new InvalidOperationException("Unexpected post-approval tree read.");
                    if(Interlocked.Increment(ref reads)!=2 || !speech)return;
                    Volatile.Write(ref injecting,Thread.CurrentThread.ManagedThreadId);
                    try { voice.HintLabResult(1); }
                    finally { Volatile.Write(ref injecting,0); }
                };
                try {
                    SwitchClick(button);
                    Require(pending.Task.Status==TaskStatus.RanToCompletion && pending.Task.Result,
                        "The independent click approval was not accepted.");
                    approvals++;
                    await WaitLab(pending);
                } finally {
                    Desktop.CopyLabRead=null;
                    voice.Post=post;
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(350);
                var after=await InspectLab("","",expectedLog);
                Require(target==window && job==null && decision==null && previous==null && approvals==1 &&
                    cancellations==0 && choicesPending==null && !takeover.Armed && !lease.IsCancellationRequested &&
                    Desktop.CompleteControlTree(after) && Rules.StillBound(scene,after,click) &&
                    Desktop.ChoiceStamp(before)==Desktop.ChoiceStamp(after) && voiceGeneration==generation &&
                    starts==0 && !PendingSpeech && heardViews.Count==0,"The refusal was not isolated to the chosen boundary.");
                if(speech) {
                    Require(Volatile.Read(ref reads)==2 && queued.Task.IsCompleted && recording && live &&
                        voice.OnsetVersion==sound+1 && voice.CommandSession(1) &&
                        LabNotices().Contains(L("已停止。","Stopped.")),
                        "The pending onset did not stop the native click before UI delivery.");
                    post(queued.Task.Result);
                    await GuideWait(()=>starts==1 && PendingSpeech && heardViews.ContainsKey(1) &&
                        heardViews[1].IsCompleted,"The deferred onset never reached the original session.");
                    Require(await heardViews[1]!=null,"Missing fixture snapshot for the deferred onset.");
                    voice.HintLabResult(1,"",true);
                    await GuideWait(()=>!PendingSpeech && heardViews.Count==0,"The missed phrase survived.");
                    Require(voice.CommandSession(1) && voiceGeneration==generation && starts==1,
                        "A new session replaced the interrupted command.");
                } else {
                    string notices=LabNotices();
                    Require(Volatile.Read(ref reads)>=1 && voice.OnsetVersion==sound &&
                        (notices.Contains(L("窗口或控件已变化","Target changed")) ||
                         notices.Contains(L("候选目标已变化","Choices changed")) || notices.Contains("Something changed.")),
                        "The changed page did not trigger a stale-choice refusal.");
                }
                SwitchClick(proof.Last);
                SwitchClick(button);
                await Task.Delay(500);
                Require(job==null && decision==null && approvals==1 && choicesPending==null && !takeover.Armed,
                    "A retired selection or approval was reusable.");
                await InspectLab("","",expectedLog);
                Console.WriteLine("Choice boundary case={0} lang={1} approved=1 reads={2} stamp_changed={3} deferred_onsets={4} clicks=0",
                    id,L("zh","en"),reads,!speech,starts);
            } finally {
                Desktop.CopyLabRead=null;
                voice.Post=post;
                voice.SpeechStarted-=started;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased,"The silent input stream did not retire.");
        }
    }
}
