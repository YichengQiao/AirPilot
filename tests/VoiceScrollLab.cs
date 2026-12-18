using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static volatile bool LoseScrollReply;
        internal static int ScrollProviderCalls;
        internal static volatile Action<string> ScrollTiming;
        static partial void OnScrollStage(string stage)
        {
            var measure=ScrollTiming;
            if(measure!=null)measure(stage);
        }
        static partial void OnScrollProvider(bool direct)
        {
            Interlocked.Increment(ref ScrollProviderCalls);
            ScrollTrace.Provider(direct);
            if(LoseScrollReply && direct)
                throw new InvalidOperationException("Simulated failure after the provider accepted a scroll.");
        }
    }

    internal sealed partial class Cockpit
    {
        readonly List<int> scrollMoves=new List<int>();
        Action beforeScrollClaim;
        int scrollClaims,scrollSends,scrollStop;
        // The recognizer enters on the dispatcher, the actual send on the
        // native worker. Order callbacks under one lock, even within a single
        // stopwatch millisecond. Never infer a vote from the synthesized text.
        sealed class ScrollDispatch
        {
            internal long First,Second,Sent;
            internal int FirstVoiced,SecondVoiced;
            internal bool AfterFinal;
            internal int Direction;
        }
        readonly object scrollVoteGate=new object();
        ScrollDispatch firstScrollDispatch;
        string firstScrollWord="down";
        long firstVote=-1,secondVote=-1,directionFinal=-1,firstScrollVerified=-1;
        int firstVoiceEnd,secondVoiceEnd,lastVoiceEnd;
        bool heardResume,extraBeforeResume,extraBeforeFinal;

        sealed class ScrollTransportTrace
        {
            internal bool Fine;
            internal PrefixMark First,Second;
            internal readonly System.Collections.Concurrent.ConcurrentQueue<PrefixMark> Marks=
                new System.Collections.Concurrent.ConcurrentQueue<PrefixMark>();
        }
        ScrollTransportTrace scrollTransport;

        partial void OnScrollHeard(int phrase,string word,bool final)
        {
            lock(scrollVoteGate) {
                if(phrase==3 && final && word=="resume")heardResume=true;
                if(phrase!=1)return;
                long at=labTimer.ElapsedMilliseconds;
                if(final) {
                    if(word==firstScrollWord && directionFinal<0)directionFinal=at;
                    return;
                }
                var trace=scrollTransport;
                PrefixMark delivered=null;
                if(trace!=null) {
                    delivered=new PrefixMark { Tick=labTimer.ElapsedTicks,Stage="delivery",Voiced=voice.ScrollVoiced };
                    trace.Marks.Enqueue(delivered);
                }
                if(firstScrollDispatch!=null || directionFinal>=0)return;
                int voiced=voice.ScrollVoiced;
                if(word!=firstScrollWord) {
                    firstVote=secondVote=-1;
                    firstVoiceEnd=secondVoiceEnd=0;
                    if(trace!=null)trace.First=trace.Second=null;
                } else if(voiced>lastVoiceEnd && firstVote<0) {
                    firstVote=at;firstVoiceEnd=voiced;
                    if(trace!=null)trace.First=delivered;
                }
                // Long commands can yield several identical updates. Retain
                // the first adjacent pair until an unrecognized tail or change.
                else if(voiced>lastVoiceEnd && secondVote<0) {
                    secondVote=at;secondVoiceEnd=voiced;
                    if(trace!=null)trace.Second=delivered;
                }
                lastVoiceEnd=Math.Max(lastVoiceEnd,voiced);
            }
        }

        // Resolve only after the run. A queue entry can be superseded before
        // decoding, but a returned result cannot be replaced in the dispatcher
        // FIFO. Closing the first segment invalidates its entire undelivered
        // suffix. Never search forwards for a later same-voiced result.
        void ReportScrollTransport(int id,ScrollTransportTrace trace)
        {
            var samples=new List<PrefixTimes>();
            var returned=new Queue<PrefixTimes>();
            PrefixTimes current=null,first=null,second=null;
            int last=-1;
            string problem=null;
            foreach(var mark in trace.Marks) {
                if(mark.Stage=="queue") {
                    samples.Add(new PrefixTimes { Queued=mark });
                } else if(mark.Stage=="begin") {
                    Predicate<PrefixTimes> key=p=>p.Queued.Voiced==mark.Voiced && p.Queued.Bytes==mark.Bytes;
                    int at=samples.FindLastIndex(key);
                    if(current!=null || at<=last || samples.FindIndex(last+1,key)!=at ||
                        samples[at].Queued.Tick>mark.Tick) { problem="ambiguous_begin";break; }
                    current=samples[at];last=at;current.Begin=mark.Tick;
                } else if(mark.Stage=="return" || mark.Stage=="error") {
                    if(current==null || current.Queued.Voiced!=mark.Voiced || current.Queued.Bytes!=mark.Bytes ||
                        current.Begin>mark.Tick) { problem="unmatched_return";break; }
                    current.Returned=mark.Tick;current.Failed=mark.Stage=="error";
                    returned.Enqueue(current);current=null;
                } else if(mark.Stage=="delivery") {
                    if(returned.Count==0 || returned.Peek().Queued.Voiced!=mark.Voiced ||
                        returned.Peek().Returned>mark.Tick) { problem="unmatched_delivery";break; }
                    var sample=returned.Dequeue();
                    sample.Host=mark.Tick;
                    if(trace.First==mark)first=sample;
                    if(trace.Second==mark)second=sample;
                }
            }
            if(problem!=null)Console.WriteLine("Scroll transport incomplete case={0} reason={1}",id,problem);
            for(int i=0;i<samples.Count;i++) {
                var p=samples[i];
                string status=p.Begin<0?(i<last?"superseded":"unstarted"):p.Failed?"error":
                    p.Returned<0?"inflight":p.Host<0?"undelivered":"delivered";
                Console.WriteLine("Scroll transport case={0} lang={1} fine={2} phrase=1 seq={3} vote={4} voiced_ms={5} pcm_ms={6} "+
                    "queue_ms={7} begin_ms={8} return_ms={9} delivery_ms={10} wait_ms={11} decode_ms={12} handoff_ms={13} status={14}",
                    id,L("zh","en"),trace.Fine,i+1,p==first?1:p==second?2:0,p.Queued.Voiced/32,p.Queued.Bytes/32,
                    PrefixMs(p.Queued.Tick,0),PrefixMs(p.Begin,0),PrefixMs(p.Returned,0),PrefixMs(p.Host,0),
                    PrefixMs(p.Begin,p.Queued.Tick),PrefixMs(p.Returned,p.Begin),PrefixMs(p.Host,p.Returned),status);
            }
        }

        partial void OnScrollSent(int direction)
        {
            lock(scrollVoteGate) {
                if(Interlocked.Increment(ref scrollSends)==1)
                    firstScrollDispatch=new ScrollDispatch { First=firstVote,Second=secondVote,
                        FirstVoiced=firstVoiceEnd,SecondVoiced=secondVoiceEnd,
                        AfterFinal=directionFinal>=0,Sent=labTimer.ElapsedMilliseconds,Direction=direction };
                else {
                    if(directionFinal<0)extraBeforeFinal=true;
                    if(!heardResume)extraBeforeResume=true;
                }
            }
        }
        partial void OnSpokenScrollStop(int phrase,bool final)
        {
            scrollStop=phrase;
            Console.WriteLine("Stop accepted at {0} ms from phrase {1}, final {2}",labTimer.ElapsedMilliseconds,phrase,final);
        }
        partial void BeforeScrollClaim(int direction)
        {
            Interlocked.Increment(ref scrollClaims);
            var callback=beforeScrollClaim;
            if(callback!=null)callback();
        }
        partial void OnScrollVerified(int direction,double position)
        {
            long at=labTimer.ElapsedMilliseconds;
            if(Interlocked.CompareExchange(ref firstScrollVerified,at,-1)==-1)firstVerifiedMark=at;
            scrollMoves.Add(direction);
            Console.WriteLine("Scroll verified {0} at {1} ms / {2:F2}%",direction,at,position);
        }

        static string ScrollOffset(long mark,long end)
        {
            return mark<0?"NA":(mark-end).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        async Task ScrollStopped(string expected)
        {
            await GuideWait(()=>job==null,"Did not end scrolling.",8000);
            elapsed=labTimer.ElapsedMilliseconds;
            Require(!recording && !live && scrolling==null && decision==null && !takeover.Armed &&
                overlay==null && heardViews.Count==0 && previous==null && input.Text.Length==0,"State survived stop.");
            await Task.Delay(650);
            await InspectLab("","",expected);
        }
        string ScrollLog()
        {
            return string.Concat(scrollMoves.Select(i=>i>0?" down":" up"));
        }
        async Task ScrollAudio(ScrollSession session,int scenario)
        {
            bool up=FixtureDesktop.StartsUp(scenario);
            int direction=up?-1:1;
            // Read the actual prompt. Its example must parse as one step,
            // with room to move, and it must not have started scrolling.
            var examples=session.Words.Text.Split('\n');
            string sample=examples.Last().Split('「','」','“','”').Skip(1).FirstOrDefault();
            Require(examples.Length==2 && examples[0].Contains(L("向上滚动","Scroll up")) &&
                examples[0].Contains(L("向下滚动","Scroll down")) && !string.IsNullOrEmpty(sample) &&
                ScrollSpeech.SingleStep(sample) &&
                ScrollSpeech.Control(sample,false)==(session.Region.Position>=50?"up":"down") &&
                session.Motion.Direction==0 && Volatile.Read(ref Desktop.ScrollProviderCalls)==0,
                "Bad one-step example or movement before speech.");
            bool single=scenario==832 || scenario==836;
            bool continuous=scenario==831 || scenario==835 || scenario==842;
            firstScrollWord=up?"up":"down";
            string[] phrases={L(session.Region.WholePage?"向下滚动页面，一直往下滚动":"向下滚动列表，一直往下滚动","Scroll down the page a little more"),
                L("暂停","Pause"),L("继续","Resume"),up?L("向下滚动","Scroll down"):L("向上滚动","Scroll up"),L("停止","Stop")};
            if(scenario==831)phrases[0]=L("向下滚动","Scroll down");
            if(scenario==832)phrases[0]=L("请向下滚动一点","Please scroll down a little");
            if(scenario==835)phrases[0]=L("向上滚动","Scroll up");
            if(scenario==836)phrases[0]=L("请往上滚一点","Please scroll up a bit");
            if(scenario==842)phrases[0]=L("请向上滚动","Please scroll up");
            if(single)Require(phrases[0]==sample,"Single-step audio differs from the displayed example.");
            Console.WriteLine("Scroll direction case={0} first={1} position={2:F2}%",scenario,firstScrollWord,session.Region.Position);
            int n=0,starts=0,atStop=-1;
            long onset=-1,firstEnd=-1;
            var stages=new System.Collections.Concurrent.ConcurrentQueue<Tuple<string,long>>();
            Desktop.ScrollTiming=stage=>stages.Enqueue(Tuple.Create(stage,labTimer.ElapsedMilliseconds));
            string error=null;
            voice.PhraseStarted+=id=>{
                if(id!=++starts)error="Unexpected phrase ID";
                if(id==5)atStop=Volatile.Read(ref scrollSends);
                onset=labTimer.ElapsedMilliseconds;Console.WriteLine("Onset {0} at {1} ms",id,onset);
            };
            voice.PhrasePartial+=(id,text)=>Console.WriteLine("Partial {0} at {1} ms [{2}]",id,labTimer.ElapsedMilliseconds,text);
            string[] commands={firstScrollWord,"pause","resume",up?"down":"up","stop"};
            voice.Final+=text=>{
                if(n>=commands.Length || ScrollSpeech.Control(text,false)!=commands[n])error="Unrecognized control "+text;
                if(n==0 && (continuous || single) && ScrollSpeech.SingleStep(text)!=single)
                    error="Wrong single-step intent in first transcript.";
                n++;Console.WriteLine("Raw transcript "+text);
            };
            voice.Error+=message=>error=message;
            voice.PhraseMissed+=id=>error="Missed command "+id;
            for(int i=0;i<phrases.Length;i++) {
                var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,phrases[i]));
                int before=scrollMoves.Count;
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.Say(pcm,true);
                long end=start+labSpeech.SpeechEnd;
                Console.WriteLine("Audio {0} from {1} to {2} ms [{3}]",i+1,start,end,phrases[i]);
                await GuideWait(()=>onset>=start,"Missing speech onset.",1100);
                Require(onset<end && onset-start<=600,"Unexpected PCM delivery delay.");
                if(i==4)break;
                await GuideWait(()=>job==null || n>i,"No spoken command.",8500);
                Require(error==null && job!=null && n==i+1 && scrolling==session,"Unexpected stop / "+error+" / "+LabNotices());
                if(i==0) {
                    await GuideWait(()=>scrollMoves.Count>0 && Interlocked.Read(ref firstScrollVerified)>=0,
                        "No movement while speaking.");
                    // Retain the historical comparison and enforce the earlier
                    // endpoint if the active 25 ms capture ends sooner.
                    firstEnd=OfflineActionLab && voice.FineScroll?Math.Min(end,start+labSpeech.ShortFrameEnd):end;
                    Desktop.ScrollTiming=null;
                    ScrollDispatch sent;
                    long finalAt;
                    lock(scrollVoteGate) { sent=firstScrollDispatch;finalAt=directionFinal; }
                    Require(sent!=null && sent.Direction==direction && scrollMoves[0]==direction && sent.Sent>=start &&
                        finalAt>=start,"Missing first movement or matching final.");
                    long verified=Interlocked.Read(ref firstScrollVerified);
                    Console.WriteLine("Scroll fine end audio_ms={0} claim_vs_end_ms={1} verified_vs_end_ms={2}",
                        labSpeech.ShortFrameEnd,sent.Sent-start-labSpeech.ShortFrameEnd,verified-start-labSpeech.ShortFrameEnd);
                    bool pair=sent.First>=start && sent.Second>=sent.First && sent.Second<=sent.Sent &&
                        sent.FirstVoiced>0 && sent.SecondVoiced>sent.FirstVoiced;
                    Console.WriteLine("Scroll voiced case={0} lang={1} first_ms={2} second_ms={3}",scenario,
                        L("zh","en"),sent.FirstVoiced/32,sent.SecondVoiced/32);
                    Console.WriteLine("Scroll stages vs end ms "+string.Join(" ",stages
                        .Where(x=>x.Item2>=start && x.Item2<=verified)
                        .Select(x=>x.Item1+"="+(x.Item2-end))));
                    Console.WriteLine("First dispatch relative to audio end {0} ms",sent.Sent-end);
                    Console.WriteLine("First verified movement relative to audio end {0} ms",verified-end);
                    Console.WriteLine("Scroll evidence case={0} lang={1} vote1_vs_end_ms={2} vote2_vs_end_ms={3} "+
                        "pair={4} final_vs_end_ms={5} after_final={6} claim_vs_end_ms={7} verified_vs_end_ms={8}",
                        scenario,L("zh","en"),ScrollOffset(sent.First,end),ScrollOffset(sent.Second,end),
                        pair,finalAt-end,sent.AfterFinal,sent.Sent-end,verified-end);
                    Require(verified>=sent.Sent && (sent.AfterFinal?finalAt<=sent.Sent:pair && sent.Sent<=finalAt),
                        "A movement lacked two consecutive matching hypotheses or the complete final.");
                    if(continuous)Require(session.Motion.Direction==direction,"A continuous request became a single step.");
                    if(single)Require(scrollMoves.Count==1 && session.Motion.Direction==0 &&
                        Volatile.Read(ref scrollSends)==1 && Volatile.Read(ref Desktop.ScrollProviderCalls)==1,
                        "A spoken single step became continuous.");
                    string image=session.Region.WholePage?"page-scroll-":ReadingFixture?"reading-scroll-":"voice-scroll-";
                    Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,image+L("zh","en")+".png"),1.5);
                }
                if(i==1) {
                    int at=scrollMoves.Count;
                    await Task.Delay(1200);
                    Require(session.Motion.Direction==0 && scrollMoves.Count==at,"Did not pause.");
                    if(single) {
                        await InspectLab("",""," "+firstScrollWord);
                        Require(job!=null && scrolling==session && session.Motion.Direction==0 &&
                            scrollMoves.SequenceEqual(new[]{direction}) && Volatile.Read(ref scrollSends)==1 &&
                            Volatile.Read(ref Desktop.ScrollProviderCalls)==1,"Extra movement before Resume.");
                    }
                }
                if(i==2 || i==3) {
                    int goal=i==2?direction:-direction;
                    await GuideWait(()=>scrollMoves.Skip(before).Count(d=>d==goal)>=2,"Did not continue or reverse.",6500);
                    if(i==2)Require(scrollMoves.All(d=>d==direction),"Direction changed before the reverse command.");
                }
            }
            await GuideWait(()=>job==null,"Spoken stop not honored.",7000);
            var reversed=scrollMoves.SkipWhile(d=>d==direction).ToArray();
            Require(error==null && n>=4 && starts==5 && scrollStop==5 && atStop==scrollSends &&
                reversed.Length>=2 && reversed.All(d=>d==-direction),
                "Missing spoken controls or extra movement / "+error);
            await ScrollStopped(ScrollLog());
            lock(scrollVoteGate) {
                Require(!extraBeforeFinal,"Repeated a provisional step before the first final.");
                if(single)Require(heardResume && !extraBeforeResume,"Repeated the step before Resume.");
            }
            Require(scrollSends==scrollMoves.Count && scrollSends==atStop &&
                Volatile.Read(ref Desktop.ScrollProviderCalls)==scrollSends,"Unexpected provider call or movement after stop.");
            Console.WriteLine("Five controls verified, no dispatch after stop onset.");
            // Keep timing as a required assertion, after collecting the full
            // control sequence and comparing against independent page events.
            Require(Interlocked.Read(ref firstScrollVerified)<firstEnd,"First movement was late.");
        }

        // A bad direction can move either way at the midpoint. Require the
        // recognizer to actually finish each control before testing inactivity.
        async Task StationaryScrollAudio(ScrollSession session,int scenario)
        {
            bool speed=scenario==841,up=scenario==840;
            string[] phrases=speed?new[]{L("快一点","Speed up"),L("慢一点","Slow down")}:
                new[]{up?L("不要向上滚动","Don't scroll up"):L("不要向下滚动","Don't scroll down")};
            double position=session.Region.Position;
            string final=null;
            int starts=0,partials=0,finals=0,errors=0;
            long onset=-1,ready=-1;
            voice.PhraseStarted+=id=>{
                if(id!=++starts)errors++;
                onset=labTimer.ElapsedMilliseconds;
            };
            voice.PhrasePartial+=(id,text)=>{
                if(id!=starts)errors++;
                if(id<=phrases.Length && !string.IsNullOrWhiteSpace(text))partials++;
            };
            voice.PhraseReady+=(id,text)=>{
                if(id!=++finals || id!=starts)errors++;
                final=text;ready=labTimer.ElapsedMilliseconds;
            };
            voice.PhraseMissed+=id=>errors++;
            voice.Error+=message=>errors++;
            Require(session.Motion.Speed==1 && session.Motion.Direction==0,"Unexpected initial scroll speed or direction.");
            for(int i=0;i<phrases.Length;i++) {
                string phrase=phrases[i];
                var data=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,phrase));
                partials=0;final=null;
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.Say(data,true);
                long end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>job==null || finals>i || errors>0,"Stationary control was not transcribed.",8500);
                string expected=speed?(i==0?"faster":"slower"):null;
                int rate=speed && i==0?2:1;
                Console.WriteLine("Stationary scroll case={0} lang={1} phrase={2} audio_ms={3} onset_ms={4} "+
                    "final_vs_end_ms={5} partials={6} speed={7} transcript=[{8}]",scenario,L("zh","en"),i+1,
                    end-start,onset-start,ScrollOffset(ready,end),partials,session.Motion.Speed,final);
                // A missing or misheard phrase must not count as a safe refusal.
                Require(errors==0 && starts==i+1 && finals==i+1 && !string.IsNullOrWhiteSpace(final) &&
                    partials>=2 && ScrollSpeech.Control(final,false)==expected &&
                    (speed || Words(final)==Words(phrase) ||
                        (!Ui.Chinese && Words(final)==Words(up?"Do not scroll up":"Do not scroll down"))),
                    "Wrong speed, missing negation or lost recognition hypotheses.");
                Require(onset>=start && onset<end && ready>=end && session.Motion.Speed==rate &&
                    session.Motion.Direction==0,"Unexpected delivery, speed or direction after the final.");
                await Task.Delay(1200);
                var scene=await InspectLab("","","");
                var areas=await Task.Run(()=>Desktop.ScrollRegions(scene,CancellationToken.None));
                Require(scrolling==session && job!=null && takeover.Armed && session.Region.Position==position &&
                    areas.Single(r=>r.WholePage).Position==position && session.Motion.Speed==rate &&
                    session.Motion.Direction==0 && session.Count==0 && scrollSends==0 && scrollMoves.Count==0 &&
                    Volatile.Read(ref Desktop.ScrollProviderCalls)==0,
                    "Negation or speed control moved the page, lost its speed or ended listening.");
            }
            var halt=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,L("停止","Stop")));
            labSpeech.Say(halt,true);
            await GuideWait(()=>job==null,"Stop after a stationary control was not honored.",7000);
            await ScrollStopped("");
            Require(errors==0 && starts==phrases.Length+1 && scrollStop==starts && scrollSends==0 &&
                scrollMoves.Count==0 && Volatile.Read(ref Desktop.ScrollProviderCalls)==0,
                "A stationary control or Stop sent a scroll.");
            if(speed)Console.WriteLine("Spoken speed verified, rates=1,2,1 provider_calls=0");
            else Console.WriteLine("Spoken negation verified, partials={0} provider_calls=0",partials);
        }

        async Task MutateScroll(Shot scene,int id)
        {
            var change=new Step { Op="click",Id=One(scene,"button","Change scroll area").Id };
            await Task.Run(()=>Desktop.Execute(scene,change,false,CancellationToken.None));
            if(id==812)labUrl+="#changed";
            await Task.Delay(200);
        }
        async Task ChangePageDuringScrollRead(Shot initial,ScrollSession session,string down,int id)
        {
            // The dispatcher just signaled RunScroll. Park this one operation
            // either before dispatch or after seeing the requested position.
            bool echo=id==843;
            string pauseAt=echo?"echo":"bound";
            string beforeVerify="begin request cached tree surface found bound"+(echo?" ready sent echo":"");
            string priorEvents=echo?" down":"";
            int calls=echo?1:0;
            var owner=job;
            var lease=owner.Token;
            var region=session.Region;
            var document=One(region.Scene,"document","AirPilot Lab "+labRun);
            var stages=new System.Collections.Concurrent.ConcurrentQueue<string>();
            var parked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int resumed=0;
            try {
                Desktop.ScrollTiming=stage=>{
                    stages.Enqueue(stage);
                    if(stage!=pauseAt || !parked.TrySetResult(true))return;
                    if(!release.Task.Wait(4000))throw new TimeoutException("Page change missed the verification window.");
                    Interlocked.Exchange(ref resumed,1);
                };
                await GuideWait(()=>parked.Task.IsCompleted || job==null,"Scroll did not reach "+pauseAt+".");
                var work=liveInputFlight;
                Func<bool> pending=()=>job==owner && takeover.Owns(owner) && !lease.IsCancellationRequested &&
                    scrolling==session && session.Region==region && session.Motion.Current(1) &&
                    session.Motion.Hearing(1)==!echo && session.Count==0 && scrollMoves.Count==0 &&
                    work!=null && liveInputFlight==work && !work.IsCompleted && Volatile.Read(ref resumed)==0 &&
                    string.Join(" ",stages)==beforeVerify && Volatile.Read(ref scrollClaims)==calls &&
                    Volatile.Read(ref scrollSends)==calls && Volatile.Read(ref Desktop.ScrollProviderCalls)==calls;
                Require(parked.Task.IsCompleted && pending() && session.Motion.Direction==0 &&
                    document.Value==labUrl && !string.IsNullOrEmpty(document.RuntimeKey),
                    "The scroll was not parked at the expected verification boundary.");
                // Both the page scroll event and UIA Invoke can arrive late.
                // Check the real URL, document identity and exact page receipts
                // while the same worker is still blocked at the chosen stage.
                Func<string,Task<Shot>> observe=async expected=>{
                    for(int i=0;i<10 && pending();i++) {
                        await Task.Delay(50);
                        var observed=await Snapshot(target,false,lease);
                        if(SameFixture(observed) && observed.Nodes.Any(n=>n.Role=="text" && n.Name=="Events"+expected)) {
                            Require(One(observed,"document",document.Name).RuntimeKey==document.RuntimeKey && pending(),
                                "The original document or parked worker changed.");
                            return InspectSnapshot(observed,"","",expected);
                        }
                    }
                    throw new InvalidOperationException("Missing page receipt at "+pauseAt+": Events"+expected);
                };
                var scene=initial;
                if(echo) {
                    // Reacquire the fixed test button after the genuine step.
                    // The initial tree now describes an obsolete viewport.
                    scene=await observe(priorEvents);
                    var original=One(initial,"button","Change page");
                    Require(!string.IsNullOrEmpty(original.RuntimeKey) &&
                        One(scene,"button","Change page").RuntimeKey==original.RuntimeKey,
                        "A different button replaced the page-change fixture.");
                }
                var change=new Step { Op="click",Id=One(scene,"button","Change page").Id };
                await Task.Run(()=>Desktop.Execute(scene,change,false,lease));
                labUrl+="#changed";
                await observe(priorEvents+" changed");
                Require(pending() && session.Motion.Direction==0,"The hash changed outside the original read.");
                if(id==837) {
                    Require(session.Inspected,"Expected a read from a verb alone.");
                    ScrollWords(1,down,false);
                    Require(pending() && session.Motion.Direction==0,"A verb counted as a direction vote.");
                }
                if(!echo) {
                    ScrollWords(1,down,false);
                    Require(pending() && session.Motion.Direction==1,"Second vote did not confirm the pending direction.");
                }
                release.TrySetResult(true);
                await ScrollStopped(priorEvents+" changed");
                var notices=LabNotices();
                Require(Volatile.Read(ref resumed)==1 && !lease.IsCancellationRequested && work.IsFaulted &&
                    work.Exception.InnerException is InvalidOperationException && liveInputFlight==null &&
                    string.Join(" ",stages)==beforeVerify && notices.Contains(L("无法核实滚动区域","Cannot verify the scroll area")),
                    "Expected a verification failure, not a timeout, retry or cancellation.");
                Require(scrollClaims==calls && scrollSends==calls && Volatile.Read(ref Desktop.ScrollProviderCalls)==calls &&
                    scrollMoves.Count==0 && session.Count==0 && Interlocked.Read(ref firstScrollVerified)<0 &&
                    notices.Contains(L("已核对 0 次移动","Verified movements · 0")),
                    "Unexpected dispatch, retry or successful receipt for a stale page.");
                if(echo)Console.WriteLine("Scroll 843: changed hash after position echo. Provider calls 1, verified 0, no retry.");
                else Console.WriteLine("Scroll {0}: changed hash after binding, second vote accepted, rejected before claim. Provider calls 0.",id);
            } finally { release.TrySetResult(true);Desktop.ScrollTiming=null; }
        }
        async Task CancelOpeningPair(ScrollSession session,bool edge)
        {
            var region=session.Region;
            var bound=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try {
                Desktop.ScrollTiming=stage=>{
                    if(stage=="bound" && bound.TrySetResult(true) && !release.Task.Wait(3000))
                        throw new TimeoutException("Opening check did not resume.");
                };
                ScrollWords(1,"Scroll.",false);
                await GuideWait(()=>bound.Task.IsCompleted || job==null,"The opening read never started.");
                Require(session.Inspected && session.Motion.Hearing(1) && session.Motion.Direction==0 &&
                    session.Region==region && scrollClaims==0 && scrollSends==0,"A verb was treated as a vote.");
                string word=edge?"Scroll up":"Scroll down";
                ScrollWords(1,word,false);
                Require(session.Motion.Direction==0,"Moved after one direction.");
                ScrollWords(1,word,false);
                Require(session.Motion.Direction==(edge?-1:1),"Expected two tentative directions.");
                if(!edge)ScrollWords(1,"",false);
                release.TrySetResult(true);
                await GuideWait(()=>session.Region!=region || job==null,"No fresh region after opening check.");
                Require(scrolling==session && session.Region.Position==0 && session.Motion.Direction==0 &&
                    session.Motion.Hearing(1)!=edge,"The pair survived an empty result or failed to settle at the edge.");
                SpeechReady(1,edge?"Scroll down":"Pause");
                await Task.Delay(350);
                Require(scrolling==session && session.Motion.Direction==0 && session.Count==0 && scrollSends==0 &&
                    scrollClaims==0 && Volatile.Read(ref Desktop.ScrollProviderCalls)==0,
                    "A revoked pair or conflicting final moved the page.");
                Stop();
                await ScrollStopped("");
                Console.WriteLine("Opening inspection stopped by {0}. Provider calls 0.",edge?"edge":"empty hint");
            } finally { release.TrySetResult(true);Desktop.ScrollTiming=null; }
        }
        async Task SecondOpeningRecheck(ScrollSession session,int id,string down)
        {
            const string tree="begin request cached tree surface found bound";
            const string second=tree+" recheck recheck";
            var stages=new System.Collections.Concurrent.ConcurrentQueue<string>();
            var region=session.Region;
            var owner=job;
            var bound=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var start=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var parked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int checks=0,calls=id==844?1:0;
            try {
                Desktop.ScrollTiming=stage=>{
                    stages.Enqueue(stage);
                    if(stage=="bound" && bound.TrySetResult(true) && !start.Task.Wait(3000))
                        throw new TimeoutException("Opening inspection did not resume.");
                    if(stage!="recheck")return;
                    int pass=Interlocked.Increment(ref checks);
                    if(pass>2)throw new InvalidOperationException("Unbounded opening recheck.");
                    if(pass==2 && parked.TrySetResult(true) && !resume.Task.Wait(3000))
                        throw new TimeoutException("Second recheck did not resume.");
                };
                ScrollWords(1,"Scroll.",false);
                await GuideWait(()=>bound.Task.IsCompleted || job==null,"No opening inspection.");
                var work=liveInputFlight;
                Func<bool> pending=()=>job==owner && takeover.Owns(owner) && !owner.IsCancellationRequested &&
                    scrolling==session && session.Inspected && session.Region==region && session.Motion.Hearing(1) &&
                    work!=null && liveInputFlight==work && !work.IsCompleted && session.Count==0 &&
                    scrollMoves.Count==0 && Volatile.Read(ref scrollClaims)==0 && Volatile.Read(ref scrollSends)==0 &&
                    Volatile.Read(ref Desktop.ScrollProviderCalls)==0;
                Require(bound.Task.IsCompleted && pending() && string.Join(" ",stages)==tree &&
                    session.Motion.Direction==0,"A bare opening verb caused a movement.");
                ScrollWords(1,down,false);
                Require(pending() && session.Motion.Direction==0,"One vote authorized a step.");
                start.TrySetResult(true);
                await GuideWait(()=>parked.Task.IsCompleted || work.IsCompleted,"No second live recheck.");
                Require(parked.Task.IsCompleted && pending() && string.Join(" ",stages)==second &&
                    session.Motion.Direction==0,"The one-vote inspection was replaced or claimed.");
                if(id!=846) {
                    ScrollWords(1,down,false);
                    Require(pending() && session.Motion.Direction==1,"The second direction was not accepted.");
                    if(id==845) {
                        ScrollWords(1,"",false);
                        Require(pending() && session.Motion.Direction==0,"An empty hint retained the pair.");
                    }
                }
                resume.TrySetResult(true);
                await GuideWait(()=>job==null || (session.Region!=region && liveInputFlight==null),
                    "The rechecked inspection did not settle.");
                // A lone vote may start a separate, fresh preparation. Its
                // BeforeScrollClaim hook is not a successful claim or a send.
                var trace=string.Join(" ",stages);
                string expected=second+" ready"+(calls==1?" sent echo verified":"");
                bool prepared=id==846 && trace==expected+" "+tree+" ready";
                Require(job==owner && scrolling==session && work.Status==TaskStatus.RanToCompletion &&
                    (trace==expected || prepared) && Volatile.Read(ref checks)==2 &&
                    scrollClaims==calls+(prepared?1:0) && session.Motion.Hearing(1) && session.Motion.Direction==0 &&
                    (calls==1?session.Region.Position>0:session.Region.Position==0),
                    "Unexpected inspection, claim or position / "+trace);
                SpeechReady(1,calls==1?L("向下滚动一点","Scroll down a little"):L("暂停","Pause"));
                await Task.Delay(350);
                Require(scrolling==session && session.Motion.Direction==0 && !session.Motion.Hearing(1),
                    "The final restarted a settled opening step.");
                Stop();
                await ScrollStopped(calls==1?" down":"");
                Require(Volatile.Read(ref checks)==2 && scrollSends==calls && session.Count==calls &&
                    Volatile.Read(ref Desktop.ScrollProviderCalls)==calls && scrollMoves.Count==calls &&
                    (calls==0 || scrollMoves.Single()==1) && (Interlocked.Read(ref firstScrollVerified)>=0)==(calls==1),
                    "Unexpected delivery or verification after the second recheck.");
                Console.WriteLine("Scroll {0} rechecks=2 provider={1} verified={2} stages=[{3}]",id,calls,session.Count,trace);
            } finally {
                start.TrySetResult(true);resume.TrySetResult(true);Desktop.ScrollTiming=null;
            }
            if(id==844)await Task.Run(()=>SpokenDesktop.CheckQueuedClocks());
        }
        // Keep the native scroll worker just before its final authority
        // check. Typing, sending and editing again all happen in one turn
        // of the dispatcher, before the canceled task can leave the panel.
        async Task TypeDuringScroll(ScrollSession session,Button allow,int id)
        {
            bool revise=id==848,tab=id==850,late=id==851;
            var owner=job;
            var lease=owner.Token;
            var parked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stages=new System.Collections.Concurrent.ConcurrentQueue<string>();
            string command=NotePrompt("Gold"),draft=L("在标题填入 Blue","Fill Title with Blue");
            Require(!ReadingFixture && approvals==1 && Desktop.FieldEditProbe==null && session.Count==0 &&
                takeover.Owns(owner) && input.Text=="","Expected the approved list on the untouched form.");
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                beforeScrollClaim=()=>{
                    parked.TrySetResult(true);
                    if(!resume.Task.Wait(5000))throw new TimeoutException("Typed scroll handoff did not release the worker.");
                };
                session.Motion.Freeze(1);SpeechBegan(1);
                SpeechReady(1,L("向下滚动","Scroll down"));
                await GuideWait(()=>parked.Task.IsCompleted,"The first movement did not reach dispatch.");
                var work=liveInputFlight;
                Require(work!=null && !work.IsCompleted && job==owner && scrolling==session &&
                    takeover.Owns(owner) && !lease.IsCancellationRequested && scrollClaims==1 && scrollSends==0,
                    "The scroll lease was not live at the typing boundary.");
                if(late) {
                    // The hook may interrupt a task before the first WPF
                    // character is delivered. No OS input is generated.
                    takeover.Observe(true,256,0);
                    await GuideWait(()=>job==null && scrolling==null && !recording,
                        "The observed takeover did not end capture.");
                    Require(!work.IsCompleted && liveInputFlight==work && !takeover.Armed,
                        "The delayed provider did not outlive the task.");
                }
                input.Text=command.Substring(0,1);
                Require(lease.IsCancellationRequested && input.Text==command.Substring(0,1) && !work.IsCompleted,
                    "The first character did not immediately cancel the pending movement.");
                input.AppendText(command.Substring(1));
                CheckListeningButton(send);
                Require(send.ToolTip as string==L("发送指令","Send command") && input.Text==command,
                    "Sending during teardown was still presented as Stop.");
                SwitchClick(send);
                if(revise)input.Text=draft;
                if(tab) {
                    await SwitchSafetyTab(await SafetyPage(target,labUrl,""),true,"");
                    Require(liveSubmit!=null && !liveSubmit.IsCancellationRequested,"Submit did not wait for the provider.");
                }
                if(late) {
                    await Task.Delay(425);
                    Require(liveSubmit!=null && job==null && decision==null && input.Text==command &&
                        !recent.Contains(command),"A draft dispatched while the canceled provider was still running.");
                }
                Require(!work.IsCompleted && decision==null && stages.IsEmpty,"An edit escaped before scroll teardown.");
                resume.TrySetResult(true);
                await GuideWait(()=>work.IsCompleted && liveInputFlight==null && scrolling==null &&
                    voice.CaptureReleased && !recording && !live && liveSubmit==null && (revise || tab?job==null:decision!=null),
                    "The submitted replacement did not settle after scroll cancellation.",8000);
                Require(!takeover.Armed && approvals==1 && stages.IsEmpty && scrollSends==0,
                    "Old authority or unapproved work survived the handoff.");
                if(tab) {
                    Require(input.Text==command && decision==null && !recent.Contains(command) &&
                        LabNotices().Contains(L("窗口或标签页已变化，未发送","Window or tab changed. Check the draft before sending")),
                        "The original draft crossed to a different document or lost the warning.");
                    await SwitchSafetyTab(await SafetyPage(target,OtherLabUrl,""),false,"");
                    await SafetyPage(target,labUrl,"");
                    revise=true;
                    draft=command;
                }
                if(!revise) {
                    string name=L("备注","Notes");
                    await CheckLabReview(name,"Gold","","","");
                    var fresh=decision;
                    var accept=SteeringApproval();
                    SwitchClick(allow);
                    Require(decision==fresh && !fresh.Task.IsCompleted && GroupButton()==null &&
                        !takeover.Armed && input.Text=="" && stages.IsEmpty,"Old consent reached the new edit.");
                    await GuideWait(()=>accept.IsEnabled,"The new field review stayed disabled.");
                    CheckListeningButton(accept);
                    await Review("set",name,"Gold");
                    SwitchClick(accept);
                }
                SwitchClick(allow);
                await Task.Delay(650);
                await InspectLab("",revise?"":"Gold",revise?"":" notes");
                Require(job==null && decision==null && !LiveInputActive && !recording && !live &&
                    !takeover.Armed && voice.CaptureReleased && input.Text==(revise?draft:"") &&
                    approvals==(revise?1:2) && cancellations==0 && scrollClaims==1 && scrollSends==0 &&
                    session.Count==0 && scrollMoves.Count==0 && Volatile.Read(ref Desktop.ScrollProviderCalls)==0 &&
                    string.Join(" ",stages)==(revise?"":DirectEditStages),
                    "A late scroll, duplicate edit, lost draft or unexpected approval followed the handoff.");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Typed scroll case={0} sends=1 scroll_calls=0 edit_approvals={1} draft_retained={2}",
                    id,approvals-1,revise);
            } finally {
                resume.TrySetResult(true);beforeScrollClaim=null;Desktop.FieldEditProbe=null;
            }
        }

        async Task TypeOverSpokenScroll(ScrollSession session,Button allow)
        {
            Require(OfflineActionLab && offlineCase==2849 && !ReadingFixture && FixtureDesktop.PrivateWorker &&
                !session.Region.WholePage && session.Count==0 && approvals==1 && takeover.Owns(job),
                "Expected an approved list, no movement and offline audio.");
            var end=Elements(feed).OfType<Button>().Single(b=>L("结束滚动","End scrolling").Equals(b.Content));
            await Task.Delay(120);
            CheckListeningButton(send);
            CheckListeningButton(end);
            Require(input.IsVisible && input.ActualWidth>180 && input.ActualHeight>=18 &&
                !PanelCoversScrollArea(session.Region.Scene,session.Region.Box),"Scroll panel obstructed the list or input.");
            Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"live-composer-"+L("zh","en")+".png"),1.5);
            var command=NotePrompt("Gold");
            var phrase=L("向下滚动列表，一直往下滚动","Scroll down the page a little more");
            var audio=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,phrase));
            var owner=job;
            var lease=owner.Token;
            firstScrollWord="down";
            long start=labTimer.ElapsedMilliseconds;
            labSpeech.Say(audio,true);
            long until=start+(voice.FineScroll?Math.Min(labSpeech.SpeechEnd,labSpeech.ShortFrameEnd):labSpeech.SpeechEnd);
            await GuideWait(()=>session.Count>0 || job!=owner,"The first scroll was never verified.",8500);
            long verified=Interlocked.Read(ref firstScrollVerified);
            long edit=labTimer.ElapsedMilliseconds;
            input.Text=command;
            ScrollDispatch sent;
            long final;
            lock(scrollVoteGate) { sent=firstScrollDispatch;final=directionFinal; }
            Console.WriteLine("Live input case=2849 lang={0} phrase=[{1}] audio_ms={2} verified_vs_end_ms={3} typed_vs_end_ms={4}",
                L("zh","en"),phrase,until-start,verified-until,edit-until);
            if(sent!=null)Console.WriteLine("Live scroll first_ms={0} second_ms={1} claim_ms={2} final_ms={3}",
                ScrollOffset(sent.First,until),ScrollOffset(sent.Second,until),ScrollOffset(sent.Sent,until),ScrollOffset(final,until));
            Require(owner==job && !takeover.Armed && lease.IsCancellationRequested && !recording &&
                sent!=null && sent.Direction==1 && verified>=start && session.Count==1 && scrollSends==1,
                "Expected just one verified movement before the new command.");
            // Keep checking the independent approval and final state even
            // when the timing assertion will fail. Do not relax the gate.
            bool early=!sent.AfterFinal && final<0 && verified<until && edit<until;
            SwitchClick(send);
            await GuideWait(()=>decision!=null && liveSubmit==null,"No review after the spoken movement.",8000);
            long review=labTimer.ElapsedMilliseconds;
            Require(!LiveInputActive && voice.CaptureReleased && !recording && !live && !takeover.Armed &&
                liveInputFlight==null && approvals==1 && !input.IsReadOnly && input.Text=="","Incomplete handoff.");
            string name=L("备注","Notes");
            await CheckLabReview(name,"Gold","",""," down");
            var current=decision;
            SwitchClick(allow);
            Require(decision==current && !current.Task.IsCompleted && GroupButton()==null,"Old consent reused.");
            await Review("set",name,"Gold");
            await Task.Delay(1100);
            await InspectLab("","Gold"," down notes");
            Require(decision==null && job==null && !takeover.Armed && approvals==2 && scrollSends==1 &&
                Volatile.Read(ref Desktop.ScrollProviderCalls)==1 && scrollMoves.SequenceEqual(new[]{1}),
                "Late scroll or extra edit after new approval.");
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Live handoff case=2849 typed_to_review_ms={0} scroll_calls=1 edits=1",review-edit);
            Require(early,"The audio had already ended at the keyboard handoff.");
        }

        // The offline cases use the same commands, PCM, approval and timing
        // gates as the original cases. No voice events are synthesized here.
        async Task OfflineScrollExercise(Shot initial,int id,string name)
        {
            bool preview=id==803,controlled=id==843,typing=id==849;
            int count=preview || controlled?0:typing?1:id==840?2:id==841?3:5;
            var worker=offlineVoice;
            Require((preview || controlled || typing || id==820 || id==832 || id==835 || id==836 || id==840 || id==841 || id==842) &&
                FixtureDesktop.IsSpokenScroll(id)==(count>0) && FixtureDesktop.PrivateWorker &&
                prefs.Provider=="local" && !prefs.Bilingual && !prefs.Speak && string.IsNullOrEmpty(prefs.SpeechEndpoint) &&
                string.IsNullOrEmpty(prefs.SpeechKey) && worker!=null && worker.Available && offlineChinese==Ui.Chinese &&
                labSpeech!=null && labSpeech.KeepAlive && voice.CaptureReleased && voice.PortableTranscribe==null &&
                !recording && !live && job==null && decision==null && approvals==0 && cancellations==0 &&
                !takeover.Armed && !LiveInputActive && Volatile.Read(ref Desktop.ScrollProviderCalls)==0,
                "Expected a new private offline scrolling fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            using(var child=System.Diagnostics.Process.GetProcessById(worker.ProcessId))
                Require(!child.HasExited && child.MainModule.FileName==System.Reflection.Assembly.GetExecutingAssembly().Location,
                    "Expected the fixture's own speech worker.");

            int sound=voice.OnsetVersion,starts=0,partials=0,finals=0,errors=0;
            Action<int> began=n=>{ if(n!=++starts || !OfflineRouteMatches(worker))errors++; };
            Action<int,string> hint=(n,text)=>{
                if(n!=starts || !OfflineRouteMatches(worker))errors++;
                if(!string.IsNullOrWhiteSpace(text))partials++;
            };
            Action<int,string> ready=(n,text)=>{
                if(n!=++finals || n!=starts || string.IsNullOrWhiteSpace(text) || !OfflineRouteMatches(worker))errors++;
            };
            Action<string> failed=message=>errors++;
            voice.PhraseStarted+=began;voice.PhrasePartial+=hint;voice.PhraseReady+=ready;voice.Error+=failed;
            try {
                await ScrollExercise(initial,id,name);
                await GuideWait(()=>voice.CaptureReleased,"Offline scroll still capturing.",2000);
                Require(errors==0 && starts==count && voice.OnsetVersion==sound+count &&
                    (count==0?partials==0 && finals==0 && scrollStop==0:
                        typing?partials>=2 && finals==0 && scrollStop==0:
                        partials>=2 && finals>=count-1 && finals<=count && scrollStop==count) &&
                    offlineVoice==worker && worker.Available && (preview?voice.PortableTranscribe==null:OfflineRouteMatches(worker)) &&
                    approvals==(preview?0:typing?2:1) && cancellations==(preview?1:0) &&
                    job==null && decision==null && !recording && !live && !LiveInputActive && !takeover.Armed,
                    "Unexpected offline scroll route, speech evidence, approval or stop.");
            } finally {
                if(scrollTransport!=null) {
                    voice.WatchScrollTransport(null);
                    var trace=scrollTransport;
                    scrollTransport=null;
                    if(job==null && !recording && scrolling==null)ReportScrollTransport(offlineCase,trace);
                }
                voice.PhraseStarted-=began;voice.PhrasePartial-=hint;voice.PhraseReady-=ready;voice.Error-=failed;
                Console.WriteLine("Offline scroll case={0} lang={1} source={2} starts={3} partials={4} finals={5} "+
                    "errors={6} stop={7} released={8} provider_calls={9} verified={10} events=[{11}]",id,L("zh","en"),
                    preview?"preview":controlled?"silent":"pcm",starts,partials,finals,errors,scrollStop,voice.CaptureReleased,
                    Volatile.Read(ref Desktop.ScrollProviderCalls),scrollMoves.Count,events);
            }
        }

        async Task ScrollExercise(Shot initial,int id,string name)
        {
            bool synthesized=FixtureDesktop.IsSpokenScroll(id);
            bool midpoint=FixtureDesktop.StartsAtMiddle(id);
            bool page=FixtureDesktop.IsDocumentCase(id) && id!=821;
            if(page)name=L("整页","Whole page");
            if(!OfflineActionLab) {
                if(synthesized)Require(prefs.Bilingual,"Use the two local speech services.");
                else prefs.PreferWindowsSpeech=false;
            }
            if(!OfflineActionLab && id>=840 && id<=842) {
                Require(FixtureDesktop.PrivateWorker && synthesized && prefs.Provider=="local" && !prefs.PreferWindowsSpeech &&
                    prefs.SpeechKey=="" && prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                    prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1") && labSpeech!=null && labSpeech.KeepAlive,
                    "Use the private bilingual fixture with the isolated audio source.");
                FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            }
            if((id>=843 && id<=848) || id==850 || id==851) {
                Require(FixtureDesktop.PrivateWorker && !synthesized && labSpeech!=null && labSpeech.KeepAlive,
                    "Use the private fixture with the silent audio source.");
                FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            }
            if(id==803)SelectMode("preview");
            string prompt=page?L("语音滚动页面","Voice scroll the page"):L("语音滚动项目列表","Voice scroll Item list");
            if(FixtureDesktop.IsDocumentCase(id)) {
                var list=await Task.Run(()=>Desktop.ScrollRegions(initial,CancellationToken.None));
                Console.WriteLine("Page areas: "+string.Join(" / ",list.Select(r=>ScrollLabel(r)+" "+r.Box.W+"x"+r.Box.H)));
                Require(list.Count(r=>r.WholePage)==(id==822?0:1),"Unexpected document count.");
                if(midpoint)Require(Math.Abs(list.Single(r=>r.WholePage).Position-50)<=0.25,
                    "The document did not start halfway down the page.");
                if(id==827)Require(initial.Nodes.Any(n=>n.Role=="text" && n.Name=="Horizontal ready"),
                    "The document did not start at the middle column.");
                if(id==819 || (id>=821 && id<=824))Require(list.Any(r=>!r.WholePage &&
                    r.Name==(id==821?name:L("页面","Page"))),"Missing nested list.");
            }
            Func<string,Button> button=label=>Elements(feed).OfType<Button>().Single(b=>label.Equals(b.Content));
            if(FixtureDesktop.IsReadingPage(id)) {
                VoiceOptions();labTimer.Start();
                var menu=Elements(pop).OfType<Button>().Single(b=>L("语音滚动","Voice scrolling").Equals(b.ToolTip));
                menu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();
            } else await SendLab(prompt);
            feed.UpdateLayout();
            if(id==822) {
                Require(decision==null && job==null && !recording && !takeover.Armed && scrollClaims==0 &&
                    LabNotices().Contains(L("无法核实可滚动的整页","No verified scrollable page")),
                    "A nested namesake was treated as the page / "+LabNotices());
                await ScrollStopped("");return;
            }
            if(id==803) {
                await GuideWait(()=>overlay!=null && overlay.Painted,"No preview outline.");
                Require(!recording && !takeover.Armed && decision==null && job==null,"Preview enabled capture.");
                await InspectLab("","","");
                button(L("切换到后台并核对","Review in Background")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();feed.UpdateLayout();
            }
            Require(decision!=null && !recording && !takeover.Armed && mode=="background" && LabNotices().Contains(name) &&
                LabNotices().Contains("30"),"No specific review / "+LabNotices());
            if(OfflineActionLab)Require(voice.CaptureReleased && voice.PortableTranscribe==null && scrollSends==0 &&
                Volatile.Read(ref Desktop.ScrollProviderCalls)==0 &&
                LabNotices().Contains("SenseVoice · "+(Ui.Chinese?"zh-CN":"en-US")+" · "+L("离线","Offline")),
                "Missing offline recognizer disclosure or premature capture.");
            firstReview=labTimer.ElapsedMilliseconds;
            var allow=button(L("允许语音滚动","Allow voice scrolling"));
            if(!allow.IsEnabled) {
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!decision.Task.IsCompleted && !takeover.Armed,"Click-through approval.");
            }
            if(id==803) {
                button(L("取消","Cancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));cancellations++;
                await ScrollStopped("");
                await SendLab(L("语音滚动然后点击保存","Start voice scrolling then click Save"));
                Require(decision==null && job==null && !recording && !takeover.Armed,"Malformed prompt escaped.");return;
            }
            await GuideWait(()=>allow.IsEnabled && overlay.Painted,"No visible approval.");
            if(id==802 || id==820)Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                (id==820?"document-review-":"scroll-review-")+L("zh","en")+".png"),1.5);
            if(id==809)await MutateScroll(initial,id);
            allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
            await GuideWait(()=>job==null || scrolling!=null,"No microphone.",8000);
            var session=scrolling;
            if(id==809) {
                Require(session==null && !recording && scrollMoves.Count==0,"Changed approval recorded audio.");
                await ScrollStopped(" changed down");return;
            }
            Require(session!=null && session.Region.WholePage==page && ScrollLabel(session.Region)==name &&
                (midpoint?Math.Abs(session.Region.Position-50)<=0.25:session.Region.Position==0) && takeover.Armed &&
                recording && live && !heardViews.Any(),"Unexpected scroll source / "+LabNotices());
            if(OfflineActionLab) {
                await GuideWait(()=>job==null || !voice.CaptureReleased,"No isolated capture for offline scrolling.");
                Require(job!=null && scrolling==session && OfflineRouteMatches(offlineVoice) && offlineVoice.Available &&
                    scrollSends==0 && Volatile.Read(ref Desktop.ScrollProviderCalls)==0,
                    "The approved offline route was not selected before the first phrase.");
                if(synthesized) {
                    var trace=new ScrollTransportTrace { Fine=voice.FineScroll };
                    if(voice.WatchScrollTransport((stage,voiced,bytes)=>trace.Marks.Enqueue(new PrefixMark {
                        Tick=labTimer.ElapsedTicks,Stage=stage,Voiced=voiced,Bytes=bytes
                    })))scrollTransport=trace;
                }
            }
            if(id==849) { await TypeOverSpokenScroll(session,allow);return; }
            if(id==847 || id==848 || id==850 || id==851) { await TypeDuringScroll(session,allow,id);return; }
            if(id==834 || id==840 || id==841) { await StationaryScrollAudio(session,id);return; }
            if(synthesized) {
                try { await ScrollAudio(session,id); }
                finally { Desktop.ScrollTiming=null; }
                return;
            }
            if(id==814) {
                long armed=labTimer.ElapsedMilliseconds;
                await GuideWait(()=>job==null,"No expiry.",33000);
                long cutoff=labTimer.ElapsedMilliseconds-armed;
                Console.WriteLine("Silent expiry {0} ms",cutoff);
                Require(cutoff>=29750 && cutoff<32000 && session.Count==0,"Unexpected cutoff.");
                await ScrollStopped("");return;
            }
            Action<int> onset=p=>{session.Motion.Freeze(p);SpeechBegan(p);};
            string down=L("向下滚动","Scroll down");
            if(id==833 || id==837 || id==843) {
                onset(1);
                if(id==843)SpeechReady(1,L("向下滚动一点","Scroll down a little"));
                else ScrollWords(1,id==833?down:"Scroll.",false);
                await ChangePageDuringScrollRead(initial,session,down,id);
                return;
            }
            if(id==838 || id==839) {
                onset(1);
                await CancelOpeningPair(session,id==839);
                return;
            }
            if(id>=844 && id<=846) {
                onset(1);
                await SecondOpeningRecheck(session,id,down);
                return;
            }
            if(id==830) {
                Desktop.LoseScrollReply=true;
                try {
                    onset(1);SpeechReady(1,L("向下滚动一点","Scroll down a little"));
                    await ScrollStopped(" down");
                    Require(Desktop.ScrollProviderCalls==1 && scrollSends==1 && scrollMoves.Count==0,
                        "A lost reply was retried or reported as verified.");
                } finally { Desktop.LoseScrollReply=false; }
                return;
            }
            if(id==828 || id==829) {
                var inspected=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                try {
                    beforeScrollClaim=()=>{
                        inspected.TrySetResult(true);
                        if(!release.Task.Wait(5000))throw new TimeoutException();
                    };
                    onset(1);ScrollWords(1,down,false);
                    await GuideWait(()=>inspected.Task.IsCompleted,"First hint did not start a read.");
                    Require(scrollSends==0 && session.Motion.Direction==0,"One hint sent a movement.");
                    ScrollWords(1,down,false);
                    Require(session.Motion.Direction==1,"Matching second hint was not heard.");
                    if(id==829)ScrollWords(1,L("向上滚动","Scroll up"),false);
                    release.TrySetResult(true);
                    if(id==828) {
                        await GuideWait(()=>scrollMoves.Count==1,"No step from the confirmed direction.");
                        SpeechReady(1,L("向下滚动一点","Scroll down a little"));
                    } else {
                        await Task.Delay(500);
                        SpeechMissed(1);
                    }
                    Require(job!=null && session.Motion.Direction==0 && scrollClaims==1 &&
                        scrollSends==(id==828?1:0),"The early check was reused after a correction or a final.");
                    onset(2);SpeechReady(2,L("停止","Stop"));
                    await ScrollStopped(id==828?" down":"");
                } finally { release.TrySetResult(true);beforeScrollClaim=null; }
                return;
            }
            if(id==825) {
                var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var owner=job;
                var lease=owner.Token;
                Action cancel=null;
                try {
                    beforeScrollClaim=()=>{
                        entered.TrySetResult(true);
                        if(!release.Task.Wait(5000))throw new TimeoutException();
                    };
                    onset(1);SpeechReady(1,down);
                    await GuideWait(()=>entered.Task.IsCompleted,"No pre-dispatch claim.");
                    CancellationTokenSource detached;
                    cancel=takeover.Revoke(out detached);
                    Require(detached==owner && !takeover.Armed && !lease.IsCancellationRequested,"Grant already canceled.");
                    release.TrySetResult(true);
                    await ScrollStopped("");
                    Require(scrollMoves.Count==0 && scrollClaims==1 && !lease.IsCancellationRequested,
                        "Detached grant survived or required cancellation.");
                } finally {
                    release.TrySetResult(true);
                    if(cancel!=null)cancel();
                    beforeScrollClaim=null;
                }
                return;
            }
            if(id==826) {
                onset(1);onset(2);
                ScrollWords(2,down,false);ScrollWords(2,down,false);
                await Task.Delay(700);
                Require(session.Motion.Direction==0 && scrollClaims==0 && recording,"New previews overtook unresolved stop.");
                SpeechReady(1,L("停止","Stop"));SpeechReady(2,down);
                await ScrollStopped("");
                Require(scrollClaims==0,"A direction escaped after the late stop.");
                return;
            }
            if(FixtureDesktop.IsDocumentCase(id)) {
                if(id==823 || id==824) {
                    var change=new Step { Op="click",Id=One(initial,"button","Change page").Id };
                    await Task.Run(()=>Desktop.Execute(initial,change,false,CancellationToken.None));
                    if(id==823)labUrl+="#changed";
                    await Task.Delay(250);
                    if(job!=null) { onset(1);SpeechReady(1,down); }
                    await ScrollStopped(" changed");
                    Require(scrollClaims==0 && scrollMoves.Count==0,"The changed page received a scroll.");
                    return;
                }
                onset(1);SpeechReady(1,L("向下滚动一点","Scroll down a little"));
                await GuideWait(()=>job==null || scrollMoves.Count!=0,"No downward step.",7000);
                Require(job!=null && scrollMoves.SequenceEqual(new[]{1}) && session.Region.Position>0 &&
                    session.Motion.Direction==0,"Wrong downward step / "+LabNotices());
                await InspectLab("","",page?" down":" listdown");
                string reverse=L("向上滚动","Scroll up");
                onset(2);
                if(id==819) {
                    ScrollWords(2,reverse,false);
                    ScrollWords(2,reverse,false);
                } else SpeechReady(2,reverse);
                await GuideWait(()=>job==null || session.Region.Position==0,"Did not reach the top.",7000);
                Require(job!=null && session.Motion.Direction==0 && session.State.Text==L("已到顶部","At the top") &&
                    scrollMoves.SequenceEqual(new[]{1,-1}),"Did not stop immediately at the top / "+LabNotices());
                if(id==819)SpeechReady(2,reverse);
                onset(3);SpeechReady(3,L("继续","Resume"));
                Require(session.Motion.Direction==0,"Resume resurrected a direction at the top.");
                onset(4);SpeechReady(4,L("停，停！","Stop, stop!"));
                await ScrollStopped(page?" down up":" listdown listup");return;
            }
            onset(1);
            ScrollWords(2,down,false);ScrollWords(1,down,false);
            await Task.Delay(200);
            Require(scrollMoves.Count==0 && session.Motion.Direction==0,"A single or stale hypothesis moved.");
            ScrollWords(1,down,false);
            await GuideWait(()=>scrollMoves.Count==1,"No in-speech step.");
            await Task.Delay(1000);
            Require(scrollMoves.Count==1 && session.Motion.Direction==0,"Unconfirmed continuous movement.");
            if(id>=810 && id<=813) {
                var after=await InspectLab("",""," down");
                await MutateScroll(after,id);
                SpeechReady(1,down);
                await ScrollStopped(id==810?" down changed down":" down changed");
                Require(scrollMoves.Count==1,"Changed area received a second move.");return;
            }
            if(id==804 || id==815) {
                SpeechReady(1,down);
                await GuideWait(()=>scrollMoves.Count==2,"Did not continue.");
                onset(2);SpeechReady(2,L("快一点","Speed up"));
                Require(session.Motion.Speed==2 && session.Motion.Direction==1,"No speed increase.");
                await GuideWait(()=>scrollMoves.Count==3,"Missing faster step.");
                onset(3);SpeechReady(3,L("慢一点","Slow down"));
                Require(session.Motion.Speed==1 && session.Motion.Direction==1,"No slowdown.");
                onset(4);SpeechReady(4,L("暂停","Pause"));await Task.Delay(1200);
                Require(scrollMoves.Count==3,"Pause moved.");
                onset(5);SpeechReady(5,L("继续","Resume"));
                await GuideWait(()=>scrollMoves.Count==4,"No resume.");
                onset(6);SpeechReady(6,L("向上滚动一点","Scroll up a little"));
                await GuideWait(()=>scrollMoves.Count==5,"No reverse.");
                Require(scrollMoves.Last()==-1,"Wrong direction.");
                onset(7);SpeechReady(7,L("停止","Stop"));
            } else if(id==805 || id==806) {
                var lease=job.Token;
                takeover.Observe(id==806,id==806?256:512,0);
                Require(lease.IsCancellationRequested,"Input did not revoke.");
            } else if(id==807) {
                onset(2);SpeechReady(1,down);SpeechMissed(2);await Task.Delay(1200);
                Require(scrollMoves.Count==1 && session.Motion.Direction==0,"Late transcript restarted.");
                button(L("结束滚动","End scrolling")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            } else if(id==808) {
                SpeechReady(1,L("点击保存","Click Save"));await Task.Delay(1300);
                Require(job!=null && decision==null && session.Motion.Direction==0 && scrollMoves.Count==1,
                    "Unrelated action escaped.");Stop();
            } else if(id==816) {
                var lease=job.Token;
                onset(2);
                ScrollWords(1,L("停止","Stop"),false);
                Require(!lease.IsCancellationRequested,"Stale tentative stop escaped.");
                SpeechReady(1,L("停止","Stop"));
                Require(lease.IsCancellationRequested,"Delayed stop lost to a new onset.");
                SpeechReady(2,down);
            } else throw new Exception("Unimplemented exercise.");
            await ScrollStopped(id==804 || id==815?" down down down down up":" down");
        }
        async Task VoiceScrollLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background",
                "Only the isolated form may be scrolled.");
            string name=L("项目列表","Item list");
            if(OfflineActionLab) { await OfflineScrollExercise(initial,id,name);return; }
            if(id!=801){await ScrollExercise(initial,id,name);return;}
            labTimer.Start();
            var list=await Task.Run(()=>Desktop.ScrollRegions(initial,CancellationToken.None));
            Console.WriteLine("Scroll areas: "+string.Join(" / ",list.Select(a=>a.Name+" "+a.Position+"%")));
            var region=list.Single(a=>a.Name==name);
            var restore=PlaceScrollPanel(region.Scene,region.Box);
            Console.WriteLine("Area {0},{1} {2}x{3}, panel {4},{5} {6}x{7}",region.Scene.Left+region.Box.X,
                region.Scene.Top+region.Box.Y,region.Box.W,region.Box.H,Left,Top,Width,Height);
            await Task.Delay(150);
            int sends=0;
            foreach(int direction in new[]{0,-1,1,1,-1}) {
                var prior=region;
                long start=labTimer.ElapsedMilliseconds;
                region=await Task.Run(()=>Desktop.ScrollStep(prior,direction,CancellationToken.None,()=>{ sends++;return true; }));
                Console.WriteLine("Step {0} from {1} to {2} in {3} ms",direction,prior.Position,region.Position,
                    labTimer.ElapsedMilliseconds-start);
                Require(region.Name==name && (direction==0 || (direction<0 && prior.Position==0)?
                    region.Position==prior.Position:(region.Position-prior.Position)*direction>0),"Scroll direction.");
            }
            Require(sends==3,"Expected exactly three sends.");
            elapsed=labTimer.ElapsedMilliseconds;
            await InspectLab("",""," down down up");
            restore();
        }
    }
}
