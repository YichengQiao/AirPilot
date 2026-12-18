// Ordinary panel approvals on a private desktop. No recorder, global input,
// foreground activation or script bridge. The form records actual input events.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static volatile Action<string> FieldEditProbe;
        static partial void OnFieldEditStage(string stage)
        {
            var probe=FieldEditProbe;
            if(probe!=null)probe(stage);
        }

        internal static bool FieldLabActive(Target fixture)
        {
            FixtureDesktop.CheckWindow(new IntPtr(fixture.Handle),fixture.Pid);
            return GetForegroundWindow().ToInt64()==fixture.Handle;
        }
    }

    internal sealed partial class Cockpit
    {
        sealed class FieldEditTrace
        {
            internal readonly ConcurrentQueue<Tuple<string,long>> Times=new ConcurrentQueue<Tuple<string,long>>();
            internal readonly TaskCompletionSource<bool> Reached=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Resume=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Released,Lost,FixtureThread,Errors;
            internal long Approved=-1;
            internal string Order { get { return string.Join(" ",Times.Select(t=>t.Item1)); } }
            internal string Timeline { get { return string.Join(" ",Times.Select(t=>t.Item1+"="+(t.Item2-Approved))); } }
        }

        const string DirectEditStages="bound ready sending sent echo verified";
        static string EditHold(int id)
        {
            if(id==1377 || id==1378 || id==1385)return "bound";
            if(id==1379 || id==1380)return "ready";
            return id==1382?"echo":null;
        }

        static string EditStages(int id)
        {
            if(id==1384)return "classic";
            if(id==1381 || id==1383)return "bound ready sending sent";
            if(id==1382)return "bound ready sending sent echo";
            if(id==1379 || id==1380)return "bound ready";
            if(id==1377 || id==1378 || id==1385)return "bound";
            return id==1376?"":DirectEditStages;
        }

        void ObserveFieldEdit(FieldEditTrace trace,int id,string stage)
        {
            // Only 1377 changes Title to trigger the fixture's synchronous
            // edit of Notes. That call is on a different worker from the
            // parked action. Never silence the probe on the action thread.
            if(Thread.CurrentThread.ManagedThreadId==Volatile.Read(ref trace.FixtureThread))return;
            trace.Times.Enqueue(Tuple.Create(stage,labTimer.ElapsedMilliseconds));
            if(stage=="sending")return;
            if(Dispatcher.CheckAccess()) {
                Interlocked.Increment(ref trace.Errors);
                return;
            }
            if(stage=="sent" && (id==1381 || id==1383) && Interlocked.Increment(ref trace.Lost)==1)
                throw new InvalidOperationException("Simulated lost field edit receipt.");
            if(stage==EditHold(id)) {
                if(!trace.Reached.TrySetResult(true) || !trace.Resume.Task.Wait(8500))
                    throw new TimeoutException("Repeated or unreleased field edit boundary.");
                Interlocked.Increment(ref trace.Released);
            }
        }

        async Task ChangeEditPage(int id,Shot initial,FieldEditTrace trace,CancellationToken stop)
        {
            bool echo=id==1382,rename=id==1385;
            string value=echo?"Green":"",log=echo?" notes":"";
            var before=await InspectLab("",value,log);
            string label=L("备注","Notes");
            var field=One(before,"field",label);
            var doc=One(before,"document","AirPilot Lab "+labRun);
            Require(Rules.SameControl(One(initial,"field",label),field) && doc.Value==labUrl &&
                !string.IsNullOrEmpty(doc.RuntimeKey),"The original document or edit target changed too soon.");
            string title="";
            if(id==1377) {
                // driveMutation=333 sets Notes to Changed before the input
                // event on Title propagates. The original Notes HWND and
                // runtime ID must survive this independent page-side edit.
                var trigger=new Step { Op="set",Id=One(before,"field",L("标题","Title")).Id,Text="Ea" };
                var result=await Task.Run(()=>{
                    Volatile.Write(ref trace.FixtureThread,Thread.CurrentThread.ManagedThreadId);
                    try { return Desktop.Execute(before,trigger,false,stop); }
                    finally { Volatile.Write(ref trace.FixtureThread,0); }
                },stop);
                Require(result.Verified,"The page-side change was not triggered.");
                title="Ea";value="Changed";log=" notes subject";
            } else {
                var change=new Step { Op="click",Id=One(before,"button",rename?"Change lab title":"Change lab address").Id };
                await Task.Run(()=>Desktop.Execute(before,change,false,stop),stop);
                if(rename)labTitleSuffix=" renamed";
                else labUrl+="#changed";
            }
            Shot after=null;
            for(int i=0;i<12 && Volatile.Read(ref trace.Released)==0;i++) {
                await Task.Delay(50,stop);
                var observed=await Snapshot(target,false,stop);
                if(SameFixture(observed) && (!rename || (observed.Target.Title!=before.Target.Title &&
                    observed.Target.Title.Contains(doc.Name+labTitleSuffix))) &&
                    observed.Nodes.Any(n=>n.Role=="text" && n.Name=="Events"+log)) {
                    after=InspectSnapshot(observed,title,value,log);
                    break;
                }
            }
            Require(after!=null && One(after,"document",doc.Name+labTitleSuffix).RuntimeKey==doc.RuntimeKey &&
                (!rename || (One(after,"document",doc.Name+labTitleSuffix).ValueHash==doc.ValueHash &&
                    before.Surface.EndsWith(before.Target.Title,StringComparison.Ordinal) &&
                    before.Surface.Substring(0,before.Surface.Length-before.Target.Title.Length)+after.Target.Title==after.Surface)) &&
                Rules.SameControl(field,One(after,"field",label)) && (id==1377?
                    before.Surface==after.Surface && One(after,"field",label).ValueHash!=field.ValueHash:
                    before.Surface!=after.Surface && One(after,"field",label).ValueHash==field.ValueHash),
                "Could not isolate a value, title or same-document URL change.");
        }

        async Task InterruptFieldEdit(int id,Shot initial,FieldEditTrace trace)
        {
            var owner=job;
            var lease=owner.Token;
            var post=voice.Post;
            var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            int version=voice.OnsetVersion,starts=0;
            Action<int> started=n=>starts++;
            voice.PhraseStarted+=started;
            try {
                await GuideWait(()=>trace.Reached.Task.IsCompleted || job==null,"No field edit boundary.",8500);
                Require(trace.Reached.Task.IsCompleted && trace.Order==EditStages(id) && job==owner &&
                    !lease.IsCancellationRequested && decision==null && !takeover.Armed,
                    "The edit was not held before the intended check / "+trace.Order);
                if(id==1379) {
                    // The detector observes 100 ms of in-memory PCM. Hold its
                    // dispatcher callback until the original job has finished.
                    labSpeech.KeepAlive=false;
                    voice.Post=action=>{
                        if(voice.OnsetVersion==version+1 && queued.TrySetResult(action))return;
                        post(action);
                    };
                    labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                    await GuideWait(()=>queued.Task.IsCompleted,"No queued interruption.");
                    voice.Post=post;
                    Require(voice.CommandSession(1) && voice.OnsetVersion==version+1 && starts==0 &&
                        !PendingSpeech && !lease.IsCancellationRequested,"Speech did not precede the UI callback.");
                } else if(id==1380) {
                    ListeningButtons();
                    SwitchClick(stopTask);
                    Require(lease.IsCancellationRequested && recording && live && voice.CommandSession(),
                        "A held native request blocked the stop button.");
                } else await ChangeEditPage(id,initial,trace,lease);
                Require(trace.Order==EditStages(id) && Volatile.Read(ref trace.Released)==0 &&
                    (id==1380 || (job==owner && !lease.IsCancellationRequested)),
                    "The hold ended before the conflicting change was verified.");
                trace.Resume.TrySetResult(true);
                await GuideWait(()=>job==null && Volatile.Read(ref trace.Released)==1,"The held edit did not retire.",8500);
                Require(lease.IsCancellationRequested==(id==1380) && trace.Order==EditStages(id),
                    "Unexpected cancellation, dispatch or retry after conflict / "+trace.Order);
                if(id==1379) {
                    Require(starts==0 && !PendingSpeech && LabNotices().Contains(L("已停止。","Stopped.")),
                        "The pending onset did not prevent the provider call independently of the UI.");
                    post(queued.Task.Result);
                    await GuideWait(()=>starts!=0,"The queued interruption was lost.");
                    Require(starts==1 && PendingSpeech && heardViews.ContainsKey(1) && await heardViews[1]!=null,
                        "The released onset did not bind the same page.");
                    SpeechMissed(1);
                }
            } finally {
                trace.Resume.TrySetResult(true);
                voice.Post=post;
                voice.PhraseStarted-=started;
            }
        }

        async Task FieldEditLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && FixtureDesktop.IsFieldEditCase(id) &&
                Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && !initialPin &&
                prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak && mode=="background" &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                Desktop.FieldEditProbe==null,"Expected private background edit fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            var trace=new FieldEditTrace();
            bool practice=id==1384,group=id==1383,title=id==1373 || group || practice;
            bool append=id==1375,seed=id>=1374 && id<=1376,listen=id==1379 || id==1380;
            string label=title?L("标题","Title"):L("备注","Notes");
            string before=seed?"Old":"",priorLog=seed?" notes":"";
            string value=practice?"K7":id==1373?"Delta 42":append?"-42":id==1376?"Old":"Green";
            string prompt=title?L("在标题填入 ","Fill Title with ")+value:
                append?L("在备注追加 ","Append Notes with ")+value:NotePrompt(value);
            if(group)prompt+=L("，然后点击保存",", then click Save");
            long finished=-1;
            using(var app=practice?FixtureDesktop.StartPractice(Ui.Chinese,true):null) {
                try {
                    var baseline=initial;
                    if(practice) {
                        var note=await WaitForPractice(app);
                        Select(note);
                        baseline=await InspectPractice(note,"","");
                    } else if(seed) {
                        var setup=new Step { Op="set",Id=One(initial,"field",label).Id,Text=before };
                        var seeded=await Task.Run(()=>Desktop.Execute(initial,setup,false,CancellationToken.None));
                        Require(seeded.Verified,"Could not prepare the existing field text.");
                        baseline=await InspectLab("",before,priorLog);
                    }
                    if(listen) {
                        prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese);
                        await OpenLabSpeech();
                    }
                    int generation=voiceGeneration;
                    var route=commandRoute;
                    var chosen=target;
                    var field=One(baseline,"field",label);
                    Require(field.Enabled && field.Editable && field.Value==before && !field.ValueClipped &&
                        !string.IsNullOrEmpty(field.RuntimeKey) && !string.IsNullOrEmpty(field.ValueHash),"Wrong field seed.");
                    Desktop.FieldEditProbe=stage=>ObserveFieldEdit(trace,id,stage);
                    labTimer.Start();
                    input.Text=prompt;Submit(true);
                    await WaitLab();
                    firstReview=labTimer.ElapsedMilliseconds;
                    var once=SteeringApproval();
                    var all=GroupButton();
                    var consent=decision;
                    var current=reviewing;
                    Require(job!=null && consent!=null && !consent.Task.IsCompleted && proposal!=null && current!=null &&
                        proposal.Op==(append?"append":"set") && proposal.Text==value &&
                        Rules.SameControl(field,Rules.Bound(current,proposal)) && Rules.Bound(current,proposal).Value==before &&
                        SameWindowChoice(chosen,current.Target) && once.IsEnabled && once.IsVisible && (all!=null)==group &&
                        LabNotices().Contains(Description(current,proposal)) && LabNotices().Contains(WindowId(chosen)) &&
                        !takeover.Armed && trace.Times.IsEmpty,"Unexpected edit approval / "+LabNotices());
                    if(group)Require(all.IsEnabled && LabNotices().Contains(Description(current,new Step {
                        Op="click",Id=One(current,"button",L("保存","Save")).Id })),"Save was not included in the group.");
                    var untouched=practice?await InspectPractice(chosen,"",""):await InspectLab("",before,priorLog);
                    Require(decision==consent && !consent.Task.IsCompleted && trace.Times.IsEmpty &&
                        Rules.StillBound(current,untouched,proposal),"An edit preceded review or changed during review.");
                    bool active=Desktop.FieldLabActive(chosen);
                    trace.Approved=labTimer.ElapsedMilliseconds;
                    SwitchClick(group?all:once);approvals++;
                    var progress=sequenceProgress;
                    Require(consent.Task.IsCompleted && consent.Task.Result && (progress!=null)==group &&
                        takeover.Armed==group,"The independent review was not accepted as intended.");
                    if(EditHold(id)!=null)await InterruptFieldEdit(id,initial,trace);
                    else await WaitLab(consent);
                    finished=elapsed=labTimer.ElapsedMilliseconds;
                    string success=L("已读回并核对文字。","Text verified");
                    string text=LabNotices();
                    bool verified=id<=1376 || practice;
                    Require(job==null && decision==null && !takeover.Armed && mode=="background" && target==chosen &&
                        (active || !Desktop.FieldLabActive(chosen)) && trace.Order==EditStages(id) &&
                        trace.Lost==(id==1381 || group?1:0) && trace.Errors==0 && trace.Released==(EditHold(id)==null?0:1) &&
                        trace.Times.All(t=>t.Item2>=trace.Approved && t.Item2<=finished),
                        "Wrong edit stage sequence, foreground takeover or leftover task / "+trace.Order+" / "+text);
                    if(verified) {
                        firstVerifiedMark=finished;
                        Require((text.Contains(success) || (id==1376 && text.Contains("Already matches"))) &&
                            (append?previous==null:previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==value),
                            "Missing exact verification or wrong edit reference / "+text);
                    } else {
                        Require(previous==null && !text.Contains(success) && !text.Contains("Already matches"),
                            "The unverified edit left a success or reusable reference.");
                        if(EditHold(id)=="bound")Require(text.Contains("Field or page changed."),
                            "Missing refusal after a page or value change / "+text);
                        if(id>=1381 && id<=1383)Require(text.Contains(L("指令已发出，请检查目标窗口。",
                            "Write dispatched. Check the field before trying again.")),
                            "Missing warning about the unverified edit / "+text);
                        if(group)Require(progress.Verified==0 && progress.Uncertain && sequenceProgress==null &&
                            text.Contains(progress.Summary(Ui.Chinese)),"The unverified first step advanced the group / "+text);
                    }
                    SwitchClick(once);
                    if(group)SwitchClick(all);
                    await Task.Delay(650);
                    if(practice) {
                        await InspectPractice(chosen,value,"");
                        CheckCopyExit(app,CopyPractice.TitleCopy);
                        Select(browser);
                        await InspectLab("","","");
                    } else {
                        string expectedTitle=title?value:id==1377?"Ea":"";
                        bool untouchedField=(id>=1378 && id<=1380) || id==1385;
                        string expectedNotes=title?"":id==1377?"Changed":untouchedField?"":
                            append?before+value:value;
                        string expectedEvents=title?" subject":id==1377?" notes subject":
                            untouchedField?"":priorLog+(id==1376?"":" notes");
                        var observed=await InspectLab(expectedTitle,expectedNotes,expectedEvents);
                        Require(Rules.SameControl(field,One(observed,"field",label)),"Unexpected field replacement.");
                    }
                    Require(approvals==1 && cancellations==0 && trace.Order==EditStages(id) && job==null &&
                        decision==null && !takeover.Armed && !LiveInputActive && commandRoute==route &&
                        generation==voiceGeneration && live==listen && recording==listen && !PendingSpeech &&
                        heardViews.Count==0 && voice.CommandSession()==listen,"Unexpected replay, retry or recording change.");
                    Console.WriteLine("Field edit lang={0} case={1} approve_to_verified_ms={2} outcome={3} events=[{4}]",
                        L("zh","en"),id,verified?(finished-trace.Approved).ToString():"NA",
                        verified?"verified":id>=1381 && id<=1383?"unverified":"refused",events);
                } finally {
                    labTitleSuffix="";
                    trace.Resume.TrySetResult(true);
                    Desktop.FieldEditProbe=null;
                    Console.WriteLine("Field stages lang={0} case={1} approved_ms={2} finish_ms={3} stages=[{4}]",
                        L("zh","en"),id,trace.Approved,finished<0?"NA":(finished-trace.Approved).ToString(),trace.Timeline);
                    Stop();
                    labSpeech.KeepAlive=true;
                    if(app!=null)FinishPractice(app);
                }
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession() && job==null,"Capture was not released.");
        }
    }
}
