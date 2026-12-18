// Isolated Edge form with controlled recognition callbacks and real WPF reviews.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        T ValueControl<T>(string name) where T:FrameworkElement
        {
            feed.UpdateLayout();
            return Elements(feed).OfType<T>().SingleOrDefault(e=>e.Name==name);
        }

        async Task<Shot> ChangeValueFixture(Shot before,string value)
        {
            Require(SameFixture(before),"Unexpected edit fixture.");
            var change=new Step { Op="set",Id=One(before,"field",L("备注","Notes")).Id,Text=value };
            var receipt=await Task.Run(()=>Desktop.Execute(before,change,false,CancellationToken.None));
            Require(receipt.Verified,"Could not prepare the independent Notes change.");
            return await InspectLab("",value," notes");
        }

        void CheckValueCard(Node field,string op,string value,bool group)
        {
            feed.UpdateLayout();
            Require(job!=null && decision!=null && !decision.Task.IsCompleted && SameFixture(reviewing) &&
                proposal!=null && proposal.Op==op && proposal.Text==value && (GroupButton()!=null)==group &&
                LabNotices().Contains(WindowId(target)) && LabNotices().Contains(Description(reviewing,proposal)) &&
                !takeover.Armed,
                "Unexpected value review / "+LabNotices());
            var current=Rules.Bound(reviewing,proposal);
            Require(Rules.SameControl(field,current) && current.ValueHash==field.ValueHash,
                "Value review changed the control or its baseline.");
        }

        // The silent lab source stays open while a controlled transcript goes
        // through the command session's real onset, retirement and UI callbacks.
        async Task ValueReplySafetyLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && id>=1501 && id<=1504 && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                voice.CaptureReleased && Desktop.FieldEditProbe==null,"Expected idle private value fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            bool cn=Ui.Chinese,literal=id==1504,spoken=id==1502 || literal;
            prefs.KeepHistory=true;
            prefs.Bilingual=true;
            prefs.SelectLocalVoice(cn);
            string prompt=NotePrompt("api."),original=L("用原文","Use original");
            string reply=id==1502?L("用原文然后点击保存","Use original then click Save"):
                id==1503?L("保留原文","Keep the original"):
                literal?L("在备注填入「用原文」。","Fill Notes with “Use original”."):original;
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,prompt));
            var second=spoken?await Task.Run(()=>SpokenDesktop.Synthesize(cn,reply)):null;
            var stages=new ConcurrentQueue<string>();
            var finals=new List<string>();
            Action<int,string> heard=(n,text)=>finals.Add(n+" "+text);
            voice.PhraseReady+=heard;
            try {
                labTimer.Start();
                await BeginHandsFree();
                var route=commandRoute;
                int generation=voiceGeneration,version=voice.OnsetVersion;
                await Task.Run(()=>voice.ControlledValueAudio(1,pcm,prompt));
                await GuideWait(()=>decision!=null && finals.Count==1,"Missing controlled value review.");
                firstReview=labTimer.ElapsedMilliseconds;
                var once=await ListeningReview("Api");
                var use=ValueControl<Button>("UseHeardValue");
                var edit=ValueControl<Button>("EditSpokenValue");
                var old=decision;
                var token=job.Token;
                var field=One(initial,"field",L("备注","Notes"));
                Require(voice.CommandSession(1) && finals[0]=="1 "+prompt && use!=null && edit!=null &&
                    (use.Content as string??"").EndsWith("api.",StringComparison.Ordinal) &&
                    Rules.SameControl(field,Rules.Bound(reviewing,proposal)) && recent.Contains(prompt) &&
                    prefs.History.Contains(prompt),"No live choice between the heard and suggested values.");
                var history=recent.ToArray();
                var saved=prefs.History.ToArray();
                if(id==1501) {
                    var changed=await ChangeValueFixture(await InspectLab("","",""),"External");
                    var current=One(changed,"field",field.Name);
                    Require(Rules.SameControl(field,current) && current.ValueHash!=field.ValueHash &&
                        decision==old && !old.Task.IsCompleted,"Could not isolate a change under the original review.");
                }
                // Observe application writes only, after the independent fixture edit.
                Desktop.FieldEditProbe=stages.Enqueue;
                if(id==1503) {
                    CheckListeningButton(stopTask);
                    SwitchClick(stopTask);
                    await GuideWait(()=>job==null && decision==null,"Task did not stop.");
                    Require(token.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result &&
                        !voice.CommandSession(1) && voice.CommandSession(),"Stop retained the original approval.");
                }
                if(spoken) {
                    await Task.Run(()=>voice.ControlledValueAudio(2,second,reply));
                    await GuideWait(()=>finals.Count==2,"No second controlled command.");
                    Require(finals[1]=="2 "+reply,"Wrong follow-up transcript.");
                } else TypeListeningCommand(reply);
                Require(token.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result,
                    "The first approval survived the follow-up.");
                cancellations++;
                if(literal) {
                    await GuideWait(()=>decision!=null && decision!=old,"No review for the quoted field value.");
                    CheckValueCard(field,"set",original,false);
                } else {
                    string refusal=id==1501?L("窗口或字段已变化","The window or field changed"):
                        L("请在有对应选项的确认卡上","on its own while reviewing that option");
                    await GuideWait(()=>job==null && decision==null && LabNotices().Contains(refusal),
                        "The reply did not reach the expected refusal.");
                }
                var currentReview=decision;
                SwitchClick(once);SwitchClick(use);SwitchClick(edit);
                Require(decision==currentReview && (currentReview==null || !currentReview.Task.IsCompleted) &&
                    stages.IsEmpty && !takeover.Armed && approvals==0,"A stale control authorized a write.");
                if(literal)await AcceptNote(await ListeningReview(original),original);
                await Task.Delay(200);
                await InspectLab("",literal?original:id==1501?"External":"",literal || id==1501?" notes":"");
                Require(job==null && decision==null && !takeover.Armed && !PendingSpeech && heardViews.Count==0 &&
                    target==browser && live && recording && commandRoute==route && voiceGeneration==generation &&
                    voice.CommandSession() && finals.Count==(spoken?2:1) && voice.OnsetVersion==version+finals.Count &&
                    (literal?approvals==1 && string.Join(" ",stages)==DirectEditStages:
                        approvals==0 && stages.IsEmpty && previous==null && history.SequenceEqual(recent) &&
                        saved.SequenceEqual(prefs.History) && string.IsNullOrEmpty(lastTyped)),
                    "Unexpected dispatch, history entry, recording restart or stale value context.");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Controlled value reply {0} lang={1} voice_finals={2} approvals={3} events=[{4}]",
                    id,L("zh","en"),finals.Count,approvals,events);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Voice capture did not close.");
        }

        // 1505: a spoken pronoun must stay bound to the painted field even
        // when replacing the punctuation-stripped proposal with the raw value.
        async Task GuidedValueLab(Shot initial)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && shortcuts==null &&
                SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                voice.CaptureReleased && Desktop.FieldEditProbe==null,"Expected idle private guide fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            bool cn=Ui.Chinese;
            prefs.Bilingual=true;
            prefs.SelectLocalVoice(cn);
            var field=One(initial,"field",L("备注","Notes"));
            string mark=L("高亮备注","Highlight Notes"),request=L("在这里填入 api。","Fill it with api.");
            string raw=L("api。","api.");
            var first=await Task.Run(()=>SpokenDesktop.Synthesize(cn,mark));
            var second=await Task.Run(()=>SpokenDesktop.Synthesize(cn,request));
            var stages=new ConcurrentQueue<string>();
            var finals=new List<string>();
            Action<int,string> heard=(n,text)=>finals.Add(n+" "+text);
            voice.PhraseReady+=heard;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int generation=voiceGeneration,version=voice.OnsetVersion;
                await Task.Run(()=>voice.ControlledValueAudio(1,first,mark));
                await GuideWait(()=>finals.Count==1 && job==null && CurrentGuide()!=null,"No rendered Notes guide.");
                await VerifyGuide(initial,field);
                var anchor=CurrentGuide().Anchor;
                Require(voice.CommandSession(1) && finals[0]=="1 "+mark && stages.IsEmpty,"Unexpected first command.");
                await Task.Run(()=>voice.ControlledValueAudio(2,second,request));
                await GuideWait(()=>finals.Count==2 && decision!=null,"No guided field approval.");
                firstReview=labTimer.ElapsedMilliseconds;
                var once=await ListeningReview("api");
                var old=decision;
                var edit=ValueControl<Button>("EditSpokenValue");
                var use=ValueControl<Button>("UseHeardValue");
                CheckListeningButton(use);
                Require(finals[1]=="2 "+request && proposalAnchor==anchor && anchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal) &&
                    edit!=null && (use.Content as string??"").EndsWith(raw,StringComparison.Ordinal) && stages.IsEmpty,
                    "The guided approval lost the marker or the original sentence punctuation.");
                SwitchClick(use);
                SwitchClick(once);
                Require(old.Task.IsCompleted && !old.Task.Result,"The original guided review remained active.");
                cancellations++;
                await GuideWait(()=>decision!=null && decision!=old,"No independent review for the original value.");
                var fresh=decision;
                var accept=SteeringApproval();
                Require(!accept.IsEnabled && once!=accept,"The replacement was immediately executable.");
                SwitchClick(accept);
                await GuideWait(()=>accept.IsLoaded && accept.IsEnabled,"Replacement did not arm.",8000);
                SwitchClick(once);SwitchClick(edit);SwitchClick(use);
                CheckValueCard(field,"set",raw,false);
                Require(decision==fresh && proposalAnchor==anchor && anchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal) &&
                    stages.IsEmpty && approvals==0,"A stale control changed the guided approval or its target.");
                await InspectLab("","","");
                await Review("set",field.Name,raw);
                await Task.Delay(200);
                await InspectLab("",raw," notes");
                Require(approvals==1 && cancellations==1 && previous!=null && previous.RuntimeKey==field.RuntimeKey &&
                    previous.Text==raw && job==null && decision==null && target==browser && live && recording &&
                    voiceGeneration==generation && voice.OnsetVersion==version+2 && voice.CommandSession(2) &&
                    finals.Count==2 && !PendingSpeech && heardViews.Count==0 && !takeover.Armed &&
                    string.Join(" ",stages)==DirectEditStages,"Unexpected guided write, stale context or speech restart.");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Controlled guided value lang={0} default=[api] approved=[{1}] events=[{2}]",
                    L("zh","en"),raw,events);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Guide fixture did not close.");
        }

        async Task ValueEditLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && id>=1388 && id<=1397 && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && prefs.Provider=="local" && !prefs.Speak &&
                mode=="background" && !recording && !live && voice.CaptureReleased && !LiveInputActive &&
                job==null && decision==null && !takeover.Armed && !labTimer.IsRunning,"Expected idle private form.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool title=id==1388,append=id==1389,typed=id==1395,group=id==1396;
            string label=title?L("标题","Title"):L("备注","Notes"),op=append?"append":"set";
            string value="Api",notes=append?"Seed-":"",log=append?" notes":"";
            string prompt=title?L("在标题填入 api","Fill Title with api"):
                append?L("在备注追加 Api","Append Notes with Api"):NotePrompt(value);
            if(group)prompt+=L("，然后点击保存",", then click Save");
            if(append)initial=await ChangeValueFixture(initial,notes);
            var field=One(initial,"field",label);
            var stale=new List<Button>();
            bool write=title || append || id==1390 || id==1397;
            labTimer.Start();
            try {
                if(typed)await SendLab(prompt);
                else {
                    // Same controlled onset and final as SteeringLab. No audio device is opened.
                    recording=live=true;Refresh();
                    await SteeringOnset(1);
                    SpeechReady(1,prompt);
                    await WaitLab();
                }
                firstReview=labTimer.ElapsedMilliseconds;
                CheckValueCard(field,op,value,group);
                var run=job;
                var token=run.Token;
                if(typed || group) {
                    Require(ValueControl<Button>("EditSpokenValue")==null,"An ineligible plan offered text editing.");
                    await Review(op,label,value,true);
                } else for(int round=0;round<(id==1397?2:1);round++) {
                    var old=decision;
                    var once=SteeringApproval();
                    var edit=ValueControl<Button>("EditSpokenValue");
                    Require(edit!=null && edit.IsEnabled,"No spoken text editor on a single-field approval.");
                    if(title)CheckListeningButton(edit);
                    SwitchClick(edit);
                    SwitchClick(once);
                    await GuideWait(()=>ValueControl<TextBox>("SpokenValueEditor")!=null,"No value editor.");
                    var editor=ValueControl<TextBox>("SpokenValueEditor");
                    var review=ValueControl<Button>("ReviewSpokenValue");
                    var discard=ValueControl<Button>("DiscardSpokenValue");
                    Require(old.Task.IsCompleted && !await old.Task && decision==null && job==run &&
                        !token.IsCancellationRequested && editor.Text==value && review!=null && discard!=null &&
                        !takeover.Armed,"Editing did not retire the old approval in the current job.");
                    stale.AddRange(new[]{once,edit,review,discard});
                    if(title) {
                        await Task.Delay(75);
                        CheckListeningButton(discard);
                        CheckListeningButton(review);
                        ListeningSnapshot("value-edit");
                    }
                    if(id==1391) {
                        foreach(string invalid in new[]{"","   ",new string('A',513),"A\u0001B","A\r\nB","A\u200dB","A\u202eB"}) {
                            editor.Text=invalid;
                            Require(!review.IsEnabled,"Invalid text enabled a new review.");
                            SwitchClick(review);
                            await Task.Delay(60);
                            Require(job==run && decision==null && !token.IsCancellationRequested &&
                                ValueControl<TextBox>("SpokenValueEditor")==editor && !takeover.Armed,
                                "Invalid text left the editor.");
                        }
                    }
                    string replacementText=title?"api":append?L("点保存","Click Save"):
                        id==1390?"Discarded":round==0?"First":"Second 👩‍💻";
                    editor.Text=replacementText;
                    Require(review.IsEnabled && editor.Text==replacementText,"Legal replacement was altered or rejected.");
                    if(id==1392 || id==1393) {
                        Task onset=null;
                        if(id==1392)Stop();else onset=SteeringOnset(2);
                        Require(token.IsCancellationRequested,"Editor outlived stop or a new utterance.");
                        foreach(var b in stale)SwitchClick(b);
                        if(onset!=null) { await onset; SpeechMissed(2); }
                        await WaitLab();
                        break;
                    }
                    if(id==1394) {
                        var changed=await ChangeValueFixture(await InspectLab("","",""),"External");
                        var other=One(changed,"field",label);
                        Require(Rules.SameControl(field,other) && field.ValueHash!=other.ValueHash,
                            "Could not isolate a change to the original target.");
                        notes="External";log=" notes";
                    }
                    if(id!=1390)value=replacementText;
                    long click=labTimer.ElapsedMilliseconds;
                    SwitchClick(id==1390?discard:review);
                    await WaitLab();
                    if(id==1394) {
                        Require(decision==null && job==null &&
                            LabNotices().Contains(L("编辑期间窗口或字段已变化","The window or field changed while editing")),
                            "Missing refusal for the changed target.");
                        break;
                    }
                    var fresh=decision;
                    CheckValueCard(field,op,value,false);
                    var replacement=SteeringApproval();
                    Require(job==run && fresh!=old && replacement!=once && !replacement.IsEnabled &&
                        ValueControl<TextBox>("SpokenValueEditor")==null,"No guarded replacement decision.");
                    SwitchClick(replacement); // Routed events can bypass IsEnabled.
                    Require(!fresh.Task.IsCompleted,"A double click approved edited text.");
                    await GuideWait(()=>replacement.IsEnabled,"Edited review stayed disabled.",8000);
                    Require(labTimer.ElapsedMilliseconds-click>=Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime),
                        "Replacement approval armed too soon.");
                    foreach(var b in stale)SwitchClick(b);
                    Require(decision==fresh && !fresh.Task.IsCompleted && job==run && !token.IsCancellationRequested,
                        "A retired card affected the current review.");
                    await InspectLab("",notes,log);
                    if(id!=1397 || round==1)await Review(op,label,value,!write);
                }
                await Task.Delay(100);
                Require(job==null && decision==null && !takeover.Armed && voice.CaptureReleased &&
                    ValueControl<TextBox>("SpokenValueEditor")==null && approvals==(write?1:0) &&
                    cancellations==(typed || group || id==1391?1:0),"Unexpected pending review or approval count.");
                if(write) {
                    Require(append?previous==null:previous!=null && previous.RuntimeKey==field.RuntimeKey &&
                        previous.Text==value,"Verified edit history does not match the final choice.");
                    log+=title?" subject":" notes";
                    if(!title)notes+=value;
                }
                await InspectLab(title?value:"",notes,log);
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Controlled value edit {0}, retired cards {1}, approvals {2}, events{3}",
                    id,stale.Count/4,approvals,log);
            } finally { Stop(); }
        }
    }
}
