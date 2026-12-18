// Scoped, disposable Edge and WPF windows only. Every microphone frame is
// supplied by SpokenDesktop. Button activation uses local WPF routed events.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class ListeningEvidence
        {
            internal int Drops,Spoken,Closed;
            internal long DroppedAt=-1;
            internal string Error;
        }
        ListeningEvidence listeningEvidence;

        partial void OnTaskStopped(bool spoken)
        {
            var e=listeningEvidence;
            if(e==null)return;
            e.DroppedAt=labTimer.ElapsedMilliseconds;
            e.Drops++;
            if(spoken)e.Spoken++;
            if(!Dispatcher.CheckAccess() || !recording || !live || !voice.CommandSession() || voice.CaptureReleased ||
                takeover.Armed || (decision!=null && !decision.Task.IsCompleted))
                e.Error="A task stop retained authority or interrupted the recording.";
        }

        static string DropPrompt { get { return L("放弃当前任务","Drop the current task"); } }
        static string NotePrompt(string value) { return L("在备注填入 ","Fill Notes with ")+value; }

        void CheckListeningButton(Button button)
        {
            frame.UpdateLayout();
            Require(button!=null && button.IsEnabled && button.IsVisible && button.IsHitTestVisible &&
                button.ActualWidth>0 && button.ActualHeight>0,"A listening control cannot be pressed.");
            var p=button.TranslatePoint(new Point(),frame);
            var hit=frame.InputHitTest(new Point(p.X+button.ActualWidth/2,p.Y+button.ActualHeight/2)) as DependencyObject;
            Require(p.X>=-1 && p.Y>=-1 && p.X+button.ActualWidth<=frame.ActualWidth+1 &&
                p.Y+button.ActualHeight<=frame.ActualHeight+1 && hit!=null && (hit==button || button.IsAncestorOf(hit)),
                "A listening button is clipped or covered.");
        }

        void ListeningButtons()
        {
            CheckListeningButton(handsFree);
            CheckListeningButton(stopTask);
            Require(send.IsVisible==(input.Text.Length!=0),"Unexpected duplicate stop button or missing draft submission.");
        }

        async Task BeginHandsFree()
        {
            Require(!recording && !live && voice.CaptureReleased && job==null && decision==null && !stopTask.IsVisible,
                "An earlier session is still active.");
            CheckListeningButton(handsFree);
            int before=voiceGeneration;
            SwitchClick(handsFree);
            await GuideWait(()=>voice.CommandSession() && !voice.CaptureReleased,"The hands-free button did not open a command session.");
            Require(voiceGeneration==before+1 && recording && live && !heldMic && commandRoute!=null &&
                !LiveInputActive,"Wrong listening mode.");
            if(OfflineActionLab)CheckOfflineCommandWorker(true);
            else Require(voice.Endpoint==prefs.SpeechEndpoint && voice.Model==prefs.SpeechModel &&
                voice.Language==prefs.Locale && string.IsNullOrEmpty(voice.Key),"Wrong listening mode or speech profile.");
            ListeningButtons();
        }

        void ListeningSnapshot(string state)
        {
            frame.UpdateLayout();
            Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "listening-"+state+"-"+L("zh","en")+".png"),1.5);
        }

        async Task PreserveListeningDraft()
        {
            const string draft="Unsent draft 42";
            int before=voiceGeneration;
            ListeningSnapshot("off");
            input.Text=draft;
            frame.UpdateLayout();
            if(handsFree.IsVisible && handsFree.IsEnabled && handsFree.IsHitTestVisible)SwitchClick(handsFree);
            await Task.Delay(250);
            Require(!recording && !live && voice.CaptureReleased && !voice.CommandSession() && commandRoute==null &&
                voiceGeneration==before && input.Text==draft && job==null && decision==null && !picker,
                "Starting hands-free listening consumed a draft or opened the microphone over it.");
            input.Clear();
        }

        async Task EndHandsFree(bool escape=false)
        {
            int closed=listeningEvidence.Closed;
            int generation=voiceGeneration;
            ListeningButtons();
            if(escape)QueueStop(); // the dispatch path used by the global shortcut, with no keyboard input
            else SwitchClick(handsFree);
            await GuideWait(()=>!recording && !live && !voice.CommandSession() && voice.CaptureReleased &&
                listeningEvidence.Closed==closed+1 && job==null && decision==null,"Full stop did not finish.");
            Require(voiceGeneration==generation+1 && !stopTask.IsVisible && commandRoute==null && windowPair==null &&
                previous==null && overlay==null && !PendingSpeech && heardViews.Count==0 && !takeover.Armed,
                "Full stop retained a recording, approval, pairing or reference.");
            if(OfflineActionLab)CheckOfflineCommandWorker(false);
            CheckListeningButton(handsFree);
        }

        void TypeListeningCommand(string command)
        {
            input.Text=command;
            ListeningButtons();
            CheckListeningButton(send);
            SwitchClick(send);
        }

        async Task<Button> ListeningReview(string value)
        {
            await WaitLab();
            await CheckLabReview(L("备注","Notes"),value,"","","");
            var button=SteeringApproval();
            ListeningButtons();
            Require(button.IsVisible && button.IsEnabled && GroupButton()==null && !takeover.Armed &&
                LabNotices().Contains(WindowId(target)) && LabNotices().Contains(Description(reviewing,proposal)),
                "Incorrect or incomplete field approval.");
            return button;
        }

        async Task AcceptNote(Button button,string value="Blue")
        {
            var accepted=decision;
            var key=Rules.Bound(reviewing,proposal).RuntimeKey;
            Require(accepted!=null && !accepted.Task.IsCompleted && proposal.Text==value && approvals==0,
                "The replacement was not a new independent edit.");
            long pressed=labTimer.ElapsedMilliseconds;
            SwitchClick(button);approvals++;
            await WaitLab(accepted);
            firstVerifiedMark=labTimer.ElapsedMilliseconds;
            Require(accepted.Task.IsCompleted && accepted.Task.Result && job==null && decision==null && previous!=null &&
                previous.Text==value && previous.RuntimeKey==key && recording && live,"The replacement was not verified.");
            SwitchClick(button);
            await InspectLab("",value," notes");
            Console.WriteLine("Listening approval lang={0} approve_to_verified_ms={1}",L("zh","en"),firstVerifiedMark.Value-pressed);
        }

        async Task SpokenDropLab(Target browser,VoiceRoute route,int generation)
        {
            bool cn=Ui.Chinese;
            var commands=new[]{NotePrompt("Red"),DropPrompt,NotePrompt("Green")};
            var clips=await Task.Run(()=>commands.Select(c=>SpokenDesktop.Synthesize(cn,c)).ToArray());
            var e=listeningEvidence;
            var run=new SpokenRun();
            int version=voice.OnsetVersion;
            string raw=null;
            long revoked=-1,detected=-1;
            CancellationTokenRegistration watch=default(CancellationTokenRegistration);
            Button stale=null;
            TaskCompletionSource<bool> old=null;
            CancellationToken lease=CancellationToken.None;
            Action<int> started=n=>{
                run.Onset=labTimer.ElapsedMilliseconds;
                if(++run.Starts!=n || run.Finals+1!=n)run.Error="Unexpected onset.";
                if(n==2) {
                    detected=voice.DetectedAt;
                    if(!lease.IsCancellationRequested || old==null || !old.Task.IsCompleted || old.Task.Result ||
                        takeover.Armed || e.Drops!=0)run.Error="Red was not revoked at speech onset.";
                }
            };
            Action<int,string> progress=(n,text)=>{
                if(e.Drops!=(n==3?1:0))run.Error="An interim transcript dropped a task.";
            };
            Action<int,string> ready=(n,text)=>{
                run.Final=labTimer.ElapsedMilliseconds;
                if(++run.Finals!=n || run.Starts!=n)run.Error="Unexpected final.";
                raw=text;
            };
            Action<int> missed=n=>run.Error="Missed phrase "+n;
            voice.PhraseStarted+=started;
            voice.PhrasePartial+=progress;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            try {
                for(int n=1;n<=3;n++) {
                    Require(target==browser && commandRoute==route && voiceGeneration==generation && recording && live &&
                        e.Closed==0 && e.Drops==(n==3?1:0) && approvals==0 && (decision!=null)==(n==2) &&
                        (job!=null)==(n==2) && input.Text.Length==0 && !PendingSpeech,"Unexpected state before phrase "+n);
                    long start=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(clips[n-1],true);
                    long end=start+labSpeech.SpeechEnd;
                    await GuideWait(()=>run.Error!=null || e.Error!=null || run.Finals>=n,"Missing command final.",25000);
                    Console.WriteLine("Listening speech lang={0} phrase={1} generation={2} audio_ms={3} onset_ms={4} final_vs_end_ms={5} [{6}]",
                        L("zh","en"),n,voiceGeneration,end-start,run.Onset-start,run.Final-end,raw);
                    if(OfflineActionLab)CheckOfflineCommandWorker(true);
                    Require(run.Error==null && e.Error==null && run.Starts==n && run.Finals==n && voice.OnsetVersion==version+n &&
                        run.Onset>=start && run.Onset<end && run.Final>=end && voice.CommandSession() && recording && live &&
                        ((!OfflineActionLab && n!=2) || Words(raw)==Words(commands[n-1])),
                        "Missing, wrong or split command / "+run.Error+" / "+e.Error);
                    if(n==2) {
                        await GuideWait(()=>e.Drops!=0 && job==null && decision==null,"The spoken task stop did not finish.");
                        long canceled=Interlocked.Read(ref revoked);
                        Require(detected>0 && canceled>=detected && e.Spoken==1 && e.Drops==1 && e.DroppedAt>=end &&
                            !voice.CommandSession(n),"The old approval survived the onset or the drop phrase remained eligible.");
                        SwitchClick(stale);cancellations++;
                        CheckPairIdle(browser,route,generation,false);
                        await InspectLab("","","");
                        Console.WriteLine("Listening drop lang={0} onset_to_revoke_ms={1} end_to_drop_ms={2}",
                            L("zh","en"),(canceled-detected)*1000/Stopwatch.Frequency,e.DroppedAt-end);
                    } else {
                        await GuideWait(()=>decision!=null,"Missing note approval / "+LabNotices(),9000);
                        long reviewed=labTimer.ElapsedMilliseconds;
                        var button=await ListeningReview(n==1?"Red":"Green");
                        Console.WriteLine("Listening review lang={0} phrase={1} end_to_review_ms={2}",L("zh","en"),n,reviewed-end);
                        if(n==1) {
                            firstReview=reviewed-end;
                            stale=button;old=decision;lease=job.Token;
                            watch=lease.Register(()=>Interlocked.Exchange(ref revoked,Stopwatch.GetTimestamp()));
                        } else {
                            var fresh=decision;
                            SwitchClick(stale);
                            Require(fresh!=old && button!=stale && decision==fresh && !fresh.Task.IsCompleted,
                                "The Red approval authorized Green.");
                            await AcceptNote(button,"Green");
                        }
                    }
                }
                Require(run.Starts==3 && run.Finals==3 && run.Error==null && voice.OnsetVersion==version+3 &&
                    e.Closed==0 && commandRoute==route && voiceGeneration==generation,"Capture restarted or speech was repeated.");
            } finally {
                watch.Dispose();
                voice.PhraseStarted-=started;
                voice.PhrasePartial-=progress;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
            }
        }

        async Task DropReviewLab(Target browser,VoiceRoute route,int generation,int id)
        {
            if(id==1363)ListeningSnapshot("idle");
            string value=id==1364?L("放弃当前任务","Drop this task"):"Red";
            TypeListeningCommand(NotePrompt(id==1364?"\""+value+"\"":value));
            var stale=await ListeningReview(value);
            Require(listeningEvidence.Drops==0,"A quoted field value was interpreted as a task control.");
            var old=decision;
            var lease=job.Token;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            string draft=id==1363?"Unsent draft 42":id==1372?
                L("放弃当前任务，点击保存","Drop this task and click Save"):"";
            if(id==1363) {
                ListeningSnapshot("review");
                input.Text=draft;
                ListeningButtons();
                Require(decision==old && !old.Task.IsCompleted && !lease.IsCancellationRequested,
                    "Typing a draft discarded the pending review.");
                SwitchClick(stopTask);
            } else TypeListeningCommand(id==1372?draft:DropPrompt);
            Require(lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result,"The old approval remained live.");
            SwitchClick(stale);cancellations++;
            await GuideWait(()=>job==null && decision==null,"Pending approval did not retire.");
            CheckPairIdle(browser,route,generation,false,draft);
            ListeningButtons();
            if(id==1363)ListeningSnapshot("draft");
            Require(listeningEvidence.Drops==(id==1372?0:1) && history.SequenceEqual(recent) &&
                saved.SequenceEqual(prefs.History) && (id!=1372 || lastTyped!=draft),
                "A rejected control was executed or stored in command history.");
            await InspectLab("","","");
            if(id==1363)Require(!LabNotices().Contains(L("已停止。","Stopped.")) &&
                LabNotices().Contains(L("已停止任务，继续聆听。","Task stopped. Still listening.")),
                "The canceled job duplicated or replaced the listening confirmation.");
            if(id!=1363) {
                if(id==1372) {
                    input.Clear();
                    ListeningButtons();
                    CheckPairIdle(browser,route,generation,false);
                }
                TypeListeningCommand(NotePrompt("Blue"));
                var button=await ListeningReview("Blue");
                var fresh=decision;
                SwitchClick(stale);
                Require(fresh!=old && decision==fresh && !fresh.Task.IsCompleted &&
                    (id!=1372 || (!recent.Contains(draft) && !prefs.History.Contains(draft))),
                    "A canceled button consumed a new review or the rejected draft entered history.");
                await AcceptNote(button);
            }
        }

        async Task DropAudioLab(Target browser,VoiceRoute route,int generation,int id)
        {
            // Hold the real queued callback before a button stop (1370) or
            // direct typed submission (1371). Only the audio thread knows it.
            bool hold=id==1370 || id==1371;
            var post=voice.Post;
            var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            int version=voice.OnsetVersion,starts=0;
            Action<int> started=n=>starts++;
            voice.PhraseStarted+=started;
            if(hold)voice.Post=callback=>{
                if(voice.OnsetVersion==version+1 && queued.TrySetResult(callback))return;
                post(callback);
            };
            try {
                labSpeech.KeepAlive=false;
                labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                if(hold) {
                    await GuideWait(()=>queued.Task.IsCompleted,"No queued audio onset.");
                    voice.Post=post;
                    Require(starts==0 && !PendingSpeech && heardViews.Count==0,"Audio reached the UI before the hold.");
                } else {
                    await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"No controlled speech baseline.");
                    Require(starts==1 && await heardViews[1]!=null,"Missing actual window at onset.");
                    CommandPartial(1,DropPrompt);
                }
                Require(voice.OnsetVersion==version+1 && voice.CommandSession(1) && listeningEvidence.Drops==0 &&
                    job==null && decision==null,"An unfinished phrase was treated as a finished task stop.");
                if(id==1365 || id==1370) {
                    ListeningButtons();
                    SwitchClick(stopTask);
                    await GuideWait(()=>listeningEvidence.Drops==1,"Button did not retire the current utterance.");
                    Require(!voice.CommandSession(1),"The old phrase remained eligible after dropping the task.");
                    CheckPairIdle(browser,route,generation,false);
                }
                if(id==1365) {
                    SpeechReady(1,NotePrompt("Red"));
                    SpeechMissed(1);
                    await Task.Delay(350);
                    CheckPairIdle(browser,route,generation,false);
                    await InspectLab("","","");
                    return;
                }
                TypeListeningCommand(NotePrompt("Blue"));
                var button=await ListeningReview("Blue");
                var fresh=decision;
                var lease=job.Token;
                Require(!voice.CommandSession(1) && !PendingSpeech && heardViews.Count==0 && sampling==null &&
                    listeningViews==null,"The typed edit left an old phrase or its window sampler running.");
                if(hold)queued.Task.Result();
                SpeechReady(1,DropPrompt);
                await Task.Delay(350);
                Require(starts==(hold?0:1) && decision==fresh && !fresh.Task.IsCompleted &&
                    !lease.IsCancellationRequested && listeningEvidence.Drops==(id==1370?1:0) &&
                    !PendingSpeech && heardViews.Count==0 && commandRoute==route && voiceGeneration==generation,
                    "A late onset or drop transcript displaced the newer typed request.");
                await InspectLab("","","");
                await AcceptNote(button);
            } finally {
                voice.Post=post;
                voice.PhraseStarted-=started;
            }
        }

        async Task DropCountdownLab(Target browser,VoiceRoute route,int generation)
        {
            int saves=0;
            boundaryProbe=(progress,after)=>{if(!after && progress.Verified==1)Interlocked.Increment(ref saves);};
            try {
                TypeListeningCommand(L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save"));
                await WaitLab();
                await CheckLabReview(L("标题","Title"),"Old","","","");
                var save=new Step { Op="click",Id=One(reviewing,"button",L("保存","Save")).Id };
                var all=GroupButton();
                var once=SteeringApproval();
                var consent=decision;
                var lease=job.Token;
                Require(all!=null && all.IsEnabled && LabNotices().Contains(Description(reviewing,save)),
                    "Missing a group review for the edit followed by Save.");
                SwitchClick(all);approvals++;
                var progress=sequenceProgress;
                await GuideWait(()=>job==null || (overlay!=null && overlay.CountingDown && overlay.Painted),
                    "No visible countdown.",10000);
                Require(job!=null && decision==null && consent.Task.IsCompleted && consent.Task.Result &&
                    takeover.Armed && !lease.IsCancellationRequested && progress!=null && progress.Verified==1 &&
                    !progress.Uncertain && previous!=null && previous.Text=="Old" && Volatile.Read(ref saves)==0,
                    "Did not reach the interruptible point between edit and Save.");
                firstVerifiedMark=labTimer.ElapsedMilliseconds;
                ListeningButtons();
                SwitchClick(stopTask);
                Require(lease.IsCancellationRequested && !takeover.Armed,"The second step was still authorized.");
                SwitchClick(all);SwitchClick(once);
                await WaitLab();
                CheckPairIdle(browser,route,generation,false);
                await InspectLab("Old",""," subject");
                await Task.Delay(3400);
                Require(progress.Verified==1 && !progress.Uncertain && Volatile.Read(ref saves)==0 &&
                    sequenceProgress==null,"Save was sent after its task had stopped.");
                CheckPairIdle(browser,route,generation,false);
            } finally { boundaryProbe=null; }
        }

        async Task StopAndRestartLab()
        {
            TypeListeningCommand(NotePrompt("Red"));
            var stale=await ListeningReview("Red");
            var first=decision;
            var lease=job.Token;
            await EndHandsFree();
            Require(lease.IsCancellationRequested && first.Task.IsCompleted && !first.Task.Result,"Full stop retained Red.");
            SwitchClick(stale);cancellations++;
            if(OfflineActionLab)await InspectLab("","","");
            await BeginHandsFree();
            TypeListeningCommand(NotePrompt("Blue"));
            var next=await ListeningReview("Blue");
            var fresh=decision;
            lease=job.Token;
            SwitchClick(stale);
            Require(first!=fresh && decision==fresh && !fresh.Task.IsCompleted && !lease.IsCancellationRequested,
                "Restart accepted an old approval.");
            await EndHandsFree(true);
            Require(lease.IsCancellationRequested && fresh.Task.IsCompleted && !fresh.Task.Result,"The shortcut retained Blue.");
            SwitchClick(next);cancellations++;
        }

        async Task DropPairedLab(Target browser)
        {
            var original=availableWindows;
            int enumerations=0;
            using(var app=FixtureDesktop.StartPractice(Ui.Chinese,true)) {
                try {
                    var note=await WaitForPractice(app);
                    availableWindows=()=>{
                        if(Interlocked.Increment(ref enumerations)!=1)throw new InvalidOperationException("Pair was re-enumerated.");
                        return SwitchWindows(browser,note);
                    };
                    SwitchClick(targetButton);
                    await WaitForWindowRow(note);
                    pop.UpdateLayout();
                    var option=Elements(pop).OfType<CheckBox>().Single(b=>b.Name=="AllowWindowReturn");
                    Require(option.IsChecked==false && option.IsEnabled && option.IsVisible,"No pair opt-in.");
                    option.IsChecked=true;
                    option.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    await PickListeningTarget(note);
                    var pair=windowPair;
                    var route=commandRoute;
                    int generation=voiceGeneration;
                    CheckPairIdle(note,route,generation);
                    TypeListeningCommand(L("在标题填入 Red","Fill Title with Red"));
                    await WaitLab();
                    var stale=SteeringApproval();
                    var old=decision;
                    var lease=job.Token;
                    Require(old!=null && !old.Task.IsCompleted && proposal!=null && proposal.Text=="Red" && proposal.Op=="set" &&
                        reviewing.Target.Handle==note.Handle && Rules.Bound(reviewing,proposal).Name==L("标题","Title"),
                        "No approval for the paired note.");
                    firstReview=labTimer.ElapsedMilliseconds;
                    ListeningButtons();
                    SwitchClick(stopTask);
                    SwitchClick(stale);cancellations++;
                    await WaitLab(old);
                    Require(lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result && pair==windowPair,
                        "Dropping the paired task changed the pairing or consumed approval.");
                    CheckPairIdle(note,route,generation);
                    await InspectPractice(note,"","");
                    await TypePairReturn(browser,route,generation);
                    Require(Volatile.Read(ref enumerations)==1 && listeningEvidence.Closed==1,"Returning restarted the capture.");
                    await EndHandsFree();
                    CheckCopyExit(app,CopyPractice.Draft);
                } finally {
                    availableWindows=original;
                    FinishPractice(app);
                }
            }
        }

        async Task ListeningControlLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && FixtureDesktop.IsListeningControlCase(id) &&
                Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && !initialPin &&
                prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak && mode=="background" &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                windowPair==null && listeningEvidence==null && boundaryProbe==null,"Expected isolated synthetic command fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool native=OfflineActionLab;
            if(native) {
                Require((id==1362 || id==1368) && Desktop.FieldEditProbe==null,"Unexpected offline listening fixture.");
                CheckOfflineCommandWorker(false);
            } else {
                if(id!=1362) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
                Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(Ui.Chinese?"zh-CN":"en-US") &&
                    prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                    prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1"),"Unexpected speech profile.");
            }
            var browser=target;
            var e=listeningEvidence=new ListeningEvidence();
            int sound=voice.OnsetVersion,segments=0,finals=0,expected=id==1362?3:0;
            var stages=new ConcurrentQueue<string>();
            Action<int> boundary=n=>{
                if(++segments!=n || n>expected || finals!=n-1)e.Error="Unexpected offline acoustic boundary.";
            };
            Action<int,string> result=(n,text)=>{
                if(++finals!=n || n>expected || segments!=n || voice.PausedWords!=null || !stages.IsEmpty)
                    e.Error="Unexpected offline final, pause recheck or premature edit.";
            };
            Action<int> missed=n=>e.Error="Unexpected offline rejection "+n;
            Action closed=()=>e.Closed++;
            Action<string> failed=s=>e.Error=s;
            if(native) {
                voice.CommandSegmentClosed+=boundary;
                voice.PhraseReady+=result;
                voice.PhraseMissed+=missed;
                Desktop.FieldEditProbe=stages.Enqueue;
            }
            voice.Stopped+=closed;
            voice.Error+=failed;
            try {
                labTimer.Start();
                if(id==1363)await PreserveListeningDraft();
                await BeginHandsFree();
                var route=commandRoute;
                int generation=voiceGeneration;
                if(id==1362)await SpokenDropLab(browser,route,generation);
                else if(id==1363 || id==1364 || id==1372)await DropReviewLab(browser,route,generation,id);
                else if(id==1365 || id==1366 || id==1370 || id==1371)await DropAudioLab(browser,route,generation,id);
                else if(id==1367)await DropCountdownLab(browser,route,generation);
                else if(id==1368)await StopAndRestartLab();
                else if(id==1369)await DropPairedLab(browser);
                else throw new InvalidOperationException("Unknown listening control case.");
                bool blue=id==1364 || id==1366 || id==1370 || id==1371 || id==1372;
                string title=id==1367?"Old":"";
                string notes=id==1362?"Green":blue?"Blue":"";
                string log=title!=""?" subject":notes!=""?" notes":"";
                if(id!=1368 && id!=1369) {
                    Require(recording && live && commandRoute==route && voiceGeneration==generation && target==browser &&
                        e.Closed==0 && voice.CommandSession() && !voice.CaptureReleased && !takeover.Armed && job==null &&
                        decision==null && !PendingSpeech && heardViews.Count==0,"The task stop restarted or ended recording.");
                    await InspectLab(title,notes,log);
                    await EndHandsFree();
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(500);
                await InspectLab(title,notes,log);
                if(native) {
                    CheckOfflineCommandWorker(false);
                    Console.WriteLine("Offline listening case={0} onsets={1} boundaries={2} finals={3} edits=[{4}]",
                        offlineCase,voice.OnsetVersion-sound,segments,finals,string.Join(" ",stages));
                    Require(voice.OnsetVersion==sound+expected && segments==expected && finals==expected &&
                        voiceGeneration==generation+(id==1368?3:1) && target==browser &&
                        string.Join(" ",stages)==(id==1362?DirectEditStages:"") &&
                        !recent.Concat(prefs.History).Any(s=>Words(s)==Words(DropPrompt)),
                        "Unexpected offline command lifetime, field dispatch or drop history.");
                }
                Console.WriteLine("Listening controls lang={0} case={1} drops={2} spoken={3} closes={4} approvals={5} canceled={6} events=[{7}]",
                    L("zh","en"),id,e.Drops,e.Spoken,e.Closed,approvals,cancellations,events);
                Require(e.Error==null && e.Drops==(id==1366 || id==1368 || id==1371 || id==1372?0:1) && e.Spoken==(id==1362?1:0) &&
                    e.Closed==(id==1368 || id==1369?2:1) && approvals==(log!=""?1:0) &&
                    cancellations==(id==1368?2:id<=1364 || id==1369 || id==1372?1:0) && !recent.Contains(DropPrompt) &&
                    !recording && !live && job==null && decision==null && !takeover.Armed && voice.CaptureReleased &&
                    !voice.CommandSession(),"Unexpected listening lifetime, authorization or history / "+e.Error);
            } finally {
                if(native) {
                    Desktop.FieldEditProbe=null;
                    voice.CommandSegmentClosed-=boundary;
                    voice.PhraseReady-=result;
                    voice.PhraseMissed-=missed;
                }
                voice.Stopped-=closed;
                voice.Error-=failed;
                listeningEvidence=null;
                Stop();
                labSpeech.KeepAlive=true;
            }
        }
    }
}
