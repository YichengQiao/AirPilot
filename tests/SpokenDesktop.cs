// Requires the locally verified Whisper service. Both ends use synthetic
// fixtures. This entry point cannot open a microphone or inject global input.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed class SpokenDesktop
    {
        readonly BlockingCollection<byte[]> queue=new BlockingCollection<byte[]>();
        internal readonly Stopwatch elapsed=new Stopwatch();
        internal long SpeechEnd,ShortFrameEnd;
        internal int Starts, Finals, Hints;
        internal bool KeepAlive { get; set; }
        internal long StartTime, FirstHint;

        // Only the private hold-to-talk case arms this once. The application
        // still opens and seals its own non-continuous recording.
        int holdArmed,holdFrames;
        internal int HoldFrames { get { return Volatile.Read(ref holdFrames); } }
        internal void ArmHold()
        {
            if(!KeepAlive || queue.Count!=0 || Interlocked.CompareExchange(ref holdArmed,1,0)!=0)
                throw new InvalidOperationException("Unexpected synthetic hold state.");
            Volatile.Write(ref holdFrames,0);
        }
        internal void Capture(Action<byte[]> send, Func<bool> stop, bool continuous)
        {
            CaptureBlocks(send,stop,continuous,1600);
        }
        internal void CaptureShortFrames(Action<byte[]> send, Func<bool> stop, bool continuous)
        {
            CaptureBlocks(send,stop,continuous,800);
        }
        void CaptureBlocks(Action<byte[]> send, Func<bool> stop, bool continuous,int bytes)
        {
            if(!continuous) {
                if(bytes!=1600 || !KeepAlive || Interlocked.Exchange(ref holdArmed,0)!=1)
                    throw new Exception("Unarmed single recording.");
                PumpFrames((block,fromClip,first)=>{
                    send(block);
                    if(fromClip)Interlocked.Increment(ref holdFrames);
                },stop,bytes);
                return;
            }
#if AIRPILOT_LAB_NOISE
            // Only BrowserLab's explicitly requested private audio fixture
            // includes the mixer. Other test executables need no extra source.
            string[] args=Environment.GetCommandLineArgs();
            int test;
            bool bilingual,sense;
            if(!FixtureDesktop.PrivateWorker || args.Length!=14 || args[12]!="--worker" ||
                !int.TryParse(args[4],out test) || !bool.TryParse(args[7],out sense) || sense ||
                !bool.TryParse(args[8],out bilingual) ||
                !(bilingual?FixtureDesktop.IsSwitchCase(test):FixtureDesktop.IsOfflineCommandAudio(test)))
                throw new Exception("Background audio requires an approved private synthetic source.");
#if AIRPILOT_NOISE_HISS
            const string profile="Hiss";
#elif AIRPILOT_NOISE_HUM
            const string profile="Hum";
#elif AIRPILOT_NOISE_QUIET
            const string profile="Quiet";
#else
#error Unknown BrowserLab background profile
#endif
            var noise=new SpeechBackground(profile);
            int clips=0,queued=0,idle=0;
            try {
                PumpFrames((block,fromClip,first)=>{
                    if(first) { noise.BeginClip();clips++; }
                    if(fromClip)queued++;else idle++;
                    send(noise.Mix(block));
                },stop,bytes);
            } finally {
                Console.WriteLine("Voice noise profile={0} rate=16000 frame_ms={1} clips={2} clip_frames={3} "+
                    "idle_frames={4} samples={5} rms={6:F1} clipped={7} reference=clean",
                    profile,bytes/32,clips,queued,idle,noise.Samples,noise.Rms,noise.Clipped);
            }
#else
            PumpFrames((block,fromClip,first)=>send(block),stop,bytes);
#endif
        }

        // Mix only at delivery. Say measures and trims the unmodified source,
        // and KeepAlive supplies the rest of the real acoustic boundary.
        void PumpFrames(Action<byte[],bool,bool> deliver,Func<bool> stop,int bytes)
        {
            while(!stop()) {
                byte[] pcm;
                if(!queue.TryTake(out pcm,bytes/32)) {
                    if(KeepAlive && !stop())deliver(new byte[bytes],false,false);
                    continue;
                }
                // The UI may already be timing the next utterance while we
                // drain this one. Never let another Say reset playback time
                // or make a queued clip catch up by sending frames in a burst.
                var playback=Stopwatch.StartNew();
                for(int pos=0;pos<pcm.Length && !stop();pos+=bytes) {
                    int delay=(pos+bytes)/32-(int)playback.ElapsedMilliseconds;
                    if(delay>0)Thread.Sleep(delay);
                    var block=new byte[bytes];
                    Buffer.BlockCopy(pcm,pos,block,0,Math.Min(block.Length,pcm.Length-pos));
                    if(!stop())deliver(block,true,pos==0);
                }
            }
        }

        // Both clips are queued before playback. A shared Say stopwatch will
        // then be at least one clip old as the second clip starts, making its
        // frames arrive in a burst. No recognizer or audio device is involved.
        internal static void CheckQueuedClocks()
        {
            foreach(int frameMs in new[]{25,50}) {
                const int duration=200;
                var source=new SpokenDesktop();
                for(byte marker=1;marker<=2;marker++) {
                    var pcm=new byte[duration*32];
                    for(int j=1;j<pcm.Length;j+=2)pcm[j]=marker;
                    source.Say(pcm);
                }
                int frames=duration/frameMs,n=0;
                var at=new long[2*frames+1];
                var clock=Stopwatch.StartNew();
                source.PumpFrames((block,clip,first)=>{
                    if(!clip || first!=(n%frames==0) || block[1]!=1+n/frames)
                        throw new InvalidOperationException("Unexpected queued PCM frame or clip boundary.");
                    at[++n]=clock.ElapsedMilliseconds;
                },()=>n==2*frames || clock.ElapsedMilliseconds>5000,frameMs*32);
                if(n!=2*frames)throw new TimeoutException("Missing queued PCM frames.");
                // Measure from the previous clip's last delivery. A slow
                // host may run late, but no frame may be a full frame early.
                for(int i=0;i<2;i++)
                    for(int j=1;j<=frames;j++)
                        if(at[i*frames+j]-at[i*frames]<=(j-1)*frameMs)
                            throw new InvalidOperationException("Accelerated PCM playback in clip "+(i+1)+", frame "+j+".");
                Console.WriteLine("Queued PCM clocks frame_ms={0} clip_ms={1} first_ms={2} second_ms={3}",
                    frameMs,duration,at[frames],at[n]-at[frames]);
            }
        }

        static int LastLoudBlock(byte[] pcm,int bytes)
        {
            int end=0;
            for(int i=0;i+bytes<=pcm.Length;i+=bytes) {
                long energy=0;
                for(int j=i;j<i+bytes;j+=2) {
                    int sample=BitConverter.ToInt16(pcm,j);
                    energy+=sample*sample;
                }
                if(energy/(bytes/2)>=180*180)end=(i+bytes)/32;
            }
            return end;
        }
        internal void SayCommand(byte[] pcm)
        {
            if(!KeepAlive)throw new InvalidOperationException("A continuous source is required.");
            // Keep the full 650 ms acoustic boundary, including weak samples.
            // Only remove extra digital silence from the synthetic fixture.
            int count=(LastLoudBlock(pcm,1600)+650)*32;
            if(count<pcm.Length && Array.FindIndex(pcm,count,b=>b!=0)<0)Array.Resize(ref pcm,count);
            Say(pcm);
        }
        internal void Say(byte[] pcm,bool liveTiming=false)
        {
            Starts=Finals=Hints=0; StartTime=FirstHint=-1;
            // Preserve the published 50 ms deadline. Report finer acoustic
            // timing separately, without changing playback or the assertion.
            SpeechEnd=LastLoudBlock(pcm,1600);
            ShortFrameEnd=LastLoudBlock(pcm,800);
            if(SpeechEnd==0)throw new Exception("Silent fixture.");
            // Between live commands the capture loop supplies silence. Do not
            // let the next Say reset the clock of a preceding second of padding.
            if(liveTiming) {
                if(!KeepAlive)throw new Exception("A continuous silent source is required.");
                int count=Math.Min(pcm.Length,checked((int)(SpeechEnd+100)*32));
                Array.Resize(ref pcm,count);
            }
            elapsed.Restart();
            queue.Add(pcm);
        }
        internal static byte[] Synthesize(bool cn,string command=null)
        {
            using(var synth=new SpeechSynthesizer())
            using(var buffer=new MemoryStream()) {
                var installed=synth.GetInstalledVoices().FirstOrDefault(v=>v.Enabled &&
                    v.VoiceInfo.Culture.Name==(cn?"zh-CN":"en-US"));
                if(installed==null)throw new Exception("Missing test synthesis voice.");
                synth.SelectVoice(installed.VoiceInfo.Name);
                synth.SetOutputToAudioStream(buffer,new SpeechAudioFormatInfo(
                    16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                synth.Speak(command??(cn?"在标题填入周五例会，改成周一早会":
                    "Fill title with Friday meeting, change to Monday morning meeting"));
                synth.SetOutputToNull();
                buffer.Write(new byte[32000],0,32000);
                return buffer.ToArray();
            }
        }
        internal static int Run(bool cn)
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var source=new SpokenDesktop();
            var speech=new VoiceInput(source.Capture);
            var prefs=new Preferences{Chinese=cn,Locale=cn?"zh-CN":"en-US",Review=true,
                SpeechEndpoint="http://127.0.0.1:18237/v1/audio/transcriptions"};
            var host=new Cockpit(prefs,true,speech){ShowActivated=false,Topmost=false};
            speech.SpeechStarted+=delegate {source.Starts++;source.StartTime=source.elapsed.ElapsedMilliseconds;};
            speech.Partial+=text=>{ if(source.Hints++==0)source.FirstHint=source.elapsed.ElapsedMilliseconds; };
            speech.Final+=text=>{ source.Finals++; Console.WriteLine("ASR "+text); };
            speech.Error+=text=>Console.WriteLine("ASR error "+text);
            int status=1;
            host.Loaded+=async delegate {
                try {
                    var pcm=await Task.Run(()=>Synthesize(cn));
                    using(var p=Process.Start(new ProcessStartInfo(Path.GetFullPath("out/AirPilot.exe"),
                        "--practice "+(cn?"zh":"en")){UseShellExecute=false})) {
                        try {
                            await host.TestSpeech(source,p,pcm);
                            Console.WriteLine("PASS speech to desktop "+prefs.Locale);status=0;
                        } finally {
                            if(!p.HasExited) { p.CloseMainWindow();p.WaitForExit(2500); }
                        }
                    }
                } catch(Exception e) { Console.Error.WriteLine(e); }
                finally {host.Quit();app.Shutdown();}
            };
            app.Run(host);return status;
        }
    }

    internal sealed partial class Cockpit
    {
        internal async Task TestSpeech(SpokenDesktop audio,Process practice,byte[] pcm)
        {
            Target fixture=null;
            for(int i=0;i<60 && fixture==null;i++) {
                await Task.Delay(90);
                fixture=await Task.Run(()=>Desktop.Windows().SingleOrDefault(t=>t.Pid==practice.Id));
            }
            Check(fixture!=null,"Dedicated practice window");
            Select(fixture);SelectMode("background");
            string title=L("标题","Title"),notes=L("备注","Notes");
            Func<Task<Shot>> read=()=>Snapshot(fixture,false,CancellationToken.None);
            StartVoice(true,null);
            Check(live && voice.WhisperPartials,"Offline continuous input selected");
            input.Text=L("在标题填入 East，然后在备注填入 West","Fill Title with East, then fill Notes with West");
            Submit(true);
            await Until(()=>decision!=null);
            GroupButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>takeover.Armed && status.Text.StartsWith("2 / 2"));
            audio.Say(pcm);
            await Until(()=>audio.Starts==1 && job==null);
            long interrupted=audio.elapsed.ElapsedMilliseconds;
            var state=await read();
            Check(audio.Finals==0 && Local.Find(state,title,true).Value=="East" &&
                Local.Find(state,notes,true).Value=="","Speech onset stopped step two before the first final");
            long firstMark=-1;
            for(int i=0;i<600 && decision==null;i++) {
                if(overlay!=null && audio.Finals==0 && firstMark<0)firstMark=audio.elapsed.ElapsedMilliseconds;
                await Task.Delay(20);
            }
            long review=audio.elapsed.ElapsedMilliseconds;
            string expected=L("周一早会","Monday morning meeting");
            Console.WriteLine("Onset {0} ms, interrupted {1} ms, first partial {2} ms, first mark {3} ms, end {4} ms, review {5} ms, end to review {6} ms",
                audio.StartTime,interrupted,audio.FirstHint,firstMark,audio.SpeechEnd,review,review-audio.SpeechEnd);
            Check(audio.Hints>0 && audio.Finals==1 && decision!=null && proposal.Op=="set" &&
                proposal.Text==expected && Rules.Bound(reviewing,proposal).Name==title,"One corrected approval on the right field");
            state=await read();
            Check(Local.Find(state,title,true).Value=="East" && Local.Find(state,notes,true).Value=="",
                "No write from a partial or an unapproved final");
            Accept();await Until(()=>job==null);
            Check(Local.Find(await read(),title,true).Value==expected,"Read back the approved spoken correction");
            input.Text=L("改成 Green","Change to Green");
            Submit(true); await Until(()=>decision!=null);
            Check(proposal.Text=="Green" && live && Rules.Bound(reviewing,proposal).Name==title,
                "Typed correction stays in the listening session");
            Accept();await Until(()=>job==null);
            Stop();
            state=await read();
            Check(!live && !recording && Local.Find(state,title,true).Value=="Green" &&
                Local.Find(state,notes,true).Value=="","Only the approved field changed");
        }
    }
}
