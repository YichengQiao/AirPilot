// Retarget a pending, one-use copy. All windows and PCM belong to BrowserLab's
// private desktop. No test picks a destination twice or approves the old field.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static string CopyTitleReply() { return L("改填标题","Use Title instead"); }

        async Task<long> SpeakCopyRevision(SpokenRun run,Button oldButton)
        {
            var old=decision;
            var token=job.Token;
            int version=voice.OnsetVersion;
            var audio=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,CopyTitleReply()));
            Require(run.Starts==1 && run.Finals==1 && decision==old && !old.Task.IsCompleted &&
                voice.CommandSession(1) && !token.IsCancellationRequested,"First review expired before the reply.");
            bool revoked=false;
            Action<int> onset=id=>{
                revoked=id==2 && run.Finals==1 && token.IsCancellationRequested &&
                    old.Task.IsCompleted && !old.Task.Result && !takeover.Armed;
            };
            voice.PhraseStarted+=onset;
            try {
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.Say(audio,true);
                long end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>run.Starts>=2 || run.Error!=null,"Missing correction onset.",3000);
                Require(revoked && run.Onset>=start && run.Onset<end && voice.OnsetVersion==version+1,
                    "The first review remained live at correction onset.");
                SwitchClick(oldButton);
                await GuideWait(()=>run.Finals>=2 || run.Error!=null,"No final field correction.",25000);
                Require(run.Error==null && run.Starts==2 && run.Finals==2 && run.Final>=run.Onset &&
                    voice.CommandSession(2) && voice.OnsetVersion==version+1,"Unexpected correction / "+run.Error);
                Console.WriteLine("Copy correction onset {0} ms, end {1} ms, final {2} ms, revoked at onset.",
                    run.Onset,end,run.Final);
                return end;
            } finally { voice.PhraseStarted-=onset; }
        }

        async Task<long> CorrectCopyField(int id,SpokenRun run,string reply)
        {
            var old=decision;
            var token=job.Token;
            var stale=SteeringApproval();
            if(id==1321)return await SpeakCopyRevision(run,stale);
            if(id==1322) {
                long submitted=labTimer.ElapsedMilliseconds;
                input.Text=reply;
                Submit(true);
                Require(old.Task.IsCompleted && !old.Task.Result && token.IsCancellationRequested,
                    "Submitting a new field kept the first review live.");
                SwitchClick(stale);
                return submitted;
            }
            if(id==1327) {
                SwitchClick(Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("取消","Cancel")));
                await WaitLab(old);
                Require(job==null && decision==null && copyOffer==null,"Canceled offer survived dismissal.");
                SwitchClick(stale);
            }
            if(id==1328)copyOffer.Expires=0;
            var onset=SteeringOnset(2);
            Require(old.Task.IsCompleted && !old.Task.Result && (id==1327 || token.IsCancellationRequested),
                "The old copy could still be accepted during the new phrase.");
            SwitchClick(stale);
            await onset;
            await WaitLab(old);
            Require(job==null && decision==null && PendingSpeech,"The correction lost its open phrase.");
            if(id==1329)await SteeringOnset(3);
            long end=labTimer.ElapsedMilliseconds;
            SpeechReady(2,reply);
            if(id==1329) {
                Require(PendingSpeech && heardViews.ContainsKey(3) && job==null && decision==null,
                    "A delayed field correction superseded the latest onset.");
                SpeechMissed(3);
            }
            return end;
        }

        async Task CopyRevisionLab(int id,SpokenRun run,Target browser,Target spare,Target chosen,
            Process left,Process right,Button[] rows,Shot page,Shot scene,int generation)
        {
            bool success=id==1321 || id==1322;
            string reply=id==1330?L("不要改到标题","Do not use Title instead"):
                id==1331?L("改造标题。","Use Title"):
                id==1332?L("改成写道标题。","Put it in Title"):
                id==1322?L("改到标题","Use Title instead"):CopyTitleReply();
            var old=decision;
            var firstButton=SteeringApproval();
            var offer=copyOffer;
            Require(offer!=null && offer.Expires>Stopwatch.GetTimestamp() && !old.Task.IsCompleted &&
                firstButton.IsEnabled && !takeover.Armed,"Missing pending one-use copy offer.");
            Require(offer.Shown>0 && PendingCopy(offer.Shown-1)==null && PendingCopy(offer.Shown)==offer,
                "An onset before the first approval loaded inherited the destination.");
            string[] history=prefs.History.ToArray(),sessionHistory=recent.ToArray();
            Process replacement=null;
            try {
                if(id==1323)await ChangeCopyCode(page);
                if(id==1324) {
                    CheckCopyExit(right,CopyPractice.Draft);
                    replacement=FixtureDesktop.StartPractice(Ui.Chinese,true);
                    var other=await WaitForPractice(replacement);
                    Require(other.Title==chosen.Title && other.Born!=chosen.Born && !Desktop.Current(chosen),
                        "Expected a new process with the same caption.");
                    chosen=other;
                    await InspectPractice(chosen,"","");
                }
                if(id==1325 || id==1326) {
                    string name=id==1325?L("备注","Notes"):L("标题","Title");
                    var edit=new Step { Op="set",Id=One(scene,"field",name).Id,Text="Delta 42" };
                    var receipt=await Task.Run(()=>Desktop.Execute(scene,edit,false,CancellationToken.None));
                    Require(receipt.Verified,"Could not stage a user edit before the correction.");
                    await InspectPractice(chosen,id==1326?edit.Text:"",id==1325?edit.Text:"");
                }
                Require(decision==old && !old.Task.IsCompleted && copyOffer==offer && target==browser,
                    "The original request did not survive test setup.");
                int sourceReads=0,destinationReads=0,unexpectedReads=0;
                Action<Target> read=t=>{
                    if(t.Pid==browser.Pid && t.Handle==browser.Handle && t.Born==browser.Born)
                        Interlocked.Increment(ref sourceReads);
                    else if(id!=1324 && t.Pid==chosen.Pid && t.Handle==chosen.Handle && t.Born==chosen.Born)
                        Interlocked.Increment(ref destinationReads);
                    else Interlocked.Increment(ref unexpectedReads);
                };
                Desktop.CopyLabRead=read;
                long end=await CorrectCopyField(id,run,reply);
                Require(old.Task.IsCompleted && !old.Task.Result && !takeover.Armed,"Old confirmation was accepted.");
                cancellations++;
                long revised=-1;
                Button approved=null;
                if(success) {
                    // A typed correction retires the old job asynchronously.
                    // Do not mistake the intervening idle turn for completion.
                    await GuideWait(()=>decision!=null && decision!=old || CopyWindowRows().Length!=0,
                        "No independent review for Title.",10000);
                    revised=labTimer.ElapsedMilliseconds-end;
                    await CheckCopyReview(browser,spare,chosen,end,true);
                    var next=decision;
                    Require(copyOffer!=null && copyOffer!=offer && copyOffer.Expires==offer.Expires &&
                        copyOffer.Shown>offer.Shown,"The new card renewed the deadline or reused its predecessor.");
                    approved=SteeringApproval();
                    Require(next!=old && approved!=firstButton && Volatile.Read(ref sourceReads)>0 &&
                        Volatile.Read(ref destinationReads)>0 && Volatile.Read(ref unexpectedReads)==0,
                        "A new review was not bound to both original windows.");
                    SwitchClick(firstButton);
                    SwitchClick(rows[0]);
                    Desktop.CopyLabRead=null;
                    await InspectLab("","","");
                    await InspectPractice(spare,"","");
                    var current=await InspectPractice(chosen,"","");
                    Require(next==decision && !next.Task.IsCompleted && approvals==0 &&
                        One(scene,"field",L("标题","Title")).RuntimeKey==One(current,"field",L("标题","Title")).RuntimeKey,
                        "An obsolete button changed the new review or the chosen field.");
                    sourceReads=destinationReads=0;
                    Desktop.CopyLabRead=read;
                    SwitchClick(approved);approvals++;
                    await WaitLab(next);
                    Require(next.Task.IsCompleted && next.Task.Result && Volatile.Read(ref sourceReads)>0 &&
                        Volatile.Read(ref destinationReads)>0,"The new approval did not recheck both windows.");
                } else {
                    await WaitLab(old);
                    Require(decision==null && job==null && CopyWindowRows().Length==0 && approvals==0,
                        "An invalid correction reached approval or a fresh window picker.");
                }
                elapsed=labTimer.ElapsedMilliseconds-run.Zero;
                SwitchClick(firstButton);SwitchClick(rows[1]);
                if(approved!=null)SwitchClick(approved);
                if(id==1327 || id==1328 || id==1329)SpeechReady(2,reply);
                await Task.Delay(650);
                Desktop.CopyLabRead=null;
                Require(Volatile.Read(ref unexpectedReads)==0 && (id<1327 || Volatile.Read(ref destinationReads)==0),
                    "An unrelated, canceled, expired, late or negated reply opened a different window.");
                await InspectLab("","",id==1323?" timer":"");
                await InspectPractice(spare,"","");
                await InspectPractice(chosen,success?"K7":id==1326?"Delta 42":"",id==1325?"Delta 42":"");
                var notices=LabNotices();
                Require(run.Error==null && target==browser && live && recording && voice.CommandSession() &&
                    voiceGeneration==generation && !voice.CaptureReleased && !picker && CopyWindowRows().Length==0 &&
                    decision==null && job==null && copyOffer==null && previous==null && !takeover.Armed &&
                    !PendingSpeech && heardViews.Count==0 && overlay==null && input.Text.Length==0 &&
                    notices.Contains(L("已写入并读回核对。","Copied and verified."))==success,
                    "The corrected copy left an unexpected result or authority / "+notices);
                Require(history.SequenceEqual(prefs.History) && sessionHistory.SequenceEqual(recent) &&
                    Words(lastTyped)!=Words(reply) && !recent.Concat(prefs.History).Any(h=>h.Contains("K7")),
                    "A temporary correction or a copied value entered history.");
                CheckCopyExit(left,CopyPractice.Draft);
                CheckCopyExit(replacement??right,success?CopyPractice.TitleCopy:id==1325?CopyPractice.UserEdit:
                    id==1326?CopyPractice.TitleEdit:CopyPractice.Draft);
                Console.WriteLine("Copy revision case={0} lang={1} first_review_ms={2} reply_to_review_ms={3} "+
                    "result_ms={4} title_copies={5} notes_copies=0 saves=0",id,L("zh","en"),firstReview,
                    revised,elapsed,success?1:0);
            } finally {
                Desktop.CopyLabRead=null;
                if(replacement!=null)using(replacement)FinishPractice(replacement);
            }
        }
    }
}
