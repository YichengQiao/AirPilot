// Ordinary bilingual commands. In-memory 50 ms frames and loopback HTTP only.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using AirPilot;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        internal Action<int,string> DecodeStageProbe;
        partial void OnEnglishDecode(int phrase,string stage)
        {
            var notify=DecodeStageProbe;
            if(notify!=null)notify(phrase,stage);
        }
    }
}

internal static partial class VoiceTests
{
    enum SlowFinalCase { Identical, LastByte, Cancel, LateBoundary, ConfirmedFailure }

    static void SlowFinalChecks()
    {
        SlowFinalCheck(SlowFinalCase.Identical);
        SlowFinalCheck(SlowFinalCase.LastByte);
        SlowFinalCheck(SlowFinalCase.Cancel);
        SlowFinalCheck(SlowFinalCase.LateBoundary);
        SlowFinalCheck(SlowFinalCase.ConfirmedFailure);
    }

    static void SlowFinalCheck(SlowFinalCase kind)
    {
        bool changed=kind==SlowFinalCase.LastByte, cancel=kind==SlowFinalCase.Cancel;
        bool late=kind==SlowFinalCase.LateBoundary, repeat=changed || late;
        bool failure=kind==SlowFinalCase.ConfirmedFailure;
        const int frame=1600, speech=10, quiet=13;
        var frames=new List<byte[]>();
        for(int i=0;i<speech;i++)
            frames.Add(Enumerable.Repeat(i<2?(byte)0:(byte)(30+i),frame).ToArray());
        for(int i=0;i<quiet;i++)frames.Add(new byte[frame]);
        byte[] projected=frames.SelectMany(f=>f).ToArray();
        if(changed)frames.Last()[frame-1]=1;
        byte[] actual=frames.SelectMany(f=>f).ToArray();

        var hints=new TcpListener(IPAddress.Loopback,0);
        var finals=new TcpListener(IPAddress.Loopback,0);
        try {
            hints.Start();finals.Start();
            hints.Server.SendTimeout=finals.Server.SendTimeout=5000;
            using(var fourth=new ManualResetEvent(false))
            using(var tail=new ManualResetEvent(false))
            using(var through600=new ManualResetEvent(false))
            using(var last=new ManualResetEvent(false))
            using(var release=new ManualResetEvent(false))
            using(var decision=new ManualResetEvent(false))
            using(var events=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,live)=>{
                Check(live,"Expected a continuous command source.");
                for(int i=0;i<speech+3;i++)send(frames[i]);
                Check(fourth.WaitOne(10000),"Timed out before 200 ms of silence.");
                if(stop())return;
                send(frames[speech+3]);
                Check(tail.WaitOne(10000),"No speculative HTTP request at 200 ms.");
                if(stop())return;
                for(int i=speech+4;i<frames.Count-1;i++)send(frames[i]);
                through600.Set();
                Check(last.WaitOne(5000),"Timed out before the actual acoustic boundary.");
                if(stop())return;
                send(frames.Last());
                Check(release.WaitOne(10000),"Slow final did not release capture.");
            }) {Language="en-US", Model="whisper-1", Key="", Endpoint="http://"+finals.LocalEndpoint,
                HintEndpoint="http://"+hints.LocalEndpoint, WhisperPartials=true, LocalDictationPreviews=true,
                Post=events.Add}) {
                var clock=Stopwatch.StartNew();
                var seen=new List<string>();
                string budget=null;
                input.DecodeStageProbe=(number,stage)=>{
                    if(number==1 && (stage=="extended" || stage=="expired")) {
                        budget=stage;
                        decision.Set();
                    }
                };
                int requests=0;
                long first=-1,at600=-1,closed=-1,reply=-1,second=-1,canceled=-1,delivered=-1;
                input.PhraseStarted+=id=>seen.Add("start "+id);
                input.PhrasePartial+=(id,text)=>seen.Add("hint "+id+" "+text);
                input.CommandSegmentClosed+=id=>{closed=clock.ElapsedMilliseconds;seen.Add("closed "+id);};
                input.PhraseMissed+=id=>seen.Add("miss");
                input.PhraseReady+=(id,text)=>{delivered=clock.ElapsedMilliseconds;seen.Add("ready "+id+" "+text);};
                input.Final+=text=>seen.Add("final "+text);
                input.Error+=text=>seen.Add("error");
                input.Stopped+=()=>seen.Add("stopped");
                try {
                    input.Start(true);
                    Reply(hints,false,"en-US","First.","sensevoice");
                    Next(events)();Next(events)();
                    Check(seen.SequenceEqual(new[]{"start 1","hint 1 First."}) && !finals.Pending(),
                        "Unexpected early command or final request before 200 ms of silence.");
                    seen.Clear();
                    fourth.Set();
                    // Reply checks the entire WAV before calling this gate. Keep the
                    // original TCP connection open across the real phrase boundary.
                    Action hold=()=>{
                        first=clock.ElapsedMilliseconds;
                        ++requests;
                        tail.Set();
                        Check(through600.WaitOne(5000) && events.Count==0 && input.CommandSession(1),
                            "A prediction closed or published the command before 650 ms.");
                        at600=clock.ElapsedMilliseconds;
                        if(late) {
                            // A projected match is not a recorded match. The short
                            // budget must expire while the last frame is missing.
                            while(clock.ElapsedMilliseconds-at600<1700)Thread.Sleep(10);
                            Check(decision.WaitOne(3000) && budget=="expired" && events.Count==0 &&
                                !finals.Pending() && input.CommandSession(1),
                                "An unfinished phrase triggered a command or a full retry.");
                        }
                        last.Set();
                        Next(events)();
                        Check(seen.SequenceEqual(new[]{"closed 1"}) && closed>=first,
                            "The pending request blocked or replaced the acoustic boundary.");
                        seen.Clear();
                        // Cross the old 1.5 s preview timeout with a genuinely
                        // blocked HTTP response, not a delayed dispatcher callback.
                        while(clock.ElapsedMilliseconds-first<1700)Thread.Sleep(10);
                        Check(decision.WaitOne(3000) && budget==(repeat?"expired":"extended"),
                            "Wrong timeout decision for the first request.");
                        Check(events.Count==0 && input.CommandSession(1) && !input.CaptureReleased,
                            "The command escaped before a final response.");
                        Check(repeat || !finals.Pending(),"Identical audio caused a second HTTP request.");
                        if(late)Check(SpinWait.SpinUntil(()=>finals.Pending(),5000),
                            "An unfinished phrase retained its prediction past the short budget.");
                        if(cancel) {
                            canceled=clock.ElapsedMilliseconds;
                            input.Cancel();
                        }
                        reply=clock.ElapsedMilliseconds;
                    };
                    try {
                        Reply(finals,failure,"en-US","Projected.",beforeReply:hold,expectedPcm:projected);
                    } catch(IOException) {
                        // A canceled or expired request can close its TCP connection.
                        // Never hide a failed read, a bad WAV or an incomplete gate.
                        if(reply<0 || (!repeat && canceled<0))throw;
                    } catch(SocketException) {
                        if(reply<0 || (!repeat && canceled<0))throw;
                    }
                    if(repeat)Reply(finals,false,"en-US","Actual.",beforeReply:()=>{
                        second=clock.ElapsedMilliseconds;
                        ++requests;
                    },expectedPcm:actual);
                    release.Set();
                    if(!cancel)Next(events)();
                    Next(events)();
                    string answer=repeat?"Actual.":"Projected.";
                    string[] expected=cancel?new[]{"stopped"}:failure?new[]{"error","stopped"}:
                        new[]{"ready 1 "+answer,"final "+answer,"stopped"};
                    Check(SpinWait.SpinUntil(()=>input.CaptureReleased,5000) && seen.SequenceEqual(expected) &&
                        events.Count==0 && !hints.Pending() && !finals.Pending() && requests==(repeat?2:1) &&
                        reply-first>1500 && (late?closed-at600>1500:closed-first<1500) &&
                        (cancel?canceled>=closed && delivered<0:failure?delivered<0:delivered>=(repeat?second:reply)) &&
                        frames.SelectMany(f=>f).SequenceEqual(actual),
                        "Missing, duplicate, stale or canceled slow command: "+kind);
                } finally {
                    input.Cancel();
                    fourth.Set();tail.Set();last.Set();release.Set();
                    // The capture worker owns the waits above. Even an assertion
                    // failure must let it retire before disposing its handles.
                    Check(SpinWait.SpinUntil(()=>input.CaptureReleased,5000),"Slow final capture cleanup timed out.");
                    Console.WriteLine("Slow final case={0} requests={1} first_ms={2} at600_ms={3} closed_ms={4} reply_ms={5} second_ms={6} cancel_ms={7} delivered_ms={8} pending={9} budget={10}",
                        kind,requests,first,at600,closed,reply,second,canceled,delivered,finals.Pending(),budget);
                }
            }
        } finally { hints.Stop();finals.Stop(); }
    }
}
