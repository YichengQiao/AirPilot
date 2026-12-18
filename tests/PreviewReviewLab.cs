// Start in the application's default Preview mode. Only 1518 uses the
// recognizers; the remaining cases drive the same silent session's callbacks.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task<Button> FreshPreviewApproval(Node field,string op,string text,long clicked,params Button[] stale)
        {
            await GuideWait(()=>decision!=null,"Missing independent preview approval.",8000);
            CheckValueCard(field,op,text,false);
            var pending=decision;
            var accept=SteeringApproval();
            Require(mode=="background" && !accept.IsEnabled && !stale.Contains(accept) && proposalAnchor!=null &&
                proposalAnchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal) &&
                ValueControl<Button>("EditSpokenValue")!=null,"Wrong approval scope, missing editor or immediate consent.");
            SwitchClick(accept); // Raising a routed event bypasses the disabled hit test.
            Require(!pending.Task.IsCompleted,"A double click armed the field edit.");
            await GuideWait(()=>accept.IsLoaded && accept.IsEnabled,"Replacement stayed disabled.",8000);
            Require(labTimer.ElapsedMilliseconds-clicked>=Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime),
                "Preview approval became usable before the double-click guard expired.");
            foreach(var button in stale)SwitchClick(button);
            Require(decision==pending && !pending.Task.IsCompleted && !takeover.Armed && approvals==0 &&
                ValueControl<Button>("ReviewSpokenPreview")==null,"An old control affected the replacement approval.");
            CheckListeningButton(accept);
            return accept;
        }

        async Task<string> ApproveSpokenPreview(Button entry,Node field,int id,string heard,long end)
        {
            bool append=id==1519;
            string op=append?"append":"set",value=id==1518?"Green":"Api";
            long click=labTimer.ElapsedMilliseconds;
            SwitchClick(entry);
            SwitchClick(entry);
            var once=await FreshPreviewApproval(field,op,value,click,entry);
            firstReview=labTimer.ElapsedMilliseconds-end;
            long firstGuard=labTimer.ElapsedMilliseconds-click;
            var first=decision;
            var edit=ValueControl<Button>("EditSpokenValue");
            if(id==1518) {
                var use=ValueControl<Button>("UseHeardValue");
                CheckListeningButton(use);
                Require((use.Content as string??"").EndsWith(heard,StringComparison.Ordinal),
                    "The original recognition was dropped in Preview.");
                click=labTimer.ElapsedMilliseconds;
                SwitchClick(use);
                await GuideWait(()=>decision!=null && decision!=first,"No review for the original transcript.");
                value=heard;
                once=await FreshPreviewApproval(field,op,value,click,entry,once,use,edit);
                Require(ValueControl<Button>("UseSuggestedValue")!=null,"No way back to the suggested display value.");
            } else if(append) {
                CheckListeningButton(edit);
                SwitchClick(edit);
                await GuideWait(()=>ValueControl<TextBox>("SpokenValueEditor")!=null,"Missing append editor.");
                var editor=ValueControl<TextBox>("SpokenValueEditor");
                Require(decision==null && editor.Text==value,"Append editor changed the proposal or retained consent.");
                value=L("点击保存","Click Save");
                editor.Text=value;
                var review=ValueControl<Button>("ReviewSpokenValue");
                click=labTimer.ElapsedMilliseconds;
                SwitchClick(review);
                once=await FreshPreviewApproval(field,op,value,click,entry,once,review,edit);
            }
            if(id!=1520)Require(first.Task.IsCompleted && !first.Task.Result && decision!=first,
                "The old proposal was not independently refused.");
            long lastGuard=labTimer.ElapsedMilliseconds-click;
            await InspectLab("",field.Value,append?" notes":"");
            long pressed=labTimer.ElapsedMilliseconds;
            await Review(op,field.Name,value,id==1520);
            elapsed=labTimer.ElapsedMilliseconds-end;
            Console.WriteLine("Preview approval case={0} first_enabled_ms={1} last_enabled_ms={2} "+
                "decision_to_settled_ms={3} action={4}",id,firstGuard,lastGuard,
                labTimer.ElapsedMilliseconds-pressed,id==1520?"cancel":"approve");
            SwitchClick(entry);SwitchClick(once);
            return id==1520?"":field.Value+value;
        }

        async Task SwitchAwayFromPreview(Button entry)
        {
            var browser=target;
            var windows=availableWindows;
            using(var app=FixtureDesktop.StartPractice(Ui.Chinese)) {
                try {
                    var note=await WaitForPractice(app);
                    availableWindows=()=>SwitchWindows(browser,note);
                    SwitchClick(targetButton);
                    await PickListeningTarget(note);
                    SwitchClick(entry);
                    await InspectPractice(note,"","");
                    Require(mode=="preview" && decision==null && job==null,"The old preview followed a different window.");
                    SwitchClick(targetButton);
                    await PickListeningTarget(browser);
                } finally { availableWindows=windows;FinishPractice(app); }
            }
        }

        async Task RejectChangedPreview(Button entry,Shot scene,Node field,bool covered)
        {
            Window cover=null;
            try {
                if(covered) {
                    // This is a separate private window, not a popup owned by Edge.
                    cover=new Window { Width=120,Height=60,WindowStyle=WindowStyle.None,ShowActivated=false,
                        Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray };
                    var handle=new WindowInteropHelper(cover);
                    cover.Show();
                    Require(PlaceGuideLab(handle.Handle,new IntPtr(-1),scene.Left+field.X,scene.Top+field.Y,
                        field.W,field.H,0x10) && !await Task.Run(()=>Desktop.GuideVisible(scene,field.Id,CancellationToken.None)),
                        "Could not independently verify field occlusion.");
                } else {
                    var changed=await ChangeValueFixture(scene,"External");
                    var same=One(changed,"field",field.Name);
                    Require(Rules.SameControl(field,same) && same.ValueHash!=field.ValueHash,
                        "The independent change must preserve field identity.");
                }
                Require(entry.IsEnabled && entry.IsVisible && overlay!=null && overlay.InPlace,
                    "The preview expired before the rejection check.");
                SwitchClick(entry);
                string warning=L("窗口或字段已变化","The window or field changed");
                await GuideWait(()=>decision!=null || (job==null && LabNotices().Contains(warning)),
                    "Missing refusal for the changed preview.",9000);
                Require(job==null && decision==null,"A changed, covered or stale field reached approval.");
            } finally { if(cover!=null)cover.Close(); }
        }

        async Task InvalidatePreview(Button entry,int id)
        {
            if(id==1521) {
                // Onset increments the capture version before its UI callback.
                voice.HintLabResult(2);
                SwitchClick(entry);
                Require(mode=="preview" && job==null && decision==null,"An onset in the UI queue was ignored.");
                await GuideWait(()=>PendingSpeech && spokenTurn.Phrase==2,"The second onset was not delivered.");
                voice.HintLabResult(2,"",true);
                await GuideWait(()=>!PendingSpeech && heardViews.Count==0,"A rejected phrase stayed current.");
            } else if(id==1522) {
                input.Text="Unsent draft";
                SwitchClick(entry);
                Require(input.Text=="Unsent draft" && job==null && mode=="preview","A preview consumed the draft.");
                input.Clear();
            } else if(id==1523) {
                SwitchClick(handsFree);
                await GuideWait(()=>voice.CaptureReleased && !recording && !live,"Listening did not stop.");
                await BeginHandsFree();
            } else if(id==1525)await SwitchAwayFromPreview(entry);
            else if(id==1528) {
                var marker=overlay;
                await GuideWait(()=>!marker.IsVisible && overlay==null,"Preview marker did not expire.",12000);
            }
            SwitchClick(entry);
            await Task.Delay(150);
            Require(mode=="preview" && job==null && decision==null && !takeover.Armed &&
                ValueControl<Button>("ReviewSpokenPreview")==null,"A stale preview could be reopened.");
        }

        async Task PreviewReviewLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && FixtureDesktop.IsPreviewReviewCase(id) &&
                Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && !initialPin &&
                mode=="preview" && prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                Desktop.FieldEditProbe==null,"Expected the default private Preview session.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool spoken=id==1518,append=id==1519,write=spoken || append;
            if(!spoken) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(Ui.Chinese?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1"),"Wrong recognizer profile.");
            prefs.KeepHistory=true;
            if(id==1520)prefs.Review=false; // This handoff must always ask before writing.
            string notes=append?"Seed-":"",log=append?" notes":"";
            if(append)initial=await ChangeValueFixture(initial,notes);
            var field=One(initial,"field",L("备注","Notes"));
            string prompt=append?L("在备注追加 Api","Append Notes with Api"):NotePrompt(spoken?"Green":"Api");
            if(id==1527)prompt+=L("，然后点击保存",", then click Save");
            var pcm=spoken?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,prompt)):null;
            var stages=new ConcurrentQueue<string>();
            string transcript=null,error=null;
            int finals=0;
            long finalAt=-1;
            Action<int,string> heard=(n,text)=>{ finals++;transcript=text;finalAt=labTimer.ElapsedMilliseconds; };
            Action<string> failed=s=>error=s;
            voice.PhraseReady+=heard;voice.Error+=failed;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int version=voice.OnsetVersion,generation=voiceGeneration;
                long start=labTimer.ElapsedMilliseconds,end=start;
                if(spoken) {
                    labSpeech.Say(pcm,true);
                    end=start+labSpeech.SpeechEnd;
                } else {
                    await HintLabOnset(1);
                    voice.HintLabResult(1,prompt,true);
                }
                await GuideWait(()=>error!=null || (finals>0 && (job==null || decision!=null)),
                    "No completed spoken preview.",25000);
                string raw=spoken?Regex.Match(transcript??"",@"[Gg]reen[。.]?\z").Value:"Api";
                Require(error==null && finals==1 && voice.OnsetVersion==version+1 && voice.CommandSession(1) &&
                    (spoken?finalAt>=end && raw.Length>0 && raw!="Green" && Words(transcript)==Words(prompt):transcript==prompt) &&
                    mode=="preview" && job==null && decision==null && !takeover.Armed && previous==null &&
                    LabNotices().Contains(L("仅预览","Preview only")),"Unexpected preview / "+error+" / "+LabNotices());
                if(!spoken)end=finalAt;
                var history=recent.ToArray();
                var saved=prefs.History.ToArray();
                var entry=ValueControl<Button>("ReviewSpokenPreview");
                if(id==1527) {
                    var save=new Step { Op="click",Id=One(initial,"button",L("保存","Save")).Id };
                    Require(entry==null && LabNotices().Contains(Description(initial,save)),
                        "A compound plan offered the single-field shortcut or lost its second step.");
                } else {
                    await GuideWait(()=>overlay!=null && overlay.Painted && overlay.InPlace && !overlay.SpeechHint,
                        "No final preview marker.");
                    await CheckHighlight(initial,field);
                    CheckListeningButton(entry);
                    long preview=labTimer.ElapsedMilliseconds;
                    Require(entry.Content as string==L("切换到后台并核对","Review in Background") &&
                        LabNotices().Contains(Description(initial,new Step { Op=append?"append":"set",
                            Id=field.Id,Text=spoken?"Green":"Api" })),"Wrong preview action or review entry.");
                    await InspectLab("",notes,log);
                    Require(stages.IsEmpty,"A field edit started before the preview was accepted.");
                    if(spoken)ListeningSnapshot("spoken-preview");
                    if(id<=1520) {
                        notes=await ApproveSpokenPreview(entry,field,id,raw,end);
                        if(write)log+=" notes";
                    } else if(id==1524 || id==1526) {
                        await RejectChangedPreview(entry,initial,field,id==1526);
                        if(id==1524) { notes="External";log=" notes"; }
                        SwitchClick(entry);
                    } else {
                        await InvalidatePreview(entry,id);
                        if(id==1528)Require(labTimer.ElapsedMilliseconds-finalAt>=8000,
                            "The marker disappeared before its natural timeout.");
                    }
                    Console.WriteLine("Spoken preview {0} lang={1} source={2} final_vs_end_ms={3} preview_vs_end_ms={4} transcript=[{5}]",
                        id,L("zh","en"),spoken?"synthetic":"controlled",finalAt-end,preview-end,transcript);
                }
                await Task.Delay(200);
                await InspectLab("",notes,log);
                Require(error==null && finals==1 && approvals==(write?1:0) && cancellations==(id==1520?1:0) &&
                    job==null && decision==null && !takeover.Armed && !PendingSpeech && heardViews.Count==0 &&
                    recording && live && voice.CommandSession() && (id==1523 || id==1525 || generation==voiceGeneration) &&
                    history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History),
                    "Unexpected approval, history or voice restart / "+LabNotices());
                // 1524 has exactly one independent fixture write to External.
                Require((write || id==1524?string.Join(" ",stages)==DirectEditStages:stages.IsEmpty) &&
                    (spoken?previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==notes:previous==null),
                    "Unexpected native writes or edit context / "+string.Join(" ",stages));
                if(elapsed<0)elapsed=labTimer.ElapsedMilliseconds-end;
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Preview fixture did not close.");
        }
    }
}
