// Real local recognition of synthesized PCM. The next utterance starts
// only after checking the preceding card and both isolated applications.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task PairedSpokenChangeLab(Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            CheckPairIdle(practice,route,gen);
            var departure=windowPair;
            Require((id==1807 || id==1808) && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && prefs.Bilingual!=OfflineActionLab && !prefs.PreferWindowsSpeech && prefs.SpeechKey=="" &&
                labSpeech.KeepAlive && SameWindowChoice(departure.Here,practice) && SameWindowChoice(departure.There,browser) &&
                Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null && approvals==0 && cancellations==0,
                "Expected a new isolated speech pair.");
            bool preview=id==1807,cn=Ui.Chinese;
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string change=L("改填标题","Use Title instead");
            var prompts=preview?new[]{fill,change,L("核对这一步","Review this step")}:new[]{fill,change};
            var clips=await Task.Run(()=>prompts.Select(p=>SpokenDesktop.Synthesize(cn,p)).ToArray());
            prefs.KeepHistory=true;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            if(preview)SelectMode("preview");
            var stages=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            int sound=voice.OnsetVersion,closures=0;
            long closed=-1,verified=-1;
            string raw=null;
            Action<int> started=n=>{
                if(++run.Starts!=n || run.Finals+1!=n || n>prompts.Length)run.Error="Unexpected onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(++closures!=n || run.Starts!=n || run.Finals!=n-1)run.Error="Split or repeated boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || run.Starts!=n || closures!=n)run.Error="Unexpected final.";
                raw=text;
                run.Final=labTimer.ElapsedMilliseconds;
            };
            Action<int> missed=n=>run.Error="Missed paired phrase "+n;
            Action<string> failed=s=>run.Error=s;
            voice.PhraseStarted+=started;voice.CommandSegmentClosed+=boundary;voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            Desktop.ToggleProbe=stage=>stages.Enqueue("toggle");
            Desktop.FieldEditProbe=stage=>{
                if(stage=="verified")Interlocked.Exchange(ref verified,labTimer.ElapsedMilliseconds);
                stages.Enqueue(stage);
            };
            try {
                var retired=new List<Button>();
                TaskCompletionSource<bool> old=null;
                CancellationToken lease=CancellationToken.None;
                ListeningPair arrived=null;
                PairedField binding=null;
                Shot first=null;
                Node notes=null,title=null;
                string heard=null;
                Button allow=null;
                for(int n=1;n<=prompts.Length;n++) {
                    bool marking=preview && n<3;
                    long start=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(clips[n-1],true);
                    long end=start+labSpeech.SpeechEnd;
                    await GuideWait(()=>run.Error!=null || (run.Starts==n && PendingSpeech && spokenTurn.Phrase==n),
                        "Missing paired speech onset.");
                    Require(run.Error==null && run.Finals==n-1 && voice.OnsetVersion==sound+n && voice.CommandSession(n) &&
                        voiceGeneration==gen && commandRoute==route && recording && live &&
                        SameWindowChoice(target,n==1?practice:browser),"Stale speech, changed target or capture restart.");
                    if(n>1) {
                        if(old!=null) {
                            Require(old.Task.IsCompleted && !old.Task.Result && lease.IsCancellationRequested,
                                "The Notes authorization survived the second onset.");
                            cancellations++;
                            await GuideWait(()=>decision==null && job==null,"The old Notes approval did not retire.");
                        }
                        foreach(var button in retired)SwitchClick(button);
                        Require(run.Finals==n-1 && PendingSpeech && spokenTurn.Change!=null &&
                            spokenTurn.Change.Pair==binding && spokenTurn.Change.Field.Text=="Red" &&
                            spokenTurn.Change.Field.Id==(n==2?notes.Id:title.Id) && windowPair==arrived &&
                            mode==(preview?"preview":"background") && decision==null && job==null &&
                            ValueControl<Button>("ReviewSpokenPreview")==null && !takeover.Armed && stages.IsEmpty,
                            "Wrong interrupted field or a stale card remained actionable.");
                    }
                    await GuideWait(()=>run.Error!=null || run.Finals==n,"Missing paired final.",25000);
                    Console.WriteLine("Paired speech case={0} lang={1} phrase={2} start_ms={3} end_ms={4} "+
                        "onset_ms={5} closed_vs_end_ms={6} final_vs_end_ms={7} transcript=[{8}]",
                        id,L("zh","en"),n,start,end,run.Onset-start,closed-end,run.Final-end,raw);
                    // Same permitted Chinese connective as 1573. The actual
                    // transcript alone reaches the application in both cases.
                    bool alternate=cn && n==1 && Words(raw)==Words("切回上一个窗口，然后再备注填入red。");
                    Require(run.Error==null && closures==n && run.Finals==n && run.Onset>=start && run.Onset<end &&
                        closed>=end && run.Final>=closed && (Words(raw)==Words(prompts[n-1]) || alternate),
                        "Unexpected speech timing or transcript / "+run.Error+" / "+raw);
                    await GuideWait(()=>SameWindowChoice(target,browser) && !PendingSpeech &&
                        (marking?job==null && decision==null && overlay!=null && overlay.Painted && overlay.InPlace &&
                            !overlay.SpeechHint && ValueControl<Button>("ReviewSpokenPreview")!=null:decision!=null),
                        "No matching paired preview or review.",9000);
                    long shown=labTimer.ElapsedMilliseconds,painted=shown,enabled=-1;
                    if(OfflineActionLab)CheckOfflineCommandWorker(true);
                    if(n==1) {
                        arrived=windowPair;
                        first=marking?await InspectLab("","",""):reviewing;
                        Require(arrived!=null && arrived!=departure && SameFixture(first) && Desktop.CompleteControlTree(first),
                            "The return had no independent Edge snapshot.");
                        notes=One(first,"field",L("备注","Notes"));
                        title=One(first,"field",L("标题","Title"));
                    }
                    var field=n==1?notes:title;
                    Require(windowPair==arrived && SameWindowChoice(arrived.Here,browser) &&
                        SameWindowChoice(arrived.There,practice) && feed.Children.Contains(arrived.Card) &&
                        arrived.Field!=null && (n==3?arrived.Field==binding:arrived.Field!=binding) &&
                        string.Equals(arrived.Field.Name,field.Name,StringComparison.OrdinalIgnoreCase) &&
                        !voice.CommandSession(1) && (n==1 || voice.CommandSession(n)) && previous==null &&
                        !takeover.Armed && stages.IsEmpty && approvals==0,"Unexpected pair, field, or inherited authority.");
                    binding=arrived.Field;
                    if(marking) {
                        var entry=await RevisionPreviewCard(first,field,"set","Red");
                        foreach(var button in retired)SwitchClick(button);
                        Require(!retired.Contains(entry) && ValueControl<Button>("ReviewSpokenPreview")==entry &&
                            spokenPreview!=null && spokenPreview.Phrase==n && spokenPreview.Edit!=null &&
                            spokenPreview.Edit.Pair==binding && spokenPreview.Edit.Field.Id==field.Id &&
                            spokenPreview.Edit.Field.Text=="Red" && spokenPreview.Edit.Suggested=="Red" &&
                            mode=="preview" && decision==null && job==null,"A preview lost its paired value or started approval.");
                        if(n==1)heard=spokenPreview.Edit.Heard;
                        Require(spokenPreview.Edit.Heard==heard,"Changing the field changed the original transcript.");
                        retired.Add(entry);
                    } else {
                        if(firstReview<0)firstReview=shown-end;
                        Require(proposalPair==binding && decision!=old && SameWindowChoice(reviewing.Target,browser) &&
                            Desktop.CompleteControlTree(reviewing) && PairedCommand.FindField(reviewing,field.Name)==
                            Rules.Bound(reviewing,proposal) && offeredValue!=null && offeredValue.Suggested=="Red",
                            "Review did not preserve the paired window, unique field and value.");
                        if(n==1)heard=offeredValue.Heard;
                        Require(offeredValue.Heard==heard,"The review changed the heard value.");
                        var checking=FreshPreviewApproval(field,"set","Red",run.Final,retired.ToArray());
                        await GuideWait(()=>checking.IsFaulted || (overlay!=null && overlay.Painted && !overlay.SpeechHint),
                            "Missing painted approval target.");
                        painted=labTimer.ElapsedMilliseconds;
                        allow=await checking;
                        enabled=labTimer.ElapsedMilliseconds;
                        await CheckHighlight(first,field);
                        if(n==1) {
                            old=decision;lease=job.Token;
                            retired.Add(allow);
                        }
                    }
                    if(n==1)firstVerifiedMark=painted-end;
                    Console.WriteLine("Paired speech case={0} lang={1} phrase={2} field={3} painted_vs_end_ms={4} "+
                        "card_vs_end_ms={5} enabled_vs_end_ms={6}",id,L("zh","en"),n,n==1?"notes":"title",
                        painted-end,marking?"NA":(shown-end).ToString(),DictationOffset(enabled,end));
                    await InspectLab("","","");
                    await InspectPractice(practice,"","");
                    Require(string.Equals(heard,"Red",StringComparison.OrdinalIgnoreCase) && stages.IsEmpty &&
                        approvals==0 && input.Text.Length==0 && heardViews.Count==0 && history.SequenceEqual(recent) &&
                        saved.SequenceEqual(prefs.History),"Unexpected transcript, early write or replay history.");
                }
                Require(allow!=null && allow==SteeringApproval() && !retired.Contains(allow) && decision!=null &&
                    !decision.Task.IsCompleted && voice.CommandSession(prompts.Length) && proposalPair==binding &&
                    windowPair==arrived && mode=="background","Missing independent final approval.");
                CheckListeningButton(allow);
                long pressed=labTimer.ElapsedMilliseconds;
                await Review("set",title.Name,"Red");
                long settled=labTimer.ElapsedMilliseconds;
                Require(previous!=null && previous.RuntimeKey==title.RuntimeKey && previous.Text=="Red" &&
                    Interlocked.Read(ref verified)>=pressed && verified<=settled,"Missing native Title verification.");
                SwitchClick(allow);
                foreach(var button in retired)SwitchClick(button);
                await Task.Delay(350);
                await InspectLab("Red",""," subject");
                await InspectPractice(practice,"","");
                Require(run.Error==null && run.Starts==prompts.Length && closures==prompts.Length && run.Finals==prompts.Length &&
                    windowPair==arrived && arrived.Field==binding && SameWindowChoice(target,browser) && !picker &&
                    voiceGeneration==gen && commandRoute==route && voice.OnsetVersion==sound+prompts.Length &&
                    recording && live && voice.CommandSession() && !voice.CaptureReleased && !PendingSpeech &&
                    job==null && decision==null && !takeover.Armed && approvals==1 && cancellations==(preview?0:1) &&
                    string.Join(" ",stages)==DirectEditStages && history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History),
                    "Unexpected paired speech lifetime, approval, history or native stages / "+string.Join(" ",stages));
                Console.WriteLine("Paired speech case={0} lang={1} approve_to_verified_ms={2} approve_to_settled_ms={3} "+
                    "approvals={4} canceled={5} events=[{6}] stages=[{7}]",id,L("zh","en"),verified-pressed,
                    settled-pressed,approvals,cancellations,events,string.Join(" ",stages));
            } finally {
                Desktop.ToggleProbe=null;
                Desktop.FieldEditProbe=null;
                voice.PhraseStarted-=started;voice.CommandSegmentClosed-=boundary;voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;voice.Error-=failed;
            }
        }
    }
}
