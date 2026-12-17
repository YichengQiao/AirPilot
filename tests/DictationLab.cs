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

        async Task TwoPhraseLab(int id)
        {
            dictationMetricsOnly=true;
            bool spoken=id==724 || id==730,command=id==730;
            string request=L("听写两句到备注","Dictate two sentences into Notes");
            string label=L("备注","Notes"),permission=L("允许听写两句","Dictate two phrases");
            string first=L("明天上午我们一起讨论新的项目计划和下周的工作安排",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes");
            string second=L("今天下午我们一起去公园散步","We can take a walk in the park this afternoon");
            byte[] a=null,b=null;
            if(spoken) {
                Require(prefs.Bilingual && labSpeech.KeepAlive,"Two local recognizers and an isolated source are required.");
                a=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,first));
                b=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,second));
            } else {
                prefs.PreferWindowsSpeech=false;
                prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                prefs.SpeechModel="whisper-1";
            }
            int starts=0,closed=0,writes=0,directWrites=0,errors=0;
            var transcripts=new List<string>();
            var pairs=new List<Tuple<int,string,string>>();
            var launch=new SpokenRun();
            string prior=null,heard=null;
            long firstFinal=-1;
            voice.PhraseStarted+=n=>{
                if(n!=1)errors++;
                if(command) { launch.Starts++;launch.Onset=labTimer.ElapsedMilliseconds;return; }
                starts++;prior=null;
            };
            voice.DictationCaptured+=()=>closed++;
            voice.Final+=text=>{
                if(command) { launch.Finals++;launch.Final=labTimer.ElapsedMilliseconds;heard=text;return; }
                if(transcripts.Count==0)firstFinal=labTimer.ElapsedMilliseconds;
                transcripts.Add(text);
            };
            voice.PhraseMissed+=n=>{if(command)launch.Error="Missed two-phrase request";else errors++;};
            voice.Error+=error=>{errors++;if(command)launch.Error=error;};
            voice.PhrasePartial+=(n,text)=>{
                if(command)return;
                var d=dictation;
                if(!spoken || d==null || n!=1 || d.Phrase!=n) { errors++;return; }
                var current=DictationText.Join(d.Prefix,text);
                if(prior!=null && current!=null)pairs.Add(Tuple.Create(d.Number,prior,current));
                prior=current;
            };
            Desktop.DictationProviderProbe=direct=>{
                Interlocked.Increment(ref writes);
                if(direct)Interlocked.Increment(ref directWrites);
            };
            try {
                if(command) {
                    var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,request));
                    await OpenLabSpeech();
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
                string value=L("点击保存并保留第一句。","Click Save and keep the first sentence.");
                int expectedWrites=1,external=0;
                long firstAt=labTimer.ElapsedMilliseconds,firstEnd=-1;
                if(spoken) {
                    labSpeech.Say(a);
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
                if(id!=725) {
                    await GuideWait(()=>job==null || (dictation!=null && dictation.Number==2 && voice.DictationOpen),
                        "No second recording after first verification.",18000);
                    feed.UpdateLayout();
                    long secondReady=labTimer.ElapsedMilliseconds;
                    var two=dictation;
                    int split=verifiedDrafts.Count;
                    if(spoken) {
                        Require(starts==1 && closed==1 && transcripts.Count==1 && Words(transcripts[0])==Words(first),
                            "First phrase recognition or capture count differs.");
                        value=transcripts[0];
                        expectedWrites=split+(verifiedDrafts.LastOrDefault()==value?0:1);
                    }
                    Require(one.Verified && verifiedFinals==1 && verifiedPhrase==value && two!=null && two!=one &&
                        two.Number==2 && two.Total==2 && two.Prefix==value && two.Phrase==0 && !two.Final &&
                        two.State.Text==L("第 2 句 · 可以说话了","Phrase 2 · speak now") && voiceGeneration>generation &&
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
                    Require(dictation==two && voice.DictationOpen && two.Phrase==0 && takeover.Owns(owner),
                        "Second recording ended or advanced without speech.");
                    if(spoken) {
                        long start=labTimer.ElapsedMilliseconds;
                        labSpeech.Say(b);
                        long end=start+labSpeech.SpeechEnd;
                        await GuideWait(()=>job==null,"Second recording did not settle.",16000);
                        elapsed=labTimer.ElapsedMilliseconds;
                        Require(starts==2 && closed==2 && transcripts.Count==2 && Words(transcripts[1])==Words(second),
                            "Second phrase recognition or capture count differs.");
                        string joined=DictationText.Join(value,transcripts[1]);
                        Require(joined!=null && joined.StartsWith(value,StringComparison.Ordinal) &&
                            Words(joined)==Words(first+" "+second) && two.Verified &&
                            verifiedFinals==2 && verifiedPhrase==joined && previous!=null && previous.Text==joined &&
                            dispatchSequence==sequence,"Combined dictation changed the first phrase or dispatched a command.");
                        string prefix="";
                        for(int i=0;i<verifiedDrafts.Count;i++) {
                            int number=i<split?1:2;
                            if(i==split)prefix=value;
                            string draft=verifiedDrafts[i];
                            Require(draft.Length>prefix.Length && draft.StartsWith(prefix,StringComparison.Ordinal) &&
                                pairs.Any(p=>p.Item1==number && p.Item2.StartsWith(draft,StringComparison.Ordinal) &&
                                    p.Item3.StartsWith(draft,StringComparison.Ordinal)),"Unstable or replayed draft.");
                            prefix=draft;
                        }
                        long early=verifiedDraftTimes.Skip(split).FirstOrDefault();
                        Console.WriteLine("Two phrases lang={0} first_audio_ms={1} second_audio_ms={2} first_drafts={3} "+
                            "second_drafts={4} second_draft_vs_end_ms={5} settled_vs_end_ms={6}",
                            L("zh","en"),firstEnd-firstAt,end-start,split,verifiedDrafts.Count-split,
                            early==0?"NA":DictationOffset(early,end),elapsed-end);
                        Require(early>=start && early<end,"Second phrase did not grow the field before speech ended.");
                        expectedWrites+=verifiedDrafts.Count-split+(prefix==joined?0:1);
                        value=joined;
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
                await GuideWait(()=>job==null,"Two-phrase grant not closed.",8500);
                if(!spoken)elapsed=labTimer.ElapsedMilliseconds;
                Require(!recording && !live && !voice.DictationOpen && !takeover.Armed && decision==null &&
                    dictation==null && liveInputFlight==null && overlay==null && heardViews.Count==0 &&
                    input.Text=="" && approvals==1 && errors==0 && !recent.Contains(value) &&
                    verifiedFinals==(spoken?2:id==725?0:1),"A grant or unexpected terminal result survived.");
                if(!spoken) { DictationPartial(1,"Late draft");SpeechReady(1,"Late final"); }
                await Task.Delay(350);
                await DictationFieldLab(value,expectedWrites+external);
                Require(Volatile.Read(ref writes)==expectedWrites && Volatile.Read(ref directWrites)==expectedWrites &&
                    !recording && voice.CaptureReleased && job==null && decision==null,
                    "Unreleased source, extra edit, retry or command after recording ended.");
                if(firstDraft>=0)firstVerifiedMark=firstDraft;
                Console.WriteLine("Two-phrase result case={0} verified_finals={1} writes={2} external={3} approvals={4}",
                    id,verifiedFinals,expectedWrites,external,approvals);
            } finally { Desktop.DictationProviderProbe=null;Stop(); }
        }

        async Task DictationLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background",
                "Only the isolated Edge fixture can be used.");
            if(id>=724 && id<=731) { await TwoPhraseLab(id);return; }
            var label=L("备注","Notes");
            var request=L("听写到备注","Dictate into Notes");
            string permission=L("允许听写一句","Dictate one phrase");
            var expected=L("明天上午我们一起讨论新的项目计划和下周的工作安排",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes");
            bool measured=id==720 || id==721 || id==723;
            dictationMetricsOnly=id>=719;
            if(id==720)expected=L("今天下午我们一起去公园散步","We can take a walk in the park this afternoon");
            if(id==721)expected=L("星期五下午我们一起整理会议记录然后准备下周的活动计划",
                "On Friday afternoon we will review the meeting notes and make a plan for next week");
            if(id==723)expected=L("明天上午我们一起讨论新的项目计划和下周的工作安排然后整理会议记录并准备下午的讨论材料",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes and then we will discuss the next steps with the rest of the team before lunch and send a summary to everyone later in the day");
            bool audioCase=id==701 || id==713 || measured;
            var data=audioCase?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,expected)):null;
            if(audioCase)Require(prefs.Bilingual,"Use the local bilingual services for spoken dictation.");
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
            string hold=id==715 || detach?"ready":id==716?"sent":id==722?"bound":null;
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
                    await OpenLabSpeech();
                    await SayLab(spoken,request,start);
                    Require(starts==1 && finals==1 && live && recording,"Missing initial spoken request.");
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
                    Require(overlay!=null && overlay.InPlace && overlay.Painted && !recording && decision!=null &&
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
