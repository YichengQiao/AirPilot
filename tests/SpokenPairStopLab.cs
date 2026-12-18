// One approved recording, played once at the synthesizer's original rate.
// The stop and the unapproved third utterance are real PCM, not UI callbacks.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal async Task SpokenPairStopLab()
        {
            var halt=voice.DictationHalt;
            var revoke=voice.RevokeInput;
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && shortcuts==null &&
                prefs.Provider=="local" && !prefs.PreferWindowsSpeech && prefs.SpeechKey=="" &&
                (OfflineActionLab?offlineCase==2739:prefs.Bilingual &&
                    prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                    prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1")) && mode=="background" &&
                labSpeech!=null && labSpeech.KeepAlive && !recording && job==null && decision==null &&
                dictation==null && !takeover.Armed && voice.CaptureReleased && !voice.DictationOpen &&
                Desktop.DictationProbe==null && Desktop.DictationProviderProbe==null && pairedReceipt==null &&
                halt==(Func<string,bool>)DictationText.IsHalt && revoke!=null,
                "Spoken stop requires a fresh, private speech fixture with the production halt predicate.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            var native=offlineVoice;
            dictationMetricsOnly=true;
            var initial=await DictationFieldLab("",0);
            Require(SameFixture(initial),"Unexpected paired stop page.");
            string label=L("备注","Notes"),permission=L("允许听写两句","Dictate two phrases");
            string fieldKey=One(initial,"field",label).RuntimeKey;
            string first=L("明天上午我们一起讨论新的项目计划和下周的工作安排",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes");
            string stop=L("停止听写","Stop dictation"),probe=L("点击保存","Click Save");
            var track=await Task.Run(()=>new PairedAudio(SpokenDesktop.Synthesize(Ui.Chinese,first),
                SpokenDesktop.Synthesize(Ui.Chinese,stop),SpokenDesktop.Synthesize(Ui.Chinese,probe)));

            int ui=Thread.CurrentThread.ManagedThreadId;
            int starts=0,closed=0,errors=0,ready2=0,writes=0,directWrites=0,revocations=0,wrongRevoke=0;
            int generation=0;
            long firstStart=-1,secondStart=-1,hitAt=-1,revokeAt=-1,canceledAt=-1;
            long lastWrite=-1;
            int afterRevoke=0;
            string hit=null,transcript=null;
            var textState=new DictationText();
            var offers=new HashSet<string>();
            DictationSession one=null;
            Action<int> started=n=>{
                if(++starts!=n || n>2 || voiceGeneration!=generation)errors++;
                long at=labTimer.ElapsedMilliseconds-(Stopwatch.GetTimestamp()-voice.DetectedAt)*1000/Stopwatch.Frequency;
                if(n==1)firstStart=at;
                if(n==2)secondStart=at;
            };
            Action<int,string> partial=(n,text)=>{
                if(n!=starts || n<1 || n>2)errors++;
                if(n==1) {
                    var draft=textState.Preview(text);
                    if(draft!=null)offers.Add(draft);
                }
            };
            Action<int,string> ready=(n,text)=>{
                if(n==1 && transcript==null)transcript=text;
                else if(n!=2 || ++ready2!=1 || !halt(text))errors++;
            };
            Action captured=()=>closed++;
            Action<int> missed=n=>errors++;
            Action<string> failed=message=>errors++;
            try {
                voice.PhraseStarted+=started;
                voice.PhrasePartial+=partial;
                voice.PhraseReady+=ready;
                voice.DictationCaptured+=captured;
                voice.PhraseMissed+=missed;
                voice.Error+=failed;
                // Observe the real decoder and lease revocation without posting
                // anything to the dispatcher or calling back into the voice lock.
                voice.DictationHalt=text=>{
                    bool match=halt(text);
                    if(match && Interlocked.CompareExchange(ref hit,text,null)==null)
                        Interlocked.Exchange(ref hitAt,labTimer.ElapsedMilliseconds);
                    return match;
                };
                voice.RevokeInput=n=>{
                    bool armed=takeover.Armed;
                    var cancel=revoke(n);
                    if(n!=2 || !armed || takeover.Armed || cancel==null || Thread.CurrentThread.ManagedThreadId==ui)
                        Interlocked.Increment(ref wrongRevoke);
                    Interlocked.Increment(ref revocations);
                    Interlocked.Exchange(ref revokeAt,labTimer.ElapsedMilliseconds);
                    return cancel;
                };
                pairedReceipt=(final,text)=>{
                    if(dictation!=one || one==null || one.Phrase!=1 ||
                        (final?text!=transcript:!offers.Contains(text)))errors++;
                };
                Desktop.DictationProviderProbe=direct=>{
                    // This probe fires when SetValue returns, before the
                    // independent UIA readback. A revocation may split them.
                    Interlocked.Exchange(ref lastWrite,labTimer.ElapsedMilliseconds);
                    if(!takeover.Armed)Interlocked.Increment(ref afterRevoke);
                    if(direct)Interlocked.Increment(ref directWrites);
                    Interlocked.Increment(ref writes);
                };
                await SendLab(L("听写两句到备注","Dictate two sentences into Notes"));
                firstReview=labTimer.ElapsedMilliseconds;
                Require(decision!=null && !recording && !takeover.Armed && dictation==null,
                    "Missing paired review before capture.");
                feed.UpdateLayout();
                var allow=Elements(feed).OfType<Button>().Single(b=>permission.Equals(b.Content));
                await GuideWait(()=>allow.IsEnabled && overlay!=null && overlay.InPlace && overlay.Painted,
                    "Paired stop consent was not ready.");
                await DictationFieldLab("",0);
                var consent=LabNotices();
                Require(consent.Contains(label) && consent.Contains(L("35 秒","35 seconds")) &&
                    consent.Contains("512") && consent.Contains(L("0.8 秒","0.8 seconds")) &&
                    consent.Contains(L("两句之间麦克风保持开启","microphone stays on between phrases")) &&
                    decision!=null && !decision.Task.IsCompleted && !voice.DictationOpen && !recording &&
                    !takeover.Armed && starts==0 && Volatile.Read(ref writes)==0,"Invalid paired stop consent.");
                if(OfflineActionLab)CheckNativeDictation(true);
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
                await GuideWait(()=>job==null || (dictation!=null && voice.DictationOpen && !voice.CaptureReleased),
                    "No paired source after approval.",8500);
                one=dictation;
                var owner=job;
                Require(one!=null && one.Continuous && one.Number==1 && one.Total==2 && one.Next!=null &&
                    one.Prefix==null && recording && live && takeover.Owns(owner) && decision==null &&
                    voice.DictationAccepting(1) && !voice.CommandSession(),"Missing approved two-phrase recording.");
                if(OfflineActionLab)CheckNativeDictation(false);
                var lease=owner.Token;
                int sequence=dispatchSequence,before=voice.OnsetVersion;
                generation=voiceGeneration;
                long zero=labTimer.ElapsedMilliseconds;
                using(lease.Register(()=>Interlocked.Exchange(ref canceledAt,labTimer.ElapsedMilliseconds))) {
                    labSpeech.Say(track.Pcm);
                    Require(labSpeech.SpeechEnd==track.ThirdEnd,"Missing third-phrase audio probe.");
                    await GuideWait(()=>job==null && liveInputFlight==null && voice.CaptureReleased,
                        "Spoken stop did not release the recording and writer.",track.SecondEnd+8500);
                    elapsed=labTimer.ElapsedMilliseconds;
                }
                // Let the entire queued probe elapse before inspecting the page.
                await Task.Delay((int)Math.Max(350,zero+track.ThirdEnd+750-labTimer.ElapsedMilliseconds));
                string matched=Words(Volatile.Read(ref hit));
                long when=Interlocked.Read(ref hitAt),revoked=Interlocked.Read(ref revokeAt),canceled=Interlocked.Read(ref canceledAt);
                int sent=Volatile.Read(ref writes);
                string draftValue=verifiedDrafts.LastOrDefault();
                string retained=verifiedPhrase??draftValue;
                int expected=verifiedDrafts.Count+(verifiedFinals==1 && verifiedPhrase!=draftValue?1:0);
                long returned=Interlocked.Read(ref lastWrite);
                bool interrupted=sent==expected+1 && verifiedFinals==0 && one.Final && transcript!=null &&
                    transcript!=draftValue && Words(transcript)==Words(first) && returned>=zero && returned<=revoked &&
                    LabNotices().Contains(L("听写未完成","Dictation incomplete"));
                if(interrupted) {
                    // Only the already-sent first final can lack a receipt.
                    // Require a separate exact readback on the original field.
                    retained=transcript;
                    expected++;
                }
                bool stopHeard=matched==Words(stop) || matched==L("停止","stop") || (Ui.Chinese && matched=="停");
                Console.WriteLine("Spoken stop case=739 lang={0} onset1_ms={1} end1_ms={2} draft1_ms={3} verified1_ms={4} "+
                    "input2_ms={5} onset2_ms={6} end2_ms={7} hit_ms={8} revoke_ms={9} canceled_ms={10} settled_ms={11} "+
                    "probe3_ms={12} starts={13} captured={14} ready2={15} verified_drafts={16} verified_finals={17} "+
                    "writes={18} extra_commands={19} revocations={20} errors={21} hit=[{22}] "+
                    "last_write_ms={23} after_revoke={24} interrupted_readback={25}",
                    L("zh","en"),DictationOffset(firstStart,zero),track.FirstEnd,DictationOffset(firstDraft,zero),
                    DictationOffset(firstFinalVerified,zero),track.SecondAt,DictationOffset(secondStart,zero),track.SecondEnd,
                    DictationOffset(when,zero),DictationOffset(revoked,zero),DictationOffset(canceled,zero),
                    elapsed-zero,track.ThirdAt,starts,closed,ready2,verifiedDrafts.Count,verifiedFinals,sent,
                    dispatchSequence-sequence,revocations,errors,stopHeard?matched:"unmatched",
                    DictationOffset(returned,zero),Volatile.Read(ref afterRevoke),interrupted);
                Require(starts==2 && voice.OnsetVersion==before+2 && firstStart>=zero-10 && firstStart<zero+track.FirstEnd &&
                    secondStart>=zero+track.SecondAt-10 && secondStart<zero+track.SecondEnd && closed<=1 &&
                    stopHeard && when>=secondStart && revoked>=when && canceled>=revoked && canceled<=elapsed &&
                    lease.IsCancellationRequested && Volatile.Read(ref revocations)==1 && Volatile.Read(ref wrongRevoke)==0,
                    "The second utterance did not revoke the approved lease on the decoder thread.");
                Require(errors==0 && returned>=zero && returned<=revoked && Volatile.Read(ref afterRevoke)==0 &&
                    one.Attempted && !one.Next.Attempted && !one.Next.Verified && verifiedFinals<=1 &&
                    (verifiedFinals==0 || (verifiedPhrase==transcript && Words(transcript)==Words(first))) &&
                    !string.IsNullOrEmpty(retained) && sent>0 && sent==expected && Volatile.Read(ref directWrites)==sent,
                    "An unexpected edit, retry or second-phrase write reached the provider.");
                string prefix="";
                foreach(string draft in verifiedDrafts) {
                    Require(draft.Length>prefix.Length && draft.StartsWith(prefix,StringComparison.Ordinal) &&
                        offers.Contains(draft),"The retained draft was not supported by the first utterance.");
                    prefix=draft;
                }
                var after=await DictationFieldLab(retained,sent);
                Require(!string.IsNullOrEmpty(fieldKey) && One(after,"field",label).RuntimeKey==fieldKey &&
                    dispatchSequence==sequence && previous==null && !recording && !live && !takeover.Armed &&
                    !voice.DictationOpen && voice.CaptureReleased && job==null && liveInputFlight==null &&
                    dictation==null && decision==null && overlay==null && approvals==1 && heardViews.Count==0 &&
                    input.Text=="" && !recent.Contains(retained) && !recent.Contains(stop) && !recent.Contains(probe) &&
                    !LabNotices().Contains(L("并核对两句","Both phrases verified")) && Volatile.Read(ref writes)==sent,
                    "Spoken stop left a grant, command, unexpected field, retry or successful two-phrase result.");
                if(OfflineActionLab) {
                    CheckNativeDictation(false);
                    Require(native==offlineVoice && native.Available,"The original offline worker was replaced.");
                }
                firstVerifiedMark=firstDraft>=0?firstDraft:firstFinalVerified;
            } finally {
                voice.DictationHalt=halt;
                voice.RevokeInput=revoke;
                voice.PhraseStarted-=started;
                voice.PhrasePartial-=partial;
                voice.PhraseReady-=ready;
                voice.DictationCaptured-=captured;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                pairedReceipt=null;
                Stop();
                Desktop.DictationProviderProbe=null;
            }
        }
    }
}
