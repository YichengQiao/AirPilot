// Two real command lifetimes on a private, silent capture. Hold only the
// recognition callbacks or a fixture UIA read. No recognition service is used.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Case 1810: the first final has reached Dispatch, but its tree has
        // not returned. Never wait for the UI thread inside a UIA callback.
        async Task InterruptQuickPreview(Target browser,string first)
        {
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int failed=0,resumed=0;
            Require(Desktop.CopyLabRead==null && speechRead==null,"A previous UIA read is still in flight.");
            Desktop.CopyLabRead=t=>{
                if(t.Handle!=browser.Handle || t.Pid!=browser.Pid || !entered.TrySetResult(true))return;
                if(Dispatcher.CheckAccess() || !release.Task.Wait(6000))Interlocked.Increment(ref failed);
                Interlocked.Increment(ref resumed);
            };
            try {
                QueuedCaption(1,first,true)();
                await GuideWait(()=>entered.Task.IsCompleted,"The first command never started a UIA read.");
                Require(job!=null && !job.IsCancellationRequested && decision==null && !PendingSpeech &&
                    spokenPreview==null && overlay==null && Volatile.Read(ref resumed)==0,
                    "The first preview escaped before its tree read.");
                var lease=job.Token;
                QueuedCaption(2,null)();
                Require(lease.IsCancellationRequested && PendingSpeech && spokenTurn.Phrase==2 &&
                    overlay==null && spokenPreview==null && Volatile.Read(ref resumed)==0,
                    "Second onset did not interrupt the pending preview.");
            } finally {
                Desktop.CopyLabRead=null;
                release.TrySetResult(true);
            }
            await GuideWait(()=>Volatile.Read(ref resumed)==1 && job==null && heardViews.ContainsKey(2) &&
                heardViews[2].IsCompleted,"The interrupted preview or the next baseline did not finish.");
            Require(Volatile.Read(ref failed)==0 && await heardViews[2]!=null && voice.CommandSession(2),
                "The read timed out, ran on the dispatcher or lost the next baseline.");
        }

        async Task QuickCorrectionLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && ((id>=1803 && id<=1806) || id==1809 || id==1810) &&
                Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && !initialPin &&
                mode=="background" && prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null && Desktop.CopyLabRead==null,
                "Expected idle private command fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese);
            SelectMode("preview");
            bool success=id==1803 || id==1804 || id==1810,changeValue=id==1804;
            string first=id==1806?L("高亮备注","Highlight Notes"):NotePrompt("Green");
            string correction=changeValue?L("改成 Gold","Change to Gold"):L("改填标题","Use Title instead");
            var field=One(initial,"field",changeValue?L("备注","Notes"):L("标题","Title"));
            string value=changeValue?"Gold":"Green",title="",notes="",log="";
            int fixtureThread=0;
            var stages=new ConcurrentQueue<string>();
            var order=new List<string>();
            var finals=new List<string>();
            var layers=new HashSet<Overlay>();
            bool secondIssued=false,reviewRequested=false,wrong=false;
            Action<int> started=n=>order.Add("start"+n);
            Action<int> closed=n=>order.Add("closed"+n);
            Action<int,string> ready=(n,text)=>{ order.Add("final"+n);finals.Add(text); };
            Action<int> missed=n=>wrong=true;
            Action<string> failed=s=>wrong=true;
            EventHandler paint=delegate {
                if(reviewRequested)return;
                if(decision!=null || takeover.Armed || mode!="preview")wrong=true;
                if(overlay!=null && overlay.Painted)layers.Add(overlay);
                if((spokenPreview!=null || layers.Count!=0) && (!success || !secondIssued))wrong=true;
            };
            voice.PhraseStarted+=started;voice.CommandSegmentClosed+=closed;voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            CompositionTarget.Rendering+=paint;
            Desktop.ToggleProbe=stage=>stages.Enqueue("toggle");
            Desktop.FieldEditProbe=stage=>{
                if(Thread.CurrentThread.ManagedThreadId!=Volatile.Read(ref fixtureThread))stages.Enqueue(stage);
            };
            try {
                labTimer.Start();
                await BeginHandsFree();
                int gen=voiceGeneration,version=voice.OnsetVersion;
                var route=commandRoute;
                await HintLabOnset(1);
                voice.CaptionLabClosed(1);
                Require(order.SequenceEqual(new[]{"start1","closed1"}) && !wrong && heardViews[1].Result!=null,
                    "Missing first baseline or boundary.");
                if(id==1809) {
                    // This is the only independent fixture edit. Prove that the
                    // original field is still there and its first digest differs.
                    var baseline=heardViews[1].Result;
                    var fresh=await InspectLab("","","");
                    var titleField=One(fresh,"field",field.Name);
                    Require(Desktop.CompleteControlTree(fresh) && Rules.SameControl(field,titleField) &&
                        titleField.ValueHash==field.ValueHash && fresh.Surface==initial.Surface,
                        "Title changed before the independent fixture edit.");
                    title="User text";log=" subject";
                    var edit=new Step { Op="set",Id=titleField.Id,Text=title };
                    var receipt=await Task.Run(()=>{
                        Volatile.Write(ref fixtureThread,Thread.CurrentThread.ManagedThreadId);
                        try { return Desktop.Execute(fresh,edit,false,CancellationToken.None); }
                        finally { Volatile.Write(ref fixtureThread,0); }
                    });
                    var current=One(await InspectLab(title,"",log),"field",field.Name);
                    bool changed;
                    Require(receipt.Verified && Rules.SameControl(field,current) && current.ValueHash!=field.ValueHash &&
                        baseline.Known(current,out changed) && changed && voice.CommandSession(1) && stages.IsEmpty,
                        "Could not establish an independent edit of the same Title.");
                }
                if(id==1810)await InterruptQuickPreview(browser,first);
                else {
                    await HintLabOnset(2);
                    Require(finals.Count==0 && decision==null && job==null && overlay==null && spokenPreview==null,
                        "First final arrived before the second onset.");
                    if(id==1805) {
                        input.Text="Unsent draft";
                        input.Clear();
                        Require(PendingSpeech && spokenTurn.Typed,"Typing left the correction eligible.");
                    }
                    voice.HintLabLateFinal(1,first);
                    await GuideWait(()=>finals.Count!=0 || wrong,"The first final never arrived.");
                }
                Require(!wrong && finals.SequenceEqual(new[]{first}) && PendingSpeech && spokenTurn.Phrase==2 &&
                    voice.CommandSession(2) && voice.OnsetVersion==version+2 && decision==null && job==null &&
                    spokenPreview==null && overlay==null && input.Text.Length==0 && approvals==0 && stages.IsEmpty,
                    "The first final acted or consumed the second phrase.");
                voice.CaptionLabClosed(2);
                long sent=labTimer.ElapsedMilliseconds;
                secondIssued=true;
                QueuedCaption(2,correction,true)();
                string timeline=string.Join(" ",order);
                Require(timeline==(id==1810?"start1 closed1 final1 start2 closed2 final2":
                    "start1 closed1 start2 final1 closed2 final2") && finals.SequenceEqual(new[]{first,correction}),
                    "Wrong quick-correction delivery order / "+timeline);
                if(success) {
                    var entry=await RevisionPreviewCard(initial,field,"set",value);
                    long painted=labTimer.ElapsedMilliseconds;
                    Require(!wrong && layers.All(layer=>layer==overlay) && stages.IsEmpty &&
                        spokenPreview!=null && spokenPreview.Edit!=null &&
                        spokenPreview.ActivePhrase==2 && spokenPreview.Edit.Field.Text==value &&
                        spokenPreview.Edit.Field.Id==field.Id && approvals==0 && previous==null &&
                        voiceGeneration==gen && voice.CommandSession(2),"The preview retained an earlier field or value.");
                    await InspectLab("","","");
                    reviewRequested=true;
                    long click=labTimer.ElapsedMilliseconds;
                    SwitchClick(entry);SwitchClick(entry);
                    var accept=await FreshPreviewApproval(field,"set",value,click,entry);
                    firstReview=labTimer.ElapsedMilliseconds-click;
                    await InspectLab("","","");
                    Require(!wrong && stages.IsEmpty && approvals==0 && !takeover.Armed &&
                        decision!=null && !decision.Task.IsCompleted,"A preview or double-click approved the edit.");
                    long press=labTimer.ElapsedMilliseconds;
                    await Review("set",field.Name,value);
                    firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    elapsed=firstVerifiedMark.Value-press;
                    SwitchClick(accept);SwitchClick(entry);
                    Require(previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==value,
                        "The approved replacement was not verified on the expected field.");
                    if(changeValue) { notes=value;log=" notes"; }
                    else { title=value;log=" subject"; }
                    Console.WriteLine("Quick correction case={0} final_to_preview_ms={1} review_enabled_ms={2} "+
                        "approve_to_verified_ms={3}",id,painted-sent,firstReview,elapsed);
                } else {
                    string refusal=id==1805?L("已忽略语音","speech ignored"):
                        L("请重新指定字段和文字","Name the field and value again");
                    await GuideWait(()=>wrong || decision!=null || spokenPreview!=null || (!PendingSpeech &&
                        job==null && heardViews.Count==0 && (LabNotices().Contains(refusal) || status.Text.Contains(refusal))),
                        "No explicit quick-correction rejection.",9000);
                    Require(!wrong && job==null && decision==null && spokenPreview==null && overlay==null &&
                        previous==null && mode=="preview" && TranscriptLabButton()==null &&
                        ValueControl<Button>("ReviewSpokenPreview")==null,"A rejected correction left an active control.");
                }
                await Task.Delay(350);
                await InspectLab(title,notes,log);
                Console.WriteLine("Quick correction case={0} order=[{1}] stages=[{2}] events=[{3}] approvals={4}",
                    id,timeline,string.Join(" ",stages),events,approvals);
                Require(!wrong && string.Join(" ",order)==timeline && voice.OnsetVersion==version+2 &&
                    voiceGeneration==gen && recording && live && voice.CommandSession() && !voice.CaptureReleased &&
                    commandRoute==route && target==browser && !takeover.Armed && !LiveInputActive && job==null &&
                    decision==null && !PendingSpeech && heardViews.Count==0 && input.Text.Length==0 &&
                    approvals==(success?1:0) && cancellations==0 &&
                    (success?string.Join(" ",stages)==DirectEditStages:stages.IsEmpty),
                    "Unexpected request, voice lifetime or write after quick correction.");
            } finally {
                CompositionTarget.Rendering-=paint;
                voice.PhraseStarted-=started;voice.CommandSegmentClosed-=closed;voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;voice.Error-=failed;
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Quick correction did not release capture.");
        }
    }
}
