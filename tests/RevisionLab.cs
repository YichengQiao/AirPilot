// Use a real private form. Cases 1101-1108 control the order in which
// the audio worker, cancellation and dispatcher run, without a microphone.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Action<RunProgress,bool> boundaryProbe;
        partial void OnBackgroundBoundary(RunProgress progress,bool afterReadback)
        {
            var probe=boundaryProbe;
            if(probe!=null)probe(progress,afterReadback);
        }

        // #1113 interrupts immediately after verified native read-back, before
        // the dispatcher resumes. #1114 interrupts after every Save check,
        // just before sending, and deliberately delays token cancellation.
        async Task RevisionBoundaryLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && SameFixture(initial) && shortcuts==null &&
                mode=="background" && job==null && !recording && prefs.Provider=="local","Unexpected test session.");
            recording=live=true;
            Refresh();
            string title=L("标题","Title");
            Action cancel=null;
            int hits=0;
            try {
                labTimer.Start();
                input.Text=L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save");
                Submit(true);
                await WaitLab();
                await CheckLabReview(title,"Old","","","");
                var token=job.Token;
                feed.UpdateLayout();
                var all=GroupButton();
                Require(all!=null,"The two-step approval was not shown.");
                boundaryProbe=(run,after)=>{
                    if(run.Verified!=1 || run.Uncertain || after!=(id==1113))return;
                    if(Interlocked.Increment(ref hits)!=1)throw new Exception("Repeated dispatch boundary.");
                    cancel=RevokeForSpeech(1);
                    if(id==1113 && cancel!=null)cancel();
                };
                var accepted=decision;
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                approvals++;
                var progress=sequenceProgress;
                await GuideWait(()=>job==null,"Old job did not finish.",15000);
                boundaryProbe=null;
                Require(accepted.Task.IsCompleted && accepted.Task.Result && progress!=null &&
                    hits==1 && cancel!=null && token.IsCancellationRequested==(id==1113) &&
                    !takeover.Armed && progress.Verified==1 && !progress.Uncertain,
                    "Speech did not win the native dispatch race.");
                if(id==1114)cancel();
                await InspectLab("Old",""," subject");
                await SteeringOnset(1);
                Require(spokenTurn!=null && spokenTurn.RevisingWrite && spokenTurn.Draft.Text==null,
                    "The verified write did not survive the dispatch boundary.");
                SpeechReady(1,L("改成 New","Change to New"));
                await WaitLab();
                firstReview=labTimer.ElapsedMilliseconds;
                await CheckLabReview(title,"New","Old",""," subject");
                Require(proposalAnchor!=null && GroupButton()==null && decision!=accepted,
                    "The correction was not an independent approval.");
                await Review("set",title,"New");
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(800);
                await InspectLab("New",""," subject subject");
                Require(approvals==2 && job==null && decision==null && !takeover.Armed &&
                    offeredRevision==null && heardRevision==null && !progress.Uncertain && progress.Verified==1,
                    "An expired approval or field survived the new edit.");
            } finally { boundaryProbe=null;Stop(); }
        }

        async Task RevisionFixtureEdit(Shot page,string value)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(page),
                "Revision edits must stay inside the synthetic form.");
            var edit=new Step { Op="set",Id=One(page,"field",L("标题","Title")).Id,Text=value };
            var receipt=await Task.Run(()=>Desktop.Execute(page,edit,false,CancellationToken.None));
            Require(receipt.Verified,"The independent fixture edit could not be verified.");
        }

        async Task RevisionLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && SameFixture(initial) && shortcuts==null &&
                mode=="background" && job==null && !recording && prefs.Provider=="local","Unexpected test session.");
            bool second=id==1102;
            string title=L("标题","Title"),notes=L("备注","Notes");
            string command=second
                ? L("在标题填入 Old，然后在备注填入 Blue，然后点击保存","Fill Title with Old, then fill Notes with Blue, then click Save")
                : L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save");
            string change=L("改成 New","Change to New");
            string before=second?"Blue":"",log=second?" subject notes":" subject";
            if(id==1108)await RevisionFixtureEdit(initial,"Old");
            prefs.KeepHistory=true; // Preferences.Isolated keeps the history in memory.
            recording=live=true;
            Refresh();
            labTimer.Start();
            try {
                input.Text=command;
                Submit(true);
                await WaitLab();
                await CheckLabReview(title,"Old",id==1108?"Old":"","",id==1108?" subject":"");
                var token=job.Token;
                var accepted=decision;
                var once=SteeringApproval();
                string label=second?L("执行全部 3 步","Run all 3"):L("执行全部 2 步","Run all 2");
                var all=Elements(feed).OfType<Button>().Single(b=>b.Content as string==label);
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                approvals++;
                int count=second?3:2;
                await GuideWait(()=>takeover.Armed && status.Text.StartsWith(count+" / "+count) &&
                    decision==null && previous!=null && previous.Text==(second?"Blue":"Old"),
                    "Did not reach the interval before Save.",10000);
                var progress=sequenceProgress;
                Require(accepted.Task.IsCompleted && accepted.Task.Result && !token.IsCancellationRequested &&
                    progress.Verified==count-1 && !progress.Uncertain,"The preceding edit was not verified.");
                if(id==1107)takeover.Observe(true,256,0);
                var cancel=RevokeForSpeech(1);
                Require(!takeover.Armed && (cancel==null)==(id==1107),"Wrong owner for speech interruption.");
                if(id==1101) {
                    // The UI timer wins while the worker has detached the lease
                    // but has yet to deliver cancellation or a speech callback.
                    await GuideWait(()=>job==null,"Detached lease did not block Save.");
                    Require(!token.IsCancellationRequested,"The race did not exercise delayed cancellation.");
                }
                if(cancel!=null)cancel();
                if(id!=1101)Require(token.IsCancellationRequested,"The running sequence did not stop.");
                await SteeringOnset(1);
                await WaitLab();
                feed.UpdateLayout();
                Require(job==null && decision==null && !takeover.Armed && progress.Verified==count-1 &&
                    !progress.Uncertain && LabNotices().Contains(progress.Summary(Ui.Chinese)),
                    "The old task did not stop before dispatching Save.");
                var page=await InspectLab("Old",before,log);
                Require(spokenTurn!=null && spokenTurn.RevisingWrite==(id!=1107 && id!=1108),
                    "Lost a verified write or retained an ineligible field.");
                if(id==1103) {
                    var baseline=await heardViews[1];
                    var original=One(page,"field",title);
                    await RevisionFixtureEdit(page,"External");
                    await GuideWait(()=>SampledEdit(baseline,original),"Missed the external edit.");
                    await RevisionFixtureEdit(await InspectLab("External",""," subject subject"),"Old");
                    log+=" subject subject";
                }
                if(id==1106) {
                    RevokeForSpeech(2);
                    await SteeringOnset(2);
                    SpeechReady(1,change);
                    SpeechReady(2,change);
                } else SpeechReady(1,id==1105
                    ? L("改成 New，然后点击保存","Change to New, then click Save"):change);
                await WaitLab();
                if(id==1101 || id==1102 || id==1104) {
                    firstReview=labTimer.ElapsedMilliseconds;
                    await CheckLabReview(second?notes:title,"New","Old",before,log);
                    var current=decision;
                    feed.UpdateLayout();
                    Require(current!=accepted && GroupButton()==null && proposalAnchor!=null && lastTyped=="" &&
                        !Elements(feed).OfType<Button>().Any(b=>b.Content as string==label),
                        "A correction retained a group or history entry.");
                    once.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(decision==current && !current.Task.IsCompleted && !takeover.Armed,
                        "The previous buttons could approve a replacement.");
                    if(id==1104)await RevisionFixtureEdit(page,"External");
                    await Review("set",second?notes:title,"New");
                    log+=second?" notes":" subject";
                } else firstReview=-1;
                elapsed=labTimer.ElapsedMilliseconds;
                Require(recent.SequenceEqual(new[]{command}) && prefs.History.SequenceEqual(new[]{command}),
                    "A context-dependent spoken correction entered history.");
                Require(job==null && decision==null && !takeover.Armed && recording && live && heardViews.Count==0 &&
                    approvals==(id==1101 || id==1102 || id==1104?2:1) && !progress.Uncertain &&
                    progress.Verified==count-1,"Correction left an active request or an unverified Save.");
                await Task.Delay(800);
                await InspectLab(id==1101?"New":id==1104?"External":"Old",second?"New":"",log);
            } finally { Stop(); }
        }
    }
}
