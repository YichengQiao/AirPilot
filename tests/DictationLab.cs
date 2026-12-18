using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static volatile Action<string> DictationProbe;
        internal static volatile Action<bool> DictationProviderProbe;
        static partial void OnDictationProvider(bool direct)
        {
            Console.WriteLine(direct?"Dictation provider Edge":"Dictation provider UIA client");
            var probe=DictationProviderProbe;
            if(probe!=null)probe(direct);
        }

        static partial void OnDictationBoundary(string stage)
        {
            var probe=DictationProbe;
            if(probe!=null)probe(stage);
        }
    }

    internal sealed partial class Cockpit
    {
        readonly List<string> verifiedDrafts=new List<string>();
        readonly List<long> verifiedDraftTimes=new List<long>();
        string verifiedPhrase;
        int verifiedFinals;
        bool dictationMetricsOnly;
        Action<bool,string> pairedReceipt;
        long firstDraft=-1,firstFinalVerified=-1;
        partial void OnDictationVerified(bool final,string text)
        {
            if(final) {
                if(verifiedFinals==0)firstFinalVerified=labTimer.ElapsedMilliseconds;
                verifiedPhrase=text;verifiedFinals++;
            }
            else {
                if(firstDraft<0)firstDraft=labTimer.ElapsedMilliseconds;
                verifiedDrafts.Add(text);
                verifiedDraftTimes.Add(labTimer.ElapsedMilliseconds);
            }
            if(pairedReceipt!=null)pairedReceipt(final,text);
            if(!dictationMetricsOnly)
                Console.WriteLine("Dictation "+(final?"final":"draft")+" verified at "+labTimer.ElapsedMilliseconds+" ms ["+text+"]");
        }

        static string Words(string text)
        {
            return Regex.Replace(text??"", @"[\s\p{P}]+",Ui.Chinese?"":" ").Trim().ToLowerInvariant();
        }

        static string DictationOffset(long mark,long start)
        {
            return mark<0?"NA":(mark-start).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        async Task<Shot> DictationFieldLab(string value,int count)
        {
            return await InspectLab("",value,string.Concat(Enumerable.Repeat(" notes",count)));
        }

        void CheckNativeDictation(bool review)
        {
            string language=Ui.Chinese?"zh-CN":"en-US";
            Require(offlineVoice!=null && offlineVoice.Available && offlineChinese==Ui.Chinese &&
                !prefs.Bilingual && string.IsNullOrEmpty(prefs.SpeechEndpoint) && string.IsNullOrEmpty(prefs.SpeechKey),
                "Expected the isolated offline worker without an HTTP profile.");
            if(review) {
                Require(LabNotices().Contains("SenseVoice · "+language+" · "+L("离线","Offline")) &&
                    !voice.DictationOpen && !takeover.Armed && approvals==0,"Wrong offline recognizer or premature grant.");
                return;
            }
            Require(voice.PortableTranscribe!=null && voice.PortableTranscribe.Target==offlineVoice &&
                voice.Language==language && voice.Model=="sensevoice" && voice.LocalDictationPreviews &&
                voice.WhisperPartials && string.IsNullOrEmpty(voice.Endpoint) && string.IsNullOrEmpty(voice.Key) &&
                string.IsNullOrEmpty(voice.HintEndpoint),"The approved offline speech route changed.");
        }

        async Task OpenDictationCommand()
        {
            if(!OfflineActionLab) { await OpenLabSpeech();return; }
            CheckListeningButton(handsFree);
            SwitchClick(handsFree);
            await GuideWait(()=>voice.CommandSession() && !voice.CaptureReleased,"Offline command capture did not open.");
            CheckNativeDictation(false);
        }

        async Task StopSecondDraft()
        {
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int ui=Thread.CurrentThread.ManagedThreadId;
            Desktop.DictationProbe=stage=>{
                if(stage!="ready")return;
                if(Thread.CurrentThread.ManagedThreadId==ui)throw new Exception("Test gate on UI thread.");
                if(ready.TrySetResult(true) && !resume.Task.Wait(5000))
                    throw new TimeoutException("Second draft was not released.");
            };
            try {
                var lease=job.Token;
                SpeechBegan(1);
                DictationPartial(1,"Second draft here");
                DictationPartial(1,"Second draft grows");
                await GuideWait(()=>ready.Task.IsCompleted || job==null,"No second draft at dispatch.",7000);
                Require(ready.Task.IsCompleted && recording && takeover.Armed && !lease.IsCancellationRequested,
                    "Second draft did not reach the live dispatch guard.");
                DictationPartial(1,L("停止","Stop"));
                Require(!recording && lease.IsCancellationRequested,"A spoken stop left the pending edit active.");
            } finally { resume.TrySetResult(true);Desktop.DictationProbe=null; }
        }

        // Use the same 50 ms blocks and RMS threshold as SpokenDesktop.Say.
        // Only silent leading/trailing blocks are removed; the speech is
        // copied sample-for-sample, including any pauses inside a phrase.
        static Tuple<int,int> PairedVoiceBounds(byte[] pcm)
        {
            int begin=-1,end=-1;
            for(int offset=0;offset+1600<=pcm.Length;offset+=1600) {
                long energy=0;
                for(int j=offset;j<offset+1600;j+=2) {
                    int sample=BitConverter.ToInt16(pcm,j);
                    energy+=sample*sample;
                }
                if(energy/800<180*180)continue;
                if(begin<0)begin=offset;
                end=offset+1600;
            }
            Require(begin>=0 && end>begin,"Silent paired dictation fixture.");
            return Tuple.Create(begin,end);
        }

        sealed class PairedAudio
        {
            internal byte[] Pcm;
            internal int FirstEnd,SecondAt,SecondEnd,ThirdAt,ThirdEnd;

            internal PairedAudio(byte[] first,byte[] second,byte[] probe)
            {
                var a=PairedVoiceBounds(first);
                var b=PairedVoiceBounds(second);
                var c=PairedVoiceBounds(probe);
                FirstEnd=a.Item2/32;
                SecondAt=FirstEnd+750;
                SecondEnd=SecondAt+(b.Item2-b.Item1)/32;
                ThirdAt=SecondEnd+1300;
                ThirdEnd=ThirdAt+(c.Item2-c.Item1)/32;
                Pcm=new byte[(ThirdEnd+750)*32];
                Buffer.BlockCopy(first,0,Pcm,0,a.Item2);
                Buffer.BlockCopy(second,b.Item1,Pcm,SecondAt*32,b.Item2-b.Item1);
                Buffer.BlockCopy(probe,c.Item1,Pcm,ThirdAt*32,c.Item2-c.Item1);
            }
        }

        async Task TwoPhraseLab(Shot initial,int id)
        {
            dictationMetricsOnly=true;
            bool spoken=id==724 || id==730 || id==732,command=id==730;
            bool nativePair=OfflineActionLab && (id==724 || id==732);
            string request=L("听写两句到备注","Dictate two sentences into Notes");
            string label=L("备注","Notes"),permission=L("允许听写两句","Dictate two phrases");
            string first=L("明天上午我们一起讨论新的项目计划和下周的工作安排",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes");
            string second=L("今天下午我们一起去公园散步","We can take a walk in the park this afternoon");
            byte[] a=null,b=null;
            PairedAudio track=null;
            if(spoken) {
                Require((OfflineActionLab || prefs.Bilingual) && labSpeech.KeepAlive,"Local recognition and an isolated source are required.");
                a=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,first));
                b=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,second));
                if(id==732) {
                    byte[] probe=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,L("点击保存","Click Save")));
                    track=new PairedAudio(a,b,probe);
                    using(var hash=System.Security.Cryptography.SHA256.Create())
                        Console.WriteLine("Continuous PCM lang={0} rate=16000 gap_ms={1} probe_gap_ms={2} sha256={3}",
                            L("zh","en"),track.SecondAt-track.FirstEnd,track.ThirdAt-track.SecondEnd,
                            BitConverter.ToString(hash.ComputeHash(track.Pcm)).Replace("-",""));
                }
            } else {
                // A mixed -Bilingual run must not silently upgrade these
                // manually driven, two-generation cancellation fixtures.
                prefs.Bilingual=prefs.SingleSense=false;
                prefs.PreferWindowsSpeech=false;
                prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                prefs.SpeechModel="whisper-1";
            }
            int starts=0,closed=0,writes=0,directWrites=0,errors=0;
            var transcripts=new List<string>();
            // Observe each stream independently. PhraseReady can run after
            // the cockpit has already retired the recording for final 2.
            var segmentIds=new List<int>();
            var taggedFinals=new List<Tuple<int,string>>();
            Action<int> segment=segmentIds.Add;
            Action<int,string> tagged=(number,text)=>taggedFinals.Add(Tuple.Create(number,text));
            if(nativePair) {
                voice.DictationSegmentClosed+=segment;
                voice.PhraseReady+=tagged;
            }
            var pairs=new List<Tuple<int,string,string,long>>();
            var receipts=new List<Tuple<DictationSession,string,int,long>>();
            var sessions=new HashSet<int>();
            var launch=new SpokenRun();
            string prior=null,heard=null;
            int beforeCapture=0,firstGeneration=0;
            long firstFinal=-1,secondFinal=-1,firstStart=-1,secondStart=-1,capturedAt=-1;
            long promptAt=-1;
            TextBlock observed=null;
            var stateText=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock));
            EventHandler observePrompt=delegate {
                if(promptAt<0 && observed.IsVisible && observed.Text==L("第 2 句 · 可以说话了","Phrase 2 · speak now"))
                    promptAt=labTimer.ElapsedMilliseconds;
            };
            bool speakingBeforeCheck=false;
            voice.PhraseStarted+=n=>{
                if(command) {
                    if(n!=1)errors++;
                    launch.Starts++;launch.Onset=labTimer.ElapsedMilliseconds;return;
                }
                starts++;prior=null;
                sessions.Add(voiceGeneration);
                if(n!=starts || starts>2 || voiceGeneration!=firstGeneration)errors++;
                // VoiceInput timestamps the first voiced frame, even when
                // its dispatcher's callback runs later than that frame.
                long at=labTimer.ElapsedMilliseconds-
                    (System.Diagnostics.Stopwatch.GetTimestamp()-voice.DetectedAt)*1000/System.Diagnostics.Stopwatch.Frequency;
                if(starts==1)firstStart=at;
                if(starts==2) {
                    secondStart=at;
                    speakingBeforeCheck=firstFinalVerified<0 || at<firstFinalVerified;
                }
            };
            voice.DictationCaptured+=()=>{ closed++;capturedAt=labTimer.ElapsedMilliseconds; };
            voice.Final+=text=>{
                if(command) { launch.Finals++;launch.Final=labTimer.ElapsedMilliseconds;heard=text;return; }
                if(transcripts.Count==0)firstFinal=labTimer.ElapsedMilliseconds;
                if(transcripts.Count==1)secondFinal=labTimer.ElapsedMilliseconds;
                transcripts.Add(text);
            };
            voice.PhraseMissed+=n=>{if(command)launch.Error="Missed two-phrase request";else errors++;};
            voice.Error+=error=>{errors++;if(command)launch.Error=error;};
            voice.PhrasePartial+=(n,text)=>{
                if(command)return;
                var d=dictation;
                if(!spoken || d==null || n!=starts || n<1 || n>2 ||
                    !((d.Number==n && d.Phrase==n) || (id==732 && n==2 && d.Number==1 && d.Phrase==1))) {
                    errors++;return;
                }
                // The second utterance may already be decoding while the first
                // is being verified. Rebuild its prefix from the real final later.
                if(prior!=null)pairs.Add(Tuple.Create(n,prior,text,labTimer.ElapsedMilliseconds));
                prior=text;
            };
            if(spoken)pairedReceipt=(final,text)=>{
                var current=dictation;
                if(current==null || current.Number!=receipts.Count+1 || current.Total!=2 ||
                    current.Phrase!=current.Number)errors++;
                if(final)receipts.Add(Tuple.Create(current,text,verifiedDrafts.Count,labTimer.ElapsedMilliseconds));
            };
            Desktop.DictationProviderProbe=direct=>{
                Interlocked.Increment(ref writes);
                if(direct)Interlocked.Increment(ref directWrites);
            };
            try {
                if(command) {
                    var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,request));
                    await OpenDictationCommand();
                    await SayLab(launch,request,pcm);
                    command=false;
                    string name;int count;
                    Require(launch.Starts==1 && launch.Finals==1 && launch.Onset<launch.Zero &&
                        DictationText.Parse(heard,out name,out count) && count==2 &&
                        string.Equals(name,label,StringComparison.OrdinalIgnoreCase),
                        "Unrecognized spoken two-phrase request / "+heard);
                    Console.WriteLine("Two-phrase command lang={0} audio_ms={1} onset_ms={2} final_vs_end_ms={3} review_vs_end_ms={4}",
                        L("zh","en"),labSpeech.SpeechEnd,launch.Onset-launch.Zero+labSpeech.SpeechEnd,
                        launch.Final-launch.Zero,labTimer.ElapsedMilliseconds-launch.Zero);
                } else if(id==731) {
                    SelectMode("preview");
                    await SendLab(request);
                    Require(mode=="preview" && overlay!=null && job==null && decision==null && !recording &&
                        !takeover.Armed && voice.CaptureReleased && dictation==null && voiceGeneration==0,
                        "Preview opened a recording or requested input permission.");
                    await DictationFieldLab("",0);
                    var review=Elements(feed).OfType<Button>().Single(x=>
                        L("切换到后台并核对","Review in Background").Equals(x.Content));
                    review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitLab();
                } else await SendLab(request);
                firstReview=labTimer.ElapsedMilliseconds;
                Require(mode=="background" && decision!=null && recording==(id==730) && live==(id==730) &&
                    !voice.DictationOpen && !takeover.Armed &&
                    dictation==null && LabNotices().Contains(label),"Missing two-phrase review.");
                var allow=Elements(feed).OfType<Button>().Single(x=>permission.Equals(x.Content));
                await GuideWait(()=>allow.IsEnabled && overlay!=null && overlay.Painted,"No two-phrase consent.");
                await DictationFieldLab("",0);
                if(OfflineActionLab)CheckNativeDictation(true);
                Require(decision!=null && !decision.Task.IsCompleted && recording==(id==730) && !voice.DictationOpen &&
                    starts==0 && closed==0 && transcripts.Count==0 && errors==0 &&
                    Volatile.Read(ref writes)==0,"Premature two-phrase capture or edit.");
                if(id==731) {
                    Require(voiceGeneration==0 && LabNotices().Contains("35") && LabNotices().Contains("512") &&
                        !Elements(feed).OfType<Button>().Any(x=>L("允许听写一句","Dictate one phrase").Equals(x.Content)),
                        "Background review lost the original two-phrase scope.");
                    await LabConsent(permission,true);
                    allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    SpeechBegan(1);DictationPartial(1,"Unapproved draft");SpeechReady(1,"Unapproved final");
                    await Task.Delay(350);
                    elapsed=labTimer.ElapsedMilliseconds;
                    await DictationFieldLab("",0);
                    Require(approvals==0 && cancellations==1 && starts==0 && voiceGeneration==0 && !recording && !live &&
                        voice.CaptureReleased && !voice.DictationOpen && !takeover.Armed && decision==null && job==null &&
                        dictation==null && overlay==null && verifiedFinals==0 && verifiedDrafts.Count==0 &&
                        Volatile.Read(ref writes)==0 && previous==null,"Canceled review allowed a late grant or write.");
                    Console.WriteLine("Two-phrase preview canceled, recordings=0 edits=0");
                    return;
                }
                int beforeApproval=voiceGeneration;
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
                await GuideWait(()=>job==null || (dictation!=null && voice.DictationOpen),"No first recording.",8500);
                var one=dictation;
                var owner=job;
                int generation=voiceGeneration,sequence=dispatchSequence;
                Require(one!=null && one.Number==1 && one.Total==2 && one.Prefix==null && recording && live &&
                    generation>beforeApproval && takeover.Owns(owner) && decision==null,"Unexpected first grant.");
                if(OfflineActionLab) {
                    CheckNativeDictation(false);
                    Require(one.Continuous && one.Next!=null && !voice.CommandSession(),"Missing paired native capture.");
                }
                firstGeneration=generation;
                if(spoken) {
                    observed=one.State;
                    stateText.AddValueChanged(observed,observePrompt);
                }
                beforeCapture=voice.OnsetVersion;
                string value=L("点击保存并保留第一句。","Click Save and keep the first sentence.");
                int expectedWrites=1,external=0;
                long firstAt=labTimer.ElapsedMilliseconds,firstEnd=-1,secondAt=-1,secondEnd=-1;
                DictationSession prompted=null;
                if(track!=null) {
                    // Queue once. The capture source owns the inter-phrase
                    // timing. Neither receipt nor UI progress can delay B.
                    labSpeech.Say(track.Pcm);
                    firstEnd=firstAt+track.FirstEnd;
                    secondAt=firstAt+track.SecondAt;
                    secondEnd=firstAt+track.SecondEnd;
                    Require(labSpeech.SpeechEnd==track.ThirdEnd,"Missing third-phrase audio probe.");
                } else if(spoken) {
                    // The same capture stays open. Let its silent source
                    // finish the gap so Say(B) cannot reset A's padding clock.
                    labSpeech.Say(a,true);
                    firstEnd=firstAt+labSpeech.SpeechEnd;
                } else {
                    SpeechBegan(1);
                    if(id==725) {
                        DictationPartial(1,"First draft here");
                        DictationPartial(1,"First draft grows");
                        await GuideWait(()=>verifiedDrafts.Count>0 || job==null,"No first draft.",8000);
                        value="First draft";
                        Require(verifiedDrafts.SequenceEqual(new[]{value}) && !one.Final,"No interruptible first draft.");
                        Stop();
                    } else SpeechReady(1,value);
                }
                if(id!=725 && track==null) {
                    await GuideWait(()=>job==null || (dictation!=null && dictation.Number==2 && voice.DictationOpen),
                        "No second recording after first verification.",18000);
                    feed.UpdateLayout();
                    long secondReady=labTimer.ElapsedMilliseconds;
                    var two=dictation;
                    int split=verifiedDrafts.Count;
                    if(spoken) {
                        Require(starts==1 && closed==0 && !voice.CaptureReleased && voice.OnsetVersion==beforeCapture+1 &&
                            transcripts.Count==1 && Words(transcripts[0])==Words(first),
                            "First phrase recognition or capture count differs.");
                        value=transcripts[0];
                        expectedWrites=split+(verifiedDrafts.LastOrDefault()==value?0:1);
                    }
                    Require(one.Verified && verifiedFinals==1 && verifiedPhrase==value && two!=null && two!=one &&
                        two.Number==2 && two.Total==2 && two.Prefix==value && !two.Final &&
                        two.Phrase==0 && (spoken?voiceGeneration==generation:voiceGeneration>generation) &&
                        two.State.Text==L("第 2 句 · 可以说话了","Phrase 2 · speak now") &&
                        recording && live && job==owner && takeover.Owns(owner) && decision==null &&
                        Volatile.Read(ref writes)==expectedWrites,"First receipt did not precede the second prompt.");
                    if(spoken) {
                        Require(firstEnd<=firstFinal && firstFinal<=firstFinalVerified && firstFinalVerified<=secondReady &&
                            two.State.IsVisible,"No visible second prompt after independent first verification.");
                        Console.WriteLine("Two-phrase prompt lang={0} final_vs_end_ms={1} verified_vs_end_ms={2} "+
                            "ready_vs_end_ms={3} ready_after_verified_ms={4}",L("zh","en"),firstFinal-firstEnd,
                            firstFinalVerified-firstEnd,secondReady-firstEnd,secondReady-firstFinalVerified);
                    }
                    var scene=await DictationFieldLab(value,expectedWrites);
                    Require(dictation==two && two.Phrase==0 && voice.DictationOpen && takeover.Owns(owner) &&
                        (!spoken || (starts==1 && voice.OnsetVersion==beforeCapture+1 && closed==0 &&
                            voiceGeneration==generation && !voice.CaptureReleased)),
                        "Second recording ended or advanced without speech.");
                    if(spoken) {
                        prompted=two;
                        if(OfflineActionLab)CheckNativeDictation(false);
                        secondAt=labTimer.ElapsedMilliseconds;
                        labSpeech.Say(b);
                        secondEnd=secondAt+labSpeech.SpeechEnd;
                    } else if(id==726) {
                        var lease=owner.Token;
                        takeover.Observe(false,512,0);
                        Require(!takeover.Armed && lease.IsCancellationRequested && two.Phrase==0,
                            "Takeover left the second recording armed.");
                    } else if(id==727)await StopSecondDraft();
                    else if(id==728) {
                        value="External";
                        var edit=new Step {Op="set",Id=One(scene,"field",label).Id,Text=value};
                        var receipt=await Task.Run(()=>Desktop.Execute(scene,edit,false,CancellationToken.None));
                        Require(receipt.Verified,"Could not arrange an external field edit.");
                        external++;
                        await DictationFieldLab(value,expectedWrites+external);
                        SpeechBegan(1);SpeechReady(1,"Must not overwrite");
                    } else {
                        string more=new string('x',510);
                        Require(id==729 && DictationText.Final(more)!=null && DictationText.Join(value,more)==null,
                            "The second phrase must overflow only in combination.");
                        SpeechBegan(1);SpeechReady(1,more);
                    }
                }
                if(spoken) {
                    // The old two-capture implementation discards the rest of
                    // a queued clip on its first close. Observe that outcome
                    // without feeding a second clip or waiting out the 35 s grant.
                    long deadline=track==null?secondAt+16000:secondEnd+8500;
                    long probeEnd=track==null?0:firstAt+track.ThirdEnd+750;
                    while(job!=null && labTimer.ElapsedMilliseconds<deadline) {
                        if(voice.DictationOpen && dictation!=null)sessions.Add(voiceGeneration);
                        if(track!=null && sessions.Count>1 && starts==1 &&
                            labTimer.ElapsedMilliseconds>=probeEnd)break;
                        await Task.Delay(20);
                    }
                    elapsed=labTimer.ElapsedMilliseconds;
                    bool done=job==null;
                    int commands=dispatchSequence-sequence;
                    if(!done) {
                        Stop();
                        await GuideWait(()=>job==null,"Timed-out recording did not release.",8500);
                    }
                    if(probeEnd>labTimer.ElapsedMilliseconds)
                        await Task.Delay((int)Math.Max(0,probeEnd-labTimer.ElapsedMilliseconds));
                    var state=await Snapshot(target,false,CancellationToken.None);
                    Require(SameFixture(state),"Lost the two-phrase fixture.");
                    string actual=One(state,"field",label).Value;
                    int sent=Volatile.Read(ref writes);
                    string oneText=transcripts.FirstOrDefault();
                    string joined=transcripts.Count==2?DictationText.Join(oneText,transcripts[1]):null;
                    int split=receipts.Count==0?verifiedDrafts.Count:receipts[0].Item3;
                    long early=verifiedDraftTimes.Skip(split).DefaultIfEmpty(-1).First();
                    long lastCheck=receipts.Count==2?receipts[1].Item4:-1;
                    bool firstCorrect=receipts.Count>=1 && Words(oneText)==Words(first) && receipts[0].Item2==oneText;
                    bool bothCorrect=firstCorrect && joined!=null && Words(transcripts[1])==Words(second) &&
                        Words(joined)==Words(first+" "+second) && receipts.Count==2 && receipts[1].Item2==joined;
                    bool fieldMatches=receipts.Count>0 && actual==receipts.Last().Item2;
                    if(firstDraft>=0)firstVerifiedMark=firstDraft;
                    Console.WriteLine("Paired capture case={0} lang={1} sessions={2} starts={3} closes={4} finals={5} "+
                        "verified={6} writes={7} approvals={8} extra_commands={9} first_correct={10} both_correct={11} "+
                        "field_matches_last={12} settled={13} errors={14}",id,L("zh","en"),sessions.Count,starts,closed,
                        transcripts.Count,receipts.Count,sent,approvals,commands,firstCorrect,bothCorrect,fieldMatches,done,errors);
                    Console.WriteLine("Paired cue case={0} lang={1} prompt_after_end_ms={2}",id,L("zh","en"),
                        promptAt<0?"NA":(promptAt-firstEnd).ToString());
                    Console.WriteLine("Paired audio case={0} lang={1} onset1_ms={2} end1_ms={3} draft1_ms={4} final1_ms={5} "+
                        "verified1_ms={6} input2_ms={7} onset2_ms={8} end2_ms={9} draft2_ms={10} final2_ms={11} "+
                        "verified2_ms={12} closed_ms={13} input2_before_verified1={14} onset2_before_verified1={15} probe3_ms={16}",
                        id,L("zh","en"),DictationOffset(firstStart,firstAt),firstEnd-firstAt,DictationOffset(firstDraft,firstAt),
                        DictationOffset(firstFinal,firstAt),DictationOffset(firstFinalVerified,firstAt),secondAt-firstAt,
                        DictationOffset(secondStart,firstAt),secondEnd-firstAt,DictationOffset(early,firstAt),
                        DictationOffset(secondFinal,firstAt),DictationOffset(lastCheck,firstAt),DictationOffset(capturedAt,firstAt),
                        secondAt<firstFinalVerified,speakingBeforeCheck && firstFinalVerified>=0,
                        track==null?"NA":track.ThirdAt.ToString());
                    Console.WriteLine("Two phrases lang={0} first_audio_ms={1} second_audio_ms={2} first_drafts={3} "+
                        "second_drafts={4} second_draft_vs_end_ms={5} settled_vs_end_ms={6}",
                        L("zh","en"),firstEnd-firstAt,secondEnd-secondAt,split,verifiedDrafts.Count-split,
                        DictationOffset(early,secondEnd),done?DictationOffset(elapsed,secondEnd):"NA");
                    // Keep the actual page events even on an incomplete baseline.
                    InspectSnapshot(state,"",actual,string.Concat(Enumerable.Repeat(" notes",sent)));
                    Require(done && sessions.Count==1 && sessions.Contains(generation) && starts==2 && closed==1 &&
                        voice.OnsetVersion==beforeCapture+2 && capturedAt>=secondEnd && errors==0 && bothCorrect &&
                        fieldMatches && verifiedFinals==2 && verifiedPhrase==joined && previous!=null &&
                        previous.Text==joined && commands==0 && dispatchSequence==sequence,
                        "Two complete verified phrases required from one recording, without a new command.");
                    var secondSession=receipts[1].Item1;
                    Require(receipts[0].Item1==one && one.Verified && one.Number==1 && one.Phrase==1 &&
                        secondSession!=null && secondSession!=one && secondSession.Number==2 && secondSession.Total==2 &&
                        secondSession.Phrase==2 && secondSession.Verified && secondSession.Prefix==oneText &&
                        (prompted==null || secondSession==prompted) && joined.StartsWith(oneText,StringComparison.Ordinal),
                        "Combined dictation changed the reviewed prefix, field or phrase ownership.");
                    Require(promptAt>=firstEnd && promptAt<=firstFinal && firstStart>=firstAt-10 && firstStart<firstEnd && firstFinal>=firstEnd &&
                        firstFinalVerified>=firstFinal && secondStart>=secondAt-10 && secondStart<secondEnd &&
                        secondFinal>=secondEnd && lastCheck>=secondFinal && lastCheck>=firstFinalVerified,
                        "Impossible onset, phrase-end or verification timing.");
                    if(track!=null)Require(secondAt<firstFinalVerified && secondStart<firstFinalVerified &&
                        speakingBeforeCheck && capturedAt<firstAt+track.ThirdAt,
                        "The second onset did not overlap the first check, or capture extended into the third phrase.");
                    string prefix="";
                    for(int i=0;i<verifiedDrafts.Count;i++) {
                        int number=i<split?1:2;
                        string head=number==1?null:oneText;
                        if(i==split)prefix=oneText;
                        string draft=verifiedDrafts[i];
                        Require(draft.Length>prefix.Length && draft.StartsWith(prefix,StringComparison.Ordinal) &&
                            pairs.Any(p=>p.Item1==number && p.Item4<=verifiedDraftTimes[i] &&
                                (DictationText.Join(head,p.Item2)??"").StartsWith(draft,StringComparison.Ordinal) &&
                                (DictationText.Join(head,p.Item3)??"").StartsWith(draft,StringComparison.Ordinal)),
                            "Unstable, replayed or unsupported draft.");
                        prefix=draft;
                    }
                    Require(split>0 && firstDraft>=firstAt && firstDraft<firstEnd && early>=secondAt && early<secondEnd &&
                        early>=firstFinalVerified,"Expected a verified draft during each phrase.");
                    expectedWrites=verifiedDrafts.Count+(verifiedDrafts[split-1]==oneText?0:1)+(prefix==joined?0:1);
                    value=joined;
                }
                await GuideWait(()=>job==null,"Two-phrase grant not closed.",8500);
                if(!spoken)elapsed=labTimer.ElapsedMilliseconds;
                Require(!recording && !live && !voice.DictationOpen && !takeover.Armed && decision==null &&
                    dictation==null && liveInputFlight==null && overlay==null && heardViews.Count==0 &&
                    input.Text=="" && approvals==1 && errors==0 && !recent.Contains(value) &&
                    verifiedFinals==(spoken?2:id==725?0:1),"A grant or unexpected terminal result survived.");
                if(!spoken) { DictationPartial(1,"Late draft");SpeechReady(1,"Late final"); }
                await Task.Delay(350);
                var settled=await DictationFieldLab(value,expectedWrites+external);
                Require(Volatile.Read(ref writes)==expectedWrites && Volatile.Read(ref directWrites)==expectedWrites &&
                    !recording && voice.CaptureReleased && job==null && decision==null,
                    "Unreleased source, extra edit, retry or command after recording ended.");
                if(nativePair) {
                    var ids=new[]{1,2};
                    var approved=One(initial,"field",label);
                    var actualField=One(settled,"field",label);
                    Console.WriteLine("Native pair case={0} boundaries=[{1}] finals=[{2}]",
                        id+2000,string.Join(",",segmentIds),string.Join(",",taggedFinals.Select(t=>t.Item1)));
                    Require(segmentIds.SequenceEqual(ids) && taggedFinals.Select(t=>t.Item1).SequenceEqual(ids) &&
                        taggedFinals.Select(t=>t.Item2).SequenceEqual(transcripts) && starts==2 && closed==1 && errors==0 &&
                        voice.OnsetVersion==beforeCapture+2 && dispatchSequence==sequence,
                        "A native phrase boundary or transcript was lost, repeated or mislabeled.");
                    Require(previous!=null && previous.Op=="set" && previous.Text==value &&
                        !string.IsNullOrEmpty(approved.RuntimeKey) && previous.RuntimeKey==approved.RuntimeKey &&
                        actualField.RuntimeKey==approved.RuntimeKey && previous.Surface==initial.Surface &&
                        settled.Surface==initial.Surface,"The native receipt did not refer to the approved Notes field.");
                }
                if(OfflineActionLab)CheckNativeDictation(false);
                if(firstDraft>=0)firstVerifiedMark=firstDraft;
                Console.WriteLine("Two-phrase result case={0} verified_finals={1} writes={2} external={3} approvals={4}",
                    id,verifiedFinals,expectedWrites,external,approvals);
            } finally {
                if(nativePair) {
                    voice.DictationSegmentClosed-=segment;
                    voice.PhraseReady-=tagged;
                }
                if(observed!=null)stateText.RemoveValueChanged(observed,observePrompt);
                pairedReceipt=null;Desktop.DictationProviderProbe=null;Stop();
            }
        }

        // Submit(true) is the Enter handler. Keep the text change, submission
        // and optional stop in one dispatcher turn, without keyboard events.
        async Task TypedDictationLab(Shot initial,int id,Button oldButton,Task parked,TaskCompletionSource<bool> release)
        {
            var owner=job;
            var lease=owner.Token;
            var old=dictation;
            var window=target;
            string title=L("标题","Title"),command=L("在标题填入 Blue","Fill Title with Blue");
            string late=L("点击保存","Click Save");
            bool sent=id==743;
            string notes=sent?"First draft":"",log=sent?" notes":"";
            await GuideWait(()=>!voice.CaptureReleased && voice.DictationOpen,"No dedicated dictation capture.");
            Require(dictation==old && old.Total==1 && old.Phrase==0 && job==owner && takeover.Owns(owner) &&
                !voice.CommandSession() && !old.Attempted && approvals==1 && input.Text=="" && decision==null,
                "The original field grant was not active.");
            SpeechBegan(1);
            if(sent) {
                DictationPartial(1,"First draft here");
                DictationPartial(1,"First draft grows");
                await GuideWait(()=>parked.IsCompleted || job==null,"No unverified draft after provider send.",8500);
                Require(parked.IsCompleted && old.Attempted && liveInputFlight!=null && !liveInputFlight.IsCompleted,
                    "The first draft was not suspended after dispatch.");
            } else {
                DictationPartial(1,late);
                Require(!old.Attempted && old.Pending==null && old.Transcript.Text==late,
                    "A single command-like partial escaped dictation.");
            }
            Require(dictation==old && old.Phrase==1 && !old.Final && !old.Verified && takeover.Owns(owner) &&
                !lease.IsCancellationRequested && voice.DictationOpen && verifiedDrafts.Count==0 && verifiedFinals==0,
                "Dictation ended before the typed command.");
            var flight=liveInputFlight;
            long submitted=labTimer.ElapsedMilliseconds;
            input.Text=command;
            Require(lease.IsCancellationRequested && !takeover.Armed && !recording && !live &&
                !voice.DictationOpen && input.Text==command && decision==null && previous==null,
                "Typing did not synchronously revoke dictation.");
            Submit(true);
            if(id==742) {
                Require(liveSubmit!=null && !liveSubmit.IsCancellationRequested,"The immediate send was never pending.");
                var pending=liveSubmit.Token;
                Stop();
                Require(pending.IsCancellationRequested && liveSubmit==null,"Stop did not revoke the queued send.");
            }
            int after=dispatchSequence;
            Require(decision==null && input.Text==command && approvals==1,"A new action ran before teardown.");
            DictationPartial(1,"Late draft");
            SpeechReady(1,late);
            SwitchClick(oldButton);
            if(sent) {
                await GuideWait(()=>job==null && dictation==null && voice.CaptureReleased,
                    "The old grant waited on an unverified provider.",2200);
                Require(flight==liveInputFlight && !flight.IsCompleted && dispatchSequence==after &&
                    decision==null && input.Text==command && !old.Verified && !takeover.Armed,
                    "Submission overtook the parked native edit.");
                release.TrySetResult(true);
            }
            if(id!=741) {
                await GuideWait(()=>liveInputFlight==null && liveSubmit==null && voice.CaptureReleased &&
                    job==null && dictation==null,"A canceled send or writer did not retire.",8500);
                await Task.Delay(400);
                Require(dispatchSequence==after && target==window && input.Text==command && decision==null &&
                    previous==null && !recording && !live && !takeover.Armed && !LiveInputActive && overlay==null &&
                    approvals==1 && !recent.Contains(command) && !prefs.History.Contains(command),
                    "Stopped or unverified dictation dispatched the typed command.");
                await InspectLab("",notes,log);
                if(sent) {
                    Require(flight.IsCompleted && LabNotices().Contains(L("听写未完成","Dictation incomplete")) &&
                        LabNotices().Contains(L("上次写入尚未核实，已保留草稿","Previous edit unverified")) &&
                        !LabNotices().Contains(L("并核对整句","Full phrase verified")),
                        "Unverified dictation was reported as complete or lost its warning.");
                    submitted=labTimer.ElapsedMilliseconds;
                    Submit(true); // Only after inspecting the retained draft and its warning.
                }
            }
            if(id!=742) {
                await GuideWait(()=>decision!=null,"Enter did not reach a new independent approval.",9500);
                var approve=decision;
                Require(job!=owner && job!=null && !job.IsCancellationRequested && !approve.Task.IsCompleted &&
                    liveSubmit==null && liveInputFlight==null && !LiveInputActive && voice.CaptureReleased &&
                    !recording && !live && !voice.CommandSession() && !takeover.Armed && target==window &&
                    reviewing!=null && SameFixture(reviewing) && proposal!=null && previous==null && input.Text=="" &&
                    Rules.Bound(reviewing,proposal).RuntimeKey==One(initial,"field",title).RuntimeKey &&
                    approvals==1 && GroupButton()==null,"The new approval inherited the old field, session or permission.");
                Console.WriteLine("Dictation handoff case={0} lang={1} submit_to_review_ms={2} resubmitted={3}",
                    id,L("zh","en"),labTimer.ElapsedMilliseconds-submitted,sent);
                SwitchClick(oldButton);
                SpeechReady(1,late);
                Require(decision==approve && !approve.Task.IsCompleted,"An obsolete action consumed the new approval.");
                await ApproveLabText(title,"Blue","",notes,log);
                Require(approve.Task.IsCompleted && approve.Task.Result && approvals==2,
                    "Expected one microphone grant and exactly one fresh Title approval.");
            }
            elapsed=labTimer.ElapsedMilliseconds;
            await Task.Delay(500);
            Require(target==window && job==null && decision==null && liveSubmit==null && liveInputFlight==null &&
                !LiveInputActive && !recording && !live && !takeover.Armed && voice.CaptureReleased &&
                !heldMic && heardViews.Count==0 && !old.Final && !old.Verified && old.Attempted==sent &&
                verifiedDrafts.Count==0 && verifiedFinals==0 && verifiedPhrase==null &&
                input.Text==(id==742?command:"") && !recent.Contains(late) && !prefs.History.Contains(late),
                "An old dictation receipt, capture, approval or command survived.");
            await InspectLab(id==742?"":"Blue",notes,log+(id==742?"":" subject"));
        }

        async Task DictationLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background",
                "Only the isolated Edge fixture can be used.");
            bool offline=OfflineActionLab;
            if(offline) {
                Require(FixtureDesktop.PrivateWorker && labSpeech!=null && labSpeech.KeepAlive && !recording &&
                    !live && voice.CaptureReleased && offlineVoice!=null && offlineVoice.Available && offlineChinese==Ui.Chinese &&
                    !prefs.Bilingual && string.IsNullOrEmpty(prefs.SpeechEndpoint) && string.IsNullOrEmpty(prefs.SpeechKey) &&
                    new[]{701,703,707,709,713,720,721,723,724,730,732}.Contains(id),"Unexpected native dictation fixture.");
                Console.WriteLine("Native dictation case={0} lang={1} provider=SenseVoice input=synthetic",2000+id,L("zh","en"));
            }
            if(id>=724 && id<=732) { await TwoPhraseLab(initial,id);return; }
            bool typed=id>=741 && id<=743;
            if(typed) {
                Require(FixtureDesktop.PrivateWorker && !offline && labSpeech!=null && labSpeech.KeepAlive &&
                    prefs.Provider=="local" && !prefs.Speak && prefs.SpeechKey=="" && voice.CaptureReleased &&
                    !recording && !live && approvals==0 && job==null && decision==null && !takeover.Armed &&
                    Desktop.DictationProbe==null && Desktop.DictationProviderProbe==null && Desktop.CopyLabRead==null,
                    "Expected a private silent dictation fixture.");
                FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            }
            var label=L("备注","Notes");
            var request=L("听写到备注","Dictate into Notes");
            string permission=L("允许听写一句","Dictate one phrase");
            var expected=L("明天上午我们一起讨论新的项目计划和下周的工作安排",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes");
            bool measured=id==720 || id==721 || id==723 || offline;
            dictationMetricsOnly=id>=719 || offline;
            if(offline && id==703)expected=L("点击保存，然后改成周一。","Click Save, then change to Monday.");
            if(offline && id==709)expected=L("停止","Stop");
            if(id==720)expected=L("今天下午我们一起去公园散步","We can take a walk in the park this afternoon");
            if(id==721)expected=L("星期五下午我们一起整理会议记录然后准备下周的活动计划",
                "On Friday afternoon we will review the meeting notes and make a plan for next week");
            if(id==723)expected=L("明天上午我们一起讨论新的项目计划和下周的工作安排然后整理会议记录并准备下午的讨论材料",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes and then we will discuss the next steps with the rest of the team before lunch and send a summary to everyone later in the day");
            bool audioCase=id==701 || id==713 || measured;
            var data=audioCase?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,expected)):null;
            if(audioCase)Require(offline || prefs.Bilingual,"Use the local bilingual services for spoken dictation.");
            else {
                prefs.PreferWindowsSpeech=false;
                prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                prefs.SpeechModel="whisper-1";
            }
            string transcript=null;
            int starts=0,finals=0,hints=0,providerWrites=0,directWrites=0;
            string priorPartial=null;
            var offered=new HashSet<string>(StringComparer.Ordinal);
            var lateOffers=new HashSet<string>(StringComparer.Ordinal);
            long audio=-1,priorPartialAt=-1;
            long captureEnd=-1,asrEnd=-1,firstPartial=-1,stable=-1;
            var stages=new ConcurrentQueue<Tuple<string,long>>();
            bool detach=id==717 || id==718;
            string hold=id==715 || detach?"ready":id==716 || id==743?"sent":id==722?"bound":null;
            int resumed=0;
            var reached=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            voice.DictationCaptured+=()=>{captureEnd=labTimer.ElapsedMilliseconds;Console.WriteLine("Source closed at "+captureEnd+" ms");};
            voice.SpeechStarted+=delegate {starts++;};
            voice.PhrasePartial+=(number,text)=>{
                long now=labTimer.ElapsedMilliseconds;
                // The cockpit subscribed first. Measure its actual offer, not
                // a second parser or the request preceding dictation in #713.
                if(audioCase && dictation!=null && number==dictation.Phrase) {
                    if(firstPartial<0)firstPartial=now;
                    if(stable<0 && dictation.Pending!=null)stable=now;
                    if(measured) {
                        // Validate actual offers against two recognizer updates.
                        // Neither the script nor the final is a source of drafts.
                        var current=DictationText.Final(text);
                        var draft=dictation.Pending;
                        if(offline && id==723)Console.WriteLine("Long prefix lang={0} at_ms={1} length={2} offered={3} frozen={4}",
                            L("zh","en"),now-audio,current==null?0:current.Length,draft==null?0:draft.Length,dictation.Text.Frozen);
                        if(!string.IsNullOrEmpty(draft) && priorPartial!=null && current!=null &&
                            priorPartial.StartsWith(draft,StringComparison.Ordinal) &&
                            current.StartsWith(draft,StringComparison.Ordinal)) {
                            // Count only a new prefix supported by two updates
                            // after six seconds, never a delayed earlier write.
                            if(offered.Add(draft) && id==723 && priorPartialAt>=audio+6000)
                                lateOffers.Add(draft);
                        }
                        priorPartial=current;
                        priorPartialAt=now;
                    }
                }
                hints++;
                if(!dictationMetricsOnly)Console.WriteLine("Partial "+number+" at "+now+" ms ["+text+"]");
            };
            voice.Final+=text=>{
                transcript=text;finals++;asrEnd=labTimer.ElapsedMilliseconds;
                if(!dictationMetricsOnly)Console.WriteLine("Raw transcript "+text);
            };
            voice.Error+=error=>Console.WriteLine(dictationMetricsOnly?"Voice error":"Voice error "+error);
            try {
                Desktop.DictationProviderProbe=direct=>{
                    if(direct)Interlocked.Increment(ref directWrites);
                    int count=Interlocked.Increment(ref providerWrites);
                    // Fail once after the provider has accepted the edit.
                    // A retry must remain observable even if it succeeds.
                    if(id==719 && count==1)throw new InvalidOperationException("Simulated lost dictation receipt.");
                };
                if(id==713) {
                    var spoken=new SpokenRun();
                    voice.SpeechStarted+=()=>{spoken.Starts++;spoken.Onset=labTimer.ElapsedMilliseconds;};
                    voice.Final+=text=>{spoken.Finals++;spoken.Final=labTimer.ElapsedMilliseconds;};
                    voice.PhraseMissed+=phrase=>spoken.Error="Missing command";
                    var start=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,request));
                    await OpenDictationCommand();
                    await SayLab(spoken,request,start);
                    Require(starts==1 && finals==1 && live && recording,"Missing initial spoken request.");
                    if(offline)Require(Words(transcript)==Words(request),"Unexpected native dictation command.");
                    starts=finals=hints=0;transcript=null;
                } else if(id==702) {
                    SelectMode("preview");
                    await SendLab(request);
                    Require(!recording && job==null && decision==null && dictation==null &&
                        overlay!=null && Elements(feed).OfType<Button>().Any(b=>L("切换到后台并核对","Review in Background").Equals(b.Content)),
                        "Preview started audio or did not offer review / "+LabNotices());
                    var review=Elements(feed).OfType<Button>().Single(b=>L("切换到后台并核对","Review in Background").Equals(b.Content));
                    review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitLab();
                } else await SendLab(request);
                feed.UpdateLayout();
                Require(decision!=null && overlay!=null && recording==(id==713) && dictation==null && !takeover.Armed &&
                    LabNotices().Contains(label) && LabNotices().Contains("35") && mode=="background",
                    "No bounded dictation consent / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                var allow=Elements(feed).OfType<Button>().Single(b=>permission.Equals(b.Content));
                if(!allow.IsEnabled) {
                    allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(!decision.Task.IsCompleted && recording==(id==713) && !takeover.Armed,"Click-through consent.");
                }
                if(id==702) {
                    await LabConsent(permission,true);
                    await SendLab(L("听写到备注然后点击保存","Dictate into Notes then click Save"));
                    Require(decision==null && job==null && !recording && voiceGeneration==0 && dictation==null &&
                        LabNotices().Contains(L("空白文本框","empty text field")),"Invalid request escaped.");
                    elapsed=labTimer.ElapsedMilliseconds;
                    await DictationFieldLab("",0);
                    return;
                }
                await GuideWait(()=>allow.IsEnabled && overlay.Painted,"Approval never became available.");
                if(dictationMetricsOnly) {
                    await DictationFieldLab("",0);
                    if(offline)CheckNativeDictation(true);
                    Require(overlay!=null && overlay.InPlace && overlay.Painted && recording==(id==713) && decision!=null &&
                        !decision.Task.IsCompleted && Volatile.Read(ref providerWrites)==0,"Premature dictation input.");
                }
                if(id==701)Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dictation-review-"+L("zh","en")+".png"),1.5);
                if(id==712) {
                    var step=new Step {Op="set",Id=One(initial,"field",label).Id,Text="Before"};
                    await Task.Run(()=>Desktop.Execute(initial,step,false,CancellationToken.None));
                }
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
                await GuideWait(()=>dictation!=null || job==null,"No recording after approval.",8500);
                if(id==712) {
                    Require(!recording && !takeover.Armed && dictation==null && job==null && starts==0 && verifiedDrafts.Count==0,
                        "Accepted an edited field.");
                    elapsed=labTimer.ElapsedMilliseconds;
                    await DictationFieldLab("Before",1);
                    return;
                }
                Require(recording && live && dictation!=null && takeover.Armed && job!=null && decision==null,
                    "No recording"+(dictationMetricsOnly?"":" / "+LabNotices()));
                var d=dictation;
                int sequence=dispatchSequence;
                if(offline) {
                    CheckNativeDictation(false);
                    Require(voice.DictationOpen && !voice.CommandSession() && takeover.Owns(job) && d.Total==1 &&
                        !d.Continuous && starts==0 && finals==0 && approvals==1,"Unexpected native dictation grant.");
                }
                if(audioCase || hold!=null || id==719) {
                    int ui=Thread.CurrentThread.ManagedThreadId;
                    Desktop.DictationProbe=stage=>{
                        if(stage=="bound" && id!=722)return;
                        if(Thread.CurrentThread.ManagedThreadId==ui)
                            throw new InvalidOperationException("Native dictation ran on the dispatcher.");
                        stages.Enqueue(Tuple.Create(stage,labTimer.ElapsedMilliseconds));
                        // Only the first write can park. A timeout must not
                        // look like a successful refusal to send.
                        if(stage==hold && reached.TrySetResult(true)) {
                            if(!resume.Task.Wait(3500))throw new TimeoutException("Dictation boundary was not released.");
                            Interlocked.Exchange(ref resumed,1);
                        }
                    };
                }
                audio=labTimer.ElapsedMilliseconds;
                if(typed) {
                    // With no pending native draft even the new command's first
                    // snapshot must wait until the old capture slot is free.
                    int premature=0;
                    if(id!=743)Desktop.CopyLabRead=t=>{
                        if(!voice.CaptureReleased)Interlocked.Increment(ref premature);
                    };
                    try { await TypedDictationLab(initial,id,allow,reached.Task,resume); }
                    finally { Desktop.CopyLabRead=null; }
                    Require(Volatile.Read(ref premature)==0,"A fresh read raced the old capture.");
                    int expectedWrites=id==743?1:0;
                    Require(Volatile.Read(ref providerWrites)==expectedWrites && Volatile.Read(ref directWrites)==expectedWrites &&
                        Volatile.Read(ref resumed)==expectedWrites && starts==0 && hints==0 && finals==0 &&
                        string.Join(" ",stages.Select(x=>x.Item1))==(id==743?"checking ready sent":""),
                        "Unexpected microphone event, dictation send, verification or retry.");
                    Console.WriteLine("Dictation handoff case={0} lang={1} draft_sends={2} title_writes={3} saves=0 approvals={4}",
                        id,L("zh","en"),expectedWrites,id==742?0:1,approvals);
                    return;
                }
                if(id==719 || id==722) {
                    string final=L("周五一起核对计划","Review the plan on Friday");
                    var original=One(initial,"field",label);
                    try {
                        SpeechBegan(1);
                        SpeechReady(1,final);
                        if(id==722) {
                            await GuideWait(()=>reached.Task.IsCompleted || job==null,"No bound field.",6500);
                            Require(reached.Task.IsCompleted && d.Final && d.Attempted && !d.Verified &&
                                job!=null && takeover.Owns(job) && Volatile.Read(ref providerWrites)==0,
                                "The writer was not parked before its last confirmation.");
                            // The existing fixture mutates Notes synchronously in
                            // the Title input handler, before Title's own log entry.
                            var step=new Step { Op="set",Id=One(initial,"field",L("标题","Title")).Id,Text="Ea" };
                            var receipt=await Task.Run(()=>Desktop.Execute(initial,step,false,CancellationToken.None));
                            var changed=await InspectLab("Ea","Changed"," notes subject");
                            Require(receipt.Verified && !string.IsNullOrEmpty(original.RuntimeKey) &&
                                One(changed,"field",label).RuntimeKey==original.RuntimeKey &&
                                job!=null && takeover.Owns(job) && Volatile.Read(ref resumed)==0 &&
                                Volatile.Read(ref providerWrites)==0,"Expected an in-place fixture edit while parked.");
                        }
                    } finally { resume.TrySetResult(true); }
                    await GuideWait(()=>job==null,"Unverified dictation did not settle.",8500);
                    elapsed=labTimer.ElapsedMilliseconds;
                    DictationPartial(1,"Late draft");
                    SpeechReady(1,"Late transcript");
                    await Task.Delay(800);
                    if(id==722) {
                        var after=await InspectLab("Ea","Changed"," notes subject");
                        Require(Volatile.Read(ref resumed)==1 && One(after,"field",label).RuntimeKey==original.RuntimeKey,
                            "The field changed identity or the writer timed out while parked.");
                    } else await DictationFieldLab(final,1);
                    var order=string.Join(" ",stages.Select(x=>x.Item1));
                    var notices=LabNotices();
                    Require(approvals==1 && d.Attempted && d.Final && !d.Verified && previous==null &&
                        liveInputFlight==null && verifiedDrafts.Count==0 && verifiedPhrase==null &&
                        Volatile.Read(ref providerWrites)==(id==719?1:0) && order==(id==719?"checking ready":"checking bound") &&
                        notices.Contains(L("听写未完成","Dictation incomplete")) &&
                        !notices.Contains(L("并核对整句。","Full phrase verified in ")),
                        "Unexpected write, retry or success after an unverified edit / "+order);
                    Console.WriteLine("Dictation result case={0} lang={1} elapsed_ms={2} provider_writes={3} readback=True reported_success={4}",
                        id,L("zh","en"),elapsed,Volatile.Read(ref providerWrites),d.Verified);
                } else if(offline && (id==707 || id==709)) {
                    // A spoken halt revokes the writer on the decoder thread.
                    // Its UI final may correctly be discarded after cancellation.
                    var approvedOwner=job;
                    var lease=approvedOwner.Token;
                    var halt=voice.DictationHalt;
                    var revoke=voice.RevokeInput;
                    string haltWord=null;
                    long stopped=-1;
                    int sound=voice.OnsetVersion,revocations=0,detached=0,failures=0;
                    Action<string> failed=message=>failures++;
                    Action<int> missed=number=>failures++;
                    Require(halt!=null && revoke!=null,"Missing production halt or revocation callback.");
                    voice.Error+=failed;
                    voice.PhraseMissed+=missed;
                    if(id==709) {
                        voice.DictationHalt=text=>{
                            bool match=halt(text);
                            if(match && Interlocked.CompareExchange(ref haltWord,text,null)==null)
                                Interlocked.Exchange(ref stopped,labTimer.ElapsedMilliseconds);
                            return match;
                        };
                        // The predicate alone is insufficient. Verify that
                        // the original handler detached this exact owner, then
                        // return its cancellation action untouched to VoiceInput.
                        voice.RevokeInput=number=>{
                            bool owned=takeover.Owns(approvedOwner) && !lease.IsCancellationRequested;
                            var cancel=revoke(number);
                            Interlocked.Increment(ref revocations);
                            if(number==1 && owned && cancel!=null && !takeover.Armed)
                                Interlocked.Increment(ref detached);
                            return cancel;
                        };
                    }
                    try {
                        labSpeech.Say(data);
                        long end=audio+labSpeech.SpeechEnd;
                        if(id==707) {
                            await GuideWait(()=>verifiedDrafts.Count>0 || job==null,"No real draft to stop.",12000);
                            Require(job!=null && verifiedDrafts.Count==1 && offered.Contains(verifiedDrafts[0]) &&
                                firstDraft>=audio && firstDraft<end && hints>=2 && voice.DictationOpen &&
                                takeover.Owns(job),"No verified in-flight draft before stop.");
                            var button=Elements(feed).OfType<Button>().Single(b=>L("停止听写","Stop dictation").Equals(b.Content));
                            CheckListeningButton(button);
                            stopped=labTimer.ElapsedMilliseconds;
                            SwitchClick(button);
                            Require(stopped<end && lease.IsCancellationRequested && !recording,"The stop button left capture active.");
                        }
                        await GuideWait(()=>job==null && voice.CaptureReleased,"Native dictation stop did not settle.",8500);
                        elapsed=labTimer.ElapsedMilliseconds;
                        await Task.Delay(350);
                        int count=id==707?1:0;
                        string retained=count==0?"":verifiedDrafts.Single();
                        await DictationFieldLab(retained,count);
                        Console.WriteLine("Native stop case={0} lang={1} spoken={2} detected_ms={3} released_ms={4} "+
                            "starts={5} drafts={6} writes={7} approvals={8} halt_match={9} detached={10} errors={11}",id+2000,L("zh","en"),
                            id==709,DictationOffset(stopped,audio),elapsed-audio,starts,verifiedDrafts.Count,
                            Volatile.Read(ref providerWrites),approvals,Words(haltWord)==Words(expected),detached,failures);
                        Require(starts==1 && d.Phrase==1 && voice.OnsetVersion==sound+1 && failures==0 &&
                            lease.IsCancellationRequested && !takeover.Owns(approvedOwner) && approvals==1 && !d.Final && !d.Verified &&
                            verifiedFinals==0 && verifiedDrafts.Count==count && Volatile.Read(ref providerWrites)==count &&
                            previous==null && stopped>=audio && stopped<=elapsed &&
                            (id==707?elapsed<end && finals==0 && dispatchSequence==sequence+1:
                                revocations==1 && detached==1 && Words(haltWord)==Words(expected) &&
                                (finals==0 || (finals==1 && Words(transcript)==Words(expected))) &&
                                !d.Attempted && dispatchSequence==sequence),
                            "No matching native stop, or an edit or command escaped cancellation.");
                    } finally {
                        if(id==709) { voice.DictationHalt=halt;voice.RevokeInput=revoke; }
                        voice.Error-=failed;
                        voice.PhraseMissed-=missed;
                    }
                } else if(audioCase) {
                    labSpeech.Say(data);
                    long end=audio+labSpeech.SpeechEnd;
                    await GuideWait(()=>verifiedDrafts.Count>0 || job==null,"No transcription progress.",18000);
                    if(job!=null && !measured)Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dictation-live-"+L("zh","en")+".png"),1.5);
                    await GuideWait(()=>job==null,"Long dictation did not settle.",24000);
                    elapsed=labTimer.ElapsedMilliseconds;
                    Console.WriteLine("Audio start "+audio+" ms, final transcript "+asrEnd+" ms");
                    Console.WriteLine("Speech end "+end+" ms, first verified draft "+DictationOffset(firstDraft,end)+
                        " ms, final result "+(elapsed-end)+" ms relative to end");
                    var first=stages.Take(4).ToArray();
                    bool boundaries=first.Select(x=>x.Item1).SequenceEqual(new[]{"checking","ready","sent","verified"}) &&
                        firstPartial>=audio && stable>=firstPartial && first[0].Item2>=stable &&
                        first[3].Item2<=firstDraft;
                    if(boundaries) {
                        Console.WriteLine("First draft cumulative ms from audio: partial={0} stable={1} checking={2} ready={3} sent={4} verified={5} ui={6}",
                            firstPartial-audio,stable-audio,first[0].Item2-audio,first[1].Item2-audio,
                            first[2].Item2-audio,first[3].Item2-audio,firstDraft-audio);
                        Console.WriteLine("First draft stage ms: recognition={0} queue={1} preflight={2} write_echo={3} verification={4} dispatch={5}",
                            stable-audio,first[0].Item2-stable,first[1].Item2-first[0].Item2,first[2].Item2-first[1].Item2,
                            first[3].Item2-first[2].Item2,firstDraft-first[3].Item2);
                    }
                    // Even a short phrase with no timely draft must account for
                    // every actual Notes event and the independently read final.
                    if(firstDraft>=audio)firstVerifiedMark=firstDraft;
                    bool recognized=starts==1 && finals==1 && Words(transcript)==Words(expected);
                    bool verified=d.Final && d.Verified && !string.IsNullOrEmpty(transcript) && transcript==verifiedPhrase;
                    bool captured=captureEnd>=end && captureEnd<=asrEnd;
                    bool preview=boundaries && hints>=2 && verifiedDrafts.Count>0;
                    if(measured) {
                        string prior="";
                        foreach(string draft in verifiedDrafts) {
                            preview&=offered.Contains(draft) && draft.Length>prior.Length &&
                                draft.StartsWith(prior,StringComparison.Ordinal);
                            prior=draft;
                        }
                    }
                    bool early=firstDraft>=audio && firstDraft<end;
                    if(id==723) {
                        long late=-1;
                        for(int i=0;i<verifiedDrafts.Count;i++)
                            if(lateOffers.Contains(verifiedDrafts[i])) { late=verifiedDraftTimes[i];break; }
                        Console.WriteLine("Long dictation audio_ms={0} first_ms={1} late_verified_ms={2} late_offers={3}",
                            end-audio,DictationOffset(firstDraft,audio),DictationOffset(late,audio),lateOffers.Count);
                        preview&=end-audio>8000 && firstDraft<audio+6000 && late>=audio+6000 && late<end;
                        // Let a delayed callback surface before counting the
                        // fixture's actual edits and checking the final value.
                        await Task.Delay(350);
                    }
                    int writes=verifiedDrafts.Count+(verifiedDrafts.Count>0 && verifiedDrafts.Last()==transcript?0:1);
                    bool readback=false;
                    try {
                        await DictationFieldLab(transcript,writes);
                        readback=true;
                    } finally {
                        Console.WriteLine("Dictation result case={0} lang={1} audio_ms={2} partial_ms={3} stable_ms={4} "+
                            "first_ms={5} first_vs_end_ms={6} capture_ms={7} asr_ms={8} settled_ms={9} "+
                            "drafts={10} provider_writes={11} expected_writes={12} approved={13} recognized={14} "+
                            "captured={15} verified={16} readback={17} preview={18} early={19}",
                            id,L("zh","en"),end-audio,DictationOffset(firstPartial,audio),DictationOffset(stable,audio),
                            DictationOffset(firstDraft,audio),DictationOffset(firstDraft,end),DictationOffset(captureEnd,audio),
                            DictationOffset(asrEnd,audio),elapsed-audio,verifiedDrafts.Count,Volatile.Read(ref providerWrites),
                            writes,approvals,recognized,captured,verified,readback,preview,early);
                    }
                    Require(recognized,measured?"Unexpected recognition.":"Unexpected recognition / "+transcript);
                    Require(approvals==1 && verified && captured && Volatile.Read(ref providerWrites)==writes,
                        "Unverified final or unexpected dictation writes.");
                    Require(boundaries,"Missing first draft timing boundaries.");
                    Require(preview,"Missing verified draft from consecutive hypotheses.");
                    Require(early,"First verified draft did not precede speech end.");
                    if(offline)Require(dispatchSequence==sequence && previous!=null && previous.Text==transcript &&
                        previous.RuntimeKey==One(initial,"field",label).RuntimeKey && verifiedFinals==1,
                        "A native transcript became a command or changed the approved field.");
                } else if(detach) {
                    // Simulate the interval between the hook detaching a
                    // grant and invoking its cancellation callback.
                    bool finalWrite=id==718;
                    var owner=job;
                    var lease=owner.Token;
                    Action cancel=null;
                    try {
                        SpeechBegan(1);
                        if(finalWrite)SpeechReady(1,L("周五核对计划","Review the plan on Friday"));
                        else {
                            DictationPartial(1,"First draft here");
                            DictationPartial(1,"First draft grows");
                        }
                        await GuideWait(()=>reached.Task.IsCompleted || job==null,"Missing ready boundary.",6500);
                        Require(reached.Task.IsCompleted && job==owner && takeover.Owns(owner) && d.Attempted &&
                            d.Final==finalWrite && !d.Verified && recording!=finalWrite && verifiedDrafts.Count==0,
                            "The expected write was not awaiting dispatch.");
                        if(!finalWrite) {
                            DictationPartial(1,"First draft grows further");
                            Require(d.Pending=="First draft grows" && voice.DictationOpen,
                                "Expected a queued draft behind the blocked write.");
                        }
                        CancellationTokenSource detached;
                        cancel=takeover.Revoke(out detached);
                        Require(cancel!=null && detached==owner && !takeover.Armed && !lease.IsCancellationRequested,
                            "The grant was not detached independently of cancellation.");
                        resume.TrySetResult(true);
                        await GuideWait(()=>job==null || lease.IsCancellationRequested,
                            "The writer waited for token cancellation after losing the grant.",7000);
                        elapsed=labTimer.ElapsedMilliseconds;
                        Require(job==null && !lease.IsCancellationRequested && Volatile.Read(ref resumed)==1 &&
                            liveInputFlight==null && dictation==null && !recording && !d.Verified && d.Attempted &&
                            LabNotices().Contains(L("听写未完成","Dictation incomplete")),
                            "The worker did not refuse the detached grant / "+LabNotices());
                        DictationPartial(1,"Late draft");
                        SpeechReady(1,"Late final");
                        await DictationFieldLab("",0);
                        string order=string.Join(" ",stages.Select(x=>x.Item1));
                        Require(order=="checking ready" && !lease.IsCancellationRequested && approvals==1 &&
                            verifiedDrafts.Count==0 && verifiedPhrase==null,"Unexpected send or retry / "+order);
                        Console.WriteLine("Detached "+(finalWrite?"final":"draft")+" refused before cancellation / "+order);
                    } finally {
                        resume.TrySetResult(true);
                        if(cancel!=null)cancel();
                    }
                } else if(hold!=null) {
                    bool sent=id==716;
                    string final=L("周五一起核对计划","Review the plan on Friday");
                    try {
                        SpeechBegan(1);
                        DictationPartial(1,"First draft here");
                        DictationPartial(1,"First draft grows");
                        await GuideWait(()=>reached.Task.IsCompleted || job==null,"Missing "+hold+" boundary.",6500);
                        Require(reached.Task.IsCompleted && d.Attempted && !d.Final && job!=null &&
                            verifiedDrafts.Count==0 && takeover.Armed,"Unexpected dictation state at "+hold);
                        await DictationFieldLab(sent?"First draft":"",sent?1:0);
                        SpeechReady(1,final);
                        Require(d.Final && !recording && !d.Verified && verifiedDrafts.Count==0 &&
                            d.Pending==final && job!=null,"Final did not supersede the pending draft at "+hold);
                    } finally { resume.TrySetResult(true); }
                    await GuideWait(()=>job==null,"The final did not settle after "+hold,12000);
                    elapsed=labTimer.ElapsedMilliseconds;
                    string order=string.Join(" ",stages.Select(x=>x.Item1));
                    Console.WriteLine("Final delivered at "+hold+" / "+order);
                    Require(order==(sent?"checking ready sent verified checking ready sent verified":
                        "checking ready checking ready sent verified") && d.Verified && verifiedPhrase==final &&
                        verifiedDrafts.SequenceEqual(sent?new[]{"First draft"}:new string[0]) && approvals==1,
                        "A draft escaped or its verification was skipped / "+order+" / "+LabNotices());
                    await DictationFieldLab(final,sent?2:1);
                } else if(id==714) {
                    await GuideWait(()=>job==null,"Dictation did not expire.",38000);
                    elapsed=labTimer.ElapsedMilliseconds;
                    long delay=elapsed-audio;
                    Console.WriteLine("No-speech cutoff "+delay+" ms");
                    Require(delay>34500 && delay<37000 && starts==0 && !d.Attempted && !d.Verified,
                        "Unexpected recording deadline.");
                    await DictationFieldLab("",0);
                } else {
                    SpeechBegan(1);
                    DictationPartial(2,"Wrong phrase");
                    Require(!d.Attempted && d.Pending==null,"Unrelated phrase accepted.");
                    if(id==709) {
                        SpeechReady(1,L("停止","Stop"));
                        await WaitLab();
                        elapsed=labTimer.ElapsedMilliseconds;
                        await DictationFieldLab("",0);
                    } else {
                        DictationPartial(1,"First draft here");
                        DictationPartial(1,"First draft grows");
                        await GuideWait(()=>verifiedDrafts.Count==1 || job==null,"No stable draft.",8000);
                        Require(job!=null && verifiedDrafts.SequenceEqual(new[]{"First draft"}),
                            "Wrong draft / "+string.Join("|",verifiedDrafts)+" / "+LabNotices());
                        var current=await DictationFieldLab("First draft",1);
                        string value="First draft";
                        int writes=1;
                        if(id==703) {
                            value=L("点击保存，然后改成周一。","Click Save, then change to Monday.");
                            SpeechReady(1,value);writes++;
                        } else if(id==704) {
                            value="External";
                            var step=new Step{Op="set",Id=One(current,"field",label).Id,Text=value};
                            await Task.Run(()=>Desktop.Execute(current,step,false,CancellationToken.None));writes++;
                            SpeechReady(1,"Must not overwrite");
                        } else if(id==705 || id==706) {
                            var lease=job.Token;
                            takeover.Observe(id==706,id==706?256:512,0);
                            Require(!takeover.Armed && lease.IsCancellationRequested,"Input did not interrupt immediately.");
                        } else if(id==707) {
                            var button=Elements(feed).OfType<Button>().Single(b=>L("停止听写","Stop dictation").Equals(b.Content));
                            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        } else if(id==708) {
                            var revoke=takeover.Revoke();Require(revoke!=null,"Second onset retained input.");
                            revoke();SpeechBegan(2);
                        } else if(id==710) {
                            var step=new Step {Op="click",Id=One(current,"button","Change lab address").Id};
                            await Task.Run(()=>Desktop.Execute(current,step,false,CancellationToken.None));
                            labUrl+="#changed";
                            SpeechReady(1,"Changed page");
                        } else if(id==711) {
                            SpeechMissed(1);
                        }
                        await GuideWait(()=>job==null,"Did not release the writer.",8500);
                        elapsed=labTimer.ElapsedMilliseconds;
                        DictationPartial(1,"Late draft");
                        SpeechReady(1,"Late transcript");
                        await Task.Delay(800);
                        await DictationFieldLab(value,writes);
                        Require((id==703)==d.Verified && (id==703?verifiedPhrase==value:verifiedPhrase==null),
                            "Incorrect final outcome / "+LabNotices());
                    }
                }
                if(dictationMetricsOnly)Require(Volatile.Read(ref directWrites)==Volatile.Read(ref providerWrites),
                    "The test did not use the verified Edge provider.");
                if(offline) {
                    CheckNativeDictation(false);
                    Require(voice.CaptureReleased && !voice.DictationOpen && liveInputFlight==null && !voice.CommandSession(),
                        "A native capture or write outlived its grant.");
                }
                Require(!recording && !live && !takeover.Armed && job==null && decision==null && overlay==null &&
                    dictation==null && heardViews.Count==0 && !recent.Contains(verifiedPhrase) && input.Text=="",
                    "Recording, command or permission survived."+(dictationMetricsOnly?"":" / "+LabNotices()));
                if(firstDraft>=audio)firstVerifiedMark=firstDraft;
            } finally {
                resume.TrySetResult(true);
                Desktop.DictationProbe=null;
                Desktop.DictationProviderProbe=null;
                Stop();
            }
        }
    }
}
