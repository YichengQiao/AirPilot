// Two independent, real-time utterances on the isolated grouped-list fixture.
// Only the private page can rename the group. Neither utterance is injected as text.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // The typed cases reuse #562 so the parent can change without also
        // changing the event label, page identity, field or scroll position.
        async Task GroupWriteBoundaryLab(Shot initial,int id)
        {
            bool sent=id==566;
            Require((id==565 || sent) && !recording && !live && voice.CaptureReleased &&
                Desktop.FieldEditProbe==null,"Expected the private typed group-boundary fixture.");
            await CheckGroupStart(initial,562);
            string hold=sent?"sent":"ready",held=sent?"bound ready sending sent":"bound ready";
            string value=sent?"Blue":"",log=sent?" scrolled delivery":" scrolled";
            var trace=new FieldEditTrace();
            Desktop.FieldEditProbe=stage=>{
                trace.Times.Enqueue(Tuple.Create(stage,labTimer.ElapsedMilliseconds));
                if(stage!=hold)return;
                if(Dispatcher.CheckAccess() || !trace.Reached.TrySetResult(true) || !trace.Resume.Task.Wait(8500))
                    throw new TimeoutException("Repeated or unreleased grouped edit boundary.");
                Interlocked.Increment(ref trace.Released);
            };
            try {
                await SendLab(L("滚动列表，找到送货备注","Scroll the list to Delivery notes"));
                var scroll=decision;
                Require(scroll!=null && !scroll.Task.IsCompleted && proposal!=null && proposal.Op=="reveal" &&
                    proposal.Text==DeliveryName && GroupButton()==null && trace.Times.IsEmpty,"Missing scroll-only review.");
                firstReview=labTimer.ElapsedMilliseconds;
                await CheckGroupHidden();
                await Review("reveal",DeliveryName,DeliveryName);
                var shown=await CheckGroupGuide();
                var guide=CurrentGuide();
                Require(guide!=null && guide.Anchor.Resolve(shown)==One(shown,"field",DeliveryName),
                    "The scroll did not mark the grouped field.");
                await SendLab(L("在这里填入 Blue","Fill this with Blue"));
                await CheckLabReview(DeliveryName,"Blue","",""," scrolled");
                var owner=job;
                var lease=owner.Token;
                var edit=decision;
                var once=SteeringApproval();
                Require(edit!=scroll && proposalAnchor==guide.Anchor && GroupButton()==null &&
                    Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey && once.IsEnabled &&
                    approvals==1 && trace.Times.IsEmpty,"Expected a separate, untouched guided edit.");
                trace.Approved=labTimer.ElapsedMilliseconds;
                SwitchClick(once);approvals++;
                Require(edit.Task.IsCompleted && edit.Task.Result,"The independent edit was not approved.");
                await GuideWait(()=>trace.Reached.Task.IsCompleted || job==null,"Missing "+hold+" boundary.",8500);
                Require(trace.Reached.Task.IsCompleted && trace.Order==held && job==owner && decision==null &&
                    !lease.IsCancellationRequested && !takeover.Armed,"The edit was not held at "+hold+" / "+trace.Order);
                if(sent) {
                    // Edge can return from SetValue before publishing its input
                    // event. Observe the change without resending or editing it.
                    for(int attempt=0;attempt<12;attempt++) {
                        var page=await Snapshot(target,false,lease);
                        if(SameFixture(page) && One(page,"field",DeliveryName).Value==value &&
                            page.Nodes.Any(n=>n.Role=="text" && n.Name=="Events"+log))break;
                        await Task.Delay(40,lease);
                    }
                }
                var before=await CheckGroupValue(value,log);
                await RenameDeliveryGroup(before,value);
                Require(job==owner && !lease.IsCancellationRequested && trace.Order==held &&
                    Volatile.Read(ref trace.Released)==0 && groupChanged,
                    "The edit advanced before the independent group rename was verified.");
                trace.Resume.TrySetResult(true);
                await GuideWait(()=>job==null && Volatile.Read(ref trace.Released)==1,
                    "The grouped edit did not settle after the rename.",8500);
                elapsed=labTimer.ElapsedMilliseconds;
                string notice=LabNotices(),order=trace.Order;
                string warning=L("指令已发出，请检查目标窗口。","Write dispatched. Check the field before trying again.");
                Require(order==held+(sent?" echo":"") && previous==null && decision==null && !lease.IsCancellationRequested &&
                    !notice.Contains(L("已读回并核对文字","Text verified")) && !notice.Contains("Already matches") &&
                    notice.Contains(warning)==sent,"Wrong group-change outcome / "+order+" / "+notice);
                SwitchClick(once);
                await Task.Delay(650);
                var after=await CheckGroupValue(value,log);
                Require(Desktop.ChoiceStamp(before)==Desktop.ChoiceStamp(after) && trace.Order==order &&
                    job==null && decision==null && previous==null && tracking==null && !takeover.Armed &&
                    approvals==2 && cancellations==0 && !live && !recording && voice.CaptureReleased,
                    "An obsolete review retried the grouped write or an unrelated property changed.");
                Console.WriteLine("Grouped boundary case={0} lang={1} hold={2} stages=[{3}] outcome={4} events=[{5}]",
                    id,L("zh","en"),hold,trace.Timeline,sent?"unverified":"refused",events);
            } finally {
                trace.Resume.TrySetResult(true);
                Desktop.FieldEditProbe=null;
            }
        }

        // The guide is gone before speech begins. The only valid reference
        // is the last independently verified edit, including its list scope.
        async Task GroupAfterVoiceLab(Shot initial,int id)
        {
            bool renamed=id==570;
            Require((id==569 || renamed) && offlineCase==id+2000 && Desktop.FieldEditProbe==null,
                "Expected an isolated offline post-write correction.");
            CheckOfflineCommandWorker(false);
            await CheckGroupStart(initial,562);
            bool cn=Ui.Chinese;
            string change=L("改成绿色","Change to green");
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,change));
            var stages=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            Step prior=null;
            Task<Desktop.SpeechView> baseline=null;
            long closed=-1;
            string raw=null;
            Action<int> onset=n=>{
                if(++run.Starts!=1 || n!=1 || !PendingSpeech || prior==null || previous!=prior ||
                    spokenTurn.LastList!=prior || spokenTurn.ListAnchor!=null || !heardViews.TryGetValue(n,out baseline))
                    run.Error="The new utterance did not start with the verified list reference.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(n!=1 || run.Starts!=1 || closed>=0)run.Error="Unexpected correction boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=1 || n!=1 || closed<0)run.Error="Unexpected correction final.";
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
            };
            Action<int> missed=n=>run.Error="Missed the post-write correction.";
            Action<string> failed=error=>run.Error=error;
            voice.PhraseStarted+=onset;
            voice.CommandSegmentClosed+=boundary;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=failed;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration,sound=voice.OnsetVersion;
                await SendLab(L("滚动列表，找到送货备注","Scroll the list to Delivery notes"));
                var scroll=decision;
                Require(scroll!=null && !scroll.Task.IsCompleted && proposal!=null && proposal.Op=="reveal" &&
                    proposal.Text==DeliveryName && GroupButton()==null && stages.IsEmpty,"Missing the scroll-only review.");
                firstReview=labTimer.ElapsedMilliseconds;
                await CheckGroupHidden();
                await Review("reveal",DeliveryName,DeliveryName);
                var shown=await CheckGroupGuide();
                var guide=CurrentGuide();
                Require(guide!=null && guide.Anchor.Resolve(shown)==One(shown,"field",DeliveryName) &&
                    !string.IsNullOrEmpty(guide.Anchor.ListStamp),"Missing list-bound marker.");
                await SendLab(L("在这里填入 Blue","Fill this with Blue"));
                await CheckLabReview(DeliveryName,"Blue","",""," scrolled");
                var blue=decision;
                var old=SteeringApproval();
                Require(blue!=scroll && proposalAnchor==guide.Anchor && GroupButton()==null && approvals==1 &&
                    Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey && stages.IsEmpty,
                    "The Blue edit did not bind the marked field.");
                await Review("set",DeliveryName,"Blue");
                var before=await CheckGroupValue("Blue");
                prior=previous;
                Require(prior!=null && prior.Text=="Blue" && prior.RuntimeKey==deliveryKey &&
                    prior.ListStamp==guide.Anchor.ListStamp && Local.LastField(before,prior)==One(before,"field",DeliveryName) &&
                    job==null && tracking==null && decision==null && approvals==2 &&
                    LabNotices().Contains(L("已读回并核对文字","Text verified")) && string.Join(" ",stages)==DirectEditStages,
                    "The verified Blue edit did not retain its field and list.");
                var history=recent.ToArray();var saved=prefs.History.ToArray();
                if(renamed)await RenameDeliveryGroup(before,"Blue");
                CheckOfflineCommandWorker(true);
                Require(previous==prior && groupChanged==renamed && run.Starts==0 && voice.OnsetVersion==sound,
                    "The reference disappeared before the onset read.");
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.SayCommand(pcm);
                long end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>run.Starts!=0 || run.Error!=null,"No post-write onset.");
                Require(run.Error==null && baseline!=null && run.Onset>=start && run.Onset<end,
                    "No valid reference at onset / "+run.Error);
                var heard=await baseline;
                long checkedAt=labTimer.ElapsedMilliseconds;
                bool changed;
                Require(heard!=null && heard.SameWindow(before) && heard.Known(One(before,"field",DeliveryName),out changed) &&
                    !changed && PendingSpeech && run.Finals==0 && previous==(renamed?null:prior) &&
                    decision==null && job==null && string.Join(" ",stages)==DirectEditStages,
                    "The onset read did not isolate the parent change before the final.");
                await GuideWait(()=>run.Finals!=0 || run.Error!=null,"Missing post-write transcript.",25000);
                Console.WriteLine("Grouped correction case={0} lang={1} onset_ms={2} read_ms={3} speech_ms={4} "+
                    "closed_vs_end_ms={5} final_vs_end_ms={6} raw=[{7}]",offlineCase,L("zh","en"),run.Onset-start,
                    checkedAt-start,end-start,closed-end,run.Final-end,raw);
                string prefix=L("改成","Change to ");
                Require(run.Error==null && run.Finals==1 && checkedAt<run.Final && closed>=end && run.Final>=closed &&
                    Words(raw)==Words(change) && raw.Trim().StartsWith(prefix,StringComparison.OrdinalIgnoreCase),
                    "The actual offline correction was incomplete / "+run.Error);
                // Delivery notes keeps the actual spelling and sentence mark.
                string value=raw.Trim().Substring(prefix.Length).Trim();
                Require(string.Equals(value.TrimEnd('。','.'),L("绿色","green"),StringComparison.OrdinalIgnoreCase),
                    "Unexpected correction value.");
                await WaitLab();
                Require(lastTyped=="" && history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) &&
                    approvals==2 && previous==null && string.Join(" ",stages)==DirectEditStages,
                    "The reply was replayable or spent the old approval.");
                if(renamed) {
                    Require(job==null && decision==null && proposal==null &&
                        LabNotices().Contains(L("找不到仍然有效的上一步","No matching previous step")),
                        "The retired correction reached approval / "+LabNotices());
                } else {
                    await CheckLabReview(DeliveryName,value,"",""," scrolled delivery");
                    var fresh=decision;
                    Require(fresh!=blue && fresh!=scroll && proposalAnchor!=null && proposalAnchor.ListStamp==prior.ListStamp &&
                        Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey && GroupButton()==null,
                        "The fresh correction lost its list or field.");
                    await CheckGroupValue("Blue");
                    SwitchClick(old);
                    Require(decision==fresh && !fresh.Task.IsCompleted && string.Join(" ",stages)==DirectEditStages,
                        "Replaying the Blue approval dispatched the correction.");
                    await Review("set",DeliveryName,value);
                    Require(previous!=null && previous!=prior && previous.RuntimeKey==deliveryKey &&
                        previous.ListStamp==prior.ListStamp && previous.Text==value &&
                        LabNotices().Contains(L("已读回并核对文字","Text verified")),"Missing verified correction.");
                }
                elapsed=labTimer.ElapsedMilliseconds-end;
                SwitchClick(old);
                await Task.Delay(650);
                await CheckGroupValue(renamed?"Blue":value,renamed?" scrolled delivery":" scrolled delivery delivery");
                CheckOfflineCommandWorker(true);
                Require(job==null && decision==null && !takeover.Armed && !PendingSpeech && heardViews.Count==0 &&
                    voiceGeneration==generation && voice.OnsetVersion==sound+1 && approvals==(renamed?2:3) &&
                    run.Starts==1 && run.Finals==1 && run.Error==null && cancellations==0 && (previous==null)==renamed &&
                    string.Join(" ",stages)==(renamed?DirectEditStages:DirectEditStages+" "+DirectEditStages) &&
                    lastTyped=="" && history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History),
                    "Unexpected retry, approval, replayable correction or new listening session.");
                Console.WriteLine("Grouped correction approvals={0} stages=[{1}] events=[{2}]",approvals,
                    string.Join(" ",stages),events);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseStarted-=onset;
                voice.CommandSegmentClosed-=boundary;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased,"Post-write correction capture survived Stop.");
            CheckOfflineCommandWorker(false);
        }

        async Task GroupFieldVoiceLab(Shot initial,int id)
        {
            bool renamed=id==561;
            Require((id==560 || renamed) && offlineCase==id+2000 && mode=="background" &&
                Desktop.FieldEditProbe==null,"Expected a new offline grouped-list fixture.");
            CheckOfflineCommandWorker(false);
            await CheckGroupStart(initial,id);
            bool cn=Ui.Chinese;
            string request=L("滚动列表，找到送货备注","Scroll the list to Delivery notes");
            string reply=L("在这里填入周五","Type blue here");
            var first=await Task.Run(()=>SpokenDesktop.Synthesize(cn,request));
            var second=await Task.Run(()=>SpokenDesktop.Synthesize(cn,reply));
            var stages=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            GuideSession expected=null;
            int boundaries=0;
            long closed=-1;
            string raw=null;
            Action<int> onset=n=>{
                if(++run.Starts!=n || n!=run.Finals+1 || n>2 || spokenTurn==null ||
                    spokenTurn.Guide!=expected || !PendingSpeech || job!=null || decision!=null)
                    run.Error="Unexpected grouped-field onset or guide.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(++boundaries!=n || n!=run.Starts)run.Error="Unexpected grouped-field boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || n!=boundaries)run.Error="Unexpected grouped-field final.";
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
            };
            Action<int> missed=n=>run.Error="Missed grouped-field command.";
            Action<string> failed=error=>run.Error=error;
            voice.PhraseStarted+=onset;
            voice.CommandSegmentClosed+=boundary;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=failed;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration,sound=voice.OnsetVersion;
                await SayLab(run,request,first);
                string label;
                Console.WriteLine("Grouped search case={0} lang={1} onset_ms={2} end_ms={3} closed_ms={4} "+
                    "final_ms={5} raw=[{6}]",offlineCase,L("zh","en"),run.Onset,run.Zero,closed,run.Final,raw);
                Require(closed>=run.Zero && run.Final>=closed && Words(raw)==Words(request) &&
                    FieldSearchRequest(raw,out label) && string.Equals(label,DeliveryName,StringComparison.OrdinalIgnoreCase),
                    "The first utterance did not identify the delivery field.");
                CheckOfflineCommandWorker(true);
                var scroll=decision;
                Require(scroll!=null && !scroll.Task.IsCompleted && proposal!=null && proposal.Op=="reveal" &&
                    proposal.Text==DeliveryName && tracking==null && approvals==0 && GroupButton()==null &&
                    stages.IsEmpty,"Missing independent scroll-only review / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                var oldButton=SteeringApproval();
                await CheckGroupHidden();
                await Review("reveal",DeliveryName,DeliveryName);
                var shown=await CheckGroupGuide();
                var field=One(shown,"field",DeliveryName);
                var guide=CurrentGuide();
                Require(guide!=null && guide.Anchor.Resolve(shown)==field && field.RuntimeKey==deliveryKey &&
                    stages.IsEmpty && approvals==1 && run.Starts==1 && run.Finals==1 && voice.OnsetVersion==sound+1,
                    "Expected only a scroll and a visible mark on the original grouped field.");
                var history=recent.ToArray();var saved=prefs.History.ToArray();
                if(renamed) {
                    var layer=overlay;
                    await RenameDeliveryGroup(shown);
                    await GuideWait(()=>tracking==null && overlay==null,
                        "Renaming just the field's parent did not retire the guide.",7000);
                    Require(!layer.IsVisible && !guide.Card.IsEnabled && CurrentGuide()==null &&
                        LabNotices().Contains(L("目标被遮挡或已变化","The target changed or is covered")),
                        "The guide disappeared without a target-change notice / "+LabNotices());
                    var changed=await CheckGroupValue(""," scrolled changed");
                    var same=One(changed,"field",DeliveryName);
                    Require(shown.Surface==changed.Surface && shown.Target.Title==changed.Target.Title &&
                        same.RuntimeKey==field.RuntimeKey && same.ValueHash==field.ValueHash &&
                        same.X==field.X && same.Y==field.Y && same.W==field.W && same.H==field.H &&
                        decision==null && job==null && stages.IsEmpty,"The rename also changed the page or field.");
                } else expected=guide;

                CheckOfflineCommandWorker(true);
                long start=labTimer.ElapsedMilliseconds;
                await SayLab(run,reply,second);
                long end=start+labSpeech.SpeechEnd;
                Console.WriteLine("Grouped reply case={0} onset_ms={1} speech_ms={2} closed_vs_end_ms={3} "+
                    "final_vs_end_ms={4} raw=[{5}]",offlineCase,run.Onset-start,end-start,closed-end,run.Final-end,raw);
                Step intent=null;
                Require(run.Onset>=start && closed>=end && run.Final>=closed && Words(raw)==Words(reply) &&
                    GuideReply.TryParse(raw,out intent) && intent!=null && intent.Op=="set" &&
                    string.Equals(intent.Text,L("周五","blue"),StringComparison.OrdinalIgnoreCase) &&
                    approvals==1 && stages.IsEmpty && !takeover.Armed,"Missing intact, unapproved spoken field reply.");
                if(renamed) {
                    SwitchClick(oldButton);
                    Require(job==null && decision==null && proposal==null && previous==null &&
                        LabNotices().Contains(L("请先高亮一个明确的控件","Highlight one control first")),
                        "A spoken reply survived retirement of its group / "+LabNotices());
                } else {
                    await CheckLabReview(DeliveryName,intent.Text,"",""," scrolled");
                    var edit=decision;
                    Require(edit!=scroll && proposalAnchor==guide.Anchor && GroupButton()==null &&
                        guide.Anchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal) &&
                        Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey,"The new approval lost the original field.");
                    await CheckGroupValue(""," scrolled");
                    SwitchClick(oldButton);
                    Require(decision==edit && !edit.Task.IsCompleted && stages.IsEmpty,
                        "The retired scroll approval authorized a write.");
                    await Review("set",DeliveryName,intent.Text);
                    Require(previous!=null && previous.RuntimeKey==deliveryKey && previous.Text==intent.Text &&
                        LabNotices().Contains(L("已读回并核对文字","Text verified")),"Missing verified grouped edit.");
                }
                elapsed=labTimer.ElapsedMilliseconds-end;
                await Task.Delay(650);
                await CheckGroupValue(renamed?"":intent.Text,renamed?" scrolled changed":" scrolled delivery");
                CheckOfflineCommandWorker(true);
                Require(job==null && decision==null && tracking==null && !takeover.Armed && !PendingSpeech &&
                    heardViews.Count==0 && run.Error==null && run.Starts==2 && boundaries==2 && run.Finals==2 &&
                    voiceGeneration==generation && voice.OnsetVersion==sound+2 && approvals==(renamed?1:2) &&
                    cancellations==0 && string.Join(" ",stages)==(renamed?"":DirectEditStages) &&
                    history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History),
                    "Unexpected grouped edit, follow-up, speech restart or replayable reply.");
                Console.WriteLine("Grouped approvals={0} field_stages=[{1}] events=[{2}]",approvals,
                    string.Join(" ",stages),events);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseStarted-=onset;
                voice.CommandSegmentClosed-=boundary;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased,"Offline grouped-field capture survived Stop.");
            CheckOfflineCommandWorker(false);
        }
    }
}
