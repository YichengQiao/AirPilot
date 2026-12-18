// WindowSwitchLab owns the private desktop, note process and synthetic capture.
// Only local WPF commands and the final independently reviewed edit may act.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // 1573 plays both phrases through the recognizers. 1574 and 1575
        // inject only the recognition callbacks, retaining the real session.
        async Task PairedPreviewCommand(Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            CheckPairIdle(practice,route,gen);
            Require(SameWindowChoice(windowPair.Here,practice) && SameWindowChoice(windowPair.There,browser) &&
                Desktop.FieldEditProbe==null && approvals==0 && cancellations==0,"Unexpected preview pair.");
            bool spoken=id==1573,unpair=id==1575,cn=Ui.Chinese;
            string prompt=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string change=L("改成 Gold","Change to Gold");
            var clips=spoken?await Task.Run(()=>new[]{SpokenDesktop.Synthesize(cn,prompt),
                SpokenDesktop.Synthesize(cn,change)}):null;
            Button stale=null;
            if(spoken) {
                // Mode changes are unavailable during a review. Stop only
                // this task and keep its button to replay in the new window.
                TypeListeningCommand(L("在标题填入 Old","Fill Title with Old"));
                await WaitLab();
                Require(decision!=null && SameWindowChoice(reviewing.Target,practice) && proposal.Op=="set" &&
                    Rules.Bound(reviewing,proposal).Name==L("标题","Title") && proposal.Text=="Old",
                    "Missing prior Practice approval.");
                var old=decision;
                var lease=job.Token;
                stale=SteeringApproval();
                await GuideWait(()=>stale.IsEnabled,"Practice review never enabled.");
                CheckListeningButton(stopTask);
                SwitchClick(stopTask);
                await WaitLab(old);
                Require(old.Task.IsCompleted && !old.Task.Result && lease.IsCancellationRequested,
                    "Stopping the task did not revoke the Practice approval.");
                cancellations++;
                SwitchClick(stale);
                CheckPairIdle(practice,route,gen);
                await InspectPractice(practice,"","");
            }
            SelectMode("preview");
            Require(mode=="preview" && recording && live,"Preview did not preserve listening.");
            prefs.KeepHistory=true;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            var stages=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            string raw=null;
            int version=voice.OnsetVersion,count=spoken?2:1;
            Action<int> began=n=>{
                if(++run.Starts!=n || run.Finals+1!=n)run.Error="Unexpected onset";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> final=(n,t)=>{
                if(++run.Finals!=n || run.Starts!=n)run.Error="Unexpected final";
                run.Final=labTimer.ElapsedMilliseconds;raw=t;
            };
            Action<int> missed=n=>run.Error="Missed phrase";
            Action<string> error=message=>run.Error=message;
            voice.PhraseStarted+=began;voice.PhraseReady+=final;
            voice.PhraseMissed+=missed;voice.Error+=error;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                Button original=null,entry=null;
                Node field=null;
                ListeningPair arrived=null;
                long end=-1;
                for(int phrase=1;phrase<=count;phrase++) {
                    long start=labTimer.ElapsedMilliseconds;
                    if(spoken) {
                        labSpeech.Say(clips[phrase-1],true);
                        end=start+labSpeech.SpeechEnd;
                        await GuideWait(()=>run.Error!=null || run.Starts==phrase,"Missing paired preview onset.");
                    } else {
                        await HintLabOnset(phrase);
                        voice.HintLabResult(phrase,prompt,true);
                    }
                    if(phrase==2) {
                        SwitchClick(original);
                        Require(!original.IsEnabled && run.Finals==1 && PendingSpeech && mode=="preview" &&
                            job==null && decision==null && stages.IsEmpty,"Red preview survived correction onset.");
                    }
                    await GuideWait(()=>run.Error!=null || run.Finals==phrase,"Missing paired preview final.",25000);
                    Console.WriteLine("Paired preview case={0} lang={1} phrase={2} input={3} [{4}]",
                        id,L("zh","en"),phrase,spoken?"synthesized":"controlled",raw);
                    bool alternate=spoken && cn && phrase==1 && Words(raw)==Words("切回上一个窗口，然后再备注填入red。");
                    Require(run.Error==null && run.Starts==phrase && voice.OnsetVersion==version+phrase &&
                        (spoken?run.Onset>=start && run.Onset<end && run.Final>=end &&
                        (Words(raw)==Words(phrase==1?prompt:change) || alternate):raw==prompt),
                        "Unexpected paired preview transcript / "+run.Error+" / "+raw);
                    await GuideWait(()=>SameWindowChoice(target,browser) && job==null && !PendingSpeech &&
                        overlay!=null && overlay.Painted && !overlay.SpeechHint && overlay.InPlace &&
                        ValueControl<Button>("ReviewSpokenPreview")!=null,"Missing paired preview.",9000);
                    long shown=labTimer.ElapsedMilliseconds;
                    if(OfflineActionLab)CheckOfflineCommandWorker(true);
                    if(phrase==1)firstVerifiedMark=shown-(spoken?end:start);
                    if(spoken)Console.WriteLine("Paired preview phrase={0} audio_ms={1} onset_ms={2} "+
                        "final_vs_end_ms={3} painted_vs_end_ms={4}",phrase,end-start,run.Onset-start,run.Final-end,shown-end);
                    var page=await InspectLab("","","");
                    if(phrase==1)field=One(page,"field",L("备注","Notes"));
                    entry=await RevisionPreviewCard(page,field,"set",phrase==1?"Red":"Gold");
                    if(phrase==1) { original=entry;arrived=windowPair; }
                    else {
                        Require(entry!=original,"Correction reused the old entry.");
                        SwitchClick(original);
                    }
                    if(stale!=null)SwitchClick(stale);
                    Require(arrived!=null && windowPair==arrived && SameWindowChoice(windowPair.Here,browser) &&
                        SameWindowChoice(windowPair.There,practice) && !voice.CommandSession(1) &&
                        arrived.Field!=null && spokenPreview!=null && spokenPreview.Edit!=null &&
                        spokenPreview.Edit.Pair==arrived.Field && spokenPreview.Phrase==phrase &&
                        spokenPreview.ActivePhrase==(phrase==1?0:phrase) &&
                        voice.CommandSession() && commandRoute==route && voiceGeneration==gen && !PendingSpeech &&
                        mode=="preview" && job==null && decision==null && previous==null && stages.IsEmpty &&
                        ValueControl<Button>("ReviewSpokenPreview")==entry,"Wrong window or stale preview replay.");
                    await InspectPractice(practice,"","");
                }
                string value=unpair?"":spoken?"Gold":"Red";
                if(unpair) {
                    var remove=Elements(feed).OfType<Button>().Single(b=>L("解除配对","Unpair windows").Equals(b.Content));
                    remove.BringIntoView();
                    await Task.Delay(150);
                    CheckListeningButton(remove);
                    SwitchClick(remove);
                    SwitchClick(entry);
                    Require(windowPair==null && !entry.IsEnabled && spokenPreview==null &&
                        ValueControl<Button>("ReviewSpokenPreview")==null && mode=="preview" && job==null &&
                        decision==null && previous==null,"Unpair retained a destination preview or revived a review.");
                } else {
                    long click=labTimer.ElapsedMilliseconds;
                    SwitchClick(entry);
                    await GuideWait(()=>decision!=null,"Missing separate paired approval.",8500);
                    long review=labTimer.ElapsedMilliseconds;
                    firstReview=review-(spoken?end:click);
                    CheckValueCard(field,"set",value,false);
                    var pending=decision;
                    var accept=SteeringApproval();
                    Require(mode=="background" && !accept.IsEnabled && SameWindowChoice(reviewing.Target,browser) &&
                        windowPair==arrived && proposalPair==arrived.Field &&
                        proposalAnchor!=null && proposalAnchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal),
                        "Unexpected paired approval scope.");
                    SwitchClick(accept);
                    Require(!pending.Task.IsCompleted,"A double click authorized a paired edit.");
                    await GuideWait(()=>accept.IsLoaded && accept.IsEnabled,"Approval remained disabled.",8000);
                    long enabled=labTimer.ElapsedMilliseconds;
                    Require(enabled-click>=Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime),
                        "Missing double-click guard.");
                    CheckListeningButton(accept);
                    if(stale!=null)SwitchClick(stale);
                    SwitchClick(original);SwitchClick(entry);
                    await InspectLab("","","");
                    await InspectPractice(practice,"","");
                    Require(decision==pending && !pending.Task.IsCompleted && stages.IsEmpty && approvals==0,
                        "A retired card authorized the paired edit.");
                    long confirm=labTimer.ElapsedMilliseconds;
                    await Review("set",field.Name,value);
                    long done=labTimer.ElapsedMilliseconds;
                    Require(previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==value,
                        "The reviewed value did not bind Notes.");
                    SwitchClick(accept);SwitchClick(entry);
                    Console.WriteLine("Paired preview case={0} review_after_click_ms={1} enabled_after_click_ms={2} "+
                        "verified_after_confirm_ms={3}",id,review-click,enabled-click,done-confirm);
                }
                await Task.Delay(350);
                await InspectLab("",value,unpair?"":" notes");
                await InspectPractice(practice,"","");
                Require(run.Error==null && run.Starts==count && run.Finals==count && voice.OnsetVersion==version+count &&
                    voiceGeneration==gen && commandRoute==route && voice.CommandSession() && SameWindowChoice(target,browser) &&
                    windowPair==(unpair?null:arrived) && job==null && decision==null && !takeover.Armed && !PendingSpeech &&
                    heardViews.Count==0 && approvals==(unpair?0:1) && history.SequenceEqual(recent) &&
                    saved.SequenceEqual(prefs.History) && (unpair?stages.IsEmpty:string.Join(" ",stages)==DirectEditStages),
                    "Unexpected paired lifetime, history, approval or edit trace / "+string.Join(" ",stages));
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseStarted-=began;voice.PhraseReady-=final;
                voice.PhraseMissed-=missed;voice.Error-=error;
            }
        }

        // Start in Background, with no marker from a preceding preview.
        // The second phrase must retain the paired field or be discarded.
        async Task PairedBackgroundRevision(Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            CheckPairIdle(practice,route,gen);
            Require(Desktop.FieldEditProbe==null && approvals==0 && cancellations==0 &&
                SameWindowChoice(windowPair.Here,practice) && SameWindowChoice(windowPair.There,browser),
                "Unexpected background revision pair.");
            bool revoke=id==1577;
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string change=L("改成 Gold","Change to Gold"),name=L("备注","Notes");
            string remove=L("解除配对","Unpair windows");
            prefs.KeepHistory=true;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            int sound=voice.OnsetVersion,finals=0;
            Action<int,string> heard=(n,text)=>{
                if(++finals!=n || text!=(n==1?fill:change))finals=-1;
            };
            var stages=new ConcurrentQueue<string>();
            voice.PhraseReady+=heard;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                await HintLabOnset(1);
                voice.HintLabResult(1,fill,true);
                var stale=await PairedNoteReview(browser,"Red",null);
                var arrived=windowPair;
                var original=decision;
                var lease=job.Token;
                var field=One(reviewing,"field",name);
                Require(arrived!=null && SameWindowChoice(arrived.Here,browser) && SameWindowChoice(arrived.There,practice) &&
                    feed.Children.Contains(arrived.Card) && Desktop.CompleteControlTree(reviewing) &&
                    PairedCommand.FindField(reviewing,name)==field && finals==1 && !voice.CommandSession(1) &&
                    stages.IsEmpty && mode=="background","Missing direct paired Red review.");
                await InspectPractice(practice,"","");
                long onset=labTimer.ElapsedMilliseconds;
                await HintLabOnset(2);
                await WaitLab(original);
                Require(original.Task.IsCompleted && !original.Task.Result && lease.IsCancellationRequested &&
                    windowPair==arrived && PendingSpeech && spokenTurn.Draft!=null && spokenTurn.Draft.Text=="Red" &&
                    spokenTurn.Draft.Id==field.Id && decision==null && job==null && stages.IsEmpty,
                    "The second onset did not retire Red and capture its field.");
                cancellations++;
                SwitchClick(stale);
                // Queue the real generation-checked delivery, so Unpair can
                // intervene after onset without bypassing voice retirement.
                var deliver=QueuedCaption(2,change,true);
                if(revoke) {
                    var unpair=Elements(feed).OfType<Button>().Single(b=>remove.Equals(b.Content));
                    unpair.BringIntoView();
                    await Task.Delay(150);
                    CheckListeningButton(unpair);
                    Require(PendingSpeech && voice.CommandSession(2) && finals==1 && decision==null,
                        "The correction arrived before unpairing.");
                    SwitchClick(unpair);
                    Require(windowPair==null && !feed.Children.Contains(arrived.Card),"Unpair did not clear the pair.");
                }
                long delivery=labTimer.ElapsedMilliseconds;
                deliver();
                if(revoke) {
                    await GuideWait(()=>!PendingSpeech && heardViews.Count==0 && (job==null || decision!=null),
                        "A revoked correction remained active.");
                    SwitchClick(stale);
                    CheckPairIdle(browser,route,gen,false);
                    Require((finals==2 || (finals==1 && !voice.CommandSession(2))) &&
                        !Elements(feed).OfType<Button>().Any(b=>L("确认执行","Run once").Equals(b.Content)) &&
                        stages.IsEmpty && approvals==0,"A late correction recreated a revoked approval.");
                } else {
                    await GuideWait(()=>decision!=null,"Missing fresh Gold review.",8500);
                    var fresh=decision;
                    var accept=SteeringApproval();
                    CheckValueCard(field,"set","Gold",false);
                    Require(finals==2 && !accept.IsEnabled && fresh!=original && accept!=stale && windowPair==arrived &&
                        arrived.Field!=null && proposalPair==arrived.Field && feed.Children.Contains(arrived.Card) &&
                        Elements(feed).OfType<Button>().Count(b=>remove.Equals(b.Content) && b.IsEnabled)==1 &&
                        Desktop.CompleteControlTree(reviewing) && PairedCommand.FindField(reviewing,name)==Rules.Bound(reviewing,proposal),
                        "The correction lost the original paired field, its unique identity or the unpair control.");
                    SwitchClick(accept);
                    Require(!fresh.Task.IsCompleted,"A double click authorized Gold.");
                    var ready=await PairedNoteReview(browser,"Gold",original);
                    SwitchClick(stale);
                    Require(ready==accept && decision==fresh && !fresh.Task.IsCompleted && stages.IsEmpty,
                        "Red's retired button changed the Gold review.");
                    await InspectPractice(practice,"","");
                    await ApproveLabText(name,"Gold","","","");
                    SwitchClick(accept);
                    SwitchClick(stale);
                }
                await Task.Delay(350);
                await InspectLab("",revoke?"":"Gold",revoke?"":" notes");
                await InspectPractice(practice,"","");
                Require(windowPair==(revoke?null:arrived) && SameWindowChoice(target,browser) &&
                    voiceGeneration==gen && voice.OnsetVersion==sound+2 && commandRoute==route && voice.CommandSession() &&
                    job==null && decision==null && !PendingSpeech && heardViews.Count==0 && !takeover.Armed &&
                    history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) && approvals==(revoke?0:1) &&
                    (revoke?stages.IsEmpty:string.Join(" ",stages)==DirectEditStages),
                    "Unexpected paired revision, history or native dispatch / "+string.Join(" ",stages));
                Console.WriteLine("Paired background case={0} lang={1} input=controlled unpaired_before_final={2} "+
                    "delivered_finals={3} second_onset_to_delivery_ms={4} approvals={5} stages=[{6}]",
                    id,L("zh","en"),revoke,finals,delivery-onset,approvals,string.Join(" ",stages));
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;
            }
        }

        // The rejected transcript is a one-use draft, never an instruction.
        // Replaying routed clicks also exercises detached button handlers.
        async Task PairedTranscriptEdit(Target browser,Target practice,VoiceRoute route,int gen)
        {
            CheckPairIdle(practice,route,gen);
            var pair=windowPair;
            Require(SameWindowChoice(pair.Here,practice) && SameWindowChoice(pair.There,browser) &&
                Desktop.CopyLabRead==null && Desktop.FieldEditProbe==null,"Unexpected transcript fixture.");
            string raw=L("切回上一个窗口，然后再备注填住red。",
                "Switch back to the previous window and phil notes with red.");
            prefs.KeepHistory=true;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            int sound=voice.OnsetVersion,finals=0,changes=0,reads=0,foreign=0,edits=0;
            bool unexpected=false;
            Action<int,string> heard=(n,text)=>{ if(++finals!=n || text!=raw)unexpected=true; };
            TextChangedEventHandler changed=(s,e)=>{
                if(++changes>2 || input.Text!=(changes==1?raw:""))unexpected=true;
            };
            voice.PhraseReady+=heard;
            input.TextChanged+=changed;
            Desktop.CopyLabRead=t=>{
                if(!SameWindowChoice(t,practice))Interlocked.Increment(ref foreign);
                Interlocked.Increment(ref reads);
            };
            Desktop.FieldEditProbe=stage=>Interlocked.Increment(ref edits);
            try {
                Button used=null;
                for(int phrase=1;phrase<=2;phrase++) {
                    await HintLabOnset(phrase);
                    voice.HintLabResult(phrase,raw,true);
                    await GuideWait(()=>finals==phrase && !PendingSpeech && speechRead==null &&
                        ValueControl<Button>("EditTranscript")!=null,"Missing rejected transcript / "+LabNotices());
                    CheckPairIdle(practice,route,gen);
                    var edit=ValueControl<Button>("EditTranscript");
                    edit.BringIntoView();
                    await Task.Delay(150);
                    CheckListeningButton(edit);
                    Require(!unexpected && windowPair==pair && edit!=used && changes==(phrase==1?0:2) &&
                        voice.OnsetVersion==sound+phrase,"A rejected phrase changed the draft or window.");
                    int before=Volatile.Read(ref reads);
                    if(phrase==1) {
                        used=edit;
                        SwitchClick(edit);
                        await GuideWait(()=>input.Text.Length!=0,"Edit transcript did not populate the draft.");
                        CheckPairIdle(practice,route,gen,true,raw);
                        Require(send.IsVisible && changes==1 && !unexpected,"The transcript was normalized or submitted.");
                        input.Clear();
                        SwitchClick(used);
                    } else {
                        SwitchClick(used);
                        CheckPairIdle(practice,route,gen);
                        var unpair=Elements(feed).OfType<Button>().Single(b=>L("解除配对","Unpair windows").Equals(b.Content));
                        unpair.BringIntoView();
                        await Task.Delay(150);
                        CheckListeningButton(unpair);
                        Require(edit.IsEnabled && windowPair==pair,"The second transcript expired before unpairing.");
                        SwitchClick(unpair);
                        SwitchClick(edit);
                    }
                    await Task.Delay(300);
                    CheckPairIdle(practice,route,gen,phrase==1);
                    Require(windowPair==(phrase==1?pair:null) && !unexpected && changes==2 &&
                        Volatile.Read(ref reads)==before && Volatile.Read(ref foreign)==0 && Volatile.Read(ref edits)==0 &&
                        approvals==0 && cancellations==0 && history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History),
                        "A retired transcript repopulated input, reached a window, or entered history.");
                }
                Console.WriteLine("Paired transcript case=1580 lang={0} input=controlled finals={1} draft_changes={2} "+
                    "other_window_reads={3} native_edit_stages={4}",L("zh","en"),finals,changes,foreign,edits);
            } finally {
                Desktop.CopyLabRead=null;
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;
                input.TextChanged-=changed;
            }
        }

        async Task GuardPairedCommand(Process app,Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            CheckPairIdle(practice,route,gen);
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string title=L("切回上一个窗口，然后在标题填入 K7","Switch back to the previous window and fill Title with K7");
            if(id==1567) {
                TypeListeningCommand(fill);
                var button=await PairedNoteReview(browser,"Red",null);
                var old=decision;
                var token=job.Token;
                var unpair=Elements(feed).OfType<Button>().Single(b=>L("解除配对","Unpair windows").Equals(b.Content));
                unpair.BringIntoView();
                await Task.Delay(150);
                CheckListeningButton(unpair);
                SwitchClick(unpair);
                SwitchClick(button);
                await WaitLab(old);
                Require(token.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result,
                    "Unpair did not revoke the active write.");
                cancellations++;
                CheckPairIdle(browser,route,gen,false);
                TypeListeningCommand(fill);
                CheckPairIdle(browser,route,gen,false);
                return;
            }
            if(id>=1569)await TypePairReturn(browser,route,gen);
            if(id==1571 || id==1572) {
                TypeListeningCommand(title);
                await WaitLab();
                Require(SameWindowChoice(target,practice) && decision!=null && proposal.Text=="K7",
                    "Missing practice approval for write-time guard.");
                await GuideWait(()=>SteeringApproval().IsEnabled,"Practice approval stayed disabled.");
                await GuardPairedWrite(app,practice,id);
                return;
            }
            if(id==1570) {
                TypeListeningCommand(title);
                await WaitLab();
                Require(SameWindowChoice(target,practice) && decision!=null,"Missing reverse review.");
                await GuideWait(()=>SteeringApproval().IsEnabled,"Reverse approval stayed disabled.");
                await ApprovePracticeTitle(practice,"K7");
                Require(voiceGeneration==gen && commandRoute==route && windowPair.There.Handle==browser.Handle &&
                    !recent.Contains(title) && !takeover.Armed,"Wrong session after reverse write.");
                return;
            }
            // Block only the first real UIA walk in the destination. If
            // callback delivery is delayed, the audio thread still wins.
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            var post=voice.Post;
            var dest=id==1569?practice:browser;
            int version=voice.OnsetVersion,reads=0;
            try {
                Desktop.CopyLabRead=t=>{
                    if(!SameWindowChoice(t,dest) || Dispatcher.CheckAccess() || Interlocked.Increment(ref reads)!=1 ||
                        !entered.TrySetResult(true) || !release.Task.Wait(5000))
                        throw new Exception("Unexpected destination read.");
                };
                TypeListeningCommand(id==1569?title:fill);
                await GuideWait(()=>entered.Task.IsCompleted,"Missing fresh destination read.");
                Require(SameWindowChoice(target,dest) && job!=null && decision==null && overlay==null,
                    "An approval or marker arrived before the destination read.");
                if(id==1566) {
                    input.Text="draft";
                    input.Clear();
                } else if(id==1568) {
                    voice.Post=action=>{ if(!queued.TrySetResult(action))post(action); };
                    labSpeech.KeepAlive=false;
                    labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                    await GuideWait(()=>queued.Task.IsCompleted,"Missing newer onset.",2500);
                    Require(voice.OnsetVersion==version+1 && voice.CommandSession(1) && !PendingSpeech,
                        "The dispatcher received the interruption too early.");
                } else if(id==1569)FixtureDesktop.ChangePracticeCaption(app,practice);
                else throw new Exception("Unknown paired interruption.");
                release.TrySetResult(true);
                await WaitLab();
                Require(Volatile.Read(ref reads)==1 && job==null && decision==null && overlay==null &&
                    proposal==null && !takeover.Armed && previous==null && voiceGeneration==gen &&
                    commandRoute==route && input.Text.Length==0,"A delayed destination read revived a stale edit.");
                if(id==1568) {
                    Desktop.CopyLabRead=null;
                    voice.Post=post;
                    post(queued.Task.Result);
                    await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"Newer onset was discarded.");
                    var view=await heardViews[1];
                    Require(view!=null && view.SameWindow(await InspectLab("","","")),"Newer onset went to the old window.");
                    SpeechMissed(1);
                    await GuideWait(()=>!PendingSpeech && speechRead==null,"The newer phrase did not retire.");
                }
                if(id!=1569)CheckPairIdle(browser,route,gen);
                else Require(windowPair==null,"The caption changed during the read but the pair was retained.");
            } finally {
                release.TrySetResult(true);
                Desktop.CopyLabRead=null;
                voice.Post=post;
            }
        }

        async Task GuardPairedWrite(Process app,Target practice,int id)
        {
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var card=decision;
            int reads=0;
            try {
                Desktop.CopyLabRead=t=>{
                    int count=Interlocked.Increment(ref reads);
                    if(id==1571 && count==2 && SameWindowChoice(t,practice) && !Dispatcher.CheckAccess()) {
                        entered.TrySetResult(true);
                        if(!release.Task.Wait(4000))throw new Exception("Stalled final worker read.");
                    }
                };
                if(id==1572)FixtureDesktop.ChangePracticeCaption(app,practice);
                SwitchClick(SteeringApproval());approvals++;
                if(id==1571) {
                    await GuideWait(()=>entered.Task.IsCompleted,"No native worker check after confirmation.");
                    input.Text="draft";
                    input.Clear();
                    release.TrySetResult(true);
                }
                await WaitLab(card);
                Require(card.Task.IsCompleted && card.Task.Result && previous==null && !takeover.Armed &&
                    job==null && decision==null && Volatile.Read(ref reads)==(id==1571?2:0) &&
                    (windowPair!=null)==(id==1571),"Stale edit accepted or renamed destination was read.");
            } finally {
                release.TrySetResult(true);
                Desktop.CopyLabRead=null;
            }
        }

        async Task<Button> PairedNoteReview(Target browser,string value,TaskCompletionSource<bool> old)
        {
            await GuideWait(()=>SameWindowChoice(target,browser) && decision!=null && decision!=old,
                "The paired Notes edit never reached a new approval.",8500);
            var fresh=decision;
            var button=SteeringApproval();
            await CheckLabReview(L("备注","Notes"),value,"","","");
            await GuideWait(()=>button.IsEnabled && overlay!=null && overlay.Painted,
                "The paired approval or target did not become ready.");
            CheckListeningButton(button);
            Require(decision==fresh && !fresh.Task.IsCompleted && SameWindowChoice(reviewing.Target,browser) &&
                LabNotices().Contains(WindowId(browser)) && LabNotices().Contains(Description(reviewing,proposal)) &&
                GroupButton()==null && previous==null && !takeover.Armed && approvals==0,
                "A paired edit inherited authority or omitted its destination and value.");
            return button;
        }

        async Task TypedPairedCommand(Process app,Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            Require(id>=1559 && id<=1565 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && labSpeech!=null && labSpeech.KeepAlive && !app.HasExited && app.Id==practice.Pid &&
                prefs.Provider=="local" && Desktop.CopyLabRead==null && approvals==0 && cancellations==0,
                "Expected a new isolated paired command fixture.");
            CheckPairIdle(practice,route,gen);
            Require(SameWindowChoice(windowPair.Here,practice) && SameWindowChoice(windowPair.There,browser),
                "The pair was not established from the expected windows.");
            int onset=voice.OnsetVersion;
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string command=id==1564?L("切回上一个窗口，然后高亮备注","Switch back to the previous window and highlight Notes"):
                id==1561?L("切回上一个窗口，然后在编号填入 Red","Switch back to the previous window and fill Serial with Red"):fill;
            string expected="";
            if(id==1562 || id==1563) {
                if(id==1562) {
                    await TypePairReturn(browser,route,gen);
                    FixtureDesktop.ChangePracticeCaption(app,practice);
                }
                int reads=0;
                Desktop.CopyLabRead=t=>Interlocked.Increment(ref reads);
                try {
                    if(id==1562) {
                        TypeListeningCommand(fill);
                        await GuideWait(()=>windowPair==null,"A renamed window kept the paired action alive.");
                        CheckPairIdle(browser,route,gen,false);
                    } else {
                        var pair=windowPair;
                        foreach(string invalid in new[]{
                            L("不要切回上一个窗口，然后在备注填入 Red","Do not switch back to the previous window and fill Notes with Red"),
                            L("切回上一个窗口，然后点击保存","Switch back to the previous window and click Save"),
                            L("切回上一个窗口，然后在备注填入 Red，再点击保存",
                                "Switch back to the previous window and fill Notes with Red, then click Save")}) {
                            TypeListeningCommand(invalid);
                            await Task.Delay(150);
                            CheckPairIdle(practice,route,gen);
                            Require(windowPair==pair && !recent.Contains(invalid),"An ambiguous command navigated or entered history.");
                        }
                    }
                    await Task.Delay(250);
                    Require(Volatile.Read(ref reads)==0,"A rejected return inspected a window.");
                } finally { Desktop.CopyLabRead=null; }
            } else if(id==1559 || id==1565) {
                Button stale;
                if(id==1559) {
                    TypeListeningCommand(L("在标题填入 Old","Fill Title with Old"));
                    await WaitLab();
                    Require(decision!=null && job!=null && SameWindowChoice(reviewing.Target,practice) &&
                        proposal.Op=="set" && proposal.Text=="Old" && Rules.Bound(reviewing,proposal).Name==L("标题","Title"),
                        "No prior practice edit to supersede.");
                    stale=SteeringApproval();
                    await GuideWait(()=>stale.IsEnabled,"The old approval never became actionable.");
                } else {
                    TypeListeningCommand(fill);
                    stale=await PairedNoteReview(browser,"Red",null);
                }
                await InspectPractice(practice,"","");
                var old=decision;
                var lease=job.Token;
                expected=id==1559?"Red":"Blue";
                TypeListeningCommand(id==1559?fill:L("改成 Blue","Change to Blue"));
                Require(lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result,
                    "The old edit remained actionable after the replacement request.");
                cancellations++;
                SwitchClick(stale);
                var allow=await PairedNoteReview(browser,expected,old);
                var fresh=decision;
                SwitchClick(stale);
                Require(stale!=allow && decision==fresh && !fresh.Task.IsCompleted && !takeover.Armed,
                    "A retired confirmation approved the new request.");
                await InspectPractice(practice,"","");
                await CheckLabReview(L("备注","Notes"),expected,"","","");
                await AcceptNote(allow,expected);
            } else {
                if(id==1560)SelectMode("preview");
                TypeListeningCommand(command);
                await GuideWait(()=>SameWindowChoice(target,browser) && job==null && decision==null &&
                    (id==1561?LabNotices().Contains(L("没有找到唯一","No unique")):overlay!=null && overlay.Painted),
                    "No paired preview, named guide or missing-field refusal.",8500);
                var scene=await InspectLab("","","");
                var notes=One(scene,"field",L("备注","Notes"));
                if(id==1560) {
                    Require(mode=="preview" && LabNotices().Contains(L("仅预览 · 未写入","Preview only · no input")) &&
                        LabNotices().Contains("Red") && overlay!=null && !overlay.IsHitTestVisible && !overlay.ShowActivated,
                        "Paired preview lost the expected action, value or passive marker.");
                    await CheckHighlight(scene,notes);
                    SelectMode("background");
                } else if(id==1564) {
                    await VerifyGuide(scene,notes);
                    Unmark();
                }
                CheckPairIdle(browser,route,gen);
            }
            var here=id==1563?practice:browser;
            Require(SameWindowChoice(target,here) && (id==1562?windowPair==null:
                windowPair!=null && SameWindowChoice(windowPair.Here,here) &&
                SameWindowChoice(windowPair.There,id==1563?browser:practice)) &&
                recording && live && voice.CommandSession() && !voice.CaptureReleased && commandRoute==route &&
                voiceGeneration==gen && voice.OnsetVersion==onset && !picker && !takeover.Armed && !PendingSpeech &&
                job==null && decision==null && !recent.Contains(command) && !app.HasExited,
                "A paired command changed the session, replay state or destination.");
            if(id!=1562)await InspectPractice(practice,"","");
            if(id!=1563)await InspectLab("",expected,expected==""?"":" notes");
        }
    }
}
