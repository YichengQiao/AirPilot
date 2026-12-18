// Ordinary commands in a single private listening session. A change of field
// or a spoken request for review never serves as approval to edit the page.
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
        static string[] FieldChangePrompts(int id)
        {
            if(id==1582 || (id>=1593 && id<=1595))return new[]{
                id==1594?L("在验证码填入 Red","Fill Password with Red"):L("在颜色填入 Red","Fill Color with Red"),
                L("改填备注","Use Notes instead")};
            string fill=NotePrompt("Green"),redirect=L("改填标题","Use Title instead"),review=L("核对这一步","Review this step");
            if(id==1592)return new[]{fill,redirect,review};
            if(id==1596)return new[]{fill};
            if(id==1599)return new[]{fill,L("改填备注","Use Notes instead")};
            return new[]{fill,id==1590?review:id==1591?L("不要核对这一步","Do not review this step"):redirect};
        }

        async Task FieldChangeLab(Shot initial,int id)
        {
            bool spoken=id==1581 || id==1582 || id==1590 || id==1592;
            bool preview=id==1581 || (id>=1590 && id<=1592),unmatched=id==1582 || (id>=1593 && id<=1595);
            bool typed=id==1596,originalCard=(id>=1583 && id<=1585) || id>=1596,success=spoken || id==1583 || typed;
            Require(FixtureDesktop.PrivateWorker && ((id>=1581 && id<=1585) || (id>=1590 && id<=1599)) &&
                Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && !initialPin &&
                mode=="background" && prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && !recording && !live &&
                voice.CaptureReleased && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null,"Expected idle private form.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            if(preview)SelectMode("preview");
            bool cn=Ui.Chinese;
            if(!spoken) { prefs.Bilingual=true;prefs.SelectLocalVoice(cn); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(cn?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(cn?"sensevoice":"whisper-1"),"Expected the built-in local recognition routes.");
            var prompts=FieldChangePrompts(id);
            var clips=spoken?await Task.Run(()=>prompts.Select(p=>SpokenDesktop.Synthesize(cn,p)).ToArray()):null;
            var notes=One(initial,"field",L("备注","Notes"));
            var title=One(initial,"field",L("标题","Title"));
            var destination=unmatched || id==1590?notes:title;
            string value=unmatched?"Red":"Green",expectedTitle="",expectedNotes="",log="";
            var run=new SpokenRun();
            var stages=new ConcurrentQueue<string>();
            int fixtureThread=0,closures=0;
            long closed=-1,reference=-1;
            string raw=null;
            Action<int> started=n=>{
                if(++run.Starts!=n || run.Finals+1!=n || n>prompts.Length)run.Error="Unexpected onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(!spoken || ++closures!=n || run.Starts!=n || run.Finals!=n-1)run.Error="Unexpected boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || run.Starts!=n || n>prompts.Length)run.Error="Split or repeated final.";
                raw=text;
                run.Final=labTimer.ElapsedMilliseconds;
            };
            Action<int> missed=n=>run.Error="Unrecognized phrase.";
            Action<string> failed=s=>run.Error=s;
            voice.PhraseStarted+=started;voice.CommandSegmentClosed+=boundary;voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            Desktop.ToggleProbe=stage=>stages.Enqueue("toggle");
            Desktop.FieldEditProbe=stage=>{
                if(Thread.CurrentThread.ManagedThreadId!=Volatile.Read(ref fixtureThread))stages.Enqueue(stage);
            };
            try {
                labTimer.Start();
                await BeginHandsFree();
                int gen=voiceGeneration,version=voice.OnsetVersion;
                var route=commandRoute;
                Button stale=null,redirected=null;
                TaskCompletionSource<bool> old=null;
                CancellationToken lease=CancellationToken.None;
                for(int n=1;n<=prompts.Length;n++) {
                    long start=labTimer.ElapsedMilliseconds,end=-1;
                    if(spoken) {
                        labSpeech.Say(clips[n-1],true);
                        end=start+labSpeech.SpeechEnd;
                        await GuideWait(()=>run.Error!=null || (run.Starts==n && PendingSpeech && spokenTurn.Phrase==n),
                            "Missing real command onset.");
                    } else await HintLabOnset(n);
                    Require(run.Error==null && run.Starts==n && run.Finals==n-1 && voice.OnsetVersion==version+n &&
                        voice.CommandSession(n) && voiceGeneration==gen && recording && live && target==browser,
                        "Unexpected command generation or overlap / "+run.Error);
                    if(n>1) {
                        if(originalCard) {
                            Require(old.Task.IsCompleted && !old.Task.Result && lease.IsCancellationRequested,
                                "The original Notes approval survived the new onset.");
                            cancellations++;
                            await GuideWait(()=>decision==null && job==null,"The original review did not retire.");
                        }
                        SwitchClick(stale);
                        if(redirected!=null)SwitchClick(redirected);
                        Require(decision==null && input.Text.Length==0 && approvals==0 && !takeover.Armed &&
                            mode==(preview?"preview":"background") && stages.IsEmpty &&
                            ValueControl<Button>("ReviewSpokenPreview")==null && TranscriptLabButton()==null,
                            "The old preview, transcript or approval survived onset.");
                        if(id==1585) {
                            input.Text="Do not submit";
                            input.Clear();
                            Require(PendingSpeech && spokenTurn.Typed,"Typing did not retire the pending phrase.");
                        }
                    }
                    if(!spoken)voice.HintLabResult(n,prompts[n-1],true);
                    await GuideWait(()=>run.Error!=null || run.Finals>=n,"Missing command final.",spoken?25000:8000);
                    reference=spoken?end:run.Final;
                    Console.WriteLine("Field change case={0} lang={1} phrase={2} source={3} audio_ms={4} onset_ms={5} "+
                        "closed_vs_end_ms={6} final_vs_end_ms={7} transcript=[{8}]",id,L("zh","en"),n,
                        spoken?"synthesis":"controlled",DictationOffset(end,start),run.Onset-start,
                        spoken?DictationOffset(closed,end):"NA",spoken?DictationOffset(run.Final,end):"NA",raw);
                    Require(run.Error==null && run.Finals==n && run.Starts==n && Words(raw)==Words(prompts[n-1]) &&
                        (!spoken || (closures==n && run.Onset>=start && run.Onset<end && closed>=end && run.Final>=closed)),
                        "Unexpected field-change transcript or timing / "+run.Error);
                    if(n==2 && (id==1581 || id==1592)) {
                        redirected=await RevisionPreviewCard(initial,title,"set",value);
                        Require(redirected!=stale && stages.IsEmpty && approvals==0,"Field change reused a preview or wrote.");
                        Console.WriteLine("Field change case={0} preview_vs_end_ms={1}",id,labTimer.ElapsedMilliseconds-reference);
                        SwitchClick(stale);
                        Require(mode=="preview" && ValueControl<Button>("ReviewSpokenPreview")==redirected && decision==null,
                            "The previous preview replaced the new field.");
                        await InspectLab("","","");
                    }
                    if(n!=1)continue;
                    long initialCard=-1;
                    if(preview)stale=await RevisionPreviewCard(initial,notes,"set",value);
                    else if(unmatched) {
                        stale=await WaitTranscriptButton();
                        Require((recoverField!=null)==(id!=1594),"Incorrect protected-label handling.");
                        // Force the monotonic deadline into the past without
                        // sleeping or affecting the manual transcript button.
                        if(id==1595)recoveryUntil=System.Diagnostics.Stopwatch.GetTimestamp()-1;
                    }
                    else {
                        await GuideWait(()=>decision!=null,"Missing original Notes approval.");
                        initialCard=labTimer.ElapsedMilliseconds;
                        stale=await ListeningReview(value);
                        old=decision;lease=job.Token;
                    }
                    Console.WriteLine("Field change case={0} initial={1} response_ms={2}",id,
                        preview?"preview":unmatched?"unmatched":"review",
                        (initialCard<0?labTimer.ElapsedMilliseconds:initialCard)-reference);
                    var page=await InspectLab("","","");
                    Require(stages.IsEmpty && approvals==0 && !takeover.Armed && voice.CommandSession(1) &&
                        (decision!=null)==originalCard && (job!=null)==originalCard,"Unexpected initial authorization.");
                    if(id==1597) {
                        // Simulate onset captured before the card was loaded
                        // but delivered to the UI after the card appeared.
                        Require(offeredValue.LoadedAt>0,"Expected a loaded proposal.");
                        offeredValue.LoadedAt=long.MaxValue;
                    }
                    if(id==1584 || id==1593 || id==1598) {
                        // Only the fixture's synchronous independent write is
                        // excluded from the command trace. Keep the same UIA node.
                        var independent=id==1598?notes:destination;
                        if(independent==title) { expectedTitle="User text";log=" subject"; }
                        else { expectedNotes="User text";log=" notes"; }
                        var edit=new Step { Op="set",Id=One(page,"field",independent.Name).Id,Text="User text" };
                        var receipt=await Task.Run(()=>{
                            Volatile.Write(ref fixtureThread,Thread.CurrentThread.ManagedThreadId);
                            try { return Desktop.Execute(page,edit,false,CancellationToken.None); }
                            finally { Volatile.Write(ref fixtureThread,0); }
                        });
                        var changed=One(await InspectLab(expectedTitle,expectedNotes,log),"field",independent.Name);
                        Require(receipt.Verified && Rules.SameControl(independent,changed) &&
                            independent.ValueHash!=changed.ValueHash && stages.IsEmpty && decision==old &&
                            (unmatched?TranscriptLabButton()==stale:!old.Task.IsCompleted),
                            "Could not establish an independent change to the requested field.");
                    }
                }

                if(success) {
                    long requested=reference;
                    if(typed) {
                        var history=recent.ToArray();
                        input.Text=L("改填标题","Use Title instead");
                        requested=labTimer.ElapsedMilliseconds;
                        Submit(true);
                        Require(lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result &&
                            !voice.CommandSession(1) && voice.CommandSession() && input.Text.Length==0,
                            "Typed submission did not cancel the old review and retire the previous phrase.");
                        cancellations++;
                        await GuideWait(()=>decision!=null && decision!=old,"No review for the typed correction.");
                        Require(history.SequenceEqual(recent),"The typed correction became a standalone request.");
                    }
                    if(id==1581) {
                        requested=labTimer.ElapsedMilliseconds;
                        SwitchClick(redirected);SwitchClick(redirected);
                    }
                    await GuideWait(()=>decision!=null && decision!=old,"No independent replacement approval.",8000);
                    long card=labTimer.ElapsedMilliseconds;
                    firstReview=card-requested;
                    var accept=await FreshPreviewApproval(destination,"set",value,requested,
                        redirected==null?new[]{stale}:new[]{stale,redirected});
                    long enabled=labTimer.ElapsedMilliseconds;
                    Require(stages.IsEmpty && input.Text.Length==0 && TranscriptLabButton()==null && voiceGeneration==gen &&
                        commandRoute==route && target==browser && voice.CommandSession(typed?0:prompts.Length),"Wrong or stale replacement.");
                    await InspectLab("","","");
                    long pressed=labTimer.ElapsedMilliseconds;
                    await Review("set",destination.Name,value);
                    firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    elapsed=firstVerifiedMark.Value-pressed;
                    Require(previous!=null && previous.RuntimeKey==destination.RuntimeKey && previous.Text==value,
                        "The verified change did not bind the requested field.");
                    SwitchClick(accept);SwitchClick(stale);
                    if(destination==title) { expectedTitle=value;log=" subject"; }
                    else { expectedNotes=value;log=" notes"; }
                    Console.WriteLine("Field change case={0} review_trigger={1} card_ms={2} enabled_ms={3} approve_to_verified_ms={4}",
                        id,id==1581?"button":typed?"typed":spoken?"speech_end":"controlled_final",card-requested,enabled-requested,elapsed);
                } else {
                    string refusal=id==1585?L("已忽略语音","speech ignored"):
                        L("请重新指定字段和文字","Name the field and value again");
                    // Field lookup can still be awaiting a fresh snapshot after
                    // speech retires, before a new job or rejection exists.
                    await GuideWait(()=>decision!=null || (!PendingSpeech && heardViews.Count==0 && job==null &&
                        (LabNotices().Contains(refusal) || status.Text.Contains(refusal))),
                        "A refused field change did not settle.",9000);
                    SwitchClick(stale);
                    Require(LabNotices().Contains(refusal) || status.Text.Contains(refusal),
                        "The rejected request did not reach the expected guard / "+LabNotices());
                    Require(decision==null && job==null && input.Text.Length==0 && previous==null &&
                        ValueControl<Button>("ReviewSpokenPreview")==null && mode==(preview?"preview":"background"),
                        "A refused change revived an old review or silently changed modes.");
                }
                await Task.Delay(350);
                await InspectLab(expectedTitle,expectedNotes,log);
                Console.WriteLine("Field change case={0} stages=[{1}] events=[{2}] approvals={3} cancellations={4}",
                    id,string.Join(" ",stages),events,approvals,cancellations);
                Require(run.Error==null && run.Starts==prompts.Length && run.Finals==prompts.Length &&
                    voice.OnsetVersion==version+prompts.Length &&
                    recording && live && voice.CommandSession() && !voice.CaptureReleased && voiceGeneration==gen &&
                    commandRoute==route && target==browser && !takeover.Armed && !LiveInputActive && job==null &&
                    decision==null && !PendingSpeech && heardViews.Count==0 && approvals==(success?1:0) &&
                    cancellations==(originalCard?1:0) && (success?string.Join(" ",stages)==DirectEditStages:stages.IsEmpty),
                    "Unexpected command lifetime, authorization or field write.");
            } finally {
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                voice.PhraseStarted-=started;voice.CommandSegmentClosed-=boundary;voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Field change capture did not close.");
        }
    }
}
