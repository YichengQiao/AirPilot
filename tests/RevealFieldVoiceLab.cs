// Private Edge fixture, in-memory system synthesis and the actual offline
// recognizer. The independent edit in #545 does not use AirPilot's writer.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task RevealFieldVoiceLab(Shot initial,int id)
        {
            bool conflict=id==545,spokenSearch=id==548;
            Require((id==544 || conflict || spokenSearch) && offlineCase==id+2000 && mode=="background" &&
                Desktop.FieldEditProbe==null,"Expected a fresh offline delivery fixture.");
            CheckOfflineCommandWorker(false);
            await CheckDeliveryStart(initial,id);
            bool cn=Ui.Chinese;
            string request=L("滚动列表，找到送货备注","Scroll the list to Delivery notes");
            string reply=L("在这里填入周五","Type blue here");
            var first=spokenSearch?await Task.Run(()=>SpokenDesktop.Synthesize(cn,request)):null;
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,reply));
            var stages=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            int phrases=spokenSearch?2:1,boundaries=0;
            long closed=-1,changedAt=-1;
            string raw=null;
            Action<int> onset=n=>{
                if(++run.Starts!=n || n!=run.Finals+1 || n>phrases)run.Error="Unexpected delivery onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(++boundaries!=n || n!=run.Starts)run.Error="Unexpected delivery boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || n!=boundaries)run.Error="Unexpected delivery final.";
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
            };
            Action<int> missed=n=>run.Error="Missed delivery reply.";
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
                if(spokenSearch) {
                    await SayLab(run,request,first);
                    string label;
                    Console.WriteLine("Offline delivery search onset_ms={0} speech_end_ms={1} closed_ms={2} "+
                        "final_ms={3} raw=[{4}]",run.Onset,run.Zero,closed,run.Final,raw);
                    Require(run.Starts==1 && run.Finals==1 && closed>=run.Zero && run.Final>=closed &&
                        Words(raw)==Words(request) && FieldSearchRequest(raw,out label) &&
                        string.Equals(label,DeliveryName,StringComparison.OrdinalIgnoreCase),
                        "The offline search did not identify the requested field.");
                    CheckOfflineCommandWorker(true);
                } else await SendLab(request);
                var scroll=decision;
                Require(scroll!=null && !scroll.Task.IsCompleted && proposal!=null && proposal.Op=="reveal" &&
                    proposal.Text==DeliveryName && tracking==null && approvals==0 && GroupButton()==null,
                    "Expected a scroll-only review / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                var oldButton=SteeringApproval();
                await InspectLab("","","");
                await Task.Run(()=>DeliveryProbe(initial.Target,false,deliveryKey));
                await Review("reveal",DeliveryName,DeliveryName);
                var shown=await CheckDeliveryGuide();
                var guide=CurrentGuide();
                var field=One(shown,"field",DeliveryName);
                Require(guide!=null && guide.Anchor.Resolve(shown)==field && stages.IsEmpty && run.Starts==phrases-1 &&
                    run.Finals==run.Starts && run.Error==null && voice.OnsetVersion==sound+run.Starts &&
                    voiceGeneration==generation && input.Text=="","The first approval did more than reveal the field.");
                CheckOfflineCommandWorker(true);
                var history=recent.ToArray();var saved=prefs.History.ToArray();
                Action externalEdit=null;
                if(conflict)await Task.Run(()=>DeliveryProbe(shown.Target,false,deliveryKey,"",prepare:action=>externalEdit=action));
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.SayCommand(pcm);
                long end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>run.Starts==phrases || run.Error!=null,"Missing offline delivery onset.");
                Require(run.Error==null && run.Onset>=start && run.Onset<end && spokenTurn!=null &&
                    spokenTurn.Guide==guide && job==null && decision==null && PendingSpeech,
                    "Speech did not start on the visibly marked delivery field.");
                if(conflict) {
                    // Wait for the application's own read of the unchanged field.
                    // The external edit must finish before the final can dispatch.
                    Task<Desktop.SpeechView> baseline;
                    Require(heardViews.TryGetValue(1,out baseline) && baseline!=null,"Missing delivery onset read.");
                    var heard=await baseline;
                    bool changed;
                    Require(heard!=null && heard.SameWindow(shown) && heard.Known(field,out changed) && !changed &&
                        run.Finals==0 && PendingSpeech && labTimer.ElapsedMilliseconds<end,
                        "The field was not unchanged at the start of the utterance.");
                    // Time the independent provider read-back itself. The later
                    // page and event inspection must not move that timestamp.
                    await Task.Run(externalEdit);
                    changedAt=labTimer.ElapsedMilliseconds;
                    Console.WriteLine("Delivery conflict onset_ms={0} readback_ms={1} pending={2} finals={3} review={4} edits={5}",
                        run.Onset-start,changedAt-start,PendingSpeech,run.Finals,decision!=null,stages.Count);
                    Require(run.Finals==0 && PendingSpeech && decision==null && stages.IsEmpty,
                        "The independent change missed the in-flight reply.");
                }
                await GuideWait(()=>run.Finals==phrases || run.Error!=null,"Missing offline delivery transcript.",25000);
                Console.WriteLine("Offline delivery case={0} lang={1} onset_ms={2} user_verified_ms={3} speech_ms={4} "+
                    "closed_vs_end_ms={5} final_vs_end_ms={6} raw=[{7}]",offlineCase,L("zh","en"),run.Onset-start,
                    ScrollOffset(changedAt,start),end-start,ScrollOffset(closed,end),ScrollOffset(run.Final,end),raw);
                Step intent=null;
                Require(run.Error==null && run.Starts==phrases && run.Finals==phrases && closed>=end && run.Final>=closed &&
                    Words(raw)==Words(reply) && GuideReply.TryParse(raw,out intent) && intent!=null &&
                    intent.Op=="set" && string.Equals(intent.Text,L("周五","blue"),StringComparison.OrdinalIgnoreCase),
                    "Missing a complete, recognized reply to the mark / "+run.Error);
                await WaitLab();
                CheckOfflineCommandWorker(true);
                Require(stages.IsEmpty && approvals==1 && !takeover.Armed,"The spoken reply authorized a write.");
                if(conflict) {
                    string notice=LabNotices();
                    Require(changedAt>=run.Onset && changedAt<run.Final && job==null && decision==null &&
                        proposal==null && previous==null &&
                        (notice.Contains(L("标注目标不再匹配","The highlighted target changed")) ||
                         notice.Contains(L("说话期间目标字段已变化","A target field changed during speech"))),
                        "Missing refusal for the independently changed field / "+notice);
                } else {
                    await CheckLabReview(DeliveryName,intent.Text,"",""," scrolled");
                    var edit=decision;
                    Require(edit!=scroll && proposalAnchor==guide.Anchor && GroupButton()==null &&
                        guide.Anchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal) &&
                        Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey,
                        "The reply lost its original field or independent approval.");
                    await CheckDeliveryValue("","");
                    SwitchClick(oldButton);
                    Require(decision==edit && !edit.Task.IsCompleted && stages.IsEmpty,
                        "Replaying the scroll approval authorized the edit.");
                    await Review("set",DeliveryName,intent.Text);
                    Require(previous!=null && previous.RuntimeKey==deliveryKey && previous.Text==intent.Text &&
                        LabNotices().Contains(L("已读回并核对文字","Text verified")),"Missing verified guided edit.");
                }
                elapsed=labTimer.ElapsedMilliseconds-end;
                await Task.Delay(650);
                await CheckDeliveryValue(conflict?"User text":intent.Text," delivery");
                CheckOfflineCommandWorker(true);
                Require(job==null && decision==null && tracking==null && !takeover.Armed && !PendingSpeech &&
                    heardViews.Count==0 && run.Error==null && run.Starts==phrases && run.Finals==phrases &&
                    voiceGeneration==generation && voice.OnsetVersion==sound+phrases && approvals==(conflict?1:2) &&
                    cancellations==0 && string.Join(" ",stages)==(conflict?"":DirectEditStages) &&
                    history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History),
                    "Unexpected edit, extra approval, speech restart or replayable reply.");
                Console.WriteLine("Offline delivery approvals={0} field_stages=[{1}] events=[{2}]",approvals,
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
            await GuideWait(()=>voice.CaptureReleased,"Offline delivery capture survived Stop.");
            CheckOfflineCommandWorker(false);
        }
    }
}
