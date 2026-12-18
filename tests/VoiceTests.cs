// Windows speech tests. Only synthesised PCM is used. No microphone or playback.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AirPilot;

namespace AirPilot
{
    internal sealed partial class LoopbackWhisper
    {
        internal HttpClient TestClient(bool preview) { return preview ? quick : full; }
    }

    public sealed partial class VoiceInput
    {
        internal Action PredecodeCompletedProbe;
        internal Action<int> QuietOfferProbe;
        partial void TraceQuietTail(SpeechSegments detector,Func<int> number)
        {
            var observe=QuietOfferProbe;
            if(observe!=null)detector.QuietTail+=_=>observe(number());
        }
        internal Action<int> HintSkippedProbe;
        partial void OnHintSkipped(int phrase)
        {
            var skipped=HintSkippedProbe;
            if(skipped!=null)skipped(phrase);
        }
        partial void OnPredecodeCompleted()
        {
            var completed=PredecodeCompletedProbe;
            if(completed!=null)completed();
        }
    }
}

internal static partial class VoiceTests
{
    static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    static void Rejected(Action fn)
    {
        try { fn(); }
        catch (VoiceProblem) { return; }
        throw new Exception("Expected rejection");
    }

    static void SpeechCheck(string path, string language, string[] phrases, bool testDictation = false)
    {
        if (!VoiceInput.Languages().Contains(language))
        {
            Console.WriteLine("SKIP " + language + " (no installed recognizer)");
            return;
        }
        using (var synth = new SpeechSynthesizer())
        using (var audio = new MemoryStream())
        {
            var voice = synth.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.Name == language)
                .OrderBy(v => v.VoiceInfo.Name.Contains("Zira") ? 0 : 1).FirstOrDefault();
            if (voice == null)
            {
                Console.WriteLine("SKIP " + language + " (no installed test voice)");
                return;
            }
            synth.SelectVoice(voice.VoiceInfo.Name);
            synth.SetOutputToAudioStream(audio, new SpeechAudioFormatInfo(16000,
                AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            foreach (string text in phrases)
            {
                synth.Speak(text);
                audio.Write(new byte[32000], 0, 32000);
            }
            synth.SetOutputToNull();
            File.WriteAllBytes(path, SpeechAudio.Wave(audio.ToArray()));
        }
        using (var stopped = new ManualResetEvent(false))
        using (var input = new VoiceInput { Language = language })
        {
            int partials = 0, finalCount = 0;
            string transcript = "", error = "";
            input.Stopped += () => stopped.Set();
            input.Error += e => error = e;
            input.Partial += s => partials++;
            input.Final += s => { transcript = s; finalCount++; };
            input.LoadWave(path);
            Check(stopped.WaitOne(15000), "Recognition timed out");
            Console.WriteLine(language + " · " + partials + " partials · " + transcript);
            Check(error.Length == 0, error);
            Check(partials > 0 && finalCount == 1, "Expected partial results and one final result");
            Check(String.Equals(transcript, String.Join(language == "zh-CN" ? "" : " ", phrases),
                StringComparison.OrdinalIgnoreCase), "Transcript mismatch");
            stopped.Reset();
            input.LoadWave(path);
            input.Cancel();
            Check(stopped.WaitOne(1000), "Missing cancellation callback");
            Thread.Sleep(250);
            Check(finalCount == 1, "Cancelled phrase leaked into final results");
        }
        SpeechStreamCheck(path, language, phrases, true);
        SpeechStreamCheck(path, language, phrases, false);
        if (testDictation) {
            var pcm=SpeechAudio.ReadFile(path);
            WindowsDictationCheck(language,pcm);
            PortableSingle(pcm,path);
        }
    }

    // Feed a multi-sentence clip, then keep the source open until SAPI itself
    // stops capture. Free dictation may reject a synthetic voice.
    static void WindowsDictationCheck(string language, byte[] pcm)
    {
        bool closed = false;
        using (var stopped = new ManualResetEvent(false))
        using (var input = new VoiceInput((send, stop, live) => {
            Check(live, "Expected a live dictation source");
            for (int i = 0; i < pcm.Length && !stop(); i += 1600) {
                var frame = new byte[Math.Min(1600, pcm.Length - i)];
                Buffer.BlockCopy(pcm, i, frame, 0, frame.Length);
                send(frame);
                Thread.Sleep(10);
            }
            while (!stop()) Thread.Sleep(5);
            closed = true;
        }) { Language = language }) {
            var events = new List<string>();
            int captured = 0, finals = 0;
            string result = null, error = null;
            input.PhraseStarted += id => events.Add("start " + id);
            input.PhraseReady += (id, text) => { events.Add("ready " + id); result = text; };
            input.PhraseMissed += id => events.Add("missed " + id);
            input.Final += text => finals++;
            input.DictationCaptured += () => captured++;
            input.Error += text => error = text;
            input.Stopped += () => stopped.Set();
            input.StartDictation(CancellationToken.None);
            Check(stopped.WaitOne(15000), "SAPI single-phrase dictation did not stop automatically");
            Check(error == null, error);
            Check(closed && captured == 1, "SAPI did not close the synthetic source exactly once");
            bool accepted = events.SequenceEqual(new[] { "start 1", "ready 1" }) &&
                !string.IsNullOrWhiteSpace(result) && finals == 1;
            bool rejected = events.SequenceEqual(new[] { "start 1", "missed 1" }) && finals == 0;
            Check(input.OnsetVersion == 1 && (accepted || rejected),
                "Unexpected SAPI dictation events: " + string.Join(", ", events));
            Console.WriteLine("PASS " + language + " · SAPI one phrase · source closed · " +
                (accepted ? "accepted · " + result : "rejected"));
        }
    }

    // Same block sequence as WinMM, including pauses while SAPI processes input.
    static void SpeechStreamCheck(string path, string language, string[] phrases, bool live)
    {
        var pcm = SpeechAudio.ReadFile(path);
        Func<int> level=null;
        int peak=0,boundaries=0;
        using (var sourceReady = new ManualResetEvent(false))
        using (var stopped = new ManualResetEvent(false))
        using (var heard = new ManualResetEvent(false))
        using (var input = new VoiceInput((send, stop, continuous) =>
        {
            Check(live == continuous, "Wrong capture mode");
            for (int offset = 0; offset < pcm.Length && !stop(); offset += 1600)
            {
                var block = new byte[Math.Min(1600, pcm.Length - offset)];
                Buffer.BlockCopy(pcm, offset, block, 0, block.Length);
                send(block);
                peak=Math.Max(peak,level());
                // Longer transfer clips can otherwise fill the bounded SAPI
                // queue while this fake source is running 30x faster than real time.
                if (offset % 4800 == 0) Thread.Sleep(pcm.Length > 10 * SpeechAudio.BytesPerSecond ? 15 : 5);
            }
            sourceReady.Set();
            while (!stop()) Thread.Sleep(5);
        }) { Language = language })
        {
            var results = new List<string>();
            var starts = new List<int>();
            var ready = new List<int>();
            var paired = new List<string>();
            int open = 0, hints = 0, tagged = 0;
            bool wrongHint = false;
            string latest = null;
            string error = "";
            level=()=>input.CommandLevel;
            input.CommandSegmentClosed+=id=>boundaries++;
            input.Error += s => error = s;
            input.PhraseStarted += id => { starts.Add(id); open = id; };
            input.Partial += text => { hints++; latest = text; };
            input.PhrasePartial += (id, text) => {
                tagged++;
                wrongHint |= id <= 0 || id != open || String.IsNullOrEmpty(text) || text != latest;
            };
            input.PhraseReady += (id, text) => { ready.Add(id); paired.Add(text); open = 0; };
            input.Final += s => { results.Add(s); if (results.Count == phrases.Length) heard.Set(); };
            input.Stopped += () => stopped.Set();
            input.Start(live);
            Check(sourceReady.WaitOne(10000), "PCM source timed out");
            if (live) Check(heard.WaitOne(5000), "Live mode did not stream each phrase");
            else Check(results.Count == 0, "Transcript committed before releasing the key");
            input.Finish();
            Check(stopped.WaitOne(5000), "Recognition did not end");
            Check(boundaries==0 && input.CommandLevel==0 && (live?peak>0 && peak<=100:peak==0),
                "SAPI command meter or synthesized boundary");
            Check(error.Length == 0, error);
            string separator = language == "zh-CN" ? "" : " ";
            Check(results.Count == (live ? phrases.Length : 1), "Wrong number of commits");
            Check(paired.SequenceEqual(results), "SAPI phrase and final transcripts disagree");
            Check(!wrongHint && hints > 0 && tagged == (live ? hints : 0), "SAPI provisional phrase mismatch");
            Check(live ? starts.SequenceEqual(Enumerable.Range(1, phrases.Length)) && ready.SequenceEqual(starts)
                : starts.Count == 0 && ready.SequenceEqual(new[] { 0 }), "SAPI phrase IDs are not paired");
            if (live) Check(results.SequenceEqual(phrases, StringComparer.OrdinalIgnoreCase), "SAPI phrase boundary mismatch");
            Check(String.Equals(String.Join(separator, results), String.Join(separator, phrases),
                StringComparison.OrdinalIgnoreCase), "Streaming transcript mismatch");
            Console.WriteLine(language + (live ? " · continuous" : " · push-to-talk") + " · " + results.Count + " final event(s)");
        }
    }

    static void Reply(TcpListener listener, bool redirect, string locale = "zh-CN", string transcript = "确认测试",
        string model="whisper-1", Action beforeReply=null,byte[] expectedPcm=null)
    {
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var pending = listener.AcceptTcpClientAsync();
        Check(pending.Wait(5000), "No transcription request for "+model+" / "+locale+" / expected "+transcript);
        using (var client = pending.Result)
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, Encoding.GetEncoding(28591)))
        {
            stream.ReadTimeout = 5000;
            Check(reader.ReadLine() == "POST /v1/audio/transcriptions HTTP/1.1", "Wrong path");
            int length = 0;
            string line;
            while (!String.IsNullOrEmpty(line = reader.ReadLine()))
            {
                if(model=="sensevoice" || expectedPcm!=null) Check(!line.StartsWith("Authorization:",StringComparison.OrdinalIgnoreCase),
                    "A key reached an unkeyed local recognizer.");
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = Int32.Parse(line.Split(':')[1]);
                if (line.StartsWith("Expect:", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] ack = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(ack, 0, ack.Length);
                }
            }
            Check(length > (model=="sensevoice"?25000:32000), "Missing multipart body");
            var body = new char[length];
            Check(reader.ReadBlock(body, 0, length) == length, "Truncated audio");
            var payload = new string(body);
            Check(payload.Contains("RIFF") && payload.Contains("voice.wav") && payload.Contains(model)
                && payload.Contains("\r\n" + locale.Split('-')[0] + "\r\n"), "Multipart payload");
            Check(payload.Contains("name=prompt") == (locale == "zh-CN"), "Wrong Whisper script hint");
            if(expectedPcm!=null) {
                // The fixture reads ISO-8859-1, mapping each request byte to one character.
                string wave=Encoding.GetEncoding(28591).GetString(SpeechAudio.Wave(expectedPcm));
                Check(payload.Contains(wave+"\r\n--"),"The English final client received the wrong WAV.");
            }
            string response = "{\"text\":\"" + transcript + "\"}";
            if(beforeReply!=null)beforeReply();
            string status = redirect ? "302 Found\r\nLocation: http://127.0.0.1:" + port + "/other" : "200 OK";
            var reply = Encoding.UTF8.GetBytes("HTTP/1.1 " + status + "\r\nConnection: close\r\nContent-Length: " +
                Encoding.UTF8.GetByteCount(response) + "\r\n\r\n" + response);
            stream.Write(reply, 0, reply.Length);
        }
    }

    static void EndpointCheck(bool redirect)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string locale = redirect ? "en-US" : "zh-CN";
            var server = Task.Run(() => Reply(listener, redirect, locale));
            var endpoint = new LoopbackWhisper("http://127.0.0.1:" + port, "", "whisper-1", locale);
            Func<string> submit = () => endpoint.Transcribe(new byte[32000], CancellationToken.None);
            if (redirect) Rejected(() => submit());
            else Check(submit() == "确认测试", "Whisper-compatible response");
            Check(server.Wait(5000), "Loopback fixture timed out");
            Check(!listener.Pending(), "Redirect was followed");
        }
        finally { listener.Stop(); }
    }

    static Action Next(BlockingCollection<Action> queue)
    {
        Action callback;
        Check(queue.TryTake(out callback, 5000), "Missing queued voice event");
        return callback;
    }

    static void PreparedClientCheck()
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        try {
            string url="http://"+listener.LocalEndpoint;
            using(var keyed=new LoopbackWhisper(url,"test-only","whisper-1","en-US")) {
                keyed.Prepare();
                Check(keyed.TestClient(true)==null && keyed.TestClient(false)==null,"Prepared a keyed speech client");
            }
            HttpClient quick,full;
            var pcm=Enumerable.Repeat((byte)30,32000).ToArray();
            using(var recognizer=new LoopbackWhisper(url,"","sensevoice","zh-CN")) {
                recognizer.Prepare();
                quick=recognizer.TestClient(true);full=recognizer.TestClient(false);
                Check(!listener.Pending() && quick!=null && full!=null && quick!=full &&
                    quick.Timeout.TotalMilliseconds==1500 && full.Timeout.TotalMilliseconds==45000 &&
                    quick.MaxResponseContentBufferSize==65536 && full.MaxResponseContentBufferSize==65536,
                    "Preparation contacted the endpoint or changed request limits");

                // Cancel an actual pending request. It must not retire the
                // client or cancel the next short or long request.
                using(var stop=new CancellationTokenSource()) {
                    var accepted=listener.AcceptTcpClientAsync();
                    var request=Task.Run(()=>{
                        try { recognizer.Transcribe(pcm,stop.Token,true);return false; }
                        catch(OperationCanceledException) { return true; }
                    });
                    Check(accepted.Wait(5000),"No cancellable preview request");
                    using(var client=accepted.Result) {
                        client.ReceiveTimeout=5000;
                        Check(client.GetStream().ReadByte()=='P',"Pending request was not a POST");
                        stop.Cancel();
                        Check(request.Wait(5000) && request.Result,"Preview did not honor cancellation");
                    }
                }
                foreach(string kind in new[]{"redirect","draft","final","another draft","another final"}) {
                    bool redirect=kind=="redirect",preview=!kind.EndsWith("final",StringComparison.Ordinal);
                    var reply=Task.Run(()=>Reply(listener,redirect,"zh-CN",kind,"sensevoice",expectedPcm:pcm));
                    Func<string> submit=()=>recognizer.Transcribe(pcm,CancellationToken.None,preview);
                    if(redirect)Rejected(()=>submit());
                    else Check(submit()==kind,"Speech client reused old content");
                    Check(reply.Wait(5000) && !listener.Pending() && recognizer.TestClient(true)==quick &&
                        recognizer.TestClient(false)==full,"Extra HTTP request or unbounded client lifetime");
                }
            }
            foreach(var client in new[]{quick,full}) {
                bool disposed=false;
                try { client.CancelPendingRequests(); } catch(ObjectDisposedException) { disposed=true; }
                Check(disposed,"Speech client survived its decoder");
            }
            Console.WriteLine("PASS local speech preparation without traffic, cancellation, reuse and disposal");
        } finally { listener.Stop(); }
    }

    static void CommandFeedbackCheck()
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        try {
            // Hold each synthetic source open while the test supplies real
            // 50 ms blocks. Never call a sink after its recording has ended.
            using(var sources=new BlockingCollection<Action<byte[]>>())
            using(var queue=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,live)=>{
                sources.Add(send);
                while(!stop())Thread.Sleep(5);
            }) { Language="en-US",Endpoint="http://"+listener.LocalEndpoint,Post=queue.Add }) {
                var seen=new List<string>();
                input.CommandSegmentClosed+=id=>seen.Add("closed "+id);
                input.PhraseReady+=(id,text)=>seen.Add("ready "+id);
                input.Error+=text=>seen.Add("error "+text);
                var quiet=new byte[1600];
                var soft=Enumerable.Repeat((byte)2,1600).ToArray();
                var loud=Enumerable.Repeat((byte)60,1600).ToArray();
                Action<byte[]> send=null;
                Action source=()=>{
                    Check(sources.TryTake(out send,5000) && input.CommandLevel==0,"Missing or stale initial command level");
                };
                Action<int> frames=n=>{ for(int i=0;i<Math.Abs(n);i++)send(n>0?loud:quiet); };
                Action answer=()=>Reply(listener,false,input.Language,"OK",input.Model);
                Check(input.CommandLevel==0,"Idle command meter active");
                input.Start(true);source();
                frames(-20);
                Check(input.CommandLevel==0 && queue.Count==0 && !listener.Pending(),"Silence generated command feedback");
                send(soft);
                int low=input.CommandLevel;
                Check(low>0 && SpinWait.SpinUntil(()=>input.CommandLevel==0,1500),"Command meter did not expire");
                frames(10);
                Check(input.CommandLevel>low && input.CommandLevel<=100 && queue.Count==0,"PCM strength or per-frame dispatch");
                frames(-12);
                Check(input.CommandLevel==0 && queue.Count==0 && !listener.Pending(),"Premature acoustic boundary");
                frames(-1);
                Next(queue)();
                Check(seen.SequenceEqual(new[]{"closed 1"}),"Boundary needed a transcript or reported the wrong phrase");
                answer();Next(queue)();
                frames(10);frames(-13);
                answer();Next(queue)();Next(queue)();
                Check(seen.SequenceEqual(new[]{"closed 1","ready 1","closed 2","ready 2"}) &&
                    !listener.Pending() && queue.Count==0,"Repeated, missing or unordered acoustic boundary");

                // A delayed UI can outlive a phrase, the whole generation,
                // or an explicit stop. A fresh phrase 1 must not revive it.
                input.Language="zh-CN";input.Model="sensevoice";
                foreach(string kind in new[]{"new onset","retire","finish","cancel","replace"}) {
                    input.Start(true);source();seen.Clear();
                    frames(10);frames(-13);
                    var delayed=Next(queue);
                    answer();var result=Next(queue);
                    if(kind=="new onset")frames(2);
                    if(kind=="retire")Check(input.RetireCommands(),"Could not retire a pending command");
                    if(kind=="finish") { send(soft);input.Finish(); }
                    if(kind=="cancel") { send(soft);input.Cancel(); }
                    if(kind=="replace") { send(soft);input.Start(true);source();frames(2); }
                    delayed();result();
                    Check(!seen.Contains("closed 1") && queue.Count==0,"Stale command boundary after "+kind);
                    if(kind=="finish" || kind=="cancel")Check(input.CommandLevel==0,"Live level after "+kind);
                }
                input.Cancel();
                Check(input.CommandLevel==0,"Cancelled generation left a level");
                input.Start(true);source();seen.Clear();
                frames(10);frames(-13);
                Next(queue)();answer();Next(queue)();
                Check(seen.SequenceEqual(new[]{"closed 1","ready 1"}),"New Sense session lost its boundary");

                foreach(string kind in new[]{"key","dictation","scroll","toggle"}) {
                    if(kind=="key")input.Start(false);
                    if(kind=="dictation")input.StartDictation(CancellationToken.None);
                    if(kind=="scroll")input.StartScrolling(CancellationToken.None,id=>{});
                    if(kind=="toggle")input.StartToggle(CancellationToken.None,id=>{},(p,t,f,v)=>{});
                    source();seen.Clear();frames(10);
                    Check(input.CommandLevel==0,"Command meter exposed "+kind);
                    if(kind!="key") {
                        frames(-13);answer();Next(queue)();
                        Check(seen.SequenceEqual(new[]{"ready 1"}) && queue.Count==0,"Command boundary escaped "+kind);
                    }
                    input.Cancel();
                }
                Check(SpinWait.SpinUntil(()=>input.CaptureReleased,5000) && !listener.Pending() && queue.Count==0,
                    "Command feedback triggered additional work");
            }
        } finally { listener.Stop(); }
        Console.WriteLine("PASS command levels, expiry, acoustic boundaries, stale callbacks and dedicated capture isolation");
    }

    // Dictation closes the microphone before a slow decoder returns.
    static void OnePhraseCheck()
    {
        var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        try {
            var loud=Enumerable.Repeat((byte)60,1600).ToArray();
            using(var closed=new ManualResetEvent(false))
            using(var queue=new BlockingCollection<Action>())
            using(var source=new CancellationTokenSource())
            using(var input=new VoiceInput((send,stop,live)=>{
                for(int i=0;i<20;i++)send(loud);
                for(int i=0;i<13;i++)send(new byte[1600]);
                if(stop())closed.Set();
                // Simulate cached hardware buffers arriving after waveInReset.
                for(int i=0;i<20;i++)send(loud);
                for(int i=0;i<13;i++)send(new byte[1600]);
            }) { Language="zh-CN",Endpoint="http://"+server.LocalEndpoint,Post=queue.Add }) {
                var events=new List<string>();
                int revoked=0;
                input.RevokeInput=id=>()=>Interlocked.Increment(ref revoked);
                input.PhraseStarted+=id=>events.Add("start "+id);
                input.PhraseReady+=(id,text)=>events.Add("final "+id+" "+text);
                input.DictationCaptured+=()=>events.Add("captured");
                input.Stopped+=()=>events.Add("stopped");
                input.StartDictation(source.Token);
                Check(closed.WaitOne(5000),"Still recording while the final decoder is blocked");
                Next(queue)();Next(queue)();
                Check(events.SequenceEqual(new[]{"start 1","captured"}) && revoked==0 && input.OnsetVersion==1,
                    "Unexpected capture or revocation before dictation");
                Reply(server,false,"zh-CN","点击保存");
                Next(queue)();Next(queue)();
                Check(events.SequenceEqual(new[]{"start 1","captured","final 1 点击保存","stopped"}) &&
                    !server.Pending() && queue.Count==0,"A second utterance leaked into an approved phrase");
            }
            using(var ready=new ManualResetEvent(false))
            using(var closed=new ManualResetEvent(false))
            using(var source=new CancellationTokenSource())
            using(var input=new VoiceInput((send,stop,live)=>{
                ready.Set();
                while(!stop())Thread.Sleep(10);
                closed.Set();
            }) { Language="zh-CN",Endpoint="http://"+server.LocalEndpoint,Post=_=>{} }) {
                input.StartDictation(source.Token);
                Check(ready.WaitOne(5000),"Missing synthetic source");
                source.Cancel();
                Check(closed.WaitOne(1200) && !server.Pending(),"Capture cancellation depended on the UI thread");
            }
        } finally { server.Stop(); }
    }

    // Deterministic PCM arrival times, with no hardware, timers or recognizer.
    static void OnsetTimestampCheck()
    {
        var sound = Enumerable.Repeat((byte)60, 1600).ToArray();
        var quiet = new byte[sound.Length];
        var starts = new List<long>();
        using (var detector = new SpeechSegments(true, pcm => {}))
        {
            detector.Started += starts.Add;
            long at = Stopwatch.GetTimestamp(), frame = Stopwatch.Frequency / 20;
            detector.AddAt(sound, at + frame);
            detector.AddAt(quiet, at + 2 * frame);
            detector.AddAt(sound, at + 5 * frame);
            Check(starts.Count == 0, "A noise spike or unconfirmed frame announced speech");
            // A marker painted inside the first voiced frame is too late,
            // even if the confirming frame arrives much later.
            long painted = at + 4 * frame + frame / 2;
            detector.AddAt(sound, at + 9 * frame);
            Check(starts.Count == 1 && starts[0] == at + 4 * frame && starts[0] < painted,
                "Speech was timestamped at confirmation or at an old noise spike");
            long boundary = at + 9 * frame;
            for (int i = 0; i < 13; i++) detector.AddAt(quiet, ++boundary);
            detector.AddAt(sound, boundary + 1);
            detector.AddAt(sound, boundary + 2);
            Check(starts.Count == 2 && starts[1] == boundary && starts[1] >= starts[0],
                "Fast synthetic frames backdated speech into the preceding phrase");
        }
    }

    // Delay the first HTTP response until both phrases have been recorded.
    // A blank result still consumes an onset. A trailing phrase has no silence
    // delimiter and is transcribed only when the synthetic capture ends.
    static void PhraseOrderCheck(bool emptyFirst, bool trailing)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var speech = Enumerable.Repeat((byte)60, 1600).ToArray();
            var silence = new byte[1600];
            using (var captured = new ManualResetEvent(false))
            using (var queue = new BlockingCollection<Action>())
            using (var input = new VoiceInput((send, stop, continuous) =>
            {
                for (int phrase = 1; phrase <= 2; phrase++)
                {
                    for (int i = 0; i < 20; i++) send(speech);
                    if (phrase == 1 || !trailing)
                        for (int i = 0; i < 13; i++) send(silence);
                }
                captured.Set();
            }) { Language = "zh-CN", Endpoint = "http://" + listener.LocalEndpoint, Post = queue.Add })
            {
                var events = new List<string>();
                var detected = new List<long>();
                int revoked = 0;
                input.RevokeInput = id => () => Check(Interlocked.Increment(ref revoked)==id,
                    "Input revocation did not identify the matching onset");
                input.PhraseStarted += id => { detected.Add(input.DetectedAt); events.Add("start " + id); };
                input.PhraseMissed += id => events.Add("missed " + id);
                input.PhraseReady += (id, text) => events.Add("ready " + id + " " + text);
                input.Error += text => events.Add("error " + text);
                input.Stopped += () => events.Add("stopped");
                input.Start(true);
                Check(captured.WaitOne(5000), "Capture blocked on an earlier transcription");
                long beforeDelivery = Stopwatch.GetTimestamp();
                Check(input.OnsetVersion == 2 && revoked == 2 && events.Count == 0,
                    "Both onsets must revoke input before the UI or recognizer responds");
                Check(!input.CommandSession(1) && input.CommandSession(2),
                    "A delayed switch request could overtake a newer onset");
                Next(queue)();
                Next(queue)();
                Check(events.SequenceEqual(new[] { "start 1", "start 2" }), "Missing or reordered phrase onsets");
                Check(detected[0] > 0 && detected[0] <= detected[1] && detected[1] <= beforeDelivery,
                    "The dispatcher changed the capture timestamps");
                Reply(listener, false, "zh-CN", emptyFirst ? "" : "点击保存");
                Reply(listener, false, "zh-CN", "高亮标题");
                var expected = new List<string> { "start 1", "start 2" };
                expected.Add(emptyFirst ? "missed 1" : "ready 1 点击保存");
                expected.Add("ready 2 高亮标题");
                expected.Add("stopped");
                while (events.Count < expected.Count) Next(queue)();
                Check(events.SequenceEqual(expected) && queue.Count == 0 && !listener.Pending(),
                    "Wrong phrase association: " + String.Join(", ", events));
            }
        }
        finally { listener.Stop(); }
    }

    // Hold the old device open even after cancellation. A waiting grant must
    // be able to expire without entering capture or waiting for that device.
    static void CaptureHandoffCheck(TcpListener listener)
    {
        int calls=0, captured=0, stopped=0;
        using(var first=new ManualResetEvent(false))
        using(var release=new ManualResetEvent(false))
        using(var next=new ManualResetEvent(false))
        using(var events=new BlockingCollection<Action>())
        using(var expiry=new CancellationTokenSource())
        using(var input=new VoiceInput((send,stop,live)=>{
            if(Interlocked.Increment(ref calls)==1) {
                first.Set();
                release.WaitOne(10000);
            } else next.Set();
        }) { Endpoint="http://"+listener.LocalEndpoint, Post=events.Add }) {
            input.DictationCaptured+=()=>captured++;
            input.Stopped+=()=>stopped++;
            try {
                input.Start(true);
                Check(first.WaitOne(5000),"Missing original microphone source");
                Check(input.CommandSession() && !input.CaptureReleased,"Missing live command capture");
                Check(Task.Run(()=>input.StartDictation(expiry.Token)).Wait(1500),"Restart blocked the caller");
                Check(!input.CommandSession() && !input.CaptureReleased,"Pending dictation allowed a window switch");
                Check(!next.WaitOne(150),"Two captures overlapped during handoff");
                expiry.Cancel();
                Next(events)();
                Check(stopped==1 && captured==0 && calls==1,"Expired grant waited for or reopened the device");
                input.StartDictation(CancellationToken.None);
                Check(!next.WaitOne(150),"Canceling a waiter released the original device");
                release.Set();
                Check(next.WaitOne(5000),"Fresh grant never acquired the released device");
                Next(events)(); Next(events)();
                Check(stopped==2 && captured==1 && calls==2 && !listener.Pending(),
                    "A canceled waiter consumed a future recording");
            } finally { release.Set(); }
        }
    }

    // Keep the UI dispatcher parked through two onsets and a delayed final.
    // Freezing belongs to this capture, not to the normal takeover callback.
    static void ScrollingCheck(TcpListener listener)
    {
        var loud=Enumerable.Repeat((byte)60,1600).ToArray();
        int sessions=0, worker=0, detached=0, revoked=0, stopped=0;
        var frozen=new List<int>();
        var delivered=new List<string>();
        bool wrongThread=false;
        using(var ready=new AutoResetEvent(false))
        using(var closed=new AutoResetEvent(false))
        using(var queue=new BlockingCollection<Action>())
        using(var expiry=new CancellationTokenSource())
        using(var input=new VoiceInput((send,stop,live)=>{
            worker=Thread.CurrentThread.ManagedThreadId;
            if(Interlocked.Increment(ref sessions)==1) {
                for(int i=0;i<20;i++)send(loud);
                for(int i=0;i<13;i++)send(new byte[1600]);
            }
            send(loud); send(loud);
            ready.Set();
            while(!stop())Thread.Sleep(5);
            closed.Set();
        }) { Language="zh-CN", Endpoint="http://"+listener.LocalEndpoint, Post=queue.Add }) {
            Action<int> freeze=id=>{
                wrongThread|=worker!=Thread.CurrentThread.ManagedThreadId;
                frozen.Add(id);
            };
            input.RevokeInput=delegate {
                Interlocked.Increment(ref detached);
                return ()=>Interlocked.Increment(ref revoked);
            };
            input.PhraseStarted+=id=>delivered.Add("start "+id);
            input.PhraseReady+=(id,text)=>delivered.Add("ready "+id);
            input.Stopped+=()=>stopped++;
            input.StartScrolling(CancellationToken.None,freeze);
            Check(ready.WaitOne(5000) && !wrongThread && frozen.SequenceEqual(new[]{1,2}) &&
                input.OnsetVersion==2 && delivered.Count==0 && detached==0 && revoked==0,
                "Scrolling did not freeze on each audio onset before UI delivery");
            Check(!input.CommandSession(),"A scrolling grant could switch windows");
            Reply(listener,false,"zh-CN","向下滚动");
            var old=new[]{Next(queue),Next(queue),Next(queue)};
            input.Cancel();
            Check(closed.WaitOne(1500),"Cancel did not release the scrolling source");
            var oldStop=Next(queue);

            input.Start(true);
            Check(ready.WaitOne(5000) && detached==1 && revoked==1 && frozen.Count==2,
                "Normal speech inherited a scrolling grant");
            foreach(var callback in old)callback();
            oldStop();
            Next(queue)();
            Check(delivered.SequenceEqual(new[]{"start 1"}) && stopped==0,
                "Delayed scrolling callbacks reached ordinary listening");
            input.Cancel();
            Check(closed.WaitOne(1500),"Ordinary source remained open");
            Next(queue)();

            input.StartScrolling(expiry.Token,freeze);
            Check(ready.WaitOne(5000) && !wrongThread && frozen.SequenceEqual(new[]{1,2,1}),
                "Fresh scrolling did not restart at phrase one");
            var delayed=Next(queue);
            expiry.CancelAfter(80);
            Check(closed.WaitOne(1500) && expiry.IsCancellationRequested,
                "A scrolling deadline depended on UI delivery");
            Next(queue)();
            delayed();
            Check(stopped==2 && delivered.Count==1 && input.OnsetVersion==4 &&
                detached==1 && revoked==1 && !listener.Pending(),"Scrolling expiry leaked an event or a request");
            input.Cancel();
        }
    }

    // A microphone can drain one last buffer after cancellation. The old
    // source is no longer current even before its replacement starts capture.
    static void OnsetRaceCheck(TcpListener listener, bool cancelFirst)
    {
        var speech = Enumerable.Repeat((byte)60, 1600).ToArray();
        int captures = 0, detached = 0, cancelled = 0, stopped = 0;
        using (var ready = new AutoResetEvent(false))
        using (var oldFrame = new ManualResetEvent(false))
        using (var newFrame = new ManualResetEvent(false))
        using (var drained = new AutoResetEvent(false))
        using (var cancelling = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var queue = new BlockingCollection<Action>())
        using (var input = new VoiceInput((send, stop, continuous) =>
        {
            bool old = Interlocked.Increment(ref captures) == 1;
            send(speech);
            ready.Set();
            if ((old ? oldFrame : newFrame).WaitOne(15000)) send(speech);
            drained.Set();
        }) { Endpoint = "http://" + listener.LocalEndpoint, Post = queue.Add })
        {
            input.Stopped += () => stopped++;
            input.RevokeInput = delegate {
                Interlocked.Increment(ref detached);
                return delegate {
                    Interlocked.Increment(ref cancelled);
                    cancelling.Set();
                    release.WaitOne(10000);
                };
            };
            try
            {
                input.Start(true);
                Check(ready.WaitOne(5000), "Missing first capture");
                if (cancelFirst) input.Cancel();
                input.Start(true);
                Check(!ready.WaitOne(100), "Replacement captured before the old device drained");
                oldFrame.Set();
                Check(drained.WaitOne(5000) && input.OnsetVersion == 0 && detached == 0 && cancelled == 0,
                    "A late frame from the replaced source revoked the new session");
                Check(ready.WaitOne(5000), "Missing replacement capture");
                newFrame.Set();
                Check(cancelling.WaitOne(5000) && input.OnsetVersion == 1 && detached == 1 && cancelled == 1,
                    "Current speech did not revoke input without UI callbacks");
                // The detached cancellation is still blocked. Cancel must be
                // able to acquire the session lock and post Stopped anyway.
                Check(Task.Run(() => input.Cancel()).Wait(3000) && stopped == 0,
                    "Cancellation held the session lock or waited for UI delivery");
                release.Set();
                Check(drained.WaitOne(5000), "Capture remained blocked after cancellation");
                while (queue.Count > 0) Next(queue)();
                Check(stopped == 1 && input.OnsetVersion == 1 && !listener.Pending(),
                    "Late capture changed the new session or sent audio");
            }
            finally { release.Set(); oldFrame.Set(); newFrame.Set(); }
        }
    }

    // Hold callbacks until after the user has stopped and restarted listening.
    // The fake device and loopback service also work without a Windows recognizer.
    static void RestartCheck()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            CaptureHandoffCheck(listener);
            Console.WriteLine("PASS serialized microphone handoff, cancellation while waiting and fresh dictation");
            ScrollingCheck(listener);
            Console.WriteLine("PASS audio-thread scroll freeze, delayed UI, ordinary takeover and scrolling deadline");
            OnsetRaceCheck(listener, false);
            OnsetRaceCheck(listener, true);
            var speech = Enumerable.Repeat((byte)60, 1600).ToArray();
            var silence = new byte[1600];
            using (var queue = new BlockingCollection<Action>())
            using (var input = new VoiceInput((send, stop, continuous) =>
            {
                for (int i = 0; i < 20; i++) send(speech);
                if (!continuous) return;
                for (int i = 0; i < 13; i++) send(silence);
                while (!stop()) Thread.Sleep(5);
            }) { Language = "zh-CN", Endpoint = "http://" + listener.LocalEndpoint, Post = queue.Add })
            {
                var events = new List<string>();
                int revocations = 0;
                input.RevokeInput = delegate { Interlocked.Increment(ref revocations); return null; };
                input.Error += text => events.Add("Error: " + text);
                input.PhraseStarted += id => events.Add("start " + id);
                input.PhraseReady += (id, text) => events.Add("ready " + id + " " + text);
                input.Partial += text => events.Add("Unexpected preview: " + text);
                input.Final += events.Add;
                input.Stopped += () => events.Add("Stopped");
                input.Start(true);
                Reply(listener, false);
                var cancelledOnset = Next(queue);
                var cancelledFinal = Next(queue);
                Check(input.CommandSession(1), "Missing queued command");
                input.Cancel();
                Check(!input.CommandSession(), "Cancelled command could switch windows");
                cancelledOnset();
                cancelledFinal();
                Next(queue)();
                Check(events.SequenceEqual(new[] { "Stopped" }), "Cancelled phrase delivered while idle");
                events.Clear();

                input.Start(true);
                for (int i = 0; i < 20; i++)
                {
                    Reply(listener, false);
                    var oldOnset = Next(queue);
                    var oldFinal = Next(queue);
                    // Both Start by itself and an explicit Cancel then Start
                    // must revoke the previous session's queued callbacks.
                    Action oldStop = null;
                    if (i % 2 == 0)
                    {
                        input.Cancel();
                        oldStop = Next(queue);
                    }
                    input.Start(i < 19);
                    oldOnset();
                    oldFinal();
                    if (oldStop != null) oldStop();
                    Check(events.Count == 0, "Previous recording leaked after restart " + (i + 1));
                }
                // Cancellation must revoke queued results even after capture ended.
                Reply(listener, false);
                var final = Next(queue);
                var stopped = Next(queue);
                input.Cancel();
                final();
                stopped();
                Check(events.Count == 0, "Cancelled completed recording leaked a queued event");
                Check(input.OnsetVersion == 21 && revocations == 21,
                    "Restart reset the version or push-to-talk revoked input");

                input.Start(true);
                Reply(listener, false, "zh-CN", "高亮标题");
                Next(queue)();
                Next(queue)();
                input.Finish();
                Next(queue)();
                Check(events.SequenceEqual(new[] { "start 1", "ready 1 高亮标题", "高亮标题", "Stopped" }),
                    "New recording did not restart at phrase 1");
                events.Clear();

                input.Start(false);
                Reply(listener, false);
                final = Next(queue);
                stopped = Next(queue);
                final();
                stopped();
                Check(events.SequenceEqual(new[] { "ready 0 确认测试", "确认测试", "Stopped" }),
                    "Lost or duplicated current transcript");
                Check(input.OnsetVersion == 22 && revocations == 22,
                    "A held recording or late callback advanced the continuous onset version");
                Console.WriteLine("PASS immediate speech revocation, stale buffers and nonblocking cancellation");
                Console.WriteLine("PASS 20 voice restarts and delayed final delivery");
            }
        }
        finally { listener.Stop(); }
    }

    static void MissingRecognizerCheck()
    {
        string locale = VoiceInput.Languages().Contains("en-US") ? "zz-ZZ" : "en-US";
        using (var queue = new BlockingCollection<Action>())
        using (var input = new VoiceInput((send, stop, live) => { throw new Exception("Unexpected capture"); })
            { Language = locale, Post = queue.Add })
        {
            string error = "";
            input.Error += text => error = text;
            input.Start(false);
            Next(queue)();
            Check(error.Contains(locale) && error.Contains("语音包") && error.Contains("speech pack") &&
                error.Contains("Whisper"), "Missing recognizer guidance: " + error);
            Console.WriteLine("PASS missing recognizer guidance · " + locale);
        }
    }

    static void ScrollCadenceCheck()
    {
        const int frame=1600, padding=6*frame;
        var sound=Enumerable.Repeat((byte)60,frame).ToArray();
        foreach(bool shared in new[]{false,true}) {
            var snapshots=new List<int>();
            byte[] final=null;
            using(var detector=new SpeechSegments(true,a=>final=a,a=>{
                int count=(a.Length-padding)/frame;
                if(count<=52) {
                    Check(a[(count-1)*frame]==count && a.Skip(count*frame).All(b=>b==0),
                        "A preview reused old audio or changed its quiet tail");
                    snapshots.Add(count);
                }
            },null,true,true,shareDecoder:shared,shortFrames:shared)) {
                for(int i=1;i<=52;i++) { sound[0]=(byte)i; detector.Add(sound); }
                Check(snapshots.SequenceEqual(shared?new[]{10,12,14,16,18,20,23,24,27,28,34,40,46,52}:
                    new[]{10,12,14,15,16,17,18,20,22,25,28,31,34,37,40,44,48,52}),"Scroll preview timing changed");
                for(int i=0;i<13;i++)detector.Add(new byte[frame]);
                Check(final!=null && final.Length==65*frame && final[51*frame]==52 &&
                    final.Skip(52*frame).All(b=>b==0),"Scroll previews changed the final PCM");
                snapshots.Clear();
                for(int i=1;i<=28;i++) { sound[0]=(byte)i; detector.Add(sound); }
                Check(snapshots.SequenceEqual(shared?new[]{10,13,16,19,22,28}:new[]{10,13,16,19,22,25,28}),
                    "Opening scroll samples repeated on a later phrase");
            }
            snapshots.Clear();
            using(var detector=new SpeechSegments(true,a=>{},a=>snapshots.Add((a.Length-padding)/frame),
                null,true,true,shareDecoder:shared)) {
                for(int i=0;i<10;i++)detector.Add(sound);
                detector.Add(new byte[frame]);
                Check(snapshots.SequenceEqual(new[]{10}),"One quiet frame duplicated a scroll hint");
                detector.Add(new byte[frame]);
                Check(snapshots.SequenceEqual(new[]{10,12}),"Missing a fresh quiet scroll sample");
                detector.Add(sound);
                detector.Add(sound);
                detector.Add(new byte[frame]);
                Check(snapshots.SequenceEqual(new[]{10,12,14}),"Silence repeated a dense opening vote");
                detector.Add(new byte[frame]);
                Check(snapshots.Last()==16,"Two fresh quiet frames failed to close the opening sample");
            }
            snapshots.Clear();
            using(var detector=new SpeechSegments(true,a=>{},a=>snapshots.Add((a.Length-padding)/frame),
                null,false,true,shareDecoder:shared,shortFrames:true)) {
                for(int i=0;i<46;i++)detector.Add(sound);
                Check(snapshots.SequenceEqual(new[]{14,30,46}),"Extra opening samples on a non-local decoder");
            }
        }
        ShortScrollCadenceCheck();
    }

    static void ShortScrollCadenceCheck()
    {
        const int frame=800, voicedEnd=93, quietFrames=26;
        var opening=new[]{400,500,575,675,700,775,875,900,975,1075,1225,1375,1525,1675,1825,1975,2125,2325};
        var nativeOpening=new[]{400,500,575,625,675,700,775,825,875,900,975,1075,1225,1375,1525,1675,1825,1975,2125};
        var later=new[]{500,650,800,950,1100,1250,1400,1550,1700,1850,2000,2200};
        var sharedLater=new[]{500,650,800,950,1100,1400,1700,2000,2300};
        foreach(bool native in new[]{false,true})
        foreach(short edge in new short[]{10,-10,11,-11}) {
            // Eight quiet blocks plus four loud blocks fill the 300 ms
            // onset buffer. A soft consonant at the very end of the first
            // 150 ms must protect the whole lead, even at negative polarity.
            var blocks=Enumerable.Range(0,voicedEnd+quietFrames).Select(i=>
                i<8 || i>=voicedEnd?new byte[frame]:Enumerable.Repeat((byte)(i+1),frame).ToArray()).ToArray();
            BitConverter.GetBytes(edge).CopyTo(blocks[5],frame-2);
            BitConverter.GetBytes((short)120).CopyTo(blocks[6],0);
            var raw=blocks.SelectMany(a=>a).ToArray();
            int position=0,starts=0,phrase=0,finals=0;
            var samples=new List<int>();
            var progress=new List<int>();
            SpeechSegments detector=null;
            using(detector=new SpeechSegments(true,a=>{
                Check(position==blocks.Length && a.SequenceEqual(raw),"Short scroll changed the final PCM or cutoff");
                finals++;
            },a=>{
                bool burst=phrase==0 && position<=40;
                int skip=burst && Math.Abs((int)edge)<=10?4*frame:0;
                int size=position*frame-skip;
                Check(a.Length==size+(burst?14:12)*frame && a.Take(size).SequenceEqual(raw.Skip(skip).Take(size)) &&
                    a.Skip(size).All(b=>b==0),"Short scroll clipped a consonant or changed the preview padding");
                Check(detector.LastVoiced==Math.Min(position,voicedEnd)*frame,
                    "Voiced progress included trimming, padding or trailing silence");
                progress.Add(detector.LastVoiced);
                if(position<=voicedEnd)samples.Add(position*25);
            },()=>starts++,fastPreview:true,scrollControl:true,shortFrames:true,shareDecoder:native,nativeScroll:native)) {
                for(phrase=0;phrase<2;phrase++) {
                    samples.Clear();progress.Clear();
                    // This 75 ms spike must neither start a phrase nor survive
                    // in the fixed-size onset buffer of the actual utterance.
                    for(int i=0;i<3;i++)detector.Add(blocks[8]);
                    Check(starts==phrase,"Short scroll accepted a noise spike");
                    for(position=1;position<=blocks.Length;position++) {
                        detector.Add(blocks[position-1]);
                        Check(starts==phrase+(position>=12?1:0),"Expected 100 ms of speech before onset");
                        Check(finals==phrase+(position==blocks.Length?1:0),"Expected 650 ms of silence before final");
                    }
                    var expected=phrase==0?(native?nativeOpening:opening):(native?sharedLater:later);
                    Check(samples.SequenceEqual(expected),"Short scroll cadence or reset changed "+native+" / "+phrase+" / "+string.Join(",",samples));
                    Check(detector.LastVoiced==0,"Voiced progress survived a completed phrase");
                    // The shared decoder's last regular preview precedes the final
                    // 200 ms of speech. Tail silence cannot add voiced progress.
                    if(phrase==0)Check(progress.Count==samples.Count+1 && progress.Last()==voicedEnd*frame &&
                        progress.Last()-progress[samples.Count-1]==(native?8:0)*frame,
                        "A quiet-tail preview supplied a new direction vote");
                }
            }
        }
        // A 75 ms spike followed by silence must not freeze motion. A
        // softer syllable inside two voiced 50 ms pairs must still do so,
        // even on the next phrase. Neither path can invent a direction vote.
        var soft=Enumerable.Repeat(BitConverter.GetBytes((short)120),400).SelectMany(b=>b).ToArray();
        var strong=Enumerable.Repeat(BitConverter.GetBytes((short)250),400).SelectMany(b=>b).ToArray();
        var silence=new byte[frame];
        int onsets=0,ends=0;
        using(var uneven=new SpeechSegments(true,a=>ends++,null,()=>onsets++,
            fastPreview:true,scrollControl:true,shortFrames:true,shareDecoder:true,nativeScroll:true)) {
            foreach(int i in new[]{0,1,2}) {
                for(int j=0;j<3;j++)uneven.Add(strong);
                for(int j=0;j<12;j++)uneven.Add(silence);
                Check(onsets==i && uneven.LastVoiced==0,"A short pulse triggered a native scroll command");
                uneven.Add(strong);
                uneven.Add(i==0?strong:soft);
                uneven.Add(strong);
                Check(onsets==i,"Native scroll started before 100 ms");
                if(i!=2) {
                    uneven.Add(soft);
                    Check(onsets==i && uneven.LastVoiced==0,"A soft tail supplied voiced progress");
                }
                uneven.Add(strong);
                Check(onsets==i+1 && uneven.LastVoiced==12*frame,"An uneven spoken interruption was ignored");
                for(int j=0;j<26;j++)uneven.Add(silence);
                Check(ends==i+1 && uneven.LastVoiced==0,"An uneven scroll phrase did not close");
            }
        }
        // A non-scrolling client must keep its ordinary 50 ms source and padding.
        int started=0,bytes=0;
        using(var regular=new SpeechSegments(true,a=>{},a=>bytes=a.Length,()=>started++,
            fastPreview:true,shortFrames:true)) {
            for(int i=1;i<=10;i++) {
                regular.Add(Enumerable.Repeat((byte)60,1600).ToArray());
                Check(started==(i<2?0:1) && bytes==(i<10?0:16*1600),"Short frames escaped the scrolling route");
            }
        }
    }

    static void DictationPrefixCheck()
    {
        const int frame=1600, padding=6*frame;
        var frames=Enumerable.Range(1,260).Select(i=>Enumerable.Repeat((byte)(1+i%100),frame).ToArray()).ToArray();
        var quiet=new byte[frame];
        foreach(int route in new[]{0,1,2}) {
            bool shared=route!=1, nativeEnglish=route==2;
            var lengths=new List<int>();
            var queue=new WhisperQueue(!shared);
            byte[] final=null;
            using(var detector=new SpeechSegments(true,a=>{final=a;queue.Final(a);},a=>{
                int count=(a.Length-padding)/frame;
                Check(count>0 && count<=240 && a.Length==count*frame+padding &&
                    a[0]==frames[0][0] && a[count*frame-1]==frames[count-1][0] &&
                    a.Skip(count*frame).All(b=>b==0),"Truncated or unbounded dictation preview");
                lengths.Add(count);
                queue.Preview(a);
            },null,true,independentDictation:!shared,shareDecoder:shared,fullDictation:true,
                nativeEnglishDictation:nativeEnglish)) {
                foreach(var pcm in frames)detector.Add(pcm);
                Check(lengths.Where(n=>n>120).SequenceEqual(nativeEnglish?
                    new[]{124,139,154,169,184,199,214,229}:shared?new[]{124,144,164,184,204,224}:
                    new[]{126,138,150,162,174,186,198,210,222,234}),"Extended dictation exceeded its decoder budget");
                for(int i=0;i<13;i++)detector.Add(quiet);
                queue.End();
                int? preview;
                Check(final!=null && final.Length==273*frame && final.Take(260*frame).SequenceEqual(frames.SelectMany(a=>a)) &&
                    final.Skip(260*frame).All(b=>b==0),"The preview cap changed or shortened final dictation");
                Check(queue.Take(CancellationToken.None,out preview)==final && !preview.HasValue &&
                    queue.Take(CancellationToken.None,out preview)==null,"A pending draft displaced final dictation");
            }
            // If the phrase goes quiet just before the first long preview,
            // leave the decoder available for the full recording.
            int longest=0;
            using(var detector=new SpeechSegments(true,a=>{},a=>longest=Math.Max(longest,a.Length),
                null,true,independentDictation:!shared,shareDecoder:shared,fullDictation:true,
                nativeEnglishDictation:nativeEnglish)) {
                foreach(var pcm in frames.Take(shared?123:125))detector.Add(pcm);
                for(int i=0;i<13;i++)detector.Add(quiet);
                Check(longest>0 && longest<=120*frame+padding,"Silence started a long preview");
            }
        }
        foreach(int mode in new[]{0,1,2}) {
            // Default fast decoder, non-local decoder, and scrolling must
            // keep their rolling six-second window even on very long input.
            int hints=0;
            using(var detector=new SpeechSegments(true,a=>{},a=>{
                Check(a.Length<=120*frame+padding,"A rolling preview exposed extra audio");
                if(a.Length==120*frame+padding && a[0]!=frames[0][0])hints++;
            },null,mode!=1,scrollControl:mode==2,fullDictation:mode!=0)) {
                foreach(var pcm in frames)detector.Add(pcm);
                Check(hints>0,"A normal rolling preview stopped following new audio");
            }
        }
    }

    static void WhisperQueueCheck()
    {
        var queue = new WhisperQueue();
        byte[] a = { 1 }, b = { 2 }, c = { 3 };
        Check(!queue.HasMatchingFinal(a),"An empty queue confirmed a prediction");
        queue.Preview(a);
        queue.Preview(b);
        int? id;
        Check(queue.Take(CancellationToken.None, out id) == b && id.HasValue, "Stale preview retained");
        queue.Preview(a);
        queue.Final(b);
        Check(!queue.Current(id.Value), "Final did not revoke preview");
        queue.Final(c);
        queue.Final(a);
        Check(queue.HasMatchingFinal(new byte[]{2}) && !queue.HasMatchingFinal(a) && !queue.HasMatchingFinal(c) &&
            !queue.HasMatchingFinal(new byte[]{2,0}),"A later or longer recording justified a stale prediction");
        Rejected(() => queue.Final(a));
        queue.Preview(c);
        foreach (var expected in new[] { b, c, a })
            Check(queue.Take(CancellationToken.None, out id) == expected && !id.HasValue, "Final order changed");
        queue.End();
        Check(queue.Take(CancellationToken.None, out id) == null, "Preview survived end of capture");

        int snapshots = 0, bytes = 0, starts = 0;
        var block = Enumerable.Repeat((byte)60, 1600).ToArray();
        using (var detector = new SpeechSegments(true, pcm => bytes = pcm.Length, pcm => {
            Check(pcm.Length <= 201600, "Unbounded Whisper preview");
            snapshots++;
        }, () => starts++))
        {
            detector.Add(block);
            Check(starts==0,"Single noise spike signaled takeover");
            detector.Add(block);
            Check(starts==1 && snapshots==0 && bytes==0,"Onset must precede inference");
            for (int i = 2; i < 180; i++) detector.Add(block);
            for (int i = 0; i < 13; i++) detector.Add(new byte[1600]);
            Check(snapshots == 11 && bytes == 193 * 1600, "Preview cadence or original final audio changed");
            Check(starts==1,"Duplicate onset during a phrase");
            detector.Add(block);detector.Add(block);
            Check(starts==2,"No onset for the next phrase");
        }
        snapshots=bytes=0;
        using(var detector=new SpeechSegments(true,pcm=>bytes=pcm.Length,pcm=>snapshots++,null,true)) {
            for(int i=0;i<10;i++)detector.Add(block);
            Check(snapshots==1 && bytes==0,"Fast local preview should start at 500 ms.");
            for(int i=0;i<3;i++)detector.Add(block);
            detector.Add(new byte[1600]);
            Check(snapshots==2 && bytes==0,"First quiet frame did not trigger a preview.");
            detector.Add(new byte[1600]);
            Check(snapshots==2 && bytes==0,"Short pause should only preview.");
            for(int i=0;i<11;i++)detector.Add(new byte[1600]);
            Check(snapshots==2 && bytes==26*1600,"Fast preview changed the final segment.");
        }
        snapshots=0;
        using(var detector=new SpeechSegments(true,pcm=>{},pcm=>snapshots++,null,true)) {
            for(int i=0;i<11;i++)detector.Add(block);
            detector.Add(new byte[1600]);
            Check(snapshots==1,"Preview ignored the minimum interval.");
            detector.Add(new byte[1600]);
            Check(snapshots==2,"Lost the second quiet frame when the first was too early.");
        }
        var early=new List<int>();
        using(var detector=new SpeechSegments(true,pcm=>bytes=pcm.Length,pcm=>early.Add(pcm.Length),null,
            true,false,true)) {
            for(int i=0;i<18;i++)detector.Add(block);
            Check(early.SequenceEqual(new[]{14*1600,18*1600,24*1600}),
                "Dedicated dictation previews must be at 400, 600 and 900 ms with 300 ms of padding.");
            for(int i=0;i<13;i++)detector.Add(new byte[1600]);
            Check(early.Count==3 && bytes==31*1600,"Preview timing changed the final phrase.");
        }
        foreach (bool fast in new[] { false, true }) {
            int frames = 0, onset = 0, first = 0, length = 0;
            using (var detector = new SpeechSegments(true, pcm => {}, pcm => {
                if (first == 0) { first = frames; length = pcm.Length; }
            }, () => onset = frames, fast)) {
                for (int i = 0; i < 8; i++) detector.Add(new byte[1600]);
                for (frames = 1; frames <= 10; frames++) detector.Add(block);
                Check(onset == 2 && first == (fast ? 6 : 10) && length == (fast ? 25600 : 32000),
                    "Unexpected first preview time or decoder padding after silent pre-roll");
            }
        }
    }

    // A single recognition client serves both phrases. The first hypothesis is
    // withheld until the second onset, while final 1 is still waiting for HTTP.
    static void TaggedPreviewCheck()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try {
            using (var resume = new AutoResetEvent(false))
            using (var events = new BlockingCollection<Action>())
            using (var input = new VoiceInput((send, stop, live) => {
                var sound = Enumerable.Repeat((byte)60, 1600).ToArray();
                for (int phrase = 0; phrase < 2; phrase++) {
                    for (int i = 0; i < 14; i++) send(sound);
                    Check(resume.WaitOne(5000), "Tagged preview fixture stalled");
                    for (int i = 0; i < 13; i++) send(new byte[1600]);
                }
                while (!stop()) Thread.Sleep(5);
            }) { Language = "en-US", Endpoint = "http://" + listener.LocalEndpoint, Post = events.Add,
                WhisperPartials = true }) {
                var seen = new List<string>();
                input.PhraseStarted += id => seen.Add("start " + id);
                input.PhrasePartial += (id, text) => seen.Add("draft " + id + " " + text);
                input.PhraseMissed += id => seen.Add("missed " + id);
                input.PhraseReady += (id, text) => seen.Add("ready " + id + " " + text);
                input.Stopped += () => seen.Add("stopped");
                input.Error += text => seen.Add("error " + text);
                input.Start(true);
                Next(events)();
                Reply(listener, false, "en-US", "Old");
                var stale = Next(events);
                resume.Set();
                Next(events)();
                stale();
                Check(seen.SequenceEqual(new[] { "start 1", "start 2" }), "A draft escaped into a new phrase");
                Reply(listener, false, "en-US", "");
                Next(events)();
                Reply(listener, false, "en-US", "New");
                Next(events)();
                resume.Set();
                Reply(listener, false, "en-US", "New value");
                Next(events)();
                input.Finish();
                Next(events)();
                Check(seen.SequenceEqual(new[] { "start 1", "start 2", "missed 1", "draft 2 New", "ready 2 New value", "stopped" })
                    && events.Count == 0 && !listener.Pending(), "A missed final displaced the next tagged draft");
            }
        } finally { listener.Stop(); }
    }

    // Keep real PCM detection and HTTP callbacks running while the dispatcher
    // holds messages from the previously selected window.
    static void RetireCommandsCheck()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try {
            int captures=0;
            using(var frames=new BlockingCollection<int>())
            using(var queue=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,live)=>{
                var speech=Enumerable.Repeat((byte)60,1600).ToArray();
                var silence=new byte[1600];
                Interlocked.Increment(ref captures);
                while(!stop()) {
                    int count;
                    if(frames.TryTake(out count,10))
                        for(int i=0;i<Math.Abs(count);i++)send(count>0?speech:silence);
                }
            }) { Language="en-US",Endpoint="http://"+listener.LocalEndpoint,Post=queue.Add,WhisperPartials=true }) {
                var seen=new List<string>();
                int starts=0,drafts=0;
                input.SpeechStarted+=()=>starts++;
                input.Partial+=text=>drafts++;
                input.PhraseStarted+=id=>seen.Add("start "+id);
                input.PhrasePartial+=(id,text)=>seen.Add("draft "+id+" "+text);
                input.PhraseMissed+=id=>seen.Add("miss "+id);
                input.PhraseReady+=(id,text)=>{
                    if(text=="Switch back")
                        seen.Add((input.RetireCommands(input.OnsetVersion,id)?"accepted ":"denied ")+id);
                    else seen.Add("ready "+id+" "+text);
                };
                input.Final+=text=>seen.Add("final "+text);
                input.Error+=text=>seen.Add("error "+text);
                input.Stopped+=()=>seen.Add("stop");
                Func<Action> begin=()=>{ frames.Add(14);return Next(queue); };
                Func<string,Action> answer=text=>{ Reply(listener,false,"en-US",text);return Next(queue); };
                Func<string,Action> finish=text=>{ frames.Add(-13);return answer(text); };

                Check(!input.RetireCommands(0),"Idle input accepted a window change");
                input.Start(true);
                Check(input.RetireCommands(input.OnsetVersion) && !input.RetireCommands(input.OnsetVersion,1),
                    "A typed switch before speech required a phrase or retired a future ID");
                var start=begin();
                var draft=answer("Old");
                int sound=input.OnsetVersion;
                Check(input.CommandSession(1) && input.RetireCommands(sound) && input.CommandSession() &&
                    !input.CommandSession(1) && !input.RetireCommands(sound,1),"Typed switch left phrase 1 eligible");
                start();draft();
                Check(seen.Count==0 && starts==0 && drafts==0,"An open retired segment still delivered its onset or partial");
                // The old final only reaches the decoder after the switch.
                frames.Add(-13); Reply(listener,false,"en-US","Old final");
                frames.Add(14); Reply(listener,false,"en-US","Fresh");
                while(!seen.Contains("draft 2 Fresh"))Next(queue)();
                Check(seen.SequenceEqual(new[]{"start 2","draft 2 Fresh"}) && input.CommandSession(2),
                    "A retired final escaped or the next phrase lost its original ID");

                // The switch request is already in the UI queue when phrase 3 starts.
                sound=input.OnsetVersion;
                var late=finish("Switch back");
                start=begin();
                Check(!input.RetireCommands(sound) && !input.RetireCommands(sound,2) && input.CommandSession(3),
                    "A stale sound version retired a newer onset");
                late();
                Check(seen.Skip(2).SequenceEqual(new[]{"denied 2","final Switch back"}) && input.CommandSession(3),
                    "An old final overtook the current phrase");
                seen.Clear();

                // A typed switch retires the whole detected prefix, including
                // an undelivered rejection and a successful queued transcript.
                draft=answer("Pending");
                var missed=finish("");
                var start4=begin();
                var draft4=answer("Other");
                var ready4=finish("Other final");
                Check(input.CommandSession(4) && input.RetireCommands(input.OnsetVersion) &&
                    !input.CommandSession(4),"Typed switch did not retire the latest phrase");
                start();draft();missed();start4();draft4();ready4();
                Check(seen.Count==0 && starts==1 && drafts==1,"Queued onset, draft, miss or final crossed the switch");

                begin()();answer("Switch")();finish("Switch back")();
                Check(seen.SequenceEqual(new[]{"start 5","draft 5 Switch","accepted 5"}) &&
                    !input.CommandSession(5) && !input.RetireCommands(input.OnsetVersion,5),
                    "Retirement inside PhraseReady allowed a second Final or repeated approval");
                seen.Clear();
                begin()();answer("Next")();finish("Next window")();
                Check(seen.SequenceEqual(new[]{"start 6","draft 6 Next","ready 6 Next window","final Next window"}) &&
                    captures==1 && !input.CaptureReleased,"A successful switch interrupted capture or blocked later commands");
                seen.Clear();

                start=begin();draft=answer("Canceled");
                sound=input.OnsetVersion;
                input.Cancel();
                var stopped=Next(queue);
                Check(!input.RetireCommands(sound) && SpinWait.SpinUntil(()=>input.CaptureReleased,5000),
                    "Canceled capture remained eligible");
                input.Start(true);
                begin()();answer("Again")();
                start();draft();stopped();
                Check(input.CommandSession(1) && !input.RetireCommands(sound,1) && input.OnsetVersion>sound &&
                    seen.SequenceEqual(new[]{"start 1","draft 1 Again"}),"Restart inherited a retired ID or old callbacks");
                finish("Again")();
                input.Finish();
                Check(!input.RetireCommands(input.OnsetVersion),"Finishing capture accepted a switch");
                Next(queue)();
                Check(seen.Last()=="stop" && captures==2 && !listener.Pending(),"Unexpected capture after restart");
                foreach(Action other in new Action[]{()=>input.Start(false),()=>input.StartDictation(CancellationToken.None),
                    ()=>input.StartScrolling(CancellationToken.None,_=>{})}) {
                    other();
                    Check(!input.RetireCommands(input.OnsetVersion),"Non-command recording accepted a switch");
                    input.Cancel();Next(queue)();
                }
            }
        } finally { listener.Stop(); }
        Console.WriteLine("PASS live command retirement, held callbacks, stale onsets and restart");
    }

    // Both recordings use phrase 1. The previous draft is still queued when
    // the replacement acquires the device and starts its own phrase.
    static void TaggedRestartCheck()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try {
            using (var release = new AutoResetEvent(false))
            using (var drained = new CountdownEvent(2))
            using (var events = new BlockingCollection<Action>())
            using (var input = new VoiceInput((send, stop, live) => {
                var sound = Enumerable.Repeat((byte)60, 1600).ToArray();
                for (int i = 0; i < 14; i++) send(sound);
                release.WaitOne(10000);
                drained.Signal();
            }) { Language = "en-US", Endpoint = "http://" + listener.LocalEndpoint, Post = events.Add,
                WhisperPartials = true }) {
                var seen = new List<string>();
                input.PhrasePartial += (id, text) => seen.Add(id + " " + text);
                try {
                    input.Start(true);
                    Reply(listener, false, "en-US", "Old");
                    var stale = Next(events);
                    input.Start(true);
                    release.Set();
                    Reply(listener, false, "en-US", "Current");
                    var fresh = Next(events);
                    stale();
                    fresh();
                    Check(seen.SequenceEqual(new[] { "1 Current" }), "A prior session delivered a same-ID draft");
                } finally {
                    input.Cancel();
                    release.Set();
                    Check(drained.Wait(5000), "Synthetic recorders did not stop");
                }
            }
        } finally { listener.Stop(); }
    }

    static void WhisperPreviewCheck(bool cancel, bool fail, bool stopInHandler = false)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using (var resume = new AutoResetEvent(false))
            using (var events = new BlockingCollection<Action>())
            using (var input = new VoiceInput((send, stop, continuous) => {
                var block = Enumerable.Repeat((byte)60, 1600).ToArray();
                for (int i = 0; i < 14; i++) send(block);
                Check(resume.WaitOne(5000), "Preview fixture stalled");
                if (stop()) return;
                for (int i = 0; i < 16; i++) send(block);
                if (!fail) Check(resume.WaitOne(5000), "Second preview fixture stalled");
                for (int i = 0; i < 13; i++) send(new byte[1600]);
                while (!stop()) Thread.Sleep(5);
            }) { Language = "zh-CN", Endpoint = "http://" + listener.LocalEndpoint, Post = events.Add, WhisperPartials = true })
            {
                var seen = new List<string>();
                input.Partial += text => seen.Add("preview " + text);
                if (stopInHandler) input.Partial += text => input.Cancel();
                input.PhrasePartial += (id, text) => seen.Add("draft " + id + " " + text);
                input.Final += text => seen.Add("final " + text);
                input.Error += text => seen.Add("error " + text);
                input.Stopped += () => seen.Add("stopped");
                input.Start(true);
                Reply(listener, fail, "zh-CN", "点击保存");
                if (cancel)
                {
                    var late = Next(events);
                    if (!stopInHandler) input.Cancel();
                    late();
                    resume.Set();
                    Next(events)();
                    Check(seen.SequenceEqual(stopInHandler ? new[] { "preview 点击保存", "stopped" } :
                        new[] { "stopped" }), "Cancelled preview delivered");
                    return;
                }
                if (!fail)
                {
                    Next(events)();
                    Check(seen.SequenceEqual(new[] { "preview 点击保存", "draft 1 点击保存" }), "Preview became a command");
                    seen.Clear();
                    resume.Set();
                    Reply(listener, false, "zh-CN", "停止");
                }
                Action delayed = fail ? null : Next(events);
                resume.Set();
                Reply(listener, false, "zh-CN", "改成早会");
                var final = Next(events);
                if (delayed != null) delayed();
                final();
                Check(seen.SequenceEqual(new[] { "final 改成早会" }), "Preview displaced a final or leaked past a boundary");
                input.Finish();
                Next(events)();
                Check(seen.Last() == "stopped" && !listener.Pending(), "Unexpected extra submission");
            }
        }
        finally { listener.Stop(); }
    }

    static void SeparateHints(bool unavailable)
    {
        var hints=new TcpListener(IPAddress.Loopback,0);
        var finals=new TcpListener(IPAddress.Loopback,0);
        hints.Start();finals.Start();
        try {
            using(var sent=new ManualResetEvent(false))
            using(var finish=new ManualResetEvent(false))
            using(var stale=new ManualResetEvent(false))
            using(var events=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,live)=>{
                var sound=Enumerable.Repeat((byte)60,1600).ToArray();
                for(int i=0;i<10;i++)send(sound);
                Check(sent.WaitOne(5000),"First hint was not requested.");
                for(int i=0;i<6;i++)send(sound);
                Check(finish.WaitOne(5000),"Second hint did not start.");
                for(int i=0;i<13;i++)send(new byte[1600]);
                while(!stop())Thread.Sleep(5);
            }){Language="en-US",Post=events.Add,Endpoint="http://"+finals.LocalEndpoint,
                HintEndpoint="http://"+hints.LocalEndpoint,WhisperPartials=true}) {
                var seen=new List<string>();
                input.Partial+=text=>seen.Add("partial "+text);
                input.PhrasePartial+=(id,text)=>seen.Add("draft "+id+" "+text);
                input.Final+=text=>seen.Add("final "+text);
                input.Error+=text=>seen.Add("error "+text);
                input.Stopped+=()=>seen.Add("stopped");
                input.Start(true);
                Reply(hints,unavailable,"en-US","Highlight Notes.","sensevoice");
                if(!unavailable) {
                    Next(events)();
                    Check(seen.SequenceEqual(new[]{"partial Highlight Notes.","draft 1 Highlight Notes."}),"A hint was treated as final.");
                    seen.Clear();
                }
                sent.Set();
                if(unavailable)finish.Set();
                // A late provisional 'stop' must not block, become a command or
                // cancel the following phrase. Keep its socket open until the
                // separate final client has already finished and delivered.
                Task slow=unavailable?null:Task.Run(()=>Reply(hints,false,"en-US","Stop.","sensevoice",()=>{
                    finish.Set();Check(stale.WaitOne(3000),"A slow hint blocked the final.");
                }));
                Reply(finals,false,"en-US","Highlight Title.");
                Next(events)();
                Check(seen.SequenceEqual(new[]{"final Highlight Title."}),"Wrong final client or stale hint.");
                stale.Set();
                if(slow!=null)Check(slow.Wait(3000),"Preview fixture stalled.");
                input.Finish();Next(events)();
                Check(seen.SequenceEqual(new[]{"final Highlight Title.","stopped"}) &&
                    !hints.Pending() && !finals.Pending() && events.Count==0,"Late result or extra transcription.");
            }
        } finally {hints.Stop();finals.Stop();}
    }

    // Keep phrase 1 open until the decoder has consumed a second snapshot.
    // Closing it sooner could discard that snapshot even without suppression.
    static void RecoverCommandHints(bool separate)
    {
        var finals=new TcpListener(IPAddress.Loopback,0);
        var hints=separate?new TcpListener(IPAddress.Loopback,0):finals;
        finals.Start();
        if(separate)hints.Start();
        try {
            string language=separate?"en-US":"zh-CN",model=separate?"whisper-1":"sensevoice";
            using(var sources=new BlockingCollection<Action<byte[]>>())
            using(var skipped=new BlockingCollection<int>())
            using(var events=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,live)=>{
                sources.Add(send);
                while(!stop())Thread.Sleep(5);
            }){ Language=language, Model=model, Endpoint="http://"+finals.LocalEndpoint, WhisperPartials=true,
                LocalDictationPreviews=!separate,
                HintEndpoint=separate?"http://"+hints.LocalEndpoint:null, Post=events.Add }) {
                var seen=new List<string>();
                input.HintSkippedProbe=skipped.Add;
                input.PhrasePartial+=(id,text)=>seen.Add("hint "+id+" "+text);
                input.PhraseReady+=(id,text)=>seen.Add("ready "+id+" "+text);
                input.Final+=text=>seen.Add("final "+text);
                input.Error+=text=>seen.Add("error "+text);
                input.Stopped+=()=>seen.Add("stopped");
                input.Start(true);
                Action<byte[]> feed;
                Check(sources.TryTake(out feed,5000),"Missing command hint source");
                Action<byte,int> frames=(value,count)=>{
                    var block=Enumerable.Repeat(value,1600).ToArray();
                    for(int i=0;i<count;i++)feed(block);
                };
                Func<byte,int,int,byte[]> pcm=(value,count,padding)=>
                    Enumerable.Repeat(value,count*1600).Concat(new byte[padding*1600]).ToArray();

                frames(30,10);
                Reply(hints,true,language,"Rejected","sensevoice",expectedPcm:pcm(30,10,6));
                frames(30,6);
                int phrase;
                Check(skipped.TryTake(out phrase,5000) && phrase==1 && events.Count==0 && !hints.Pending() &&
                    !finals.Pending(),"A failed hint retried, surfaced a result or stopped the decoder");
                frames(0,13);
                Reply(finals,false,language,"First",model,expectedPcm:pcm(30,16,13));
                Next(events)();
                Check(seen.SequenceEqual(new[]{"ready 1 First","final First"}),"Hint failure displaced the first final");

                frames(45,10);
                Reply(hints,false,language,"Draft","sensevoice",expectedPcm:pcm(45,10,6));
                Next(events)();
                Check(seen.Last()=="hint 2 Draft","Next phrase did not resume provisional recognition");
                frames(0,13);
                Reply(finals,false,language,"Second",model,expectedPcm:pcm(45,10,13));
                Next(events)();
                input.Finish();Next(events)();
                Check(seen.SequenceEqual(new[]{"ready 1 First","final First","hint 2 Draft",
                    "ready 2 Second","final Second","stopped"}) && !hints.Pending() && !finals.Pending() &&
                    skipped.Count==0 && events.Count==0,"Recovered hint duplicated or replaced a command");
            }
        } finally { if(separate)hints.Stop();finals.Stop(); }
    }

    static void PrivateVoiceRoute(bool live, bool enabled = true)
    {
        var hints=new TcpListener(IPAddress.Loopback,0);
        var finals=new TcpListener(IPAddress.Loopback,0);
        hints.Start();finals.Start();
        try {
            using(var events=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,continuous)=>{
                var sound=Enumerable.Repeat((byte)60,1600).ToArray();
                for(int i=0;i<21;i++)send(sound);
            }) { Language="en-US",Endpoint="http://"+finals.LocalEndpoint,Key=live&&enabled?"test-only":"",
                WhisperPartials=enabled,HintEndpoint="http://"+hints.LocalEndpoint,Post=events.Add }) {
                var seen=new List<string>();
                input.Partial+=text=>seen.Add("partial");
                input.PhrasePartial+=(id,text)=>seen.Add("draft");
                input.Final+=text=>seen.Add(text);
                input.Stopped+=()=>seen.Add("stopped");
                input.Start(live);
                Reply(finals,false,"en-US","One.");
                Next(events)();Next(events)();
                Check(!hints.Pending() && seen.SequenceEqual(new[]{"One.","stopped"}),
                    "A held or custom-key recording reached a second client.");
            }
        } finally {hints.Stop();finals.Stop();}
    }

    enum EarlyCase { Exact, BrokenQuiet, NoZeroPair, LastByte, Continued, Canceled, NoGrant, Failed,
        Resumed, ResumedLastByte, ResumedCancel }

    // No HTTP server, Windows recognizer or audio device. Reuse an existing
    // synthesized WAV in the full suite, without creating an intermediate file.
    static void PortableSingle(byte[] pcm,string file=null)
    {
        int captures=0,calls=0;
        using(var done=new ManualResetEvent(false))
        using(var input=new VoiceInput((send,stop,live)=>{captures++;send(pcm);}) {
            Model="sensevoice",Language="en-US",WhisperPartials=true,LocalDictationPreviews=true
        }) {
            string result=null,error=null;
            input.PortableTranscribe=(audio,language,token)=>{
                calls++;
                Check(language=="en-US" && token.CanBeCanceled && audio.SequenceEqual(pcm),"Expected only raw PCM");
                return "  Fill Notes with Green.  ";
            };
            input.PhraseReady+=(id,text)=>result=id+" "+text;
            input.Error+=message=>error=message;
            input.Stopped+=()=>done.Set();
            if(file==null)input.Start(false);else input.LoadWave(file);
            Check(done.WaitOne(5000) && error==null && result=="0 Fill Notes with Green." &&
                calls==1 && captures==(file==null?1:0),"Offline single-input route, language or PCM changed");
        }
    }

    static void PortableCommands(bool granted,bool noisy=false,bool conflict=false)
    {
        var pcm=PauseFrames(10,-7,7,-13);
        if(noisy) {
            var random=new Random(731);
            pcm=Enumerable.Range(0,37).SelectMany(i=>AmbientFrame(random,0,i,
                i<10 || (i>=17 && i<24)?3100:0)).ToArray();
        }
        byte[] expected=CommandNoise.ForRecognition(pcm,CancellationToken.None);
        Check(noisy!=object.ReferenceEquals(pcm,expected),"Incorrect portable command noise fixture");
        byte[] left,right;
        Check(SpeechAudio.SplitAtPause(pcm,out left,out right),"Missing offline test pause");
        using(var ui=new BlockingCollection<Action>())
        using(var sources=new BlockingCollection<Action<byte[]>>())
        using(var input=new VoiceInput((send,stop,live)=>{
            sources.Add(send);
            while(!stop())Thread.Sleep(1);
        }) {Model="sensevoice",Language="zh-CN",Post=ui.Add,CheckPause=SpokenCommand.CheckPause,
            WhisperPartials=granted,LocalDictationPreviews=granted}) {
            string full=conflict?"在备注填入green，改成gold。":"在备注填入green改成gold。";
            var seen=new List<string>();
            int halves=0,calls=0;
            input.PortableTranscribe=(audio,language,token)=>{
                calls++;
                Check(language=="zh-CN" && !token.IsCancellationRequested,"Route changed during a phrase");
                if(audio.SequenceEqual(expected))return full;
                if(audio.SequenceEqual(left)) { halves++;return "在备注填入green。"; }
                if(audio.SequenceEqual(right)) { halves++;return conflict?"改成go。":"改成gold。"; }
                return audio.Length==16*1600?"在 备 注":"";
            };
            input.PhraseStarted+=id=>seen.Add("start "+id);
            input.PhrasePartial+=(id,text)=>seen.Add("hint "+id+" "+text);
            input.CommandSegmentClosed+=id=>seen.Add("closed "+id);
            input.PhraseMissed+=id=>seen.Add("miss "+id);
            input.PhraseReady+=(id,text)=>{
                var parts=input.PausedWords;
                seen.Add("ready "+id+" "+text);
                Check(input.UnconfirmedPause==conflict,"Wrong filtered correction status");
                Check(granted && !conflict?parts!=null && parts.First=="在备注填入green。" && parts.Next=="改成gold。":parts==null,
                    "Wrong offline pause evidence");
            };
            input.Error+=message=>seen.Add("error");
            input.Start(true);
            Action<byte[]> send;
            Check(sources.TryTake(out send,5000),"Missing synthetic source");
            input.Language="en-US";
            input.PortableTranscribe=(a,l,t)=>"Wrong generation";
            input.LocalDictationPreviews=input.WhisperPartials=!granted;
            Action<byte[],int,int> feed=(data,start,end)=>{
                for(int pos=start;pos<end;pos+=1600) {
                    var frame=new byte[1600];Buffer.BlockCopy(data,pos,frame,0,1600);send(frame);
                }
            };
            feed(pcm,0,10*1600);
            Next(ui)();
            if(granted)Next(ui)();
            Check(seen.SequenceEqual(granted?new[]{"start 1","hint 1 在备注"}:new[]{"start 1"}),
                "Unauthorized, missing or unpaired offline preview");
            seen.Clear();
            feed(pcm,10*1600,pcm.Length);
            Next(ui)();Next(ui)();
            Check(seen.SequenceEqual(new[]{"closed 1","ready 1 "+full}) && input.PausedWords==null && !input.UnconfirmedPause &&
                halves==(granted?2:0) && (granted || calls==1),"Offline final, grant or snapshot changed");
            seen.Clear();
            var unclear=PauseFrames(4,-13);
            feed(unclear,0,unclear.Length);
            Next(ui)();Next(ui)();Next(ui)();
            Check(seen.SequenceEqual(new[]{"start 2","closed 2","miss 2"}),"Empty offline final displaced a phrase");
            input.Cancel();
            Check(SpinWait.SpinUntil(()=>input.CaptureReleased,5000),"Offline capture did not close");
        }
    }

    enum PortableTail { Exact, LastByte, Cancel, NoGrant, NoPartials, Resumed }

    static void PortablePredecode(string language,PortableTail kind)
    {
        const int frame=1600;
        bool granted=kind!=PortableTail.NoGrant,partials=kind!=PortableTail.NoPartials;
        bool predict=granted && partials,resume=kind==PortableTail.Resumed,cancel=kind==PortableTail.Cancel;
        string label=language+" "+kind;
        // One real, nonzero quiet block before the first sound. Only the
        // authorized English route fills the missing three pre-roll blocks.
        var lead=new byte[language=="en-US" && granted?3*frame:0];
        var opening=PauseFrames(-1,6);
        var first=lead.Concat(opening).Concat(new byte[13*frame]).ToArray();
        var continuation=resume?new byte[4*frame].Concat(PauseFrames(7)).ToArray():new byte[0];
        var captured=opening.Concat(continuation).Concat(new byte[13*frame]).ToArray();
        if(kind==PortableTail.LastByte)captured[captured.Length-1]=1;
        var actual=lead.Concat(captured).ToArray();
        var seen=new List<string>();
        var reads=new ConcurrentQueue<byte[]>();
        int offers=0,predictions=0,errors=0;
        using(var ui=new BlockingCollection<Action>())
        using(var sources=new BlockingCollection<Action<byte[]>>())
        using(var decoded=new AutoResetEvent(false))
        using(var release=new ManualResetEvent(false))
        using(var input=new VoiceInput((send,stop,live)=>{
            Check(live,"Expected a live offline command source");
            sources.Add(send);
            Check(release.WaitOne(20000),"Offline source did not close");
        }) {Language=language,Model="sensevoice",Post=ui.Add,
            WhisperPartials=partials,LocalDictationPreviews=granted}) {
            // Observe the offer synchronously on capture, so an unauthorized
            // guess cannot hide by losing a scheduling race with the final.
            input.QuietOfferProbe=id=>{ if(id!=1)errors++;offers++; };
            input.PredecodeCompletedProbe=()=>{ Interlocked.Increment(ref predictions);decoded.Set(); };
            input.PortableTranscribe=(audio,locale,token)=>{
                if(locale!=language || !token.CanBeCanceled || token.IsCancellationRequested)
                    Interlocked.Increment(ref errors);
                // Only the resumed phrase is long enough for ordinary hints.
                // Neither their length nor their content is a final candidate.
                if(resume && (audio.Length==18*frame || audio.Length==24*frame))return "";
                reads.Enqueue((byte[])audio.Clone());
                return reads.Count==1?"First.":"Replacement.";
            };
            input.PhraseStarted+=id=>seen.Add("start "+id);
            input.PhrasePartial+=(id,text)=>seen.Add("hint "+id);
            input.CommandSegmentClosed+=id=>seen.Add("closed "+id);
            input.PhraseMissed+=id=>seen.Add("miss "+id);
            input.PhraseReady+=(id,text)=>seen.Add("ready "+id+" "+text);
            input.Final+=text=>seen.Add("final "+text);
            input.Error+=message=>seen.Add("error");
            input.Stopped+=()=>seen.Add("stopped");
            try {
                input.Start(true);
                Action<byte[]> send;
                Check(sources.TryTake(out send,5000),"No offline capture "+label);
                int pos=0;
                Action<int> feed=count=>{
                    for(int i=0;i<count;i++,pos+=frame) {
                        var block=new byte[frame];
                        Buffer.BlockCopy(captured,pos,block,0,frame);
                        send(block);
                    }
                };
                feed(7+3);
                Next(ui)();
                Check(seen.SequenceEqual(new[]{"start 1"}) && offers==0 && reads.IsEmpty,
                    "Predicted before 200 ms of quiet "+label);
                feed(1);
                if(predict)Check(decoded.WaitOne(5000) && reads.Count==1 && reads.First().SequenceEqual(first),
                    "Missing or altered first offline prediction "+label);
                if(resume) {
                    feed(7+4);
                    Check(decoded.WaitOne(5000) && reads.Count==2 && reads.Last().SequenceEqual(actual),
                        "No fresh prediction after 350 ms of resumed speech "+label);
                }
                feed(8); // Twelve 50 ms quiet frames; the source is still open.
                int expected=resume?2:predict?1:0;
                Check(offers==expected && predictions==expected && reads.Count==expected && ui.Count==0 &&
                    input.CommandSession(1) && !input.CaptureReleased && pos==captured.Length-frame,
                    "Missing grant, early publication or unexpected offline decode "+label);
                if(cancel)input.Cancel();
                feed(1); // Even the last buffered frame after Cancel must not publish a result.
                if(!cancel) {
                    Next(ui)();Next(ui)();
                    string text=resume || kind==PortableTail.LastByte?"Replacement.":"First.";
                    Check(seen.SequenceEqual(new[]{"start 1","closed 1","ready 1 "+text,"final "+text}),
                        "Changed boundary or wrong offline result "+label+" / "+string.Join(", ",seen));
                }
                seen.Clear();
                release.Set();
                Next(ui)();
                int total=resume || kind==PortableTail.LastByte?2:1;
                Check(SpinWait.SpinUntil(()=>input.CaptureReleased,5000) && seen.SequenceEqual(new[]{"stopped"}) &&
                    ui.Count==0 && errors==0 && predictions==expected && reads.Count==total &&
                    reads.Last().SequenceEqual(actual),"Stale, duplicated or altered offline decode "+label);
            } finally { release.Set(); }
        }
    }

    static void PortableCorrection(bool changed,bool custom,bool drained=false)
    {
        const int frame=1600;
        const string original="在备注填入green。",revision="改成gold。",full="在备注填入green改成gold。";
        var predicted=PauseFrames(10,-5,8).Concat(new byte[13*frame]).ToArray();
        byte[] left,right;
        Check(SpeechAudio.SplitAtPause(predicted,out left,out right),"Missing synthetic correction");
        var captured=(byte[])predicted.Clone();
        if(changed)captured[captured.Length-2]=1;
        int main=0,pieces=0,external=0;
        var seen=new List<string>();
        using(var releaseSource=new ManualResetEvent(false))
        using(var ui=new BlockingCollection<Action>())
        using(var previewed=new ManualResetEvent(false))
        using(var finish=new ManualResetEvent(false))
        using(var input=new VoiceInput((send,stop,live)=>{
            for(int pos=0;pos<captured.Length;pos+=frame) {
                if(pos==captured.Length-frame && !finish.WaitOne(10000))throw new TimeoutException();
                var block=new byte[frame];
                Buffer.BlockCopy(captured,pos,block,0,frame);
                send(block);
            }
            // Exercise both sides of natural capture completion deliberately.
            // The live-only caption must not race the source returning.
            if(!drained && !releaseSource.WaitOne(10000))throw new TimeoutException("Live correction was not consumed.");
        }) {Language="zh-CN",Model="sensevoice",Post=ui.Add,LocalDictationPreviews=true,
            WhisperPartials=true}) {
            input.UseLocalPauseCheck();
            if(custom)input.CheckPause=(text,audio,recognize)=>{
                Interlocked.Increment(ref external);
                return SpokenCommand.CheckPause(text,audio,recognize);
            };
            input.PredecodeCompletedProbe=()=>previewed.Set();
            input.PortableTranscribe=(pcm,locale,token)=>{
                if(pcm.SequenceEqual(predicted)) { main++;return full; }
                if(pcm.SequenceEqual(captured)) { main++;return original; }
                if(pcm.SequenceEqual(left)) { pieces++;return original; }
                if(pcm.SequenceEqual(right)) { pieces++;return revision; }
                return "";
            };
            input.PhraseStarted+=id=>seen.Add("start");
            input.PhrasePartial+=(id,text)=>seen.Add("partial");
            input.CommandSegmentClosed+=id=>seen.Add("closed");
            input.PhraseReady+=(id,text)=>{
                var split=input.PausedWords;
                Check(changed?split==null:split!=null && split.First==original && split.Next==revision,
                    "Wrong correction attached to the real recording");
                seen.Add(text);
            };
            input.Stopped+=()=>seen.Add("stopped");
            try {
                input.Start(true);
                Next(ui)();
                Check(previewed.WaitOne(5000) && main==1 && pieces==(custom?0:2) && external==0 &&
                    seen.SequenceEqual(new[]{"start"}) && ui.Count==0 && input.PausedWords==null,
                    "Private correction escaped before the endpoint");
                finish.Set();
                // Post queues endpoint, final and stop, in that order. After
                // natural completion the queued endpoint must suppress itself,
                // but the final and its split still belong to this recording.
                if(drained)Check(SpinWait.SpinUntil(()=>ui.Count==3,5000),"Missing queued correction callbacks");
                Next(ui)();Next(ui)();
                releaseSource.Set();
                Next(ui)();
                var expected=drained?new[]{"start",changed?original:full,"stopped"}:
                    new[]{"start","closed",changed?original:full,"stopped"};
                Check(seen.SequenceEqual(expected) && ui.Count==0 &&
                    main==(changed?2:1) && pieces==2 && external==(custom?1:0) && input.PausedWords==null,
                    "Stale or repeated correction reads. drained="+drained+" changed="+changed+" custom="+custom+
                    " whole="+main+" pieces="+pieces+" external="+external+" pending="+(input.PausedWords!=null)+
                    " callbacks="+string.Join("/",seen));
            } finally { finish.Set();releaseSource.Set(); }
        }
    }

    enum DraftCase
    {
        Match, ChangedTail, OtherField, OtherValue, Capitalization, Punctuation, Negative,
        Unavailable, Timeout, Cancel, Retire, Valid, Denial, Compound, NoParser, Custom,
        NoGrant, NoPartials, Chinese, Single, Dictation
    }

    static void PortableDraft(DraftCase kind)
    {
        const int frame=1600;
        const string good="Fill title with red.";
        string original=kind==DraftCase.Valid?good:kind==DraftCase.Denial?"Do not fill title with red.":
            kind==DraftCase.Compound?"Fhll title with red and click Save.":"Fhll title with red.";
        string second=kind==DraftCase.OtherField?"Fill notes with red.":
            kind==DraftCase.OtherValue?"Fill title with blue.":kind==DraftCase.Capitalization?"Fill title with Red.":
            kind==DraftCase.Punctuation?"Fill title with red":kind==DraftCase.Negative?"Don't fill title with red.":good;
        bool single=kind==DraftCase.Single,dictate=kind==DraftCase.Dictation,command=!single && !dictate;
        bool granted=kind!=DraftCase.NoGrant,partials=kind!=DraftCase.NoPartials;
        bool predict=command && granted && partials,changed=kind==DraftCase.ChangedTail;
        bool reread=predict && kind!=DraftCase.NoParser && kind!=DraftCase.Custom && kind!=DraftCase.Chinese &&
            kind!=DraftCase.Valid && kind!=DraftCase.Denial && kind!=DraftCase.Compound;
        bool cancel=kind==DraftCase.Cancel,retire=kind==DraftCase.Retire;
        string language=kind==DraftCase.Chinese?"zh-CN":"en-US";
        string expected=kind==DraftCase.Match || changed?good:null;
        // One nonzero quiet frame and six voiced frames avoid ordinary hint
        // requests. Include the exact short-start context and full 650 ms tail.
        var source=PauseFrames(-1,6).Concat(new byte[13*frame]).ToArray();
        var lead=new byte[command && granted && language=="en-US"?3*frame:0];
        var guess=lead.Concat(source).ToArray();
        if(changed)source[source.Length-1]=1;
        var actual=lead.Concat(source).ToArray();
        var padded=new byte[60*32].Concat(actual).ToArray();
        var reads=new ConcurrentQueue<byte[]>();
        var seen=new List<string>();
        int bad=0,lateCanceled=0;
        using(var ui=new BlockingCollection<Action>())
        using(var sources=new BlockingCollection<Action<byte[]>>())
        using(var predicted=new ManualResetEvent(false))
        using(var entered=new ManualResetEvent(false))
        using(var left=new ManualResetEvent(false))
        using(var finish=new ManualResetEvent(false))
        using(var input=new VoiceInput((send,stop,live)=>{
            sources.Add(send);
            Check(finish.WaitOne(20000),"Stalled alternate draft source");
        }) {Language=language,Model="sensevoice",Post=ui.Add,
            LocalDictationPreviews=granted,WhisperPartials=partials}) {
            if(kind!=DraftCase.NoParser)input.UseLocalPauseCheck();
            if(kind==DraftCase.Custom)input.CheckPause=(text,pcm,decode)=>{Interlocked.Increment(ref bad);return null;};
            input.PredecodeCompletedProbe=()=>predicted.Set();
            input.PortableTranscribe=(pcm,locale,token)=>{
                if(locale!=language || !token.CanBeCanceled || token.IsCancellationRequested)Interlocked.Increment(ref bad);
                reads.Enqueue((byte[])pcm.Clone());
                if(!pcm.SequenceEqual(padded))return original;
                entered.Set();
                try {
                    if(kind==DraftCase.Unavailable)throw new VoiceProblem("Unavailable second read");
                    if(cancel || kind==DraftCase.Timeout) {
                        if(token.WaitHandle.WaitOne(3000))Interlocked.Increment(ref lateCanceled);
                        // Even a plausible answer returned after cancellation is stale.
                    }
                    return second;
                } finally {left.Set();}
            };
            input.CommandSegmentClosed+=id=>seen.Add("closed "+id);
            input.PhrasePartial+=(id,text)=>seen.Add("partial");
            input.PhraseMissed+=id=>seen.Add("miss");
            input.PhraseReady+=(id,text)=>{
                Check(input.AlternateDraft==expected && input.PausedWords==null && !input.UnconfirmedPause,
                    "Incorrect or cross-routed alternate draft "+kind);
                seen.Add("ready "+id+" "+text);
            };
            input.Final+=text=>{
                Check(input.AlternateDraft==null,"Alternate escaped PhraseReady "+kind);
                seen.Add("final "+text);
            };
            input.Error+=text=>seen.Add("error");
            input.Stopped+=()=>seen.Add("stopped");
            try {
                if(dictate)input.StartDictation(CancellationToken.None);else input.Start(!single);
                Action<byte[]> send;
                Check(sources.TryTake(out send,5000),"Missing alternate draft source "+kind);
                for(int pos=0;pos<source.Length;pos+=frame) {
                    if(pos==source.Length-frame) {
                        if(predict)Check(predicted.WaitOne(5000) && reads.Count==1 && reads.First().SequenceEqual(guess),
                            "Missing prediction or premature second read "+kind);
                        Check(reads.Count==(predict?1:0) && !entered.WaitOne(0) && ui.Count==0 && input.AlternateDraft==null,
                            "Unclosed speech triggered an alternate or publication "+kind);
                    }
                    var block=new byte[frame];
                    Buffer.BlockCopy(source,pos,block,0,frame);
                    send(block);
                }
                if(command) {
                    Next(ui)();
                    Check(seen.SequenceEqual(new[]{"closed 1"}) && input.AlternateDraft==null,
                        "Draft preceded the real boundary "+kind);
                    seen.Clear();
                } else finish.Set();
                if(cancel) {
                    Check(entered.WaitOne(5000) && ui.Count==0,"No pending second read to cancel");
                    input.Cancel();
                } else {
                    var deliver=Next(ui);
                    Check(input.AlternateDraft==null,"Queued alternate visible outside callback "+kind);
                    if(retire)Check(input.RetireCommands(input.OnsetVersion,1),"Could not retire queued draft");
                    deliver();
                }
                finish.Set();
                Next(ui)();
                var events=cancel || retire?new[]{"stopped"}:
                    new[]{"ready "+(single?0:1)+" "+original,"final "+original,"stopped"};
                Check(seen.SequenceEqual(events) && input.AlternateDraft==null && ui.Count==0 &&
                    SpinWait.SpinUntil(()=>input.CaptureReleased,5000),"Wrong original delivery "+kind+" / "+string.Join(", ",seen));
                if(reread)Check(left.WaitOne(5000),"Missing second read "+kind);
                var calls=reads.ToArray();
                Check(bad==0 && lateCanceled==(cancel || kind==DraftCase.Timeout?1:0) &&
                    calls.Length==1+(changed?1:0)+(reread?1:0) && calls[changed?1:0].SequenceEqual(actual) &&
                    (!reread || calls.Last().SequenceEqual(padded)),"Incorrect PCM, route or cancellation "+kind);
            } finally { finish.Set(); }
        }
    }

    static void SharedPredictions()
    {
        var work=new WhisperQueue(predictOnShared:true);
        byte[] hint={1},guess={2},actual={3};
        int? id; int voiced; bool pending;
        work.Preview(hint,1600);work.Anticipate(guess);
        Check(work.Take(CancellationToken.None,out id,out voiced,out pending)==hint &&
            id==0 && voiced==1600 && !pending,"An idle prediction held back a live preview");
        Check(work.Take(CancellationToken.None,out id,out voiced,out pending)==guess &&
            !id.HasValue && voiced==0 && pending,"A prediction became a draft or final");
        work.Anticipate(guess);work.Final(actual);
        Check(work.Take(CancellationToken.None,out id,out voiced,out pending)==actual &&
            !id.HasValue && voiced==0 && !pending,"An unstarted prediction survived the real final");
        work.Anticipate(guess);work.Preview(hint,3200);
        Check(work.Take(CancellationToken.None,out id,out voiced,out pending)==hint &&
            id==1 && voiced==3200 && !pending,"A live continuation did not supersede pending work");
        work.End();
        Check(work.Take(CancellationToken.None,out id,out voiced,out pending)==null && !pending,
            "An offline prediction outlived capture");
    }

    static void PortableChecks()
    {
        PortableLead();
        foreach(DraftCase kind in Enum.GetValues(typeof(DraftCase)))PortableDraft(kind);
        Console.WriteLine("PASS offline alternate draft PCM, boundary, callback scope, cancellation and fallback");
        PortableCorrection(false,false);
        PortableCorrection(true,false);
        PortableCorrection(false,true);
        PortableCorrection(false,false,true);
        PortableCorrection(true,false,true);
        PortableCorrection(false,true,true);
        Console.WriteLine("PASS live and naturally completed correction callbacks, including a delayed UI");
        SharedPredictions();
        foreach(string language in new[]{"zh-CN","en-US"})
        foreach(PortableTail kind in Enum.GetValues(typeof(PortableTail)))PortablePredecode(language,kind);
        Console.WriteLine("PASS offline predecode, exact and changed tails, cancellation, paired evidence and private routing");
        var pcm=PauseFrames(5);
        PortableSingle(pcm);
        PortableCommands(true);
        PortableCommands(true,true);
        PortableCommands(true,true,true);
        PortableCommands(false);
        foreach(int count in new[]{1,2}) {
            int calls=0,released=0;
            var ready=new List<int>();
            using(var done=new ManualResetEvent(false))
            using(var input=new VoiceInput((send,stop,live)=>{
                var loud=Enumerable.Repeat((byte)30,1600).ToArray();
                for(int i=0;i<3;i++) {
                    send(loud);send(loud);
                    for(int j=0;j<13;j++)send(new byte[1600]);
                }
                Check(stop(),"Offline dictation did not seal at its approved limit");
            }) {Language="en-US",Model="sensevoice",WhisperPartials=true,LocalDictationPreviews=true,
                PortableTranscribe=(a,l,t)=>"Phrase "+(++calls)}) {
                input.DictationCaptured+=()=>released++;
                input.PhraseReady+=(id,text)=>ready.Add(text=="Phrase "+id?id:0);
                input.Stopped+=()=>done.Set();
                if(count==1)input.StartDictation(CancellationToken.None);
                else input.StartPairedDictation(CancellationToken.None);
                Check(done.WaitOne(5000) && calls==count && released==1 && input.CaptureReleased &&
                    ready.SequenceEqual(Enumerable.Range(1,count)),"Offline dictation exceeded or lost a phrase");
            }
        }
        foreach(string bad in new[]{"endpoint","hint","key","model","locale","grant","partials"}) {
            using(var input=new VoiceInput((send,stop,live)=>{throw new Exception("Unexpected capture");}) {
                Model=bad=="model"?"whisper-1":"sensevoice",Language=bad=="locale"?"fr-FR":"zh-CN",
                Endpoint=bad=="endpoint"?"http://127.0.0.1:1":"",HintEndpoint=bad=="hint"?"http://127.0.0.1:2":null,
                Key=bad=="key"?"secret":"",LocalDictationPreviews=bad!="grant",WhisperPartials=bad!="partials",
                PortableTranscribe=(a,l,t)=>"unexpected"
            }) {
                bool refused=false;
                try {
                    if(bad=="grant" || bad=="partials")input.StartPairedDictation(CancellationToken.None);
                    else input.Start(true);
                } catch(InvalidOperationException) { refused=true; }
                Check(refused,"Mixed or unauthorized offline route "+bad);
            }
        }
        using(var entered=new ManualResetEvent(false))
        using(var returned=new ManualResetEvent(false))
        using(var stopped=new AutoResetEvent(false))
        using(var input=new VoiceInput((send,stop,live)=>send(pcm)) {Model="sensevoice",Language="zh-CN"}) {
            var outcomes=new ConcurrentQueue<string>();
            input.Final+=outcomes.Enqueue;
            input.Error+=message=>outcomes.Enqueue(message.Contains("secret")?"leaked":"error");
            input.Stopped+=()=>stopped.Set();
            input.PortableTranscribe=(a,l,t)=>{
                entered.Set();
                if(t.WaitHandle.WaitOne(5000))returned.Set();
                return "late";
            };
            input.Start(false);
            Check(entered.WaitOne(5000),"Offline decoder not entered");
            input.Cancel();
            Check(stopped.WaitOne(1000) && returned.WaitOne(1000),"Offline decoder did not receive cancellation");
            input.PortableTranscribe=(a,l,t)=>"fresh";
            input.Start(false);
            Check(stopped.WaitOne(5000) && outcomes.SequenceEqual(new[]{"fresh"}),"Stale offline result escaped");
            input.PortableTranscribe=(a,l,t)=>{throw new VoiceProblem("secret");};
            input.Start(false);
            Check(stopped.WaitOne(5000) && outcomes.SequenceEqual(new[]{"fresh","error"}),
                "Worker failure leaked private text or fell back to another recognizer");
        }
        Console.WriteLine("PASS offline PCM, snapshot, route separation, grants, previews, pause, rejection and cancellation");
    }

    static void PredecodeBoundaries()
    {
        var loud=Enumerable.Repeat((byte)30,1600).ToArray();
        foreach(int speech in new[]{10,107,108}) // 107 frames plus the 13-frame tail is exactly six seconds.
        foreach(int lastNoise in new[]{0,5,6}) {
            int offer=0,boundary=0,quiet=0;
            using(var detector=new SpeechSegments(true,a=>{
                Check(boundary==0 && a.Length==(speech+13)*1600,"Unexpected final length or duplicate boundary.");
                boundary=quiet;
            })) {
                detector.QuietTail+=a=>{
                    Check(offer==0 && boundary==0 && a.Length==(speech+13)*1600,"Repeated or unbounded prediction.");
                    offer=quiet;
                };
                for(int i=0;i<speech;i++)detector.Add(loud);
                for(quiet=1;quiet<=13;quiet++) {
                    var frame=new byte[1600];
                    if(quiet<=lastNoise)frame[1599]=1;
                    detector.Add(frame);
                }
                int expected=speech>107 || lastNoise==6?0:Math.Max(4,lastNoise+2);
                Check(offer==expected && boundary==13,"A prediction changed the 200–350 ms window or the real boundary.");
            }
        }
    }

    static void ResumedPredictions()
    {
        const int frame=1600;
        var offers=new List<byte[]>();
        var finals=new List<byte[]>();
        using(var d=new SpeechSegments(true,finals.Add)) {
            d.QuietTail+=offers.Add;
            var loud=Enumerable.Repeat((byte)30,frame).ToArray();
            var quiet=new byte[frame];
            Action<int[]> send=runs=>{
                foreach(int run in runs)
                    for(int i=0;i<Math.Abs(run);i++)d.Add(run>0?loud:quiet);
            };
            send(new[]{10,-7,3,-1,3,-7}); // Only six voiced frames since prediction 1.
            Check(offers.Count==1 && finals.Count==0,"Quiet frames rearmed an English prediction");
            send(new[]{1,-4});
            Check(offers.Count==2 && offers[1].Length==(10+7+3+1+3+7+1+13)*frame && finals.Count==0,
                "Missing second prediction after 350 ms of actual voice");
            send(new[]{8,-13});
            Check(offers.Count==2 && finals.Count==1 && !WhisperQueue.SameAudio(offers[1],finals[0]),
                "Third prediction or clipped final");
            send(new[]{10,-7,7,-13});
            Check(offers.Count==4 && finals.Count==2 && WhisperQueue.SameAudio(offers[3],finals[1]),
                "Changed PCM or prediction budget did not reset");
            send(new[]{10,-7,91,-13}); // Final would be 6050 ms.
            Check(offers.Count==5 && finals.Count==3,"Second prediction exceeded the duration limit");
            send(new[]{10,-7,7});
            var noise=new byte[frame];noise[0]=1;
            for(int i=0;i<13;i++)d.Add(noise);
            Check(offers.Count==6 && finals.Count==4,"Nondigital tail triggered a second prediction");
        }
        var queue=new WhisperQueue(true);
        int? id;int voiced;bool speculative;
        queue.Anticipate(offers[0]);queue.Anticipate(offers[1]);
        Check(queue.Take(CancellationToken.None,out id,out voiced,out speculative)==offers[1] && speculative,
            "Unstarted prediction was not replaced");
        queue.Anticipate(offers[2]);queue.Final(finals[1]);queue.Anticipate(offers[3]);
        Check(queue.Take(CancellationToken.None,out id,out voiced,out speculative)==finals[1] && !speculative,
            "Prediction displaced an already queued final");
        queue.End();
        Check(queue.Take(CancellationToken.None,out id,out voiced,out speculative)==null,"Stale prediction after end");
    }

    // Keep the 50 ms source open after the speculative request. No predicted
    // transcript may escape as a draft, command or missed utterance.
    static void EnglishPredecode(EarlyCase kind)
    {
        bool second=kind==EarlyCase.Resumed || kind==EarlyCase.ResumedLastByte || kind==EarlyCase.ResumedCancel;
        bool more=kind==EarlyCase.Continued || second, cancel=kind==EarlyCase.Canceled || kind==EarlyCase.ResumedCancel;
        bool grant=kind!=EarlyCase.NoGrant;
        const int frame=1600, speech=10, tail=13;
        bool attempt=grant && kind!=EarlyCase.NoZeroPair, failed=kind==EarlyCase.Failed;
        int cut=speech+(kind==EarlyCase.BrokenQuiet?7:4);
        var frames=new List<byte[]>();
        // Two frames of pre-roll, then different loud frames. The first
        // ordinary hint is due at 500 ms, before the controlled pause.
        for(int i=0;i<speech;i++)frames.Add(Enumerable.Repeat(i<2?(byte)0:(byte)(30+i),frame).ToArray());
        for(int i=0;i<tail;i++)frames.Add(new byte[frame]);
        if(kind==EarlyCase.BrokenQuiet) {
            // A pair before 200 ms is too early. At 200 ms only the last
            // frame is all zero. Both quiet clicks must survive in the WAV.
            frames[speech+2][41]=1;
            frames[speech+4][173]=1;
        }
        if(kind==EarlyCase.NoZeroPair)
            for(int i=speech;i<frames.Count;i++)frames[i][17*i]=1;
        byte[] projected=frames.SelectMany(f=>f).ToArray();
        if(kind==EarlyCase.LastByte || !grant)frames.Last()[frame-1]=1;
        if(more) {
            frames.RemoveRange(cut,frames.Count-cut);
            for(int i=0;i<(second?7:2);i++)frames.Add(Enumerable.Repeat((byte)50,frame).ToArray());
            for(int i=0;i<tail;i++)frames.Add(new byte[frame]);
        }
        byte[] replacement=second?frames.SelectMany(f=>f).ToArray():null;
        if(kind==EarlyCase.ResumedLastByte)frames.Last()[frame-1]=1;
        byte[] actual=frames.SelectMany(f=>f).ToArray();
        var hints=new TcpListener(IPAddress.Loopback,0);
        var finals=new TcpListener(IPAddress.Loopback,0);
        hints.Start();finals.Start();
        try {
            using(var decoded=new ManualResetEvent(false))
            using(var resume=new ManualResetEvent(false))
            using(var finish=new ManualResetEvent(false))
            using(var complete=new ManualResetEvent(false))
            using(var release=new ManualResetEvent(false))
            using(var events=new BlockingCollection<Action>())
            using(var input=new VoiceInput((send,stop,live)=>{
                Check(live,"Expected a continuous source.");
                for(int i=0;i<cut;i++)send(frames[i]);
                Check(resume.WaitOne(10000),"English predecode did not release capture.");
                if(stop())return;
                int next=cut;
                if(more) {
                    send(frames[next++]);send(frames[next++]);
                    Check(finish.WaitOne(5000),"Resumed speech hint blocked capture.");
                    if(second) {
                        for(;next<frames.Count-tail+4;next++)send(frames[next]);
                        Check(complete.WaitOne(10000),"Second prediction blocked capture.");
                        if(stop())return;
                    }
                }
                for(;next<frames.Count;next++)send(frames[next]);
                Check(release.WaitOne(5000),"Acoustic boundary did not release the source.");
            }) { Language="en-US", Model="whisper-1", Key="", Endpoint="http://"+finals.LocalEndpoint,
                HintEndpoint="http://"+hints.LocalEndpoint, WhisperPartials=true, LocalDictationPreviews=grant,
                Post=events.Add }) {
                var seen=new List<string>();
                int predictions=0;
                input.PredecodeCompletedProbe=()=>{ Interlocked.Increment(ref predictions);decoded.Set(); };
                input.PhraseStarted+=id=>seen.Add("start "+id);
                input.CommandSegmentClosed+=id=>seen.Add("closed "+id);
                input.PhrasePartial+=(id,text)=>seen.Add("hint "+id+" "+text);
                input.PhraseMissed+=id=>seen.Add("miss "+id);
                input.PhraseReady+=(id,text)=>seen.Add("ready "+id+" "+text);
                input.Final+=text=>seen.Add("final "+text);
                input.Error+=text=>seen.Add("error "+text);
                input.Stopped+=()=>seen.Add("stopped");
                try {
                    input.Start(true);
                    Reply(hints,false,"en-US","First.","sensevoice");
                    Next(events)();Next(events)();
                    Check(seen.SequenceEqual(new[]{"start 1","hint 1 First."}),"Wrong initial provisional events.");
                    seen.Clear();
                    if(attempt) {
                        Reply(finals,failed,"en-US","Predicted.",expectedPcm:projected);
                        Check((failed || decoded.WaitOne(5000)) && events.Count==0 && input.CommandSession(1) &&
                            !input.CaptureReleased,"A prediction was not buffered until the acoustic boundary.");
                    }
                    if(cancel && !second)input.Cancel();
                    resume.Set();
                    if(more) {
                        Reply(hints,false,"en-US","Continued.","sensevoice");
                        Next(events)();
                        Check(seen.SequenceEqual(new[]{"hint 1 Continued."}),"Resumption escaped the first phrase.");
                        seen.Clear();decoded.Reset();finish.Set();
                    }
                    if(second) {
                        Reply(hints,false,"en-US","Longer.","sensevoice");
                        Next(events)();
                        Check(seen.SequenceEqual(new[]{"hint 1 Longer."}),"Second pause changed the phrase");
                        seen.Clear();
                        Reply(finals,false,"en-US","Replacement.",expectedPcm:replacement);
                        Check(decoded.WaitOne(5000) && events.Count==0 && input.CommandSession(1) &&
                            !input.CaptureReleased,"Second prediction escaped before the real boundary");
                        if(cancel)input.Cancel();
                        complete.Set();
                    }
                    if(!cancel) {
                        Next(events)();
                        Check(seen.SequenceEqual(new[]{"closed 1"}),"Predicted silence changed the boundary: "+kind);
                        seen.Clear();
                    }
                    release.Set();
                    bool decode=!attempt || failed || !(second?replacement:projected).SequenceEqual(actual);
                    if(decode)Reply(finals,false,"en-US","Actual.",expectedPcm:actual);
                    if(!cancel)Next(events)();
                    Next(events)();
                    string final=decode?"Actual.":second?"Replacement.":"Predicted.";
                    var expected=cancel?new[]{"stopped"}:new[]{"ready 1 "+final,"final "+final,"stopped"};
                    Check(SpinWait.SpinUntil(()=>input.CaptureReleased,5000) && seen.SequenceEqual(expected) &&
                        predictions==(second?2:attempt && !failed?1:0) && frames.SelectMany(f=>f).SequenceEqual(actual) &&
                        !hints.Pending() && !finals.Pending() && events.Count==0,
                        "Unexpected predecode, changed PCM, stale or duplicate result: "+kind+" predictions="+
                        predictions+" "+String.Join(", ",seen));
                } finally { resume.Set();finish.Set();complete.Set();release.Set(); }
            }
        } finally { hints.Stop();finals.Stop(); }
    }

    static void EnglishPredecodeChecks()
    {
        PredecodeBoundaries();
        ResumedPredictions();
        foreach(EarlyCase kind in Enum.GetValues(typeof(EarlyCase))) {
            try { EnglishPredecode(kind); }
            catch(Exception ex) { throw new InvalidOperationException("English predecode "+kind,ex); }
        }
        SlowFinalChecks();
        Console.WriteLine("PASS bounded English predecode, exact PCM reuse, changed tails, cancellation and route isolation");
    }

    // Positive counts are RMS 180 frames, negative counts RMS 179.
    // A different sign marker per frame makes shifted samples observable.
    static byte[] PauseFrames(params int[] runs)
    {
        using(var audio=new MemoryStream())
        using(var writer=new BinaryWriter(audio)) {
            int index=0;
            foreach(int run in runs)
                for(int n=0;n<Math.Abs(run);n++,index++) {
                    int level=run>0?180:179;
                    for(int i=0;i<800;i++)writer.Write((short)(i==index?-level:level));
                }
            return audio.ToArray();
        }
    }

    static void PortableLead()
    {
        const int frame=1600;
        foreach(bool enabled in new[]{false,true})
        foreach(int count in new[]{0,1,2,3,4,5}) {
            var recorded=PauseFrames(-count,10,-13);
            var expected=new byte[enabled?Math.Max(0,4-count)*frame:0].Concat(recorded.Skip(Math.Max(0,count-4)*frame)).ToArray();
            int frames=0,began=0,ended=0;
            byte[] final=null;
            using(var detector=new SpeechSegments(true,a=>{final=a;ended=frames;},
                started:()=>began=frames,screenBackground:true,padCommandLead:enabled)) {
                for(int at=0;at<recorded.Length;at+=frame) {
                    var data=new byte[frame];
                    Buffer.BlockCopy(recorded,at,data,0,frame);
                    frames++;
                    detector.Add(data);
                    if(frames==count+10)Check(detector.Remaining().SequenceEqual(expected.Take(expected.Length-13*frame)),
                        "Offline tail lost real pre-roll or changed voiced audio.");
                }
                Check(began==count+2 && ended==count+23 && final.SequenceEqual(expected) && detector.Remaining()==null,
                    "Native pre-roll shifted an onset, closure or a sample.");
                var next=PauseFrames(-4,7,-13);
                for(int at=0;at<next.Length;at+=frame) {
                    var data=new byte[frame];
                    Buffer.BlockCopy(next,at,data,0,frame);
                    detector.Add(data);
                }
                Check(final.SequenceEqual(next),"Padding leaked into a later command.");
            }
        }
    }

    static void SplitAtPauseCheck()
    {
        const int frame=1600;
        byte[] left,right;
        foreach(int gap in new[]{2,7,12}) {
            var pcm=PauseFrames(-4,3,-1,4,-gap,4,-1,3,-13);
            var original=(byte[])pcm.Clone();
            int split=(12+gap)*frame;
            Check(SpeechAudio.SplitAtPause(pcm,out left,out right) && pcm.SequenceEqual(original) &&
                left.Length==25*frame && left.Take(split).SequenceEqual(original.Take(split)) &&
                left.Skip(split).All(b=>b==0) && right.Take(4*frame).All(b=>b==0) &&
                right.Skip(4*frame).SequenceEqual(original.Skip(split)),
                "A pause split changed PCM, pre-roll or the 650 ms tail: "+gap);
        }
        Check(SpeechAudio.SplitAtPause(PauseFrames(7,-2,138,-13),out left,out right),"Rejected exactly eight seconds");
        var good=PauseFrames(7,-2,7,-13);
        foreach(var pcm in new[]{null,new byte[0],new byte[40*frame],good.Take(good.Length-1).ToArray(),
            good.Concat(new byte[frame/2]).ToArray(),PauseFrames(7,-2,139,-13),PauseFrames(-4,14,-13),
            PauseFrames(7,-1,7,-13),PauseFrames(7,-13,7,-13),PauseFrames(7,-2,8,-7,7,-13),
            PauseFrames(3,-1,3,-2,7,-13),PauseFrames(7,-7,3,-1,3,-13),PauseFrames(7,-2,7,-12),
            PauseFrames(7,-2,7),PauseFrames(-2,7,-13)})
            Check(!SpeechAudio.SplitAtPause(pcm,out left,out right) && left==null && right==null,
                "Incomplete or ambiguous audio was split");
        Console.WriteLine("PASS one internal 100-600 ms pause, voiced counts, retained PCM and real endpoint");
    }

    static void QuickCorrectionCheck()
    {
        PausedCommandCheck();
        string field,value;
        foreach(var pair in new[]{
            new[]{"在备注填入green。","备注","green。"},new[]{"请把标题设为 iOS","标题","iOS"},
            new[]{"将编号写入 A2","编号","A2"},new[]{"Fill notes with green.","notes","green."},
            new[]{"Please set First Name to Ann Lee","First Name","Ann Lee"},new[]{"FILL Code WITH iOS","Code","iOS"}})
            Check(SpokenCommand.QuickFill(pair[0],out field,out value) && field==pair[1] && value==pair[2],
                "Quick fill altered a field or its value: "+pair[0]);
        foreach(var pair in new[]{
            new[]{"改成gold。","gold。"},new[]{"请改为 周五例会","周五例会"},new[]{"换成 A2","A2"},
            new[]{"Change to gold","gold"},new[]{"Please change to Dark Blue.","Dark Blue."},new[]{"CHANGE TO iOS","iOS"}})
            Check(SpokenCommand.QuickValue(pair[0])==pair[1],"Quick correction changed the literal: "+pair[0]);
        foreach(var text in new[]{null,"","  ","填入 Green","备注填入green。","再备注填入green。","在再备注填入 Green",
            "在备注填住green。","在这里填入 Green","请不要在备注填入 Green","在备注填入 Green，改成 Gold",
            "切回原窗口，然后在备注填入 Green","在备注追加 Green","Phil notes with green.","Fill Notes green",
            "Fill Notes to Green","Set Notes with Green","Fill it with Green","Append Notes with Green",
            "Don't fill Notes with Green","Fill Notes with Green. Change to Gold.","Use Title instead."})
            Check(!SpokenCommand.QuickFill(text,out field,out value) && field==null && value==null,
                "Uncertain first final exposed a quick edit: "+text);
        foreach(var text in new[]{null,"","  ","改成","改到三点半","不改成 Gold","改填标题","改成 Gold，点击保存",
            "改造标题","Gold","Change Gold","Change it to Gold","Don't change to Gold","Review this step."})
            Check(SpokenCommand.QuickValue(text)==null,"Uncertain second final accepted: "+text);
        foreach(var literal in new[]{"它","刚才那个","用原文","什么","也许是金色","金色吗","金色或红色","停下",
            "点保存","核对这一步","金色再勾选置顶","「点击保存」","that","the previous one","maybe Gold",
            "Blue or Gold","Stop.","Cancel","Click Save","Use original","Review in background","Gold then submit",
            "“Click Save”","Gold?","Gold..","A\nB","A\u200bB","A\u202eB",new string('A',49)}) {
            foreach(var prefix in new[]{"在备注填入 ","Fill Notes with "})
                Check(!SpokenCommand.QuickFill(prefix+literal,out field,out value) && field==null && value==null,
                    "Unsafe quick-fill literal: "+literal);
            foreach(var prefix in new[]{"改成 ","Change to "})
                Check(SpokenCommand.QuickValue(prefix+literal)==null,"Unsafe quick correction: "+literal);
        }
        var scene=new Shot();
        scene.Nodes.Add(new Node{Id=1,Name="备注",Role="field",Enabled=true,Editable=true});
        scene.Nodes.Add(new Node{Id=2,Name="Notes",Role="field",Enabled=true,Editable=true});
        foreach(var pair in new[]{new[]{"在备注填入「改成 Gold」","改成 Gold"},new[]{"Fill Notes with “Click Save”","Click Save"}}) {
            var step=Local.Parse(scene,pair[0],null);
            Check(!SpokenCommand.QuickFill(pair[0],out field,out value) && step!=null && step.Op=="set" && step.Text==pair[1],
                "A quoted command must remain literal field text: "+pair[0]);
        }
        Console.WriteLine("PASS explicit two-final field commands, literal values and rejected ambiguous corrections");
    }

    static void PausedCommandCheck()
    {
        foreach(var text in new[]{"Fill Notes with Green, use Title instead.","在备注填入 Green，改填标题。",
            "Fill Notes with Green. Put it in Title instead."}) {
            var parts=SpokenCommand.InlineField(text);
            Check(parts!=null && parts.First.EndsWith("Green") && text.EndsWith(parts.Next),"Lost an explicit field change.");
        }
        foreach(var text in new[]{null,"Fill Notes with Green use Title instead.","Fill Notes with Green. Never use Title instead.",
            "Fill Notes with Green. Use Title instead and save.","Fill Notes with “Green, use Title instead.”",
            "在备注填入「Green，改填标题」","在备注填入 Green，别改填标题","在备注填入 Green，改填标题吗",
            "在备注填入 Green，核对这一步","在备注填入 Green改填标题","在备注填入蓝色。改填标题再点击保存"})
            Check(SpokenCommand.InlineField(text)==null,"Uncertain inline correction: "+text);
        foreach(var text in new[]{"在备注填入green改填标题。","在备注填入gr改填标题。","在备注填入green改成gold。",
            "在备注填入green，盖成go。","把标题写入周一改为周二","在备注填入blue不要改填标题。","在标题填入说明，换成",
            "Fill Notes with Green use Title instead.","Please set Title to One change to two.",
            "Fill notes with Green. Put it into Title instead."})
            Check(SpokenCommand.UnverifiedRevision(text),"Unverified correction reached the literal parser: "+text);
        foreach(var text in new[]{null,"","在备注填入周五例会。","在备注填入「green改填标题」","在备注填入“周五改为周一”",
            "在备注填入改成蓝色","改填标题。","改成 Gold","Fill notes with useful feedback.",
            "Fill Notes with “Green use Title instead.”","Use Title instead.","Fill Title with Change to schedule",
            SpokenCommand.Review("在备注填入蓝色，改成红色。"),SpokenCommand.Review("Fill Notes with Green, change to Gold.")})
            Check(!SpokenCommand.UnverifiedRevision(text),"Unrelated or quoted text became a correction: "+text);
        var pcm=PauseFrames(-4,19,-7,14,-13);
        const string first="在备注填入green。";
        foreach(var pair in new[]{
            new[]{"在备注填入greenen改填标题。","改填标题。"},new[]{"在备注填入green改成gold。","改成gold。"},
            new[]{"在备注填入green盖填标题。","改填标题。"},new[]{"在备注填入green，盖成g。","改成gold。"}}) {
            int calls=0;
            var parts=SpokenCommand.CheckPause(pair[0],pcm,clip=>++calls==1?first:pair[1]);
            Check(calls==2 && parts!=null && parts.First==first && parts.Next==pair[1],"Independent recheck lost a command.");
        }
        foreach(var pair in new[]{
            new[]{"在备注填入green，不要改成gold。","改成gold。"},new[]{"在备注填入green改成red。","改成gold。"},
            new[]{"在备注填入green改成gold。","改填标题。"},new[]{"在备注填入green改填描述。","改填标题。"},
            new[]{"在标题填入green改填备注。","改填备注。"},new[]{"在备注填入「green改成gold」","改成gold。"},
            new[]{"在备注填入green改填标题。","改成gold。"},new[]{"在备注填入green盖成red。","改成gold。"},
            new[]{"在备注填入green盖成g。",""},new[]{"在备注填入green完成目标。","改成gold。"},
            new[]{"在备注填入green改填标题。","核对这一步。"},new[]{"在备注填入green改填标题。","改填标题再按下保存。"},
            new[]{"在备注填入green说明到底改填标题。","改填标题。"},new[]{"在备注填入green改填标题。","改造标题。"}}) {
            int count=0;
            Check(SpokenCommand.CheckPause(pair[0],pcm,clip=>++count==1?first:pair[1])==null,
                "Conflicting recheck became an edit: "+pair[0]+" / "+pair[1]);
        }
        int extra=0;
        foreach(var text in new[]{"在备注填入周五例会","在备注填入green。","改成gold。","Fill Notes with Green, use Title instead.",
            "在备注填入green，不要改成gold。","停止","在备注填入green，改成gold然后提交"})
            SpokenCommand.CheckPause(text,pcm,clip=>{extra++;return "";});
        SpokenCommand.CheckPause("在备注填入green改成gold。",PauseFrames(20,-13),clip=>{extra++;return "";});
        Check(extra==0,"Unrelated or continuous audio triggered an extra request.");
        Console.WriteLine("PASS corroborated inline field changes and private short-pause rechecks");
    }

    static void FieldReplyCheck()
    {
        var failures=new List<string>();
        string destination,label;
        bool review;
        foreach(var pair in new[]{
            new[]{"在颜色填入red。","red。"},new[]{"请帮我把项目写入 周五例会","周五例会"},
            new[]{"将编号设为 B7","B7"},new[]{"Fill color with red.","red."},
            new[]{"Please set First Name to Ann Lee","Ann Lee"},new[]{"FILL Code WITH iOS","iOS"}})
            if(SpokenCommand.UnmatchedValue(pair[0],out label)!=pair[1] || string.IsNullOrWhiteSpace(label))
                failures.Add("lost literal or label "+pair[0]);
        foreach(var pair in new[]{new[]{"在验证码填入 123456","验证码"},new[]{"Fill Password with abc123","Password"}})
            if(SpokenCommand.UnmatchedValue(pair[0],out label)==null || label!=pair[1])
                failures.Add("lost label for protection check "+pair[0]);
        foreach(var text in new[]{null,"","  ","填入 Red","在填入 Red","在这里填入 Red","Fill it with Red",
            "再备注填住red。","Phil notes with red.","改成 Gold","Append Notes with Blue","在备注追加 Red",
            "在颜色填入「改填标题」。","Fill Color with “Use Notes instead”.","Fill Color with Red?",
            "不要在颜色填入 Red","在颜色填入 Red或Blue","在颜色填入 Red 再勾选置顶","在颜色填入 Red再切回原窗口",
            "Fill Color with Red and save","Set First Name to Red or Blue","在颜色填入 A\u200bB",
            "Fill Color with Red\n","Fill Color with "+new string('a',81)})
            if(SpokenCommand.UnmatchedValue(text,out label)!=null || label!=null)failures.Add("unsafe fallback "+text);
        foreach(var pair in new[]{
            new[]{"改填标题。","标题"},new[]{"填到备注","备注"},new[]{"请改填到备注输入框！","备注"},
            new[]{"改填备注","备注"},new[]{"填到标题。","标题"},new[]{"Use Notes instead","Notes"},
            new[]{"不，改填标题字段","标题"},new[]{"Use title instead.","title"},
            new[]{"Use the Title field instead","Title"},new[]{"Put it in Notes instead.","Notes"},
            new[]{"No, put it into First Name instead!","First Name"}})
            if(!SpokenCommand.FieldReply(pair[0],out destination,out review) || destination!=pair[1] || review)
                failures.Add("wrong destination "+pair[0]);
        foreach(var text in new[]{"切换到后台核对。","转到后台核对","请核对这一步！","Review in background",
            "Review this in background.","Please review this step!"})
            if(!SpokenCommand.FieldReply(text,out destination,out review) || destination!=null || !review)
                failures.Add("missing review "+text);
        foreach(var text in new[]{"不要改填标题","别核对这一步","改填","改填它","填到标题和备注","改填标题吗",
            "改造标题。","改道备注。","改道标题","改到标题","改填到","改填标题再核对","改填标题再复制到备注",
            "核对这一步然后点击保存","改填标题\u200b","核对\u202e这一步",
            "Don't use Title instead.","Use it instead","Use Title or Notes instead","Put it in Notes instead?",
            "Use Title instead then click Save","Do not review this step","Review in background and save",
            "Review this step\n","Use Ti\u200btle instead","Use "+new string('X',120)+" instead"})
            if(!SpokenCommand.FieldReply(text,out destination,out review) || destination!=null || review)
                failures.Add("unsafe reply "+text);
        foreach(var text in new[]{null,"","  ","用原文","用建议格式。","Use the original.","Please use the suggestion!",
            "改成 Gold","改到三点半","Change to Gold.","复制标题到备注","Copy Title to Notes","切换窗口",
            "核对发票金额","请核对订单","核对这张表","Review the last changes","Review this stepper",
            "切回原窗口，然后高亮备注","Switch back to the previous window","Use keyboard shortcuts",
            "在备注填入「改填标题」。","Fill Notes with Use Title instead.","在标题填入核对这一步",
            "Fill Notes with Review this step.","“Review in Background”","「填到备注」"})
            if(SpokenCommand.FieldReply(text,out destination,out review) || destination!=null || review)
                failures.Add("intercepted another command "+text);
        foreach(var text in new[]{"Use the original instead.","Use suggestion instead."}) {
            bool? format;
            if(!SpokenCommand.ValueReply(text,out format) || SpokenCommand.FieldReply(text,out destination,out review) ||
                destination!=null || review)
                failures.Add("format reply became a destination "+text);
        }
        Check(failures.Count==0,string.Join(" / ",failures));
        Console.WriteLine("PASS bilingual missing-field literals, field corrections, review and competing commands");
    }

    static void SpokenCorrections()
    {
        var shot = new Shot();
        string[] fields = { "标题", "备注", "Title", "Notes" };
        for (int i = 0; i < fields.Length; i++)
            shot.Nodes.Add(new Node { Id = i + 1, Enabled = true, Editable = true, Name = fields[i] });
        var edits = new[] {
            new[] { "在标题填入周五立会,改成周一早会。", "在标题填入周一早会", "标题", "周一早会" },
            new[] { "请在备注输入周五，换成周二", "请在备注输入周二", "备注", "周二" },
            new[] { "Fill title with Friday meeting. Change to Monday morning meeting.",
                "Fill title with Monday morning meeting", "Title", "Monday morning meeting" },
            new[] { "Please set Notes to blue, change to Gold.", "Please set Notes to Gold", "Notes", "Gold" }
        };
        foreach (var edit in edits)
        {
            string revised = SpokenCommand.Review(edit[0]);
            Check(revised == edit[1] && Local.Commands(revised).Length == 1, "Incorrect revision: " + revised);
            var step = Local.Parse(shot, revised, null);
            Check(step != null && step.Op == "set" && step.Text == edit[3] && Rules.Bound(shot, step).Name == edit[2],
                "Revision changed the field or operation: " + revised);
        }
        foreach (var text in new[] {
            null, "", "在标题填入周五例会。", "Fill Title with Friday meeting.", "改成周一早会", "Change to Monday.",
            "点击保存，改成周一", "Click Save. Change to Monday.", "在标题追加周五，改成周二",
            "在标题填入「周五，改成周一」", "在标题填入“周五”，改成周一", "在标题填入周五，改成‘早会’",
            "Fill Title with \"Friday, change to Monday\"", "Fill Title with Blue. Change to 'Gold'.",
            "Fill Notes with Friday. Change to Monday. Click Save.", "在标题填入周五，改成周一然后点击保存",
            "在标题填入周五，改成周一，改成周二", "Fill Title with blue, change to red then click Save",
            "在标题填入周五，不要改成周一", "在标题填入周五，改成不要开会", "Fill Title with Blue, do not change to Gold",
            "Fill Title with no change, change to Blue", "在标题填入周五，改成停止", "在标题填入取消，改成周一",
            "Fill Notes with Friday. Change to Cancel.", "Fill Notes with Stop. Change to Monday.",
            "Fill Title with Blue. Change to maybe Gold.", "在标题填入周五，改成周一或者周二",
            "在标题填入周五改成周一", "Fill Title with Friday change to Monday", "Fill Notes with 1.5. Change to 2.5.",
            "Fill Title with A. Change to A.", "在标题填入周五，改成", "在标题填入周五。改成周一？",
            "在标题填入周五，改成" + new string('字', 1000)
        }) Check(SpokenCommand.Review(text) == text, "Ambiguous transcript was rewritten: " + text);
        foreach(var text in new[]{null,"","  ","a\rb","a\nb","a\tb","\u202eabc","a\u200bb","a\u2029b",new string('x',513)})
            Check(!SpokenCommand.CanEdit(text),"Unsafe or overlong command entered the editor.");
        foreach(var text in new[]{"再备注填住red。","Phil notes with red.",new string('字',512)})
            Check(SpokenCommand.CanEdit(text),"A visible transcript was rejected.");
        var label=new Node { Name="Subject", Role="field", Editable=true, Enabled=true };
        bool? useOriginal;
        foreach(var reply in new[]{"保留原文。","用原文","请使用原文！","Use the original.","USE original","Keep the original!"})
            Check(SpokenCommand.ValueReply(reply,out useOriginal) && useOriginal==true,"Missing original selection "+reply);
        foreach(var reply in new[]{"用建议格式。","请使用建议格式","Use the suggestion.","please use suggestion"})
            Check(SpokenCommand.ValueReply(reply,out useOriginal) && useOriginal==false,"Missing format selection "+reply);
        foreach(var reply in new[]{"用原文然后点击保存","不要保留原文","保留原文？","用建议格式并提交","Use original then click Save",
                "Don't use the original.","Use suggestion?","Use original\u202e.","Use the original\nthen click Save"})
            Check(SpokenCommand.ValueReply(reply,out useOriginal) && !useOriginal.HasValue,"Unsafe selection "+reply);
        foreach(var value in new[]{null,"","在备注填入「保留原文」。","Append Notes with Use original","Fill Title with Use the suggestion",
                "“Use the original”","Use originals","Change to Use the original"})
            Check(!SpokenCommand.ValueReply(value,out useOriginal) && !useOriginal.HasValue,"Literal treated as selection "+value);
        Check(SpokenCommand.DisplayValue("Fill Subject with violet.",label,"violet.")=="Violet","Spoken label");
        Check(SpokenCommand.DisplayValue("Change to C37.",label,"C37.")=="C37","Short spoken code");
        foreach(var word in new[]{"abc.xyz.","iOS.","report v2.","12.3.","all caps.","“literal.”","NASA."})
            Check(SpokenCommand.DisplayValue("Fill Subject with "+word,label,word)==word,"Unexpected formatting");
        Check(SpokenCommand.DisplayValue("Fill Subject with “violet”",label,"violet")=="violet","Quoted text changed");
        label.Name="Username";
        Check(SpokenCommand.DisplayValue("Fill Username with violet.",label,"violet.")=="violet.","Technical field changed");
        var options=new Shot();options.Nodes.Add(label);label.Name="Price";
        Check(SpokenCommand.GuideSuggestion(options,"Highlight prize.")==label,"Unique guide suggestion");
        Check(SpokenCommand.GuideSuggestion(options,"Click prize.")==null,"Click correction");
        options.Nodes.Add(new Node{Name="Prime",Role="field",Editable=true,Enabled=true});
        Check(SpokenCommand.GuideSuggestion(options,"Highlight prize.")==null,"Ambiguous guide suggestion");
        Console.WriteLine("PASS bilingual spoken corrections, display values and read-only suggestions");
    }

    static void StreamSpeech(string endpoint, string locale, string command)
    {
        using (var synth = new SpeechSynthesizer())
        using (var audio = new MemoryStream())
        using (var stopped = new ManualResetEvent(false))
        {
            var voice = synth.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name == locale);
            if (voice == null) { Console.WriteLine("SKIP " + locale + " · no synthesis voice"); return; }
            synth.SelectVoice(voice.VoiceInfo.Name);
            synth.SetOutputToAudioStream(audio, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synth.Speak(command);
            synth.SetOutputToNull();
            audio.Write(new byte[32000], 0, 32000);
            byte[] pcm = audio.ToArray();
            var clock = new Stopwatch();
            using (var input = new VoiceInput((send, stop, continuous) => {
                clock.Start();
                for (int offset = 0; offset < pcm.Length && !stop(); offset += 1600)
                {
                    int delay = (offset + 1600) / 32 - (int)clock.ElapsedMilliseconds;
                    if (delay > 0) Thread.Sleep(delay);
                    byte[] block = new byte[Math.Min(1600, pcm.Length - offset)];
                    Buffer.BlockCopy(pcm, offset, block, 0, block.Length);
                    send(block);
                }
            }) { Language = locale, Endpoint = endpoint, WhisperPartials = true })
            {
                int partials = 0, finals = 0;
                string error = "";
                Console.WriteLine("Synthetic real-time PCM · {0} · {1}", locale, command);
                input.Partial += text => {
                    if (finals != 0) error = "Preview arrived after the final transcript.";
                    partials++;
                    Console.WriteLine("Partial {0} ms · {1}", clock.ElapsedMilliseconds, text);
                };
                input.Final += text => {
                    finals++;
                    Console.WriteLine("Final {0} ms · {1}", clock.ElapsedMilliseconds, text);
                    Console.WriteLine("Review · {0}", SpokenCommand.Review(text));
                };
                input.Error += message => error = message;
                input.Stopped += () => stopped.Set();
                input.Start(true);
                Check(stopped.WaitOne(60000), "Whisper stream timed out");
                Check(error.Length == 0, error);
                Check(partials > 0 && finals == 1, "Expected rolling previews and exactly one final");
            }
        }
    }

    static void TaskStopCheck()
    {
        bool allowed;
        foreach(var request in new[]{"放弃当前任务。","请放弃这个任务","放弃这一步！","请帮我放弃当前任务",
            "Drop this task","Drop the current task.","  PLEASE DROP THIS TASK! ","Drop current task, please."}) {
            Check(TaskStop.Parse(request,out allowed) && allowed,"Missing task stop: "+request);
            Check(!Local.StopWord(request),"Task stop also ends listening: "+request);
        }
        foreach(var request in new[]{"不要放弃当前任务","放弃这一步吗？","放弃这个任务，点击保存","「放弃当前任务」",
            "放弃当前任务\u200b","放弃当前任务\n","Do not drop the current task","Drop this task and click Save",
            "Drop this task?","Drop this task\nthen submit","Drop this task\0","Drop this task \u200B"})
            Check(TaskStop.Parse(request,out allowed) && !allowed,"Unsafe task stop: "+request);
        foreach(var request in new[]{null,"","取消","停止","在备注填入放弃当前任务","输入放弃这一步",
            "Fill Notes with Drop the current task","Type 'Drop this task' in Notes","Stop","Drop this test",
            "Drop the current tab","Drop this","Switch back"})
            Check(!TaskStop.Parse(request,out allowed) && !allowed,"Unexpected task stop: "+request);
        Console.WriteLine("PASS bilingual task-only interruption, emergency stop separation and literal values");
    }

    static void WindowReturnCheck()
    {
        bool allowed;
        PairedCommand command;
        foreach(var request in new[]{"切回上一个窗口。","请切回上个窗口","返回上一个窗口","换回上个窗口",
            "切回原窗口","切回刚才的窗口","回到之前的窗口","切回上一窗口","Switch back to the previous window.",
            "Go back to the previous window","Please return to the last window!","Switch to the previous window",
            "Switch back to the other window, please.","Switch back","SWITCH BACK TO THE PREVIOUS WINDOW"})
            Check(WindowReturn.Parse(request,out allowed,out command) && allowed && command==null,"Missing standalone return: "+request);
        foreach(var request in new[]{"不要切回上一个窗口","别切回原窗口","不要返回上一个窗口","切回上一个窗口吗？",
            "切回上一个窗口并保存","切回上一个窗口，在标题填入 Red","“切回上一个窗口”","切回上一个窗口\u200b",
            "Do not switch back to the previous window","Don't switch back","Switch back and save",
            "Go back to the previous window and click Send","Switch back?","Switchback","Switch back to Edge",
            "Never return to the previous window","Switch back\nthen submit","Switch back to the previous window\0",
            "切回原窗口，然后高亮这里","切回原窗口，然后高亮第一个","切回原窗口，然后高亮#5",
            "切回原窗口，然后高亮备注并点击保存","切回原窗口，然后输入密码","切回原窗口，然后在备注填入新值再发送",
            "切回上一个窗口，然后在备注填入红色或蓝色","切回上一个窗口，然后在备注填入 Red 再勾选订阅",
            "切回上一个窗口，然后在备注填入 Red 吗？","不要切回原窗口，然后在备注填入 Red",
            "切回上一个窗口，然后在备注填入 Red\n","切回原窗口，然后在标题填入 Blue\u200b",
            "Switch back and fill Notes with Red","Switch back to the previous window and highlight it",
            "Switch back to the other window, then highlight Notes and click Save",
            "Return to the previous window and click Delete","Switch back to the previous window and fill #4 with Red",
            "Go back to the other window and fill Notes with Blue or Red",
            "Go back to the other window and fill Notes with Red and save",
            "Switch back to the previous window and fill Notes with Red then click Save",
            "Go back to the other window and highlight Notes?","Switch back to the other window and fill Notes with Red\0"})
            Check(WindowReturn.Parse(request,out allowed,out command) && !allowed && command==null,"Unsafe navigation: "+request);
        foreach(var request in new[]{null,"","切换窗口","切换到下一个窗口","返回上一个页面","上一个窗口在哪里",
            "在备注填入切回上一个窗口","Switch windows","Switch tabs","Go back to the previous page",
            "Type 'Switch back' in Notes","Fill Notes with Switch back","Switch black","Return to work"})
            Check(!WindowReturn.Parse(request,out allowed,out command) && !allowed && command==null,"Reserved unrelated text: "+request);
        foreach(var item in new[]{
            new[]{"切回上一个窗口，然后高亮备注。","备注",null},new[]{"请切回原窗口并在标题填入蓝色","标题","蓝色"},
            new[]{"返回之前的窗口，接着把备注改成 Red","备注","Red"},
            new[]{"切回上一个窗口，然后再备注填入red。","备注","red"},
            new[]{"Switch back to the previous window and highlight Notes.","Notes",null},
            new[]{"Please go back to the last window, then set First Name to Eddy","First Name","Eddy"},
            new[]{"Return to the other window and then fill Notes with Blue sky.","Notes","Blue sky"}}) {
            Check(WindowReturn.Parse(item[0],out allowed,out command) && allowed && command!=null &&
                command.Name==item[1] && command.Value==item[2],"Unexpected paired task: "+item[0]);
            var field=new Node { Name=item[1]+" 2",Role="field",Enabled=true,Editable=true,Id=2,RuntimeKey="a" };
            var scene=new Shot();
            scene.Nodes.Add(field);
            Check(command.Bind(scene)==null,"Partial field-name match");
            field.Name=item[1].ToLowerInvariant();
            var step=command.Bind(scene);
            Check(step!=null && step.Id==2 && step.Op==(item[2]==null?"highlight":"set") &&
                step.Text==(item[2]??""),"Wrong field operation");
            field.ValueClipped=true;
            Check(command.Bind(scene)==null,"Clipped value accepted");
            field.ValueClipped=false;
            scene.Nodes.Add(new Node { Name=item[1],Role="field",Enabled=false,Id=3 });
            Check(command.Bind(scene)==null,"Duplicate name accepted");
        }
        Console.WriteLine("PASS bilingual paired-window grammar, corrections and literal field values");
    }

    static int Main(string[] args)
    {
        string path = Path.Combine(Path.GetTempPath(), "airpilot-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            if(args.Length==1 && args[0]=="--slow-final-only") {
                SlowFinalChecks();
                return 0;
            }
            if(args.Length==1 && args[0]=="--predecode-only") {
                EnglishPredecodeChecks();
                return 0;
            }
            if(args.Length==1 && args[0]=="--retire-only") {
                TaskStopCheck();
                WindowReturnCheck();
                RetireCommandsCheck();
                return 0;
            }
            if(args.Length==1 && args[0]=="--segments-only") {
                PortableChecks();
                PredecodeBoundaries();
                ResumedPredictions();
                SplitAtPauseCheck();
                QuickCorrectionCheck();
                FieldReplyCheck();
                BackgroundChecks();
                WhisperQueueCheck();
                ScrollCadenceCheck();
                DictationPrefixCheck();
                Console.WriteLine("PASS in-memory speech segmentation, preview queue, scroll cadence and long dictation");
                return 0;
            }
            if (args.Length == 1)
            {
                StreamSpeech(args[0], "zh-CN", "在标题填入周五例会，改成周一早会");
                StreamSpeech(args[0], "en-US", "Fill title with Friday meeting, change to Monday morning meeting");
                return 0;
            }
            foreach (var bad in new[]{ "https://example.org", "file:///C:/x", "http://localhost.example",
                "http://user@127.0.0.1", "http://127.0.0.1/api?secret", "http://127.0.0.1@remote.invalid/" })
                Rejected(() => new LoopbackWhisper(bad, "", "", "en-US"));
            EndpointCheck(false);
            EndpointCheck(true);
            PreparedClientCheck();
            PortableChecks();
            SplitAtPauseCheck();
            QuickCorrectionCheck();
            FieldReplyCheck();
            SpokenCorrections();
            OnePhraseCheck();
            Console.WriteLine("PASS one-phrase capture, ignored tail buffers and independent microphone cancellation");
            CommandFeedbackCheck();
            BackgroundChecks();
            OnsetTimestampCheck();
            PhraseOrderCheck(false, false);
            PhraseOrderCheck(true, false);
            PhraseOrderCheck(true, true);
            Console.WriteLine("PASS phrase IDs across delayed responses, empty transcripts and trailing speech");
            RestartCheck();
            WhisperQueueCheck();
            ScrollCadenceCheck();
            DictationPrefixCheck();
            TaggedPreviewCheck();
            TaggedRestartCheck();
            TaskStopCheck();
            WindowReturnCheck();
            RetireCommandsCheck();
            WhisperPreviewCheck(false, false);
            WhisperPreviewCheck(true, false);
            WhisperPreviewCheck(true, false, true);
            WhisperPreviewCheck(false, true);
            SeparateHints(false);
            SeparateHints(true);
            RecoverCommandHints(false);
            RecoverCommandHints(true);
            Console.WriteLine("PASS per-phrase preview recovery on shared and independent command decoders");
            EnglishPredecodeChecks();
            PrivateVoiceRoute(false);
            PrivateVoiceRoute(true);
            PrivateVoiceRoute(true, false);
            Console.WriteLine("PASS provisional phrase IDs, missed finals, cancellation in Partial and warm preview timing");
            Console.WriteLine("PASS independent hint streaming, late previews, unavailable hints and private routes");
            Console.WriteLine("PASS bounded previews, final priority, cancellation and preview failure fallback");
            MissingRecognizerCheck();
            File.WriteAllText(path, "invalid");
            Rejected(() => SpeechAudio.ReadFile(path));
            var pcm = Enumerable.Repeat((byte)60, 1600).ToArray();
            var silence = new byte[1600];
            var segments = new List<byte[]>();
            using (var gate = new SpeechSegments(true, segments.Add))
            {
                for (int i = 0; i < 10; i++) gate.Add(silence);
                Check(segments.Count == 0 && gate.Remaining() == null, "Silence sent");
                for (int i = 0; i < 8; i++) gate.Add(pcm);
                for (int i = 0; i < 15; i++) gate.Add(silence);
                Check(segments.Count == 1 && gate.Remaining() == null, "Speech boundary");
                gate.Add(pcm); gate.Add(pcm);
                Check(gate.Remaining().Length > 0, "Lost final segment");
            }
            SpeechCheck(path, "zh-CN", new[] { "高亮标题", "点击保存", "高亮备注", "在标题填入周五例会", "向下滚动", "切换窗口" }, true);
            SpeechCheck(path, "zh-CN", new[] { "勾选置顶", "取消勾选置顶", "勾选自动换行", "取消勾选自动换行" });
            SpeechCheck(path, "zh-CN", new[] { "放弃当前任务", "放弃这个任务", "放弃这一步" });
            SpeechCheck(path, "zh-CN", new[] {
                "把纯文本文档的正文填入浏览器的备注",
                "把浏览器中的代号追加到纯文本文档另起一行",
                "把另一个窗口的标题填入备注",
                "将记事本里的正文换行追加到当前窗口的描述",
                "从来源窗口的名称复制到这个窗口的标题",
                "请把别的窗口的主题写入备注",
                "把浏览器的代号追加到文本文档",
                "把Edge的名称复制到标题"
            });
            SpeechCheck(path, "zh-CN", new[] {
                "把代号复制到另一个窗口的备注",
                "将当前窗口的标题复制到另一窗口的描述",
                "请把名称复制到其他窗口的主题"
            });
            SpeechCheck(path, "en-US", new[] { "Highlight Title", "Click Save", "Highlight Notes", "Scroll down", "Switch windows",
                "Copy Code to Notes in another window", "Check Pin", "Uncheck Pin", "Check Word Wrap", "Uncheck Word Wrap" });
            SpeechCheck(path, "en-US", new[] { "Drop the current task", "Drop this task" });
            Console.WriteLine("PASS VoiceTests");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { File.Delete(path); }
    }
}
