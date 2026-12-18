// One private Edge source and two separate WPF processes with identical titles.
// 1312 and 1321 synthesize commands. 1320 injects just two voiced frames at dispatch.
// Other cases deliver command callbacks over a silent test capture.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static volatile Action<Target> CopyLabRead;
        static partial void OnTreeRead(Target target)
        {
            var read=CopyLabRead;
            if(read!=null)read(target);
        }
    }

    // A final UIA read alone cannot detect an edit followed by a restore,
    // or a Save followed by an edit. Return the child's independent observation.
    internal static class CopyPractice
    {
        internal const int Draft=60,Copied=61,UserEdit=62,Unexpected=63,TitleCopy=64,TitleEdit=65;
        internal static int Run(Application app,Practice note)
        {
            int result=Draft;
            note.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((sender,e)=>{
                var box=e.OriginalSource as TextBox;
                string name=box==null?null:AutomationProperties.GetName(box);
                if(result!=Draft || box==null)result=Unexpected;
                else if(name==Ui.L("备注","Notes"))result=box.Text=="K7"?Copied:box.Text=="Delta 42"?UserEdit:Unexpected;
                else if(name==Ui.L("标题","Title"))result=box.Text=="K7"?TitleCopy:box.Text=="Delta 42"?TitleEdit:Unexpected;
                else result=Unexpected;
            }),true);
            note.AddHandler(Button.ClickEvent,new RoutedEventHandler((sender,e)=>result=Unexpected),true);
            return app.Run(note)==0?result:Unexpected;
        }
    }

    internal sealed partial class Cockpit
    {
        static void CheckCopyExit(Process child,int expected)
        {
            Require(!child.HasExited,"Practice exited early.");
            FinishPractice(child);
            Require(child.ExitCode==expected,"Unexpected note edit count, content or button event: "+child.ExitCode);
        }

        Button[] CopyWindowRows()
        {
            feed.UpdateLayout();
            return Elements(feed).OfType<Button>().Where(b=>(AutomationProperties.GetAutomationId(b)??"")
                .StartsWith("Destination window ",StringComparison.Ordinal)).ToArray();
        }

        static bool CopyRowMatches(Button row,Target window)
        {
            return row.IsEnabled && AutomationProperties.GetAutomationId(row)=="Destination window "+window.Handle &&
                Elements(row).OfType<TextBlock>().Any(t=>t.Text.Contains(WindowId(window)) && t.Text.Contains(window.Title));
        }

        async Task BeginCopySpeech(SpokenRun run,bool spoken,bool changeDuringSpeech=false,string reply=null)
        {
            string prompt=L("把代号复制到另一个窗口的备注","Copy Code to Notes in another window");
            if(!spoken) {
                prefs.PreferWindowsSpeech=false;
                prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                prefs.SpeechModel="whisper-1";
                StartVoice(true,null);
                await GuideWait(()=>voice.CommandSession() && !voice.CaptureReleased,"Missing silent copy session.");
                labTimer.Start();
                await SteeringOnset(1);
                if(changeDuringSpeech) {
                    var onset=await heardViews[1];
                    var before=await InspectLab("","","");
                    string name=L("代号","Code");
                    bool changed;
                    Require(PendingSpeech && onset.SameWindow(before) && onset.Known(One(before,"field",name),out changed) &&
                        !changed,"The first phrase did not bind the original code.");
                    await ChangeCopyCode(before);
                    var after=await InspectLab("",""," timer");
                    Require(PendingSpeech && heardViews[1].Result==onset && onset.SameWindow(after) &&
                        onset.Known(One(after,"field",name),out changed) && changed && job==null && decision==null,
                        "The same source field did not change during the open phrase.");
                }
                run.Zero=labTimer.ElapsedMilliseconds;
                SpeechReady(1,prompt);
                return;
            }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.SpeechKey=="" &&
                prefs.Locale==(Ui.Chinese?"zh-CN":"en-US") && prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1") &&
                prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl),
                "Expected both local recognizers.");
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,prompt));
            int version=voice.OnsetVersion;
            voice.PhraseStarted+=id=>{
                if(++run.Starts!=id || id!=run.Finals+1 || id>(reply==null?1:2))run.Error="Unexpected onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            voice.PhraseReady+=(id,text)=>{
                run.Final=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Copy transcript [{0}]",text);
                if(++run.Finals!=id || id!=run.Starts || Words(text)!=Words(id==1?prompt:reply))
                    run.Error="Unexpected copy transcript.";
            };
            voice.PhraseMissed+=id=>run.Error="Missing copy phrase.";
            voice.Error+=error=>run.Error=error;
            await OpenLabSpeech();
            labTimer.Start();
            labSpeech.Say(pcm,true);
            run.Zero=labSpeech.SpeechEnd;
            await GuideWait(()=>run.Error!=null || run.Finals>0,"No final copy phrase.",25000);
            Require(run.Error==null && run.Starts==1 && run.Finals==1 && voice.OnsetVersion==version+1 &&
                run.Onset>=0 && run.Onset<run.Zero && run.Final>=run.Onset,"Unexpected copy speech / "+run.Error);
            Console.WriteLine("Copy onset {0} ms, end {1} ms, final {2} ms",run.Onset,run.Zero,run.Final);
        }

        async Task ChangeCopyCode(Shot page)
        {
            var button=One(page,"button",L("四秒后换代号","Change code in 4s"));
            var step=new Step { Op="click",Id=button.Id };
            await Task.Run(()=>Desktop.Execute(page,step,false,CancellationToken.None));
            await Task.Delay(4000);
            for(int i=0;i<12;i++) {
                var now=await Snapshot(target,false,CancellationToken.None);
                if(SameFixture(now) && One(now,"field",L("代号","Code")).Value=="M4") {
                    InspectSnapshot(now,"",""," timer");return;
                }
                await Task.Delay(100);
            }
            throw new Exception("The reviewed source value did not change.");
        }

        async Task CheckCopyReview(Target browser,Target spare,Target chosen,long end,bool title=false)
        {
            await WaitLab();
            Require(job!=null && decision!=null && !decision.Task.IsCompleted && target==browser &&
                !takeover.Armed && approvals==0 && recording && live,"No independent copy review / "+LabNotices());
            if(!title)firstReview=labTimer.ElapsedMilliseconds-end;
            var run=SteeringApproval();
            var consent=decision;
            var card=((FrameworkElement)run.Parent).Parent;
            var review=string.Join("\n",Elements(card).OfType<TextBlock>().Select(t=>t.Text)).Replace("\r","");
            Require(GroupButton()==null && !review.Contains(WindowId(spare)) &&
                review.Contains(title?L("改填备注","Use Notes instead"):CopyTitleReply()) &&
                review.Contains(L("从 ","From ")+WindowId(browser)+" · "+L("代号","Code")) &&
                review.Contains(L("到 ","To ")+WindowId(chosen)+" · "+(title?L("标题","Title"):L("备注","Notes"))) &&
                review.Split('\n').Contains("K7") && review.Contains(L("写入后的完整内容","Full result")+"\nK7"),
                "Incomplete or misdirected copy review / "+review);
            if(!run.IsEnabled) {
                SwitchClick(run);
                Require(!consent.Task.IsCompleted,"A click through the picker authorized a write.");
            }
            await GuideWait(()=>run.IsEnabled && run.IsLoaded,"The copy approval did not become available.");
            Require(decision==consent && !consent.Task.IsCompleted && CopyWindowRows().Length==0,
                "Destination choice survived or approved the review.");
        }

        // No InspectPractice calls here. Metadata and child exit records suffice,
        // so even one read of a note tree (including a replacement) is a failure.
        async Task RejectBeforeCopy(int id,Target browser,Process left,Target first,Process right,Target second)
        {
            int enumerations=0,foreignReads=0,browserReads=0;
            availableWindows=()=>{
                Interlocked.Increment(ref enumerations);
                return SwitchWindows(browser,first,second)
                    .OrderBy(t=>t.Handle==browser.Handle?0:t.Handle==first.Handle?1:2).ToList();
            };
            Desktop.CopyLabRead=t=>{
                if(t.Handle==browser.Handle && t.Pid==browser.Pid && t.Born==browser.Born)
                    Interlocked.Increment(ref browserReads);
                else Interlocked.Increment(ref foreignReads);
            };
            bool during=id==1318;
            var run=new SpokenRun();
            await BeginCopySpeech(run,false,during);
            int generation=voiceGeneration;
            await GuideWait(()=>job==null || decision!=null || CopyWindowRows().Length!=0,
                "The copy did not reach a refusal or a window choice.",8500);
            Process replacement=null;
            try {
                if(!during) {
                    var rows=CopyWindowRows();
                    Require(job!=null && decision==null && rows.Length==2 && CopyRowMatches(rows[0],first) &&
                        CopyRowMatches(rows[1],second) && Volatile.Read(ref foreignReads)==0,
                        "The stale choice was not bound to the second note.");
                    var owner=job;
                    var token=owner.Token;
                    CheckCopyExit(right,CopyPractice.Draft);
                    replacement=FixtureDesktop.StartPractice(Ui.Chinese,true);
                    var other=await WaitForPractice(replacement);
                    Require(other.Born!=second.Born && other.Title==second.Title && !Desktop.Current(second) &&
                        owner==job && decision==null && CopyWindowRows().SequenceEqual(rows) && rows[1].IsEnabled,
                        "The original row did not survive the same-title process replacement.");
                    second=other;
                    int before=Volatile.Read(ref browserReads);
                    SwitchClick(rows[1]);
                    await WaitLab();
                    Require(!token.IsCancellationRequested && Volatile.Read(ref browserReads)>before &&
                        job==null && decision==null,"The stale choice timed out or reached a review.");
                    SwitchClick(rows[1]);
                }
                elapsed=labTimer.ElapsedMilliseconds-run.Zero;
                await Task.Delay(650);
                await InspectLab("","",during?" timer":"");
                var notices=LabNotices();
                string reason=during?L("无法核实唯一且未变化的来源字段","No unique, unchanged source."):
                    L("无法核实所选目标窗口，未复制。","Could not verify the selected destination. Nothing copied.");
                Require(Volatile.Read(ref enumerations)==(during?0:1) && Volatile.Read(ref foreignReads)==0 &&
                    target==browser && live && recording && voiceGeneration==generation && voice.CommandSession() &&
                    !PendingSpeech && heardViews.Count==0 && !takeover.Armed && !picker && CopyWindowRows().Length==0 &&
                    job==null && decision==null && previous==null && overlay==null && approvals==0 &&
                    notices.Contains(reason) && !notices.Contains("K7") && !notices.Contains("M4"),
                    "Expected refusal without reading or exposing note contents / "+notices);
                CheckCopyExit(left,CopyPractice.Draft);
                CheckCopyExit(replacement??right,CopyPractice.Draft);
                Console.WriteLine("Copy case={0} window_lists={1} note_reads=0 approvals=0 edits=0 saves=0",id,enumerations);
            } finally { if(replacement!=null)using(replacement)FinishPractice(replacement); }
        }

        // The app has an accepted review but has not yet written. Delay only
        // voice dispatch, not the UIA worker or the completion of the old job.
        async Task InterruptCopyBeforeWrite(Target browser,Target chosen,Button accept)
        {
            var consent=decision;
            var token=job.Token;
            var count=Desktop.CopyLabRead;
            var post=voice.Post;
            var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            int version=voice.OnsetVersion,posted=0,delivered=0,reads=0,sourceReads=0,armed=0;
            long detected=voice.DetectedAt;
            // The original request used callbacks, so the first real PCM
            // onset has ID 1. Do not feed a quiet tail that would invoke ASR.
            labSpeech.KeepAlive=false;
            Action<int> received=phrase=>delivered=phrase;
            voice.PhraseStarted+=received;
            try {
                voice.Post=action=>{
                    if(Interlocked.Increment(ref posted)==1)queued.TrySetResult(action);
                    else post(action);
                };
                Desktop.CopyLabRead=t=>{
                    count(t);
                    if(t.Pid==browser.Pid)Interlocked.Increment(ref sourceReads);
                    if(t.Pid!=chosen.Pid || t.Handle!=chosen.Handle || t.Born!=chosen.Born)return;
                    if(Interlocked.Increment(ref reads)!=1 || Dispatcher.CheckAccess() ||
                        !consent.Task.IsCompleted || !consent.Task.Result || Volatile.Read(ref sourceReads)==0 ||
                        token.IsCancellationRequested || voice.OnsetVersion!=version)
                        throw new InvalidOperationException("Unexpected copy dispatch order.");
                    labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                    if(!queued.Task.Wait(3000))throw new TimeoutException("No queued audio onset.");
                    if(voice.OnsetVersion==version+1 && voice.CommandSession(1) && !token.IsCancellationRequested)
                        Interlocked.Exchange(ref armed,1);
                };
                SwitchClick(accept);approvals++;
                await WaitLab(consent);
                Require(Volatile.Read(ref armed)==1 && Volatile.Read(ref reads)==1 && Volatile.Read(ref posted)==1 &&
                    consent.Task.Result && job==null && decision==null && !token.IsCancellationRequested &&
                    voice.OnsetVersion==version+1 && voice.DetectedAt==detected && delivered==0 && !PendingSpeech &&
                    LabNotices().Contains(L("已停止。","Stopped.")),
                    "The pending audio onset did not stop the native write before UI cancellation.");
                SwitchClick(accept);
                voice.Post=post;
                post(queued.Task.Result);
                await GuideWait(()=>delivered!=0,"The queued audio onset was not delivered.");
                Require(delivered==1 && voice.DetectedAt>detected && PendingSpeech && heardViews.ContainsKey(1) &&
                    await heardViews[1]!=null && job==null && decision==null && !token.IsCancellationRequested,
                    "The released onset lost the source or revived the old approval.");
                SpeechMissed(1);
                await GuideWait(()=>!PendingSpeech && heardViews.Count==0 && sampling==null && speechRead==null,
                    "The new onset left a pending observation.");
                Console.WriteLine("Copy onset before write: queued=1 stopped_before_ui=True job_token_canceled=False delivered=1");
            } finally {
                voice.Post=post;
                voice.PhraseStarted-=received;
                Desktop.CopyLabRead=count;
            }
        }

        // The first post-approval source check has already passed. Hold only
        // the chosen note's UIA walk while the fixture changes its own Code.
        async Task ChangeCodeDuringCopy(Shot page,Target chosen,Button approve)
        {
            var consent=decision;
            var token=job.Token;
            var offer=copyOffer;
            var count=Desktop.CopyLabRead;
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int before=0,after=0,blocked=0,resumed=0,sound=voice.OnsetVersion;
            Require(FixtureDesktop.PrivateWorker && offer!=null && offer.Current &&
                SameWindowChoice(page.Target,target) && One(page,"field",L("代号","Code")).Value=="K7",
                "Expected a current one-time offer and the original source.");
            Desktop.CopyLabRead=t=>{
                count(t);
                if(SameWindowChoice(t,page.Target)) {
                    if(Volatile.Read(ref resumed)!=0)Interlocked.Increment(ref after);
                    else if(!entered.Task.IsCompleted)Interlocked.Increment(ref before);
                }
                if(!SameWindowChoice(t,chosen) || Interlocked.Increment(ref blocked)!=1)return;
                if(Dispatcher.CheckAccess() || !consent.Task.IsCompleted || !consent.Task.Result ||
                    Volatile.Read(ref before)==0 || token.IsCancellationRequested)
                    throw new InvalidOperationException("Wrong post-approval copy order.");
                entered.TrySetResult(true);
                if(!release.Task.Wait(12000) || !release.Task.Result)
                    throw new InvalidOperationException("Failed to stage the source change.");
                Interlocked.Exchange(ref resumed,1);
            };
            try {
                SwitchClick(approve);approvals++;
                await GuideWait(()=>entered.Task.IsCompleted || job==null,"The destination read did not start.",8000);
                Require(entered.Task.IsCompleted && job!=null,"The approved copy did not reach the destination.");
                await ChangeCopyCode(page);
                Require(job!=null && !token.IsCancellationRequested && offer.Current && voice.OnsetVersion==sound &&
                    Volatile.Read(ref resumed)==0,"The copy expired or ended during the controlled change.");
                release.TrySetResult(true);
                await WaitLab(consent);
                Console.WriteLine("Copy drift case=1912 before={0} resumed={1} source_rechecks={2} claimed={3}",
                    before,resumed,after,consent.Task.Result);
                Require(job==null && Volatile.Read(ref resumed)==1 && !token.IsCancellationRequested && offer.Current &&
                    voice.OnsetVersion==sound && Volatile.Read(ref after)>0,
                    "No fresh source observation between destination binding and dispatch / "+LabNotices());
            } finally {
                release.TrySetResult(false);
                Desktop.CopyLabRead=count;
            }
        }

        async Task SpokenWindowCopyLab(Shot initial,int id)
        {
            FixtureDesktop.CheckSwitchDesktop();
            Require(labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && SameFixture(initial),
                "Missing isolated speech source.");
            var browser=target;
            var available=availableWindows;
            var run=new SpokenRun();
            using(var left=FixtureDesktop.StartPractice(Ui.Chinese,true)) {
                Process right=null,replacement=null;
                try {
                    var first=await WaitForPractice(left);
                    right=FixtureDesktop.StartPractice(Ui.Chinese,true);
                    var second=await WaitForPractice(right);
                    Require(first.Pid!=second.Pid && first.Handle!=second.Handle && first.Title==second.Title,
                        "Expected two independent same-title notes.");
                    if(id==1318 || id==1319) {
                        await RejectBeforeCopy(id,browser,left,first,right,second);
                        return;
                    }
                    await InspectPractice(first,"","");
                    await InspectPractice(second,"","");
                    int enumerations=0;
                    availableWindows=()=>{
                        Interlocked.Increment(ref enumerations);
                        return SwitchWindows(browser,first,second)
                            .OrderBy(t=>t.Handle==browser.Handle?0:t.Handle==first.Handle?1:2).ToList();
                    };
                    int spareReads=0,chosenReads=0;
                    Desktop.CopyLabRead=t=>{
                        if(t.Pid==first.Pid)Interlocked.Increment(ref spareReads);
                        if(t.Pid==second.Pid)Interlocked.Increment(ref chosenReads);
                    };
                    await BeginCopySpeech(run,id==1312 || id==1321,reply:id==1321?CopyTitleReply():null);
                    int generation=voiceGeneration;
                    await GuideWait(()=>CopyWindowRows().Length>0 || job==null || decision!=null,
                        "Missing destination choice.",8500);
                    var rows=CopyWindowRows();
                    Require(job!=null && decision==null && target==browser && live && recording && !picker &&
                        rows.Length==2 && CopyRowMatches(rows[0],first) && CopyRowMatches(rows[1],second) &&
                        Volatile.Read(ref spareReads)==0 && Volatile.Read(ref chosenReads)==0 && !takeover.Armed,
                        "Wrong choices or premature note access / "+LabNotices());
                    Console.WriteLine("Copy choices at {0} ms after phrase end. Neither note read.",labTimer.ElapsedMilliseconds-run.Zero);
                    SwitchClick(rows[1]);
                    await CheckCopyReview(browser,first,second,run.Zero);
                    SwitchClick(rows[0]); // a retired same-title row must not redirect review
                    Require(Volatile.Read(ref spareReads)==0 && Volatile.Read(ref chosenReads)>0,
                        "Expected a tree read only for the chosen note.");
                    Desktop.CopyLabRead=null;
                    var consent=decision;
                    var accept=SteeringApproval();
                    var token=job.Token;
                    var before=await InspectLab("","","");
                    await InspectPractice(first,"","");
                    var scene=await InspectPractice(second,"","");
                    if(id>=1321 && id<=1332) {
                        await CopyRevisionLab(id,run,browser,first,second,left,right,rows,before,scene,generation);
                        Require(Volatile.Read(ref enumerations)==1,"A correction enumerated windows again.");
                        return;
                    }
                    if(id==1313)await ChangeCopyCode(before);
                    if(id==1314) {
                        CheckCopyExit(right,CopyPractice.Draft);
                        replacement=FixtureDesktop.StartPractice(Ui.Chinese,true);
                        var other=await WaitForPractice(replacement);
                        Require(other.Title==second.Title && other.Born!=second.Born,"Expected a replacement process.");
                        second=other;
                        await InspectPractice(second,"","");
                    }
                    if(id==1315) {
                        var edit=new Step { Op="set",Id=One(scene,"field",L("备注","Notes")).Id,Text="Delta 42" };
                        var receipt=await Task.Run(()=>Desktop.Execute(scene,edit,false,CancellationToken.None));
                        Require(receipt.Verified,"Could not stage a destination edit.");
                        await InspectPractice(second,"","Delta 42");
                    }
                    Require(consent==decision && !consent.Task.IsCompleted && accept.IsEnabled && !token.IsCancellationRequested,
                        "The approval changed before the decision.");
                    int sourceChecks=0,destinationChecks=0;
                    Desktop.CopyLabRead=t=>{
                        if(t.Pid==browser.Pid)Interlocked.Increment(ref sourceChecks);
                        if(t.Pid==first.Pid)Interlocked.Increment(ref spareReads);
                        if(t.Pid==second.Pid)Interlocked.Increment(ref destinationChecks);
                    };
                    if(id==1320) {
                        await InterruptCopyBeforeWrite(browser,second,accept);
                    } else if(id==1912) {
                        await ChangeCodeDuringCopy(before,second,accept);
                    } else if(id==1317) {
                        var onset=SteeringOnset(2);
                        Require(token.IsCancellationRequested,"A new onset left the copy live.");
                        SwitchClick(accept);
                        await onset;
                        SpeechMissed(2);
                        cancellations++;
                    } else if(id==1316) {
                        SwitchClick(Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("取消","Cancel")));
                        cancellations++;
                    } else {
                        SwitchClick(accept);approvals++;
                    }
                    await WaitLab(consent);
                    elapsed=labTimer.ElapsedMilliseconds-run.Zero;
                    Require(consent.Task.IsCompleted && consent.Task.Result==(approvals==1) && job==null && decision==null,
                        "Copy review hung or reached another decision.");
                    SwitchClick(accept);SwitchClick(rows[1]);
                    await Task.Delay(650);
                    Desktop.CopyLabRead=null;
                    Require(Volatile.Read(ref spareReads)==0 && (approvals==0 || Volatile.Read(ref sourceChecks)>0) &&
                        (id==1320?Volatile.Read(ref destinationChecks)==1:
                            (Volatile.Read(ref destinationChecks)>0)==(id==1312 || id==1315 || id==1912)),
                        "Unexpected window access after the decision.");
                    await InspectLab("","",id==1313 || id==1912?" timer":"");
                    await InspectPractice(first,"","");
                    await InspectPractice(second,"",id==1312?"K7":id==1315?"Delta 42":"");
                    string outcome=LabNotices();
                    if(id==1313 || id==1912)Require(outcome.Contains(L("来源已变化，未复制。","Source changed. Nothing copied.")),
                        "The changed code was not explicitly rejected.");
                    Require(run.Error==null && target==browser && recording && live && voiceGeneration==generation &&
                        voice.CommandSession() && !voice.CaptureReleased && !picker && job==null && previous==null &&
                        !PendingSpeech && heardViews.Count==0 && !takeover.Armed && decision==null && overlay==null &&
                        !recent.Any(s=>s.Contains("K7")) && !prefs.History.Any(s=>s.Contains("K7")) &&
                        outcome.Contains(L("已写入并读回核对。","Copied and verified."))==(id==1312),
                        "Wrong copy result or retained authority / "+outcome);
                    CheckCopyExit(left,CopyPractice.Draft);
                    CheckCopyExit(replacement??right,id==1312?CopyPractice.Copied:id==1315?CopyPractice.UserEdit:CopyPractice.Draft);
                    if(id==1320) {
                        Stop();
                        await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Test capture did not close.");
                        Require(!recording && !live && !PendingSpeech && heardViews.Count==0 && job==null &&
                            decision==null && previous==null && !takeover.Armed,"Authority survived capture cleanup.");
                    }
                    Console.WriteLine("Copy case={0} review_ms={1} result_ms={2} copy_edits={3} saves=0 spare_edits=0",
                        id,firstReview,elapsed,id==1312?1:0);
                } finally {
                    Desktop.CopyLabRead=null;
                    availableWindows=available;
                    Stop();
                    if(id==1320)labSpeech.KeepAlive=true;
                    if(replacement!=null)using(replacement)FinishPractice(replacement);
                    if(right!=null)using(right)FinishPractice(right);
                    FinishPractice(left);
                }
            }
        }
    }
}
