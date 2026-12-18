// Exercise the live preview handoff using the private Edge form and the
// capture session's own callbacks. The offline variants use the actual
// built-in worker and synthesized speech for the initial request.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task<Button> RevisionPreviewCard(Shot page,Node field,string op,string value)
        {
            await GuideWait(()=>job==null && decision==null && overlay!=null && overlay.InPlace &&
                overlay.Painted && !overlay.SpeechHint && ValueControl<Button>("ReviewSpokenPreview")!=null,
                "Missing spoken preview for "+value,8000);
            await CheckHighlight(page,field);
            var entry=ValueControl<Button>("ReviewSpokenPreview");
            CheckListeningButton(entry);
            Require(mode=="preview" && !takeover.Armed && !PendingSpeech &&
                LabNotices().Contains(Description(page,new Step { Op=op,Id=field.Id,Text=value })),
                "Wrong field or value in preview / "+LabNotices());
            return entry;
        }

        async Task TypedPreviewLab(Shot initial,int id)
        {
            bool native=OfflineActionLab,cn=Ui.Chinese,append=id==1847;
            Require(id>=1841 && id<=1850 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="preview" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                voice.CaptureReleased && !recording && !live && job==null && decision==null && !takeover.Armed &&
                !LiveInputActive && approvals==0 && Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null,
                "Expected a fresh private form in Preview.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            if(native) {
                Require(id<=1843 && offlineCase==id+2000,"Wrong offline typed revision case.");
                CheckOfflineCommandWorker(false);
            } else { prefs.Bilingual=true;prefs.SelectLocalVoice(cn); }
            prefs.KeepHistory=true;
            string title="",notes=append?"Seed-":"",log=append?" notes":"";
            if(append)initial=await ChangeValueFixture(initial,notes);
            var from=One(initial,"field",L("备注","Notes"));
            var other=One(initial,"field",L("标题","Title"));
            string prompt=append?L("在备注追加 Green","Append Notes with Green"):
                native && !cn?"Please fill Notes with Green":NotePrompt("Green");
            string reply=id==1842?L("改填标题","Use Title instead"):
                id==1843 || id==1845 || id==1846?L("核对这一步","Review this step"):
                id==1848?L("在标题填入 Manual","Fill Title with Manual"):L("改成 Gold","Change to Gold");
            var pcm=native?await Task.Run(()=>SpokenDesktop.Synthesize(cn,prompt)):null;
            var stages=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            string raw=null;
            long closed=-1;
            Action<int> onset=n=>{
                if(++run.Starts!=n || run.Finals+1!=n)run.Error="Unexpected onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(!native || n!=1 || run.Starts!=1 || run.Finals!=0 || closed>=0)run.Error="Unexpected boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> final=(n,text)=>{
                if(++run.Finals!=n || run.Starts!=n)run.Error="Duplicate or mismatched final.";
                raw=text;run.Final=labTimer.ElapsedMilliseconds;
            };
            Action<int> miss=n=>run.Error="Missed speech.";
            Action<string> fail=s=>run.Error=s;
            voice.PhraseStarted+=onset;voice.CommandSegmentClosed+=boundary;voice.PhraseReady+=final;
            voice.PhraseMissed+=miss;voice.Error+=fail;
            Desktop.FieldEditProbe=stages.Enqueue;Desktop.ToggleProbe=stages.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int gen=voiceGeneration,sound=voice.OnsetVersion;
                var route=commandRoute;
                long start=labTimer.ElapsedMilliseconds,end=-1;
                if(native) {
                    labSpeech.SayCommand(pcm);
                    end=start+labSpeech.SpeechEnd;
                } else {
                    await HintLabOnset(1);
                    voice.HintLabResult(1,prompt,true);
                }
                await GuideWait(()=>run.Error!=null || run.Finals!=0,"No initial preview transcript.",25000);
                Console.WriteLine("Typed preview case={0} lang={1} source={2} onset_ms={3} audio_ms={4} "+
                    "closed_vs_end_ms={5} final_vs_end_ms={6} transcript=[{7}]",native?offlineCase:id,L("zh","en"),
                    native?"synthesis":"controlled",run.Onset-start,native?(end-start).ToString():"NA",
                    native?ScrollOffset(closed,end):"NA",native?ScrollOffset(run.Final,end):"NA",raw);
                Require(run.Error==null && run.Starts==1 && run.Finals==1 && voice.OnsetVersion==sound+1 &&
                    voice.CommandSession(1) && Words(raw)==Words(prompt) &&
                    (!native || (run.Onset>=start && run.Onset<end && closed>=end && run.Final>=closed)),
                    "Wrong first phrase or timing / "+run.Error);
                var original=await RevisionPreviewCard(initial,from,append?"append":"set","Green");
                var history=recent.ToArray();var saved=prefs.History.ToArray();
                await InspectLab(title,notes,log);
                Require(previous==null && stages.IsEmpty && original.IsEnabled,"The voice preview wrote or expired.");
                input.Text=reply.Substring(0,1);
                Require(!original.IsEnabled && ValueControl<Button>("ReviewSpokenPreview")==null,
                    "The first typed character did not retire the voice button.");
                SwitchClick(original);
                Require(input.Text==reply.Substring(0,1) && mode=="preview" && job==null && decision==null,
                    "The old preview consumed the first character.");
                if(id==1844) {
                    var changed=One(await ChangeValueFixture(initial,"External"),"field",from.Name);
                    Require(Rules.SameControl(from,changed) && from.ValueHash!=changed.ValueHash &&
                        string.Join(" ",stages)==DirectEditStages,"Expected a single independent edit of Notes.");
                    notes="External";log=" notes";
                }
                if(id==1845) {
                    input.Clear();
                    SwitchClick(original);
                    Require(input.Text=="" && job==null && decision==null && mode=="preview",
                        "Clearing the draft revived the retired voice button.");
                }
                input.AppendText(reply.Substring(input.Text.Length));
                Require(input.Text==reply,"The typed follow-up lost part of its draft.");
                CheckListeningButton(send);
                if(id==1846) {
                    // Advance the capture version before the dispatcher can
                    // process (or suppress) the queued onset notification.
                    voice.HintLabResult(2);
                    Require(voice.OnsetVersion==sound+2 && voice.CommandSession(2) && run.Starts==1,
                        "The recording did not advance ahead of the UI.");
                }
                long submitted=labTimer.ElapsedMilliseconds;
                SwitchClick(send);
                if(id==1848) {
                    await WaitLab();
                    await CheckHighlight(initial,other);
                    Require(mode=="preview" && decision==null && stages.IsEmpty && input.Text=="" &&
                        LabNotices().Contains(Description(initial,new Step { Op="set",Id=other.Id,Text="Manual" })),
                        "A complete typed command inherited the pending voice field.");
                    await HintLabOnset(2);
                    voice.HintLabResult(2,NotePrompt("Blue"),true);
                    await GuideWait(()=>run.Finals==2,"Speech did not continue after typed input.");
                    Require(raw==NotePrompt("Blue"),"Unexpected follow-up transcript.");
                }
                bool alternate=id==1849 || id==1850;
                bool write=id<=1843 || id==1848 || alternate;
                if(write) {
                    bool toTitle=id==1842 || id==1849;
                    var field=toTitle?other:from;
                    string value=id==1841 || alternate?"Gold":id==1848?"Blue":"Green";
                    Button entry=original,revised=original;
                    long click=submitted;
                    if(alternate) {
                        revised=await RevisionPreviewCard(initial,from,"set","Gold");
                        SwitchClick(original);
                        Require(revised!=original && ValueControl<Button>("ReviewSpokenPreview")==revised &&
                            mode=="preview" && job==null && decision==null && stages.IsEmpty && approvals==0 &&
                            run.Finals==1 && voice.OnsetVersion==sound+1 && history.SequenceEqual(recent) &&
                            saved.SequenceEqual(prefs.History),"The first correction lost its scope or ran a step.");
                        await InspectLab("","","");
                        string follow=id==1849?L("改填标题","Use Title instead"):L("核对这一步","Review this step");
                        if(id==1849)await HintLabOnset(2);
                        else input.Text=follow.Substring(0,1);
                        SwitchClick(original);SwitchClick(revised);
                        Require(!revised.IsEnabled && ValueControl<Button>("ReviewSpokenPreview")==null &&
                            input.Text==(id==1849?"":follow.Substring(0,1)) && mode=="preview" &&
                            job==null && decision==null && stages.IsEmpty,"A prior preview survived the second correction.");
                        if(id==1849) {
                            voice.HintLabResult(2,follow,true);
                            await GuideWait(()=>run.Finals==2,"Missing spoken field change after typing.");
                            Require(raw==follow && voice.CommandSession(2),"Wrong spoken field change.");
                        } else {
                            input.AppendText(follow.Substring(1));
                            CheckListeningButton(send);
                            click=labTimer.ElapsedMilliseconds;
                            SwitchClick(send);
                        }
                    }
                    if(id!=1843 && id!=1850) {
                        entry=await RevisionPreviewCard(initial,field,"set",value);
                        SwitchClick(original);
                        if(alternate)SwitchClick(revised);
                        Require(entry!=original && entry!=revised && ValueControl<Button>("ReviewSpokenPreview")==entry &&
                            mode=="preview" && job==null && decision==null && stages.IsEmpty,
                            "An old button displaced or approved the revised preview.");
                        await InspectLab(title,notes,log);
                        click=labTimer.ElapsedMilliseconds;
                        SwitchClick(entry);
                    }
                    var stale=alternate?new[]{original,revised,entry}:new[]{original,entry};
                    var accept=await FreshPreviewApproval(field,"set",value,click,stale);
                    await InspectLab(title,notes,log);
                    Require(stages.IsEmpty && approvals==0,"A draft or double click reached a provider.");
                    await Review("set",field.Name,value);
                    if(toTitle) { title=value;log=" subject"; }
                    else { notes=value;log=" notes"; }
                    Require(previous!=null && previous.Text==value && previous.RuntimeKey==field.RuntimeKey,
                        "The typed revision wrote to the wrong field.");
                    SwitchClick(accept);SwitchClick(entry);
                    if(alternate)SwitchClick(revised);
                } else {
                    await WaitLab();
                    Require(job==null && decision==null && mode=="preview" &&
                        ValueControl<Button>("ReviewSpokenPreview")==null && previous==null,
                        "An invalid or expired reference produced a preview or approval / "+LabNotices());
                }
                SwitchClick(original);
                await InspectLab(title,notes,log);
                bool secondPhrase=id==1848 || id==1849;
                Require(run.Error==null && run.Finals==(secondPhrase?2:1) && live && recording && voice.CommandSession() &&
                    voiceGeneration==gen && commandRoute==route && voice.OnsetVersion==sound+(id==1846 || secondPhrase?2:1) &&
                    !PendingSpeech && heardViews.Count==0 && !takeover.Armed && job==null && decision==null &&
                    ValueControl<Button>("ReviewSpokenPreview")==null && approvals==(write?1:0) && cancellations==0 &&
                    string.Join(" ",stages)==(write || id==1844?DirectEditStages:"") &&
                    ((id>1843 && !alternate) || (history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History))),
                    "Unexpected edit, history or speech state / "+LabNotices());
                if(native)CheckOfflineCommandWorker(true);
                elapsed=labTimer.ElapsedMilliseconds-submitted;
                Console.WriteLine("Typed preview case={0} preserved_session=True approvals={1} finals={2} events=[{3}]",
                    native?offlineCase:id,approvals,run.Finals,events);
            } finally {
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                voice.PhraseStarted-=onset;voice.CommandSegmentClosed-=boundary;voice.PhraseReady-=final;
                voice.PhraseMissed-=miss;voice.Error-=fail;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Typed preview retained the session.");
            if(native)CheckOfflineCommandWorker(false);
        }

        async Task PreviewRevisionLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && id>=1534 && id<=1539 && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="preview" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                voice.CaptureReleased && !recording && !live && job==null && decision==null && !takeover.Armed &&
                !LiveInputActive && Desktop.FieldEditProbe==null,"Expected idle private Preview form.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool spoken=id==1539,success=id==1534 || spoken;
            if(!spoken) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(Ui.Chinese?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1"),"Unexpected speech profile.");
            prefs.KeepHistory=true;
            bool seed=success || id==1536,append=id==1536,correct=id<=1536 || spoken;
            string title=seed?"Old":"",notes=append?"Seed-":"",log=append?" notes":"";
            if(append)initial=await ChangeValueFixture(initial,notes);
            labTimer.Start();
            if(seed) {
                SelectMode("background");
                await SendLab(L("在标题填入 Old","Fill Title with Old"));
                await Review("set",L("标题","Title"),title);
                log+=" subject";
                initial=await InspectLab(title,notes,log);
                SelectMode("preview");
            }
            int prior=approvals;
            var field=One(initial,"field",L("备注","Notes"));
            string prompt=append?L("在备注追加 Red","Append Notes with Red"):NotePrompt("Red");
            string change=L("改成 Gold","Change to Gold");
            bool cn=Ui.Chinese;
            var clips=spoken?await Task.Run(()=>new[]{SpokenDesktop.Synthesize(cn,prompt),
                SpokenDesktop.Synthesize(cn,change)}):null;
            var stages=new ConcurrentQueue<string>();
            var finals=new List<string>();
            long end=-1,final=-1;
            Action<int,string> heard=(n,text)=>{
                final=labTimer.ElapsedMilliseconds;
                if(spoken)Console.WriteLine("Preview phrase lang={0} phrase={1} final_vs_end_ms={2} transcript=[{3}]",
                    L("zh","en"),n,final-end,text);
                finals.Add(n+" "+text);
            };
            voice.PhraseReady+=heard;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                await BeginHandsFree();
                Require(!seed || (prior==1 && previous!=null && previous.Text==title &&
                    previous.RuntimeKey==One(initial,"field",L("标题","Title")).RuntimeKey),
                    "No competing previously approved Title edit.");
                int version=voice.OnsetVersion,generation=voiceGeneration;
                if(spoken) {
                    long start=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(clips[0],true);
                    end=start+labSpeech.SpeechEnd;
                    await GuideWait(()=>finals.Count>0,"No first preview transcript.",25000);
                    Require(final>=end && voice.OnsetVersion==version+1 && voice.CommandSession(1) &&
                        Words(finals[0])==Words("1 "+prompt),"First preview transcription mismatch.");
                } else {
                    await HintLabOnset(1);
                    voice.HintLabResult(1,prompt,true);
                }
                var original=await RevisionPreviewCard(initial,field,append?"append":"set","Red");
                var entry=original;
                var history=recent.ToArray();
                var saved=prefs.History.ToArray();
                await InspectLab(title,notes,log);
                Require(stages.IsEmpty && finals.Count==1 && (spoken || finals[0]=="1 "+prompt),"Unexpected action before revision.");
                if(id==1535) {
                    var changed=await ChangeValueFixture(initial,"External");
                    var same=One(changed,"field",field.Name);
                    Require(Rules.SameControl(field,same) && same.ValueHash!=field.ValueHash,"Expected same changed Notes.");
                    notes="External";log=" notes";
                }
                if(correct) {
                    if(spoken) {
                        long start=labTimer.ElapsedMilliseconds;
                        labSpeech.Say(clips[1],true);
                        end=start+labSpeech.SpeechEnd;
                        await GuideWait(()=>PendingSpeech && spokenTurn.Phrase==2,"No second speech onset.");
                    } else await HintLabOnset(2);
                    SwitchClick(original);
                    Require(mode=="preview" && job==null && decision==null,"The previous preview survived onset.");
                    if(!spoken)voice.HintLabResult(2,change,true);
                    await GuideWait(()=>finals.Count==2 && !PendingSpeech && (job==null || decision!=null),
                        "Revision did not settle.",spoken?25000:8000);
                    if(spoken)Require(final>=end && voice.OnsetVersion==version+2 && voice.CommandSession(2) &&
                        voiceGeneration==generation && Words(finals[1])==Words("2 "+change),"Revision transcription mismatch.");
                    if(success) {
                        entry=await RevisionPreviewCard(initial,field,"set","Gold");
                        Require(entry!=original,"Revision reused the old preview button.");
                        if(spoken)Console.WriteLine("Preview correction lang={0} seen_vs_end_ms={1}",
                            L("zh","en"),labTimer.ElapsedMilliseconds-end);
                    } else {
                        string refusal=id==1535?L("无法核实这次修改","Cannot verify this change"):
                            L("找不到仍然有效的上一步","No matching previous step");
                        Require(LabNotices().Contains(refusal),"Missing local refusal / "+LabNotices());
                        entry=null;
                    }
                    SwitchClick(original);
                    Require(mode=="preview" && job==null && decision==null && !takeover.Armed &&
                        ValueControl<Button>("ReviewSpokenPreview")==entry,"Stale Red preview displaced the revision.");
                    await InspectLab(title,notes,log);
                }
                if(entry!=null) {
                    string value=success?"Gold":"Red";
                    long click=labTimer.ElapsedMilliseconds;
                    SwitchClick(entry);
                    await GuideWait(()=>decision!=null,"Missing separate approval.",8000);
                    CheckValueCard(field,"set",value,false);
                    var pending=decision;
                    var accept=SteeringApproval();
                    Require(mode=="background" && !accept.IsEnabled && proposalAnchor!=null &&
                        proposalAnchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal),"Wrong review scope.");
                    SwitchClick(accept);
                    Require(!pending.Task.IsCompleted,"A double click authorized the edit.");
                    await GuideWait(()=>accept.IsLoaded && accept.IsEnabled,"Approval remained disabled.",8000);
                    Require(labTimer.ElapsedMilliseconds-click>=Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime),
                        "Missing double-click guard.");
                    SwitchClick(original);SwitchClick(entry);
                    Require(decision==pending && !pending.Task.IsCompleted && stages.IsEmpty,"Old entry affected approval.");
                    if(id==1537) {
                        voice.Finish();
                        await GuideWait(()=>!recording && !live && voice.CaptureReleased && !voice.CommandSession() &&
                            pending.Task.IsCompleted && job==null,"Natural capture end retained approval.",8000);
                        Require(!pending.Task.Result,"Natural capture end authorized a write.");
                    } else {
                        if(id==1538) {
                            await ChangeValueFixture(initial,"External");
                            notes="External";log=" notes";
                        }
                        await Review("set",field.Name,value);
                        if(success) {
                            notes=value;log+=" notes";
                            Require(previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==notes,
                                "The approved revision did not bind Notes.");
                        } else Require(LabNotices().Contains(L("窗口或控件已变化","Target changed. Preview again.")),
                            "Missing post-approval drift refusal / "+LabNotices());
                    }
                    SwitchClick(accept);SwitchClick(entry);
                }
                await Task.Delay(200);
                await InspectLab(title,notes,log);
                Require(job==null && decision==null && !PendingSpeech && heardViews.Count==0 && !takeover.Armed &&
                    approvals==prior+(success || id==1538?1:0) && history.SequenceEqual(recent) &&
                    saved.SequenceEqual(prefs.History) && !recent.Contains(change) && finals.Count==(correct?2:1) &&
                    (!correct || spoken || finals[1]=="2 "+change) && (id==1537?!live && !recording:live && recording && voice.CommandSession()),
                    "Unexpected approval, voice session or history / "+LabNotices());
                // Only Gold in 1534/1539 or the external mutation in 1535/1538 may have reached UIA.
                Require(id==1536 || id==1537?stages.IsEmpty:string.Join(" ",stages)==DirectEditStages,
                    "Unexpected edit trace / "+string.Join(" ",stages));
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Preview revision {0} seed_approvals={1} review_approvals={2} finals={3} events=[{4}]",
                    id,prior,approvals-prior,finals.Count,log);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Preview revision fixture did not close.");
        }
    }
}
