// Compiled instead of the HTTP transport. Neither a socket nor an audio
// device is needed to exercise a delayed recognizer and a blocked dispatcher.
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

    internal static class PairedDictationTests
    {
        const string Sense="http://127.0.0.1:18244/v1/audio/transcriptions";
        const string English="http://127.0.0.1:18237/v1/audio/transcriptions";
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception(reason);
        }
        static void Emit(Action<byte[]> send,int marker,int frames)
        {
            var pcm=Enumerable.Repeat((byte)marker,1600).ToArray();
            for(int i=0;i<frames;i++)send(pcm);
        }
        static void Short(Action<byte[]> send,int marker)
        {
            Emit(send,marker,3);Emit(send,0,13);
        }
        sealed class Run : IDisposable
        {
            internal readonly VoiceInput Input;
            internal readonly BlockingCollection<Action> UI=new BlockingCollection<Action>();
            internal readonly List<string> Events=new List<string>();
            internal Action<Action<byte[]>,Func<bool>> Capture;
            internal int Opened,Revoked;
            internal Run(bool separate=false)
            {
                Input=new VoiceInput((send,stop,live)=>{
                    Check(live,"Not continuous");
                    Interlocked.Increment(ref Opened);
                    Capture(send,stop);
                }) { Language=separate?"en-US":"zh-CN",Model=separate?"whisper-1":"sensevoice",
                    Endpoint=separate?English:Sense,HintEndpoint=separate?Sense:null,
                    WhisperPartials=true,LocalDictationPreviews=true,Post=UI.Add };
                Input.RevokeInput=n=>{Interlocked.Increment(ref Revoked);return null;};
                Input.PhraseStarted+=n=>Events.Add("start"+n);
                Input.DictationSegmentClosed+=n=>Events.Add("close"+n);
                Input.PhrasePartial+=(n,t)=>Events.Add("p"+n+"="+t);
                Input.PhraseReady+=(n,t)=>Events.Add("f"+n+"="+t);
                Input.PhraseMissed+=n=>Events.Add("miss"+n);
                Input.DictationCaptured+=()=>Events.Add(Input.CaptureReleased?"released":"held");
                Input.Stopped+=()=>Events.Add("end");
                Input.Error+=s=>{throw new Exception("Unexpected recognition failure: "+s);};
            }
            internal void Until(string mark)
            {
                var clock=Stopwatch.StartNew();
                while(!Events.Contains(mark) && clock.ElapsedMilliseconds<4500) {
                    Action call;
                    if(UI.TryTake(out call,20))call();
                }
                Check(Events.Contains(mark),"Missing "+mark+" / "+string.Join(" ",Events));
            }
            internal void Done()
            {
                Until("end");
                Check(Input.CaptureReleased && !Input.DictationOpen && !Input.DictationAccepting(1) &&
                    !Input.DictationAccepting(2) && Revoked==0,"Capture or authorization survived");
            }
            public void Dispose() { Input.Dispose(); }
        }

        static void DelayedFirst(bool separate,bool missed)
        {
            using(var h=new Run(separate)) {
                var decoding=new ManualResetEventSlim();
                var release=new ManualResetEventSlim();
                var twoClosed=new ManualResetEventSlim();
                var reply=new ManualResetEventSlim();
                int requests=0;
                LoopbackWhisper.Reply=(url,data,stop,preview)=>{
                    int n=Interlocked.Increment(ref requests);
                    Check(!preview && url==(separate?English:Sense) && data.Length==16*1600 && data[0]==n,
                        "A final used the wrong audio or recognizer");
                    if(n==1) {
                        decoding.Set();
                        Check(reply.Wait(4000,stop),"First final held too long");
                        if(missed)return "";
                    }
                    return "word"+n;
                };
                h.Capture=(send,stop)=>{
                    Check(!h.Input.CommandSession() && h.Input.DictationAccepting(1) &&
                        !h.Input.DictationAccepting(0) && !h.Input.DictationAccepting(2),"Wrong initial lease");
                    Short(send,1);
                    Check(!stop() && h.Input.DictationOpen && !h.Input.DictationAccepting(1) &&
                        h.Input.DictationAccepting(2) && decoding.Wait(3000),"First boundary failed");
                    Short(send,2);
                    Check(stop() && !h.Input.DictationAccepting(2) && !h.Input.DictationOpen,"Second boundary leaked");
                    // Simulate already queued driver buffers even after stop().
                    Short(send,3);
                    twoClosed.Set();
                    Check(release.Wait(4000),"Capture held too long");
                };
                try {
                    h.Input.StartPairedDictation(CancellationToken.None);
                    Check(twoClosed.Wait(3500) && h.Input.OnsetVersion==2 && !h.Input.CaptureReleased,
                        "Closing the second phrase waited for UI, accepted a third, or released early");
                    h.Until("close2");
                    Check(h.Events.SequenceEqual(new[]{"start1","close1","start2","close2"}),"Boundary order changed");
                    release.Set();h.Until("released");
                    reply.Set();h.Done();
                    Check(h.Events.SequenceEqual(new[]{"start1","close1","start2","close2","released",
                        missed?"miss1":"f1=word1","f2=word2","end"}) && h.Opened==1 && requests==2,
                        "Lost a phrase ID, reopened capture or forwarded extra audio");
                } finally { release.Set();reply.Set(); }
            }
        }

        static void LongPrefixes(bool separate)
        {
            using(var h=new Run(separate)) {
                var first=new ManualResetEventSlim();
                var stale=new ManualResetEventSlim();
                var resume=new ManualResetEventSlim();
                var second=new ManualResetEventSlim();
                var grown=new ManualResetEventSlim();
                int early=separate?8:10;
                h.Input.PhrasePartial+=(n,t)=>{
                    if(n==1 && t=="early")first.Set();
                    if(n==2 && t=="early")second.Set();
                    if(n==2 && t=="long")grown.Set();
                };
                LoopbackWhisper.Reply=(url,data,stop,preview)=>{
                    if(!preview) {
                        if(separate && data[0]==1)Check(second.Wait(3000,stop),"Hints blocked by final");
                        return "word"+data[0];
                    }
                    Check(url==Sense,"Wrong preview recognizer");
                    int length=data.Length/1600-6;
                    if(length==early)return "early";
                    if(length<=120)return "mid";
                    if(data[0]==1) {
                        stale.Set();
                        Check(resume.Wait(3000,stop),"Late hypothesis timed out");
                        return "obsolete";
                    }
                    return "long";
                };
                h.Capture=(send,stop)=>{
                    Emit(send,1,early);Check(first.Wait(3000),"No initial preview");
                    Emit(send,1,168-early);Check(stale.Wait(3000),"No extended preview");
                    Emit(send,0,13);Emit(send,2,early);resume.Set();
                    Check(second.Wait(3000),"Second preview schedule did not reset");
                    Emit(send,2,168-early);Check(grown.Wait(3000),"Second long prefix did not grow");
                    Emit(send,0,13);
                };
                h.Input.StartPairedDictation(CancellationToken.None);
                h.Done();
                Check(!h.Events.Any(s=>s.Contains("obsolete")) && h.Events.Contains("p1=early") &&
                    h.Events.Contains("p2=early") && h.Events.Contains("p2=long") &&
                    h.Events.Contains("f1=word1") && h.Events.Contains("f2=word2") &&
                    h.Events.IndexOf("released")<h.Events.IndexOf("f2=word2"),"Stale or misnumbered recognition");
            }
        }

        static bool RecoverPreview(bool separate)
        {
            using(var h=new Run(separate)) {
                var failed=new ManualResetEventSlim();
                var retried=new ManualResetEventSlim();
                var resumed=new ManualResetEventSlim();
                var extended=new ManualResetEventSlim();
                int early=separate?8:10,firstHints=0,secondHints=0,finals=0;
                h.Input.PhrasePartial+=(n,t)=>{
                    if(n==2 && t=="new")resumed.Set();
                    if(n==2 && t=="new text")extended.Set();
                };
                LoopbackWhisper.Reply=(url,data,stop,preview)=>{
                    if(!preview) {
                        Check(url==(separate?English:Sense) && data[0]==Interlocked.Increment(ref finals),
                            "Preview failure changed final order");
                        return "word"+data[0];
                    }
                    Check(url==Sense,"Preview used the final service");
                    if(data[0]==1) {
                        if(Interlocked.Increment(ref firstHints)>1)retried.Set();
                        failed.Set();
                        throw new VoiceProblem("Simulated preview failure");
                    }
                    Check(data[0]==2,"Old audio reached the new preview");
                    return Interlocked.Increment(ref secondHints)==1?"new":"new text";
                };
                h.Capture=(send,stop)=>{
                    Emit(send,1,early);
                    Check(failed.Wait(2500),"First preview did not start");
                    Emit(send,1,12); // Fresh snapshots of the failed phrase must also be ignored.
                    retried.Wait(100);
                    Emit(send,0,13);Emit(send,2,early);
                    if(resumed.Wait(1500)) {
                        Emit(send,2,separate?4:6);
                        extended.Wait(1500);
                    }
                    Emit(send,0,13);
                };
                h.Input.StartPairedDictation(CancellationToken.None);
                h.Done();
                Console.WriteLine("{0} decoder: first hints={1}, second hints={2}, finals={3}",
                    separate?"Separate":"Shared",firstHints,secondHints,finals);
                Check(firstHints==1 && finals==2 && h.Events.Contains("f1=word1") &&
                    h.Events.Contains("f2=word2") && !h.Events.Any(s=>s.StartsWith("p1=")),
                    "A failed preview was retried or affected a final");
                return secondHints==2 && resumed.IsSet && extended.IsSet;
            }
        }

        static void Cancellation()
        {
            using(var h=new Run())
            using(var lease=new CancellationTokenSource()) {
                var old=new ManualResetEventSlim();
                var release=new ManualResetEventSlim();
                LoopbackWhisper.Reply=(url,pcm,stop,preview)=>"word"+pcm[0];
                h.Capture=(send,stop)=>{
                    if(h.Opened==1) {
                        Short(send,9);old.Set();
                        Check(release.Wait(3500),"Old capture not released");
                        Emit(send,9,10);
                    } else { Short(send,1);Short(send,2); }
                };
                try {
                    h.Input.StartPairedDictation(lease.Token);
                    Check(old.Wait(2500) && SpinWait.SpinUntil(()=>h.UI.Count>=3,2500),"No pending old final");
                    lease.Cancel();
                    Check(!h.Input.DictationOpen && !h.Input.DictationAccepting(2),"Canceled draft still active");
                    h.Input.StartPairedDictation(CancellationToken.None);
                    Check(h.Opened==1 && !h.Input.CaptureReleased,"Two captures owned one source");
                    release.Set();h.Done();
                    Check(h.Opened==2 && h.Events.Count==8 && h.Events.Contains("f2=word2") &&
                        !h.Events.Any(s=>s.Contains("word9")),"Old speech reached a restart");
                } finally { release.Set(); }
            }
            using(var h=new Run())
            using(var lease=new CancellationTokenSource()) {
                h.Capture=(send,stop)=>{Short(send,1);Short(send,2);};
                LoopbackWhisper.Reply=(url,pcm,stop,preview)=>"queued";
                h.Input.StartPairedDictation(lease.Token);
                Check(SpinWait.SpinUntil(()=>h.UI.Count==8,3500),"Missing delayed callbacks");
                // Natural completion may already have disposed the linked source.
                lease.Cancel();h.Done();
                Check(h.Events.SequenceEqual(new[]{"end"}),"Expired lease allowed queued speech");
            }
        }

        static void HaltBeforeDispatch(string mode)
        {
            using(var h=new Run(true))
            using(var lease=new CancellationTokenSource()) {
                var decoding=new ManualResetEventSlim();
                var previewing=new ManualResetEventSlim();
                var closed=new ManualResetEventSlim();
                var canceled=new ManualResetEventSlim();
                var probe=new ManualResetEventSlim();
                bool single=mode=="single",hint=mode=="partial" || mode=="boundary";
                int revoked=0;
                h.Input.DictationHalt=text=>text=="Stop dictation";
                h.Input.RevokeInput=n=>{
                    Interlocked.Increment(ref h.Revoked);
                    revoked=n;
                    return ()=>{
                        // A cancellation callback may need VoiceInput on another thread.
                        ThreadPool.QueueUserWorkItem(_=>{ h.Input.DictationAccepting(1);probe.Set(); });
                        Check(probe.Wait(1500),"Cancellation ran under the session lock");
                        lease.Cancel();
                        canceled.Set();
                    };
                };
                LoopbackWhisper.Reply=(url,data,stop,preview)=>{
                    if(preview) {
                        previewing.Set();
                        if(mode=="boundary")Check(closed.Wait(3000,stop),"No second acoustic cutoff");
                    } else if(!single && data[0]==1) {
                        decoding.Set();
                        // The independent hint must be able to interrupt a late first final.
                        if(hint) {
                            stop.WaitHandle.WaitOne(4000);
                            stop.ThrowIfCancellationRequested();
                        }
                        return "first";
                    }
                    return "Stop dictation";
                };
                h.Capture=(send,stop)=>{
                    Short(send,1);
                    if(single)return;
                    if(!hint) { Short(send,2);return; }
                    Check(decoding.Wait(3000),"No first final");
                    Emit(send,2,8);
                    Check(previewing.Wait(3000),"No second hint");
                    if(mode=="boundary") {
                        Emit(send,0,13);
                        Check(stop(),"Second phrase still open");
                        closed.Set();
                    } else Check(SpinWait.SpinUntil(()=>stop(),3500),"Hint did not close the capture");
                };
                try {
                    if(single)h.Input.StartDictation(lease.Token);
                    else h.Input.StartPairedDictation(lease.Token);
                    Check(canceled.Wait(3500) && revoked==(single?1:2) && h.Events.Count==0,
                        "Halt waited for UI or used the wrong phrase: "+mode);
                    h.Until("end");
                    Check(h.Revoked==1 && h.Input.CaptureReleased && h.Events.SequenceEqual(new[]{"end"}),
                        "Halt leaked a queued result or capture: "+mode);
                } finally { closed.Set();lease.Cancel(); }
            }
        }

        static void RetiredHint()
        {
            using(var h=new Run(true)) {
                var decoding=new ManualResetEventSlim();
                var release=new ManualResetEventSlim();
                h.Input.DictationHalt=text=>text=="Stop";
                LoopbackWhisper.Reply=(url,data,stop,preview)=>{
                    if(!preview)return "word"+data[0];
                    decoding.Set();
                    Check(release.Wait(3500,stop),"Old hint held too long");
                    return "Stop";
                };
                h.Capture=(send,stop)=>{
                    Emit(send,1,8);
                    Check(decoding.Wait(3000),"No old preview");
                    Emit(send,0,13);Short(send,2);
                };
                try {
                    h.Input.StartPairedDictation(CancellationToken.None);
                    h.Until("f1=word1");
                    release.Set();h.Done();
                    Check(h.Events.Contains("f2=word2") && !h.Events.Contains("p1=Stop"),
                        "Late stop overrode an accepted final");
                } finally { release.Set(); }
            }
        }

        static void RestartDuringHalt()
        {
            using(var h=new Run()) {
                var matching=new ManualResetEventSlim();
                var release=new ManualResetEventSlim();
                var restart=new ManualResetEventSlim();
                Thread worker=null;
                bool matched=false;
                h.Input.DictationHalt=text=>{
                    if(text!="Stop")return false;
                    worker=Thread.CurrentThread;
                    matching.Set();
                    Check(release.Wait(3500),"Halt predicate held the session lock");
                    matched=true;
                    return true;
                };
                LoopbackWhisper.Reply=(url,data,stop,preview)=>data[0]==9?"Stop":"word"+data[0];
                h.Capture=(send,stop)=>{
                    if(h.Opened==1) { Short(send,9);return; }
                    Check(restart.Wait(3500),"Restart timed out");
                    Short(send,1);Short(send,2);
                };
                try {
                    h.Input.StartPairedDictation(CancellationToken.None);
                    Check(matching.Wait(3000),"Old stop was not recognized");
                    h.Input.StartPairedDictation(CancellationToken.None);
                    Check(SpinWait.SpinUntil(()=>h.Opened==2,2000),"Restart could not acquire the lease");
                    release.Set();
                    Check(worker.Join(3000) && matched,"Old decoder blocked restart or did not exit");
                    restart.Set();h.Done();
                    Check(h.Events.Contains("f2=word2") && !h.Events.Contains("f1=Stop"),"Old stop crossed sessions");
                } finally { release.Set();restart.Set(); }
            }
        }

        static void Guard()
        {
            foreach(var edit in new Action<VoiceInput>[] {v=>v.Endpoint="",v=>v.Endpoint="https://example.invalid",
                v=>v.Key="token",v=>v.LocalDictationPreviews=false,v=>v.WhisperPartials=false,v=>v.Model="whisper-1"})
                using(var h=new Run()) {
                    edit(h.Input);
                    bool rejected=false;
                    try { h.Input.StartPairedDictation(CancellationToken.None); }
                    catch(InvalidOperationException) { rejected=true; }
                    Check(rejected && h.Opened==0 && !h.Input.DictationOpen,"Invalid paired route accepted");
                }
        }

        static void OtherRoutes()
        {
            foreach(string mode in new[]{"command","single","scroll"})
                using(var h=new Run()) {
                    int frozen=0,checkedStops=0;
                    h.Input.DictationHalt=text=>{Interlocked.Increment(ref checkedStops);return false;};
                    LoopbackWhisper.Reply=(url,data,stop,preview)=>"word"+data[0];
                    h.Capture=(send,stop)=>{
                        Check(h.Input.CommandSession()==(mode=="command"),"Unexpected command lease");
                        Short(send,1);
                        Check(stop()==(mode=="single"),"Changed single-phrase cutoff");
                        Short(send,2);
                    };
                    if(mode=="command")h.Input.Start(true);
                    else if(mode=="single")h.Input.StartDictation(CancellationToken.None);
                    else h.Input.StartScrolling(CancellationToken.None,n=>Interlocked.Increment(ref frozen));
                    h.Until("end");
                    Check(h.Events.Contains("f1=word1") && h.Events.Contains("f2=word2")==(mode!="single") &&
                        !h.Events.Any(s=>s.StartsWith("close")) &&
                        checkedStops==(mode=="single"?1:0) && h.Revoked==(mode=="command"?2:0) &&
                        frozen==(mode=="scroll"?2:0),
                        "Paired boundaries affected "+mode);
                }
        }
        static void Main()
        {
            Guard();
            OtherRoutes();
            foreach(bool separate in new[]{false,true}) {
                DelayedFirst(separate,false);
                DelayedFirst(separate,true);
                LongPrefixes(separate);
            }
            Cancellation();
            bool sharedRecovered=RecoverPreview(false);
            bool separateRecovered=RecoverPreview(true);
            Check(sharedRecovered && separateRecovered,"A failed first preview disabled phrase 2");
            foreach(string mode in new[]{"single","final","partial","boundary"})HaltBeforeDispatch(mode);
            RetiredHint();
            RestartDuringHalt();
            Console.WriteLine("PASS paired capture, ordering, overlap, prefixes, cancellation, routes and pre-dispatch halt");
        }
    }
}
