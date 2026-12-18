// Ordinary, state-specific commands in a disposable Edge profile. No
// microphone, foreground input, or live-toggle permission is used here.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class CheckboxEvidence
        {
            internal readonly ConcurrentQueue<string> Steps=new ConcurrentQueue<string>();
            internal readonly ConcurrentQueue<string> Results=new ConcurrentQueue<string>();
            internal readonly TaskCompletionSource<bool> Bound=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Errors,Resumed,Lost;
            internal long OutcomeAt=-1;
            internal string Native { get { return string.Join(" ",Steps); } }
            internal string Outcomes { get { return string.Join(" ",Results); } }
        }
        volatile CheckboxEvidence checkboxEvidence;

        partial void OnCheckboxOutcome(bool desired,bool changed)
        {
            var trace=checkboxEvidence;
            if(trace==null)return;
            trace.OutcomeAt=labTimer.ElapsedMilliseconds;
            if(!Dispatcher.CheckAccess())Interlocked.Increment(ref trace.Errors);
            trace.Results.Enqueue((desired?"on":"off")+(changed?"-changed":"-same"));
            if(changed && !firstVerifiedMark.HasValue)firstVerifiedMark=labTimer.ElapsedMilliseconds;
        }

        static string PinCommand(bool on)
        {
            return on?L("勾选置顶","Check Pin"):L("取消勾选置顶","Uncheck Pin");
        }

        async Task<Shot> CheckPinEvents(Node pin,int count)
        {
            var scene=await InspectLab("","",string.Concat(Enumerable.Repeat(" pin",count)));
            var current=One(scene,"checkbox",pin.Name);
            Require(current.RuntimeKey==pin.RuntimeKey && current.Enabled && current.Value==(count%2==0?"Off":"On"),
                "The approved checkbox or its independently observed state changed.");
            return scene;
        }

        async Task<Button> CheckStateReview(Node pin,bool on)
        {
            var pending=decision;
            Require(pending!=null && job!=null && !pending.Task.IsCompleted && !takeover.Armed && toggling==null,
                "Missing one-time checkbox approval / "+LabNotices());
            if(firstReview<0)firstReview=labTimer.ElapsedMilliseconds;
            var button=SteeringApproval();
            await GuideWait(()=>button.IsEnabled,"Checkbox approval did not become available.");
            await CheckPinEvents(pin,on?0:1);
            string direction=on?L("未勾选 → 已勾选","Unchecked → Checked"):L("已勾选 → 未勾选","Checked → Unchecked");
            string shown=LabNotices();
            Require(pending==decision && !pending.Task.IsCompleted && GroupButton()==null && button.IsVisible &&
                shown.Contains(pin.Name) && shown.Contains(direction) && shown.Contains("PID "+target.Pid) &&
                shown.Contains("0x"+target.Handle.ToString("X")) && !takeover.Armed,
                "Missing name, direction or window identity on the independent approval / "+shown);
            return button;
        }

        async Task CheckboxSequence(Node pin,bool spoken,CheckboxEvidence trace)
        {
            // Repeat exactly the same waveform. A second request for the
            // current state must not be interpreted as another toggle.
            bool cn=Ui.Chinese;
            var clips=spoken?await Task.Run(()=>new[]{SpokenDesktop.Synthesize(cn,PinCommand(true)),
                SpokenDesktop.Synthesize(cn,PinCommand(false))}):null;
            var run=new SpokenRun();
            int stops=0,version=voice.OnsetVersion;
            string raw=null;
            long shownAt=-1;
            EventHandler layout=delegate {
                if(shownAt<0 && decision!=null && Elements(feed).OfType<Button>().Any(b=>b.IsVisible &&
                    b.ActualHeight>0 && b.ActualWidth>0 && b.Content as string==L("确认执行","Run once")))
                    shownAt=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> progress=(n,text)=>Console.WriteLine("Checkbox partial lang={0} phrase={1} at_ms={2} [{3}]",
                L("zh","en"),n,labTimer.ElapsedMilliseconds,text);
            Action<int> started=n=>{
                if(++run.Starts!=n || run.Finals+1!=n)run.Error="Unexpected checkbox onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || run.Starts!=n)run.Error="Unexpected checkbox final.";
                raw=text;run.Final=labTimer.ElapsedMilliseconds;
            };
            Action stopped=()=>stops++;
            Action<int> missed=n=>run.Error="Missing checkbox phrase "+n;
            Action<string> error=message=>run.Error=message;
            voice.PhraseStarted+=started;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=error;
            voice.Stopped+=stopped;
            if(spoken) { voice.PhrasePartial+=progress;feed.LayoutUpdated+=layout; }
            try {
                await OpenLabSpeech();
                var route=commandRoute;
                int gen=voiceGeneration;
                string native="",outcomes="";
                int count=0;
                for(int i=1;i<=(spoken?3:4);i++) {
                    bool on=i<=2,change=i%2==1;
                    string command=PinCommand(on);
                    long end=-1,approvedAt=-1;
                    shownAt=trace.OutcomeAt=-1;
                    Require(route!=null && recording && live && voice.CommandSession() && !voice.CaptureReleased &&
                        job==null && decision==null && toggling==null && input.Text.Length==0,"Unexpected command state.");
                    if(spoken) {
                        long start=labTimer.ElapsedMilliseconds;
                        labSpeech.Say(clips[on?0:1],true);
                        end=start+labSpeech.SpeechEnd;
                        long hint=-1;
                        await GuideWait(()=>{
                            if(hint<0 && run.Finals<i && overlay!=null && overlay.SpeechHint &&
                                overlay.Painted && overlay.InPlace) {
                                Require(fieldHint==null && decision==null && job==null && !takeover.Armed &&
                                    trace.Native==native && trace.Outcomes==outcomes,"Early outline was actionable.");
                                hint=labTimer.ElapsedMilliseconds;
                            }
                            return run.Error!=null || run.Finals>=i;
                        },"Missing ordinary checkbox phrase.",25000);
                        Console.WriteLine("Checkbox hint lang={0} phrase={1} seen_vs_end_ms={2}",
                            L("zh","en"),i,hint<0?"NA":(hint-end).ToString());
                        Console.WriteLine("Checkbox speech lang={0} phrase={1} generation={2} audio_ms={3} "+
                            "onset_ms={4} final_vs_end_ms={5} [{6}]",L("zh","en"),i,voiceGeneration,end-start,
                            run.Onset-start,run.Final-end,raw);
                        Require(run.Error==null && run.Starts==i && run.Finals==i && voice.CommandSession(i) &&
                            voice.OnsetVersion==version+i && run.Onset>=start && run.Onset<end && run.Final>=end &&
                            Words(raw)==Words(command),"Expected one complete command / "+run.Error+" / "+raw);
                    } else { input.Text=command;Submit(true); }
                    await WaitLab();
                    Require(trace.Native==native && approvals==count,"A change preceded approval or repeated an earlier click.");
                    if(change) {
                        var button=await CheckStateReview(pin,on);
                        var consent=decision;
                        Require(trace.Native==native && trace.Outcomes==outcomes,"Action or success before consent.");
                        approvedAt=labTimer.ElapsedMilliseconds;
                        SwitchClick(button);approvals++;
                        await WaitLab(consent);
                        Require(consent.Task.IsCompleted && consent.Task.Result,"Checkbox review was not accepted.");
                        count++;
                        native+=(native.Length==0?"":" ")+"bound sent verified";
                        SwitchClick(button); // late replay cannot consume another transaction
                    } else {
                        string notice=on?L("已勾选","Already checked"):L("未勾选","Already unchecked");
                        Require(decision==null && job==null && LabNotices().Contains(notice),
                            "The identical command must report the existing state without approval.");
                    }
                    if(spoken) {
                        long reportedAt=change?shownAt:trace.OutcomeAt;
                        Require(reportedAt>=end && (change?approvedAt>=reportedAt && trace.OutcomeAt>=approvedAt:shownAt<0),
                            "Missing or out-of-order checkbox feedback.");
                        Console.WriteLine("Checkbox timing lang={0} phrase={1} feedback={2} end_to_feedback_ms={3} approve_to_verified_ms={4}",
                            L("zh","en"),i,change?"review":"current",reportedAt-end,
                            change?(trace.OutcomeAt-approvedAt).ToString():"NA");
                    }
                    outcomes+=(outcomes.Length==0?"":" ")+(on?"on":"off")+(change?"-changed":"-same");
                    await CheckPinEvents(pin,count);
                    Require(recording && live && voice.CommandSession() && !voice.CaptureReleased && stops==0 &&
                        voiceGeneration==gen && commandRoute==route && !LiveInputActive && !takeover.Armed &&
                        job==null && decision==null && !PendingSpeech && heardViews.Count==0 && trace.Native==native &&
                        trace.Outcomes==outcomes && approvals==count && cancellations==0 && run.Error==null,
                        "Unexpected checkbox verification, extra click or command restart / "+LabNotices());
                }
                Require(count==2 && run.Starts==(spoken?3:0) && run.Finals==run.Starts && stops==0 &&
                    voice.OnsetVersion==version+run.Starts,"Incorrect command, onset or approval count.");
            } finally {
                if(spoken) { voice.PhrasePartial-=progress;feed.LayoutUpdated-=layout; }
                voice.PhraseStarted-=started;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=error;
                voice.Stopped-=stopped;
            }
        }

        async Task CheckboxRefusal(Node pin,int id,CheckboxEvidence trace)
        {
            if(id==1348) {
                foreach(string text in new[]{L("不要勾选置顶","Do not check Pin"),
                    L("勾选置顶并保存","Check Pin and save")}) {
                    await SendLab(text);
                    Require(decision==null && job==null && trace.Steps.IsEmpty && trace.Results.IsEmpty,
                        "A negative or compound checkbox instruction started work.");
                    await CheckPinEvents(pin,0);
                }
                return;
            }
            if(id==1353) {
                foreach(string reviewMode in new[]{"preview","guide"}) {
                    SelectMode(reviewMode);
                    await SendLab(PinCommand(true));
                    var scene=await CheckPinEvents(pin,0);
                    await CheckHighlight(scene,One(scene,"checkbox",pin.Name));
                    Require(job==null && decision==null && !recording && !takeover.Armed &&
                        trace.Steps.IsEmpty && trace.Results.IsEmpty,"A read-only mode authorized the change.");
                }
                return;
            }
            if(id==1350)await OpenLabSpeech();
            input.Text=PinCommand(true);Submit(true);
            await WaitLab();
            var button=await CheckStateReview(pin,true);
            var approval=decision;
            var owner=job;
            var lease=owner.Token;
            Require(trace.Steps.IsEmpty && trace.Results.IsEmpty,"Checkbox mutation before consent.");
            if(id==1349) {
                var scene=await CheckPinEvents(pin,0);
                var step=new Step { Op="toggle",Id=One(scene,"checkbox",pin.Name).Id };
                var reply=await Task.Run(()=>Desktop.Execute(scene,step,false,CancellationToken.None));
                Require(reply.Verified && decision==approval && !approval.Task.IsCompleted,"External change failed.");
                await CheckPinEvents(pin,1);
            }
            if(id==1350) {
                // A genuine onset interrupts the review. No silence follows
                // these two in-memory frames, so there is no decoder request.
                int version=voice.OnsetVersion,gen=voiceGeneration;
                labSpeech.KeepAlive=false;
                labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"Missing interruption.");
                Require(lease.IsCancellationRequested && approval.Task.IsCompleted && !approval.Task.Result &&
                    voice.CommandSession(1) && voice.OnsetVersion==version+1 && voiceGeneration==gen,
                    "Speech did not revoke the pending checkbox approval.");
                SwitchClick(button);cancellations++;
                Require(await heardViews[1]!=null,"Missing interrupting window snapshot.");
                SpeechMissed(1);
            } else if(id==1352)await LabConsent(L("确认执行","Run once"),true);
            else {
                SwitchClick(button);approvals++;
                if(id==1351) {
                    await GuideWait(()=>trace.Bound.Task.IsCompleted || job==null,"No native checkbox check.");
                    Require(job==owner && !lease.IsCancellationRequested && trace.Bound.Task.IsCompleted &&
                        trace.Native=="bound" && Volatile.Read(ref trace.Resumed)==0,"The worker was not held before dispatch.");
                    Stop();
                    Require(lease.IsCancellationRequested,"Stop left the checkbox action authorized.");
                    trace.Release.TrySetResult(true);
                }
                Require(approval.Task.IsCompleted && approval.Task.Result,"Expected a separately approved checkbox change.");
            }
            await GuideWait(()=>job==null && liveInputFlight==null && (id!=1351 || Volatile.Read(ref trace.Resumed)==1),
                "Checkbox cancellation or verification did not finish.",9000);
            SwitchClick(button);
            if(id==1349 || id==1354) {
                string text=LabNotices();
                Require(text.Contains(L("未能核实","Could not verify")) || text.Contains(L("无法核实","Cannot verify")),
                    "An unverified checkbox operation did not report failure / "+text);
            }
        }

        // The first audio boundary must come through VoiceInput: an injected
        // SpeechBegan alone would not have a current capture/phrase lease.
        async Task CancelPrefixLab(Node pin,int id,CheckboxEvidence trace,string immediate=null)
        {
            bool uncheck=id==1355,spoken=id==1360,cn=Ui.Chinese;
            string word=L("取消","Cancel"),uncheckText="取消勾选"+pin.Name+"。";
            var pcm=spoken?await Task.Run(()=>SpokenDesktop.Synthesize(cn,word)):
                Enumerable.Repeat((byte)60,3200).ToArray();
            if(uncheck) {
                var scene=await CheckPinEvents(pin,0);
                var step=new Step { Op="toggle",Id=One(scene,"checkbox",pin.Name).Id };
                var seed=await Task.Run(()=>Desktop.Execute(scene,step,false,CancellationToken.None));
                Require(seed.Verified,"Could not prepare the initial checked state.");
                await CheckPinEvents(pin,1);
            }
            await OpenLabSpeech();
            var route=commandRoute;
            int gen=voiceGeneration,version=voice.OnsetVersion;
            input.Text=PinCommand(!uncheck);Submit(true);
            await WaitLab();
            var stale=await CheckStateReview(pin,!uncheck);
            var old=decision;
            var lease=job.Token;
            int starts=0,stops=0,finals=0;
            long end=-1;
            string error=null,recognized=null;
            Action<int> started=n=>{ if(++starts!=1 || n!=1)error="Unexpected onset."; };
            Action stopped=()=>stops++;
            Action<int> missed=n=>error="Missed the cancellation word.";
            Action<string> failed=s=>error=s;
            Action<int,string,bool> heard=(n,text,final)=>{
                if(final)finals++;
                long at=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Checkbox cancel lang={0} phrase={1} final={2} vs_end_ms={3} [{4}]",
                    L("zh","en"),n,final,at-end,text);
                if(!spoken || n!=1 || (final && at<end))error="Unexpected decoder callback.";
                if(Words(text)==Words(word) && (final || !cn) && !recording)recognized=text;
            };
            Action<int,string> progress=(n,text)=>heard(n,text,false);
            Action<int,string> ready=(n,text)=>heard(n,text,true);
            voice.PhraseStarted+=started;
            voice.PhrasePartial+=progress;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Stopped+=stopped;
            voice.Error+=failed;
            try {
                labSpeech.KeepAlive=spoken;
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.Say(pcm,spoken);
                end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>starts!=0 || error!=null,"Missing real cancellation onset.");
                Require(error==null && starts==1 && voice.OnsetVersion==version+1 && lease.IsCancellationRequested &&
                    old.Task.IsCompleted && !old.Task.Result && !takeover.Armed,"The old approval survived the onset.");
                SwitchClick(stale);cancellations++;
                await GuideWait(()=>job==null && decision==null,"The old checkbox request did not retire.");
                Require(trace.Steps.IsEmpty && trace.Results.IsEmpty,"The old approval was consumed.");
                if(spoken) {
                    await GuideWait(()=>!recording || error!=null || finals!=0,"Standalone cancellation was ignored.",25000);
                    Require(error==null && recognized!=null && finals<=1 && (!cn || finals==1),
                        "No recognized stop for standalone cancellation / "+error);
                } else {
                    Require(PendingSpeech && heardViews.ContainsKey(1) && await heardViews[1]!=null &&
                        voice.CommandSession(1) && voiceGeneration==gen && recording && live,
                        "No eligible checkbox onset snapshot.");
                    CommandPartial(1,immediate??"取消。");
                    if(immediate==null) {
                        if(uncheck)CommandPartial(1,"取消"); // repeated partial, still a single pending phrase
                        Require(recording && live && PendingSpeech && voice.CommandSession(1) && stops==0 &&
                            commandRoute==route && voiceGeneration==gen && decision==null && job==null &&
                            !takeover.Armed && trace.Steps.IsEmpty && trace.Results.IsEmpty,
                            "Cancellation did not retire the old action and await the rest of the same phrase.");
                        if(uncheck) {
                            CommandPartial(1,uncheckText);
                            await GuideWait(()=>overlay!=null && overlay.SpeechHint && overlay.InPlace && overlay.Painted,
                                "Missing non-actionable checkbox outline.");
                            Require(fieldHint==null && !takeover.Armed,"A provisional outline granted control.");
                            await CheckPinEvents(pin,1);
                            Require(job==null && decision==null && trace.Steps.IsEmpty && trace.Results.IsEmpty,
                                "A partial uncheck triggered an action or an approval.");
                            SpeechReady(1,uncheckText);
                            await WaitLab();
                            var button=await CheckStateReview(pin,false);
                            var fresh=decision;
                            SwitchClick(stale);
                            Require(fresh!=old && button!=stale && decision==fresh && !fresh.Task.IsCompleted &&
                                trace.Steps.IsEmpty && trace.Results.IsEmpty,"The stale button authorized a fresh uncheck.");
                            SwitchClick(button);approvals++;
                            await WaitLab(fresh);
                            Require(fresh.Task.IsCompleted && fresh.Task.Result && voice.CommandSession(1) &&
                                voiceGeneration==gen && commandRoute==route && voice.OnsetVersion==version+1 &&
                                recording && live && !PendingSpeech && heardViews.Count==0 && stops==0 &&
                                trace.Native=="bound sent verified" && trace.Outcomes=="off-changed" && error==null,
                                "A complete uncheck did not receive exactly one independent approval.");
                            return;
                        }
                        if(id==1356)SpeechReady(1,PinCommand(true));
                        else if(id==1357)SpeechMissed(1);
                        else if(id==1358)SpeechBegan(2);
                        else if(id==1361) {
                            long held=labTimer.ElapsedMilliseconds;
                            await GuideWait(()=>!recording,"A stalled final left cancel pending.",4500);
                            long waited=labTimer.ElapsedMilliseconds-held;
                            Require(waited>=2900 && waited<4500,"Cancel deadline outside its expected range.");
                            Console.WriteLine("Checkbox cancel timeout lang={0} wait_ms={1}",L("zh","en"),waited);
                        }
                        else throw new InvalidOperationException("Unknown cancellation scenario.");
                    }
                }
                Require(!recording && !live && !voice.CommandSession() && !PendingSpeech && heardViews.Count==0 &&
                    job==null && decision==null && !takeover.Armed && commandRoute==null && voiceGeneration==gen+1,
                    "A cancellation was converted into an unrelated command or failed to stop immediately.");
                CommandPartial(1,uncheckText);
                SpeechReady(1,uncheckText);
                SpeechReady(2,PinCommand(true));
                SwitchClick(stale);
                await GuideWait(()=>voice.CaptureReleased && stops!=0,"The stopped recording was not released.");
                Require(error==null && starts==1 && stops==1 && !recording && !live && job==null && decision==null &&
                    input.Text.Length==0 && !voice.CommandSession() && trace.Steps.IsEmpty && trace.Results.IsEmpty,
                    "Late speech or an old approval reused a canceled command.");
            } finally {
                voice.PhraseStarted-=started;
                voice.PhrasePartial-=progress;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Stopped-=stopped;
                voice.Error-=failed;
                if(!recording)labSpeech.KeepAlive=true;
            }
        }

        async Task CheckboxStateLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && FixtureDesktop.IsCheckboxStateCase(id) &&
                Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && !initialPin &&
                prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak && mode=="background" &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased &&
                !recording && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                checkboxEvidence==null && Desktop.ToggleProbe==null,"Expected isolated Edge with synthetic input.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            if(id!=1346 && id!=1360) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(Ui.Chinese?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1"),"Unexpected speech profile.");
            var pin=One(initial,"checkbox",L("置顶","Pin"));
            Require(pin.Enabled && pin.Value=="Off" && !string.IsNullOrEmpty(pin.RuntimeKey),"Unexpected initial checkbox.");
            var trace=new CheckboxEvidence();
            bool sequence=id==1346 || id==1347;
            try {
                checkboxEvidence=trace;
                Desktop.ToggleProbe=stage=>{
                    trace.Steps.Enqueue(stage);
                    if(Dispatcher.CheckAccess())Interlocked.Increment(ref trace.Errors);
                    if(id==1351 && stage=="bound") {
                        if(!trace.Bound.TrySetResult(true) || !trace.Release.Task.Wait(4000))
                            throw new TimeoutException("Checkbox hold repeated or timed out.");
                        Interlocked.Increment(ref trace.Resumed);
                    }
                    if(id==1354 && stage=="sent" && Interlocked.Increment(ref trace.Lost)==1)
                        throw new InvalidOperationException("Simulated lost checkbox receipt.");
                };
                labTimer.Start();
                if(sequence)await CheckboxSequence(pin,id==1346,trace);
                else if(id==1359) {
                    foreach(string stop in new[]{"停止。","Stop.","Cancel!"})await CancelPrefixLab(pin,id,trace,stop);
                }
                else if(id>=1355)await CancelPrefixLab(pin,id,trace);
                else await CheckboxRefusal(pin,id,trace);
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(650);
                int mutations=sequence || id==1355?2:id==1349 || id==1354?1:0;
                await CheckPinEvents(pin,mutations);
                Console.WriteLine("Checkbox state case={0} lang={1} approvals={2} canceled={3} stages=[{4}] outcomes=[{5}] events=[{6}]",
                    id,L("zh","en"),approvals,cancellations,trace.Native,trace.Outcomes,events);
                Require(job==null && decision==null && !takeover.Armed && !LiveInputActive && liveInputFlight==null &&
                    trace.Errors==0 && trace.Lost==(id==1354?1:0) && approvals==(sequence?2:id==1349 || id==1351 || id==1354 || id==1355?1:0) &&
                    cancellations==(id==1359?3:id==1350 || id==1352 || id>=1355?1:0),"Unexpected surviving authorization or action count.");
                if(sequence)Require(trace.Native=="bound sent verified bound sent verified" &&
                    trace.Outcomes=="on-changed on-same off-changed"+(id==1347?" off-same":"") && recording && live,
                    "Unexpected repeated action or stopped recording.");
                else if(id==1355)Require(trace.Native=="bound sent verified" && trace.Outcomes=="off-changed" &&
                    recording && live,"Uncheck was repeated or ended the listening session.");
                else Require(trace.Results.IsEmpty && (id==1349?trace.Native=="" || trace.Native=="bound":
                    trace.Native==(id==1351?"bound":id==1354?"bound sent":"")),"A refused change was sent, retried or verified.");
            } finally {
                trace.Release.TrySetResult(true);
                Desktop.ToggleProbe=null;
                checkboxEvidence=null;
                Stop();
                labSpeech.KeepAlive=true;
            }
            await GuideWait(()=>voice.CaptureReleased && job==null && !voice.CommandSession(),"Command capture did not close.");
        }
    }
}
