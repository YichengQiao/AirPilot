// The production HTTP transport is deliberately omitted from this build.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace AirPilot
{
    internal sealed class LoopbackWhisper
    {
        internal static Func<string,byte[],CancellationToken,bool,string> Reply;
        readonly string url;
        internal LoopbackWhisper(string endpoint,string key,string model,string locale) { url=endpoint; }
        internal string Transcribe(byte[] pcm,CancellationToken stop,bool preview=false)
        {
            stop.ThrowIfCancellationRequested();
            return Reply(url,pcm,stop,preview);
        }
    }

    static class ToggleInputTests
    {
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException(reason);
        }
        static void Wait(Func<bool> done,string reason)
        {
            Check(SpinWait.SpinUntil(done,3500),reason);
        }

        // The worker alone supplies evidence. An acoustic cutoff is a
        // separate signal, never an empty recognition or a rejected final.
        sealed class Trial
        {
            internal readonly ToggleIntent Intent;
            internal readonly ConcurrentQueue<int> Progress=new ConcurrentQueue<int>();
            internal int Starts,Closed,Finals,Invalid;
            internal Trial(VoiceInput input,CancellationToken stop,string name,bool on)
            {
                Intent=new ToggleIntent(on);
                input.StartToggle(stop,id=>{
                    Intent.Freeze(id);
                    Interlocked.Increment(ref Starts);
                },(id,text,final,voiced)=>{
                    if(id!=1 || (final?voiced!=0:voiced<=0 || Closed!=0))Interlocked.Increment(ref Invalid);
                    Intent.Listen(id,ToggleSpeech.Control(text,name,!final),final,voiced);
                    if(final)Interlocked.Increment(ref Finals);
                    else Progress.Enqueue(voiced);
                },()=>{
                    Intent.Listen(1,null,false,0);
                    Interlocked.Increment(ref Closed);
                });
            }
        }

        sealed class Lab : IDisposable
        {
            readonly BlockingCollection<byte[]> audio=new BlockingCollection<byte[]>();
            readonly BlockingCollection<Action> dispatch=new BlockingCollection<Action>();
            readonly int frameMs;
            readonly string name;
            internal readonly string On,Off;
            internal readonly VoiceInput Input;
            internal readonly List<string> UI=new List<string>();
            internal readonly int First,Third;
            internal int Opened,Previews,Finals,FinalBytes,Foreign;
            internal Func<bool,int,string> Answer;
            internal Lab(bool separate)
            {
                frameMs=separate?25:50;
                First=separate?400:500;
                Third=separate?575:700;
                name=separate?"Pin":"置顶";
                On=separate?"Check Pin":"勾选置顶";
                Off=separate?"Uncheck Pin":"取消勾选置顶";
                Answer=(preview,n)=>On;
                Input=new VoiceInput((send,stop,live)=>Capture(send,stop,live,50),
                    (send,stop,live)=>Capture(send,stop,live,25)) {
                    Language=separate?"en-US":"zh-CN",Model=separate?"whisper-1":"sensevoice",
                    Endpoint=separate?"final":"sense",HintEndpoint=separate?"sense":null,
                    WhisperPartials=true,Post=dispatch.Add
                };
                Input.RevokeInput=n=>{Interlocked.Increment(ref Foreign);return null;};
                Input.DictationHalt=t=>{Interlocked.Increment(ref Foreign);return true;};
                Input.PhraseStarted+=id=>UI.Add("start"+id);
                Input.PhrasePartial+=(id,t)=>UI.Add("hint"+id);
                Input.PhraseReady+=(id,t)=>UI.Add("final"+id+"="+t);
                Input.PhraseMissed+=id=>UI.Add("miss"+id);
                Input.Error+=text=>UI.Add("error");
                Input.DictationCaptured+=()=>UI.Add("released");
                Input.Stopped+=()=>UI.Add("end");
                LoopbackWhisper.Reply=(url,data,stop,preview)=>{
                    if(url!=(preview || !separate?"sense":"final") || data.Contains((byte)77))
                        Interlocked.Increment(ref Foreign);
                    if(!preview)FinalBytes=data.Length;
                    return Answer(preview,preview?Interlocked.Increment(ref Previews):Interlocked.Increment(ref Finals));
                };
            }
            void Capture(Action<byte[]> send,Func<bool> stop,bool live,int ms)
            {
                if(!live || ms!=frameMs || Input.CommandSession())Interlocked.Increment(ref Foreign);
                Interlocked.Increment(ref Opened);
                while(!stop()) {
                    byte[] data;
                    if(!audio.TryTake(out data,10))continue;
                    if(data.Length==0)return;
                    if(data.Length==1)throw new VoiceProblem("Simulated source failure");
                    send(data);
                }
                // Driver buffers already queued when the device is stopped.
                for(int i=0;i<900;i+=ms)send(Enumerable.Repeat((byte)(i<200?77:0),ms*32).ToArray());
            }
            internal void Feed(int ms,bool quiet=false)
            {
                Check(ms%frameMs==0,"Invalid PCM duration");
                var data=Enumerable.Repeat((byte)(quiet?0:60),frameMs*32).ToArray();
                for(int i=0;i<ms;i+=frameMs)audio.Add(data);
            }
            internal void Cut(bool fail) { audio.Add(new byte[fail?1:0]); }
            internal Trial Begin(bool on=true,CancellationToken stop=default(CancellationToken))
            {
                return new Trial(Input,stop,name,on);
            }
            internal void Pair(Trial t,bool quiet=false)
            {
                Feed(First);
                Wait(()=>t.Progress.Count==1,"Missing first hint");
                Check(!t.Intent.Ready,"One result authorized a toggle");
                Feed(100,quiet);
                Wait(()=>t.Progress.Count==2,"Missing second hint");
                if(quiet) {
                    Check(!t.Intent.Ready,"Trailing silence upgraded one vote");
                    Feed(Third-First-100);
                    Wait(()=>t.Progress.Count==3,"Missing fresh hint after quiet");
                }
                var expected=quiet?new[]{First,First,Third}:new[]{First,First+100};
                Check(t.Progress.SequenceEqual(expected.Select(ms=>ms*32)) && t.Intent.Ready &&
                    !t.Intent.Claimed && UI.Count==0,"Worker did not form a fresh pair with UI blocked");
            }
            internal void Drain(Trial t)
            {
                // Hold every posted callback through the producer's cutoff.
                Wait(()=>t.Closed==1 && Input.CaptureReleased,"A source remained open");
                var timer=Stopwatch.StartNew();
                while(!UI.Contains("end") && timer.ElapsedMilliseconds<4000) {
                    Action call;
                    if(dispatch.TryTake(out call,20))call();
                }
                Check(UI.Contains("end") && Foreign==0 && t.Invalid==0 && t.Starts==1 && t.Closed==1 &&
                    UI.All(e=>!e.StartsWith("hint")),"Wrong session, stale hint or duplicate cutoff: "+string.Join(" ",UI));
            }
            public void Dispose() { Input.Dispose(); }
        }

        static void Boundary(bool separate,bool claimEarly)
        {
            using(var h=new Lab(separate)) {
                var release=new ManualResetEventSlim();
                h.Answer=(preview,n)=>{
                    if(!preview)Check(release.Wait(4000),"Final decoder not released");
                    return h.On;
                };
                try {
                    var t=h.Begin();
                    h.Pair(t,true);
                    if(claimEarly)Check(t.Intent.Claim(),"Fresh pair was unusable");
                    h.Feed(650,true);
                    Wait(()=>t.Closed==1 && h.Finals==1 && h.Input.CaptureReleased,"No first cutoff");
                    Check(!t.Intent.Ready && !t.Intent.Claim() && t.Finals==0 && h.UI.Count==0,
                        "A pending pair survived acoustic cutoff");
                    release.Set();
                    Wait(()=>t.Finals==1,"Missing full phrase");
                    Check(t.Intent.Claim()==!claimEarly && t.Intent.Claimed && !t.Intent.Claim(),"Final replayed a toggle");
                    h.Drain(t);
                    Check(h.Opened==1 && h.Input.OnsetVersion==1 && h.Finals==1 && h.FinalBytes==(h.Third+650)*32 &&
                        h.UI.Count==4 && h.UI.Contains("released") && h.UI.Contains("final1="+h.On),
                        "Capture reopened, accepted a second phrase or corrupted the final");
                } finally { release.Set(); }
            }
        }

        static void Withdraw(bool separate,string correction)
        {
            using(var h=new Lab(separate)) {
                h.Answer=(preview,n)=>{
                    if(!preview || n<3)return h.On;
                    if(correction=="error")throw new VoiceProblem("Preview failed");
                    return correction=="opposite"?h.Off:correction;
                };
                var t=h.Begin();
                h.Pair(t);
                h.Feed(h.Third-h.First-100);
                Wait(()=>t.Progress.Count==3,"Missing correction");
                Check(h.UI.Count==0 && !t.Intent.Ready && !t.Intent.Claim(),"Queued UI delayed revocation: "+correction);
                bool veto=correction!="" && correction!="error";
                Check(t.Intent.Ended==veto,"Wrong veto status");
                h.Feed(650,true);
                h.Drain(t);
                Check(t.Finals==1 && t.Intent.Claim()==!veto && !h.UI.Contains("error"),
                    "A correction affected the final incorrectly: "+correction);
            }
        }

        static void Terminal(bool separate,string kind)
        {
            using(var h=new Lab(separate)) {
                h.Answer=(preview,n)=>{
                    if(kind=="error")throw new VoiceProblem("Final failed");
                    return kind=="empty"?" ":kind=="wrong"?h.On:h.Off;
                };
                var t=h.Begin(false);
                h.Feed(150);h.Feed(650,true);
                Wait(()=>t.Finals==1,"No terminal evidence: "+kind);
                Check(h.UI.Count==0 && t.Intent.Claim()==(kind=="match") && t.Intent.Ended,
                    "Terminal decision waited for UI or allowed an incorrect result");
                h.Drain(t);
                string expected=kind=="error"?"error":kind=="empty"?"miss1":"final1="+(kind=="wrong"?h.On:h.Off);
                Check(h.Previews==0 && h.Finals==1 && h.UI.Contains(expected) && !t.Intent.Claim(),
                    "Unexpected terminal delivery: "+kind);
            }
        }

        static void Interrupt(bool separate,string kind)
        {
            using(var h=new Lab(separate))
            using(var token=new CancellationTokenSource()) {
                var t=h.Begin(stop:token.Token);
                h.Pair(t);
                if(kind=="finish")h.Input.Finish();
                else if(kind=="cancel")h.Input.Cancel();
                else if(kind=="token")token.Cancel();
                else h.Cut(kind=="error");
                Wait(()=>t.Closed==1 && h.Input.CaptureReleased,"Unclosed source: "+kind);
                Check(!t.Intent.Claim() && h.UI.Count==0,"A pending pair survived "+kind);
                h.Drain(t);
                Check(h.Finals==0 && h.UI.Contains("error")==(kind=="error") &&
                    !h.UI.Any(e=>e.StartsWith("final")),"Unfinished audio replayed after "+kind);
            }
        }

        static void LateHint(bool separate)
        {
            using(var h=new Lab(separate)) {
                var decoding=new ManualResetEventSlim();
                var release=new ManualResetEventSlim();
                h.Answer=(preview,n)=>{
                    if(preview && n==3) {
                        decoding.Set();
                        Check(release.Wait(5000),"Late preview timed out");
                        return h.Off;
                    }
                    return h.On;
                };
                try {
                    var t=h.Begin();
                    h.Pair(t);
                    h.Feed(h.Third-h.First-100);
                    Check(decoding.Wait(3000),"No pending preview");
                    h.Feed(650,true);
                    Wait(()=>t.Closed==1,"Pending preview blocked cutoff");
                    // The independent final decoder can finish before the
                    // stale hint. The shared decoder must wait for it.
                    if(separate)Wait(()=>t.Finals==1,"Independent final waited for a hint");
                    else Check(!t.Intent.Ready && t.Finals==0,"Sealed pair survived in-flight preview");
                    release.Set();
                    h.Drain(t);
                    Check(t.Progress.Count==2 && t.Finals==1 && t.Intent.Claim(),
                        "A late hint overrode a sealed phrase or its final");
                } finally { release.Set(); }
            }
        }

        static void PrefixLimit(bool separate)
        {
            using(var h=new Lab(separate)) {
                h.Answer=(preview,n)=>preview?h.On:"Use a different field";
                var t=h.Begin();
                h.Pair(t);
                h.Feed(6100-h.First-100);
                Wait(()=>t.Closed==1,"A clipped suffix could still authorize a change");
                Check(!h.Input.CaptureReleased && !t.Intent.Ready && !t.Intent.Claim(),
                    "The prefix cutoff ended capture or left a queued click");
                h.Feed(1300);
                h.Feed(650,true);
                h.Drain(t);
                Check(t.Progress.All(v=>v<=6000*32) && h.FinalBytes==8050*32 &&
                    t.Finals==1 && t.Intent.Ended && !t.Intent.Claim(),"A rolling suffix bypassed the complete final");
            }
        }

        static void ReplaceOpen(bool separate)
        {
            using(var h=new Lab(separate)) {
                var old=h.Begin();
                h.Pair(old);
                var current=h.Begin();
                Check(old.Closed==1 && !old.Intent.Claim(),"Source switch left old approval available");
                Wait(()=>h.Opened==2,"A fresh capture could not acquire the source");
                h.Feed(150);h.Feed(650,true);
                h.Drain(current);
                Check(old.Closed==1 && old.Finals==0 && h.Finals==1 && h.UI.Count==4 && current.Intent.Claim(),
                    "Unfinished audio or an old callback crossed the switch");
            }
        }

        static void Restart(bool separate)
        {
            using(var h=new Lab(separate)) {
                var decoding=new ManualResetEventSlim();
                var release=new ManualResetEventSlim();
                Thread first=null;
                h.Answer=(preview,n)=>{
                    if(!preview && n==1) {
                        first=Thread.CurrentThread;
                        decoding.Set();
                        // Deliberately return an old terminal result despite cancellation.
                        Check(release.Wait(4000),"Stale decoder timed out");
                        return h.Off;
                    }
                    return h.On;
                };
                try {
                    var old=h.Begin();
                    h.Feed(150);h.Feed(650,true);
                    Check(decoding.Wait(3000),"No old final");
                    var current=h.Begin();
                    Wait(()=>h.Opened==2,"A pending final blocked a fresh capture");
                    h.Pair(current);
                    release.Set();
                    Check(first.Join(3000) && old.Finals==0 && old.Closed==1 && current.Intent.Ready,
                        "A late final crossed sessions");
                    h.Feed(650,true);
                    h.Drain(current);
                    Check(current.Intent.Claim() && h.UI.Count==4 && h.UI.Contains("final1="+h.On) &&
                        h.UI.Count(s=>s=="start1")==1,"Queued UI or final leaked across a restart");
                } finally { release.Set(); }
            }
        }
        static int Main()
        {
            try {
                foreach(bool separate in new[]{false,true}) {
                    Boundary(separate,false);Boundary(separate,true);
                    foreach(var text in new[]{"","error","Stop","opposite","Don't check Pin"})Withdraw(separate,text);
                    foreach(var kind in new[]{"match","empty","wrong","error"})Terminal(separate,kind);
                    foreach(var kind in new[]{"finish","cancel","token","eof","error"})Interrupt(separate,kind);
                    LateHint(separate);PrefixLimit(separate);ReplaceOpen(separate);Restart(separate);
                }
                Console.WriteLine("PASS 40 in-memory voice toggle cases, shared and independent recognizers");
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e.Message);return 1; }
        }
    }
}
