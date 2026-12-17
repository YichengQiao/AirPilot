// Paired dictation races on the private Edge fixture. Only #733 sends
// synthetic PCM. #734–738 and #740 deliver callbacks to the same approved UI.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal async Task PairedGuardLab(int id)
        {
            bool afterSend=id==740;
            Require(((id>=733 && id<=738) || afterSend) && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && prefs.Provider=="local" && prefs.Bilingual && !prefs.PreferWindowsSpeech &&
                prefs.SpeechKey=="" && prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1") && mode=="background" &&
                labSpeech!=null && labSpeech.KeepAlive && !recording && job==null && decision==null &&
                dictation==null && !takeover.Armed && voice.CaptureReleased && !voice.DictationOpen &&
                Desktop.DictationProbe==null && Desktop.DictationProviderProbe==null && pairedReceipt==null,
                "Paired guards require a fresh private bilingual fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            dictationMetricsOnly=true;
            var initial=await DictationFieldLab("",0);
            Require(SameFixture(initial),"Unexpected paired dictation page.");
            string label=L("备注","Notes"),permission=L("允许听写两句","Dictate two phrases");
            string first=L("今天下午我们一起去公园散步","We can take a walk in the park this afternoon");
            string second=L("点击保存","Click Save");
            string combined=first+(Ui.Chinese?"":" ")+second;
            string fieldKey=One(initial,"field",label).RuntimeKey;
            var receipts=new List<Tuple<DictationSession,string>>();
            var pcm=id==733?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,first)):null;
            int ui=Thread.CurrentThread.ManagedThreadId;
            int attempts=0,released=0,writes=0,directWrites=0,sent=0,lost=0,errors=0;
            int starts=0,ends=0,finals=0,nativeVerified=0;
            string transcript=null;
            var parked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action holdFirst=()=>{
                parked.TrySetResult(voice.DictationAccepting(1));
                if(!release.Task.Wait(5000))throw new TimeoutException("Paired writer not released.");
                Interlocked.Exchange(ref released,1);
            };
            var secondParked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSecond=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var originalPost=voice.Post;
            var held=new Queue<Action>();
            bool postpone=false;
            Action<int> started=n=>{ starts++;if(n!=1)errors++; };
            Action<int> ended=n=>{
                ends++;
                if(id!=733 || n!=1) { errors++;return; }
                // Keep the final out of the UI until the old worker has
                // returned. A final replacing a draft would mask this race.
                postpone=true;
            };
            Action<int,string> ready=(n,text)=>{ finals++;if(n!=1)errors++;transcript=text; };
            Action<int> missed=n=>errors++;
            Action<string> failed=message=>errors++;
            try {
                if(id==736)pairedReceipt=(final,text)=>{
                    if(!final)errors++;
                    receipts.Add(Tuple.Create(dictation,text));
                };
                voice.PhraseStarted+=started;
                voice.DictationSegmentClosed+=ended;
                voice.PhraseReady+=ready;
                voice.PhraseMissed+=missed;
                voice.Error+=failed;
                if(id==733)voice.Post=action=>originalPost(delegate {
                    if(postpone)held.Enqueue(action);
                    else action();
                });
                Desktop.DictationProviderProbe=direct=>{
                    if(direct)Interlocked.Increment(ref directWrites);
                    Interlocked.Increment(ref writes);
                };
                Desktop.DictationProbe=stage=>{
                    if(Thread.CurrentThread.ManagedThreadId==ui)
                        throw new InvalidOperationException("Native dictation ran on the dispatcher.");
                    if(stage=="ready") {
                        int attempt=Interlocked.Increment(ref attempts);
                        if(attempt==1 && !afterSend)holdFirst();
                        else if(id==736 && attempt==2) {
                            // Inspect the actual first edit before the same
                            // provider can replace the field with both phrases.
                            secondParked.TrySetResult(true);
                            if(!releaseSecond.Task.Wait(5000))throw new TimeoutException("Second writer not released.");
                        }
                    }
                    // This point is after the provider's own echo, before
                    // independent fresh-tree verification in DictationWriter.
                    if(stage=="sent" && Interlocked.Increment(ref sent)==1) {
                        if(afterSend)holdFirst();
                        else if(id==735) {
                            Interlocked.Exchange(ref lost,1);
                            throw new InvalidOperationException("Simulated missing first verification.");
                        }
                    }
                    if(afterSend && stage=="verified")Interlocked.Increment(ref nativeVerified);
                };
                await SendLab(L("听写两句到备注","Dictate two sentences into Notes"));
                firstReview=labTimer.ElapsedMilliseconds;
                Require(decision!=null && !recording && !takeover.Armed && dictation==null,
                    "Missing paired review before capture.");
                feed.UpdateLayout();
                var allow=Elements(feed).OfType<Button>().Single(b=>permission.Equals(b.Content));
                await GuideWait(()=>allow.IsEnabled && overlay!=null && overlay.InPlace && overlay.Painted,
                    "Paired consent was not ready.");
                await DictationFieldLab("",0);
                // Ask places its details in a ScrollViewer. Its text joins
                // the visual tree only after the control template is loaded.
                var consent=LabNotices();
                Require(consent.Contains(label) && consent.Contains(L("35 秒","35 seconds")) &&
                    consent.Contains("512") && consent.Contains(L("0.8 秒","0.8 seconds")) &&
                    consent.Contains(L("两句之间麦克风保持开启","microphone stays on between phrases")),
                    "Missing bounded continuous capture disclosure.");
                Require(decision!=null && !decision.Task.IsCompleted && !voice.DictationOpen && !recording &&
                    !takeover.Armed && starts==0 && Volatile.Read(ref writes)==0,"Premature paired input.");
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
                await GuideWait(()=>job==null || (dictation!=null && voice.DictationOpen && !voice.CaptureReleased),
                    "No paired source after approval.",8500);
                var one=dictation;
                var owner=job;
                Require(one!=null && one.Continuous && one.Number==1 && one.Total==2 && one.Prefix==null &&
                    recording && live && takeover.Owns(owner) && decision==null && voice.DictationAccepting(1) &&
                    !voice.CommandSession(),"Missing dedicated first-phrase lease.");
                var lease=owner.Token;
                int generation=voiceGeneration,sequence=dispatchSequence;
                if(id==733)labSpeech.Say(pcm);
                else {
                    SpeechBegan(1);
                    DictationClosed(1);
                    SpeechReady(1,first);
                }
                await GuideWait(()=>parked.Task.IsCompleted || job==null,
                    afterSend?"No first post-send boundary.":"No first pre-send boundary.",8500);
                Require(parked.Task.IsCompleted && one.Attempted && !one.Verified && dictation==one &&
                    takeover.Owns(owner) && !lease.IsCancellationRequested && Volatile.Read(ref writes)==(afterSend?1:0) &&
                    verifiedDrafts.Count==0 && verifiedFinals==0,"First write escaped the requested gate.");
                if(id==733) {
                    Require(parked.Task.Result && !one.Final && starts==1,"First write was not a live draft.");
                    await GuideWait(()=>ends>0 || job==null,"No first acoustic boundary.",5000);
                    Require(ends==1 && postpone && one.Captured && !one.Final && finals==0 && !one.Next.Released &&
                        status.Text==L("两句听写 · 正在收音","Two phrases · Listening") &&
                        one.State.Text==L("第 2 句 · 可以说话了","Phrase 2 · speak now") &&
                        !voice.CaptureReleased && recording &&
                        !voice.DictationAccepting(1) && voice.DictationAccepting(2) &&
                        Volatile.Read(ref released)==0 && takeover.Owns(owner),"First segment did not retire its draft.");
                    release.TrySetResult(true);
                    await GuideWait(()=>liveInputFlight==null || job==null,"Stale draft did not settle.");
                    Require(Volatile.Read(ref released)==1 && Volatile.Read(ref attempts)==1 &&
                        Volatile.Read(ref writes)==0 && verifiedDrafts.Count==0 && verifiedFinals==0 &&
                        job==owner && !lease.IsCancellationRequested && !one.Final && finals==0 &&
                        voiceGeneration==generation,"Retired draft reached the provider before the final.");
                    await DictationFieldLab("",0);
                    postpone=false;
                    while(held.Count>0)held.Dequeue()();
                    await GuideWait(()=>job==null || (dictation!=null && dictation.Number==2),
                        "Could not verify the genuine first final.",12000);
                    Require(job==owner && takeover.Owns(owner) && voiceGeneration==generation && recording && live &&
                        one.Verified && dictation!=one && dictation.Prefix==transcript && dictation.Phrase==0 &&
                        finals==1 && Words(transcript)==Words(first) && verifiedFinals==1 && verifiedPhrase==transcript &&
                        Volatile.Read(ref writes)==1 && Volatile.Read(ref attempts)==2,
                        "First final failed, repeated, or started a new capture.");
                    firstVerifiedMark=firstFinalVerified;
                    Stop();
                } else {
                    Require(one.Final && one.Phrase==1 && verifiedFinals==0,"First final not pending.");
                    SpeechBegan(2);
                    var two=one.Next;
                    Require(two!=null && two.Phrase==2 && dictation==one && !one.Verified && !two.Verified &&
                        takeover.Owns(owner) && !lease.IsCancellationRequested && voiceGeneration==generation,
                        "Second onset did not overlap the unverified first write.");
                    if(id==734) {
                        takeover.Observe(false,512,0);
                        Require(!takeover.Armed && lease.IsCancellationRequested,"Takeover failed to revoke both phrases.");
                    } else if(afterSend) {
                        Require(Volatile.Read(ref directWrites)==1 && Volatile.Read(ref sent)==1 &&
                            Volatile.Read(ref nativeVerified)==0 && Volatile.Read(ref released)==0,
                            "Stop must land after the Edge edit but before independent verification.");
                        DictationClosed(2);
                        SpeechReady(2,L("停止","Stop"));
                        Require(lease.IsCancellationRequested && !recording && !live && !two.Final &&
                            !two.Attempted && two.Pending==null && !one.Verified,"Stop left a phrase authorized.");
                        // Retire the permission while the actual writer is
                        // still parked. A timeout is not evidence of revocation.
                        await GuideWait(()=>job==null && !takeover.Armed,
                            "The grant waited for the parked writer before revoking.",2000);
                        var unverified=await DictationFieldLab(first,1);
                        Require(!string.IsNullOrEmpty(fieldKey) && One(unverified,"field",label).RuntimeKey==fieldKey &&
                            liveInputFlight!=null && !liveInputFlight.IsCompleted && Volatile.Read(ref released)==0 &&
                            Volatile.Read(ref writes)==1 && verifiedFinals==0 && verifiedPhrase==null &&
                            LabNotices().Contains(L("听写未完成","Dictation incomplete")),
                            "The unverified edit was lost or reported as verified before release.");
                    } else if(id==737 || id==738) {
                        if(id==737) {
                            DictationClosed(2);
                            SpeechReady(2,L("停止","Stop"));
                        } else {
                            DictationPartial(2,L("取消明天的会议","Stop by the store"));
                            Require(takeover.Owns(owner) && !lease.IsCancellationRequested,
                                "Dictated words mentioning a stop canceled the grant.");
                            DictationPartial(2,L("请停止听写。","Please stop dictation."));
                        }
                        Require(lease.IsCancellationRequested && !recording && !live && !two.Final &&
                            !two.Attempted && two.Pending==null && !one.Verified && Volatile.Read(ref writes)==0 &&
                            Volatile.Read(ref released)==0,"Spoken stop did not cancel before the first send.");
                    } else {
                        DictationClosed(2);
                        SpeechReady(2,second);
                        Require(two.Final && two.Pending==second && two.Prefix==null && !two.Verified &&
                            !two.Attempted && !one.Verified && dictation==one && Volatile.Read(ref released)==0 &&
                            takeover.Owns(owner) && !lease.IsCancellationRequested && Volatile.Read(ref writes)==0,
                            "Second final bypassed the first receipt or canceled the grant.");
                    }
                    release.TrySetResult(true);
                    if(id==736) {
                        await GuideWait(()=>secondParked.Task.IsCompleted || job==null,
                            "No second send after the first verification.",9000);
                        Require(secondParked.Task.IsCompleted && one.Verified && dictation==two && two.Attempted &&
                            !two.Verified && two.Prefix==first && receipts.Count==1 && receipts[0].Item1==one &&
                            receipts[0].Item2==first && verifiedFinals==1 && verifiedPhrase==first &&
                            takeover.Owns(owner) && !lease.IsCancellationRequested && Volatile.Read(ref writes)==1 &&
                            Volatile.Read(ref sent)==1 && previous==null && !recording && !live,
                            "The buffered second phrase was not ordered after the first verification.");
                        var intermediate=await DictationFieldLab(first,1);
                        Require(!string.IsNullOrEmpty(fieldKey) && One(intermediate,"field",label).RuntimeKey==fieldKey &&
                            job==owner && Volatile.Read(ref writes)==1,"First edit reached a different field.");
                        firstVerifiedMark=firstFinalVerified;
                        releaseSecond.TrySetResult(true);
                    }
                }
                await GuideWait(()=>job==null && liveInputFlight==null && voice.CaptureReleased,
                    "Paired recording or writer still active.",9000);
                elapsed=labTimer.ElapsedMilliseconds;
                // Old callbacks must neither open a command turn nor retry.
                DictationPartial(2,second);
                SpeechReady(2,second);
                await Task.Delay(500);
                bool complete=id==736;
                int expected=complete?2:id==734 || id==737 || id==738?0:1;
                int confirmed=complete?2:id==733?1:0;
                var after=await DictationFieldLab(complete?combined:id==733?transcript:expected==0?"":first,expected);
                if(afterSend)Require(One(after,"field",label).RuntimeKey==fieldKey && !one.Next.Attempted &&
                    !one.Next.Verified && verifiedPhrase==null && Volatile.Read(ref nativeVerified)==0 &&
                    LabNotices().Contains(L("听写未完成","Dictation incomplete")) &&
                    !LabNotices().Contains(L("并核对整句","Full phrase verified")),
                    "A late read-back, success or second edit survived the post-send stop.");
                if(complete)Require(one.Next.Verified && receipts.Count==2 && receipts[1].Item1==one.Next &&
                    receipts[1].Item2==combined && verifiedPhrase==combined && previous!=null && previous.Op=="set" &&
                    previous.RuntimeKey==fieldKey && previous.Text==combined && One(after,"field",label).RuntimeKey==fieldKey &&
                    !recent.Contains(combined),"Merged final or field identity differed from the two ordered receipts.");
                Require(Volatile.Read(ref released)==1 && Volatile.Read(ref writes)==expected &&
                    Volatile.Read(ref directWrites)==expected && Volatile.Read(ref sent)==expected &&
                    Volatile.Read(ref lost)==(id==735?1:0) && Volatile.Read(ref attempts)==(id==733 || complete?2:1) &&
                    verifiedDrafts.Count==0 && verifiedFinals==confirmed && one.Verified==(confirmed>0) &&
                    starts==(id==733?1:0) && ends==starts && finals==starts && errors==0 &&
                    job==null && liveInputFlight==null && voice.CaptureReleased && !voice.DictationOpen &&
                    !recording && !live && !takeover.Armed && dictation==null && (previous!=null)==complete &&
                    input.Text=="" && !recent.Contains(first) && !recent.Contains(second) &&
                    overlay==null && decision==null && heardViews.Count==0 && approvals==1 &&
                    dispatchSequence==sequence+(id==733 || id==737 || id==738 || afterSend?1:0) &&
                    LabNotices().Contains(L("并核对两句","Both phrases verified"))==complete &&
                    (id!=735 || LabNotices().Contains(L("听写未完成","Dictation incomplete"))),
                    "Paired guard leaked an edit, permission, retry, command or success.");
                Console.WriteLine("Paired guard case={0} lang={1} source={2} pre_send={3} provider_writes={4} "+
                    "lost_first_verification={5} verified_finals={6} verified_drafts={7}",
                    id,L("zh","en"),id==733?"synthetic":"controlled",attempts,writes,lost,verifiedFinals,verifiedDrafts.Count);
            } finally {
                release.TrySetResult(true);
                releaseSecond.TrySetResult(true);
                pairedReceipt=null;
                voice.Post=originalPost;
                voice.PhraseStarted-=started;
                voice.DictationSegmentClosed-=ended;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                Stop();
                Desktop.DictationProbe=null;
                Desktop.DictationProviderProbe=null;
            }
        }
    }
}
