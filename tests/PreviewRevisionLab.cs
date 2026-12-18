// Exercise the live preview handoff using the private Edge form and the
// capture session's own callbacks. Only 1539 uses the local recognizers.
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
