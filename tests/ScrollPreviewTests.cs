// Real segmentation, queue, session and vote processing. Only the PCM source
// and decoder are in-memory stand-ins. No HTTP client or speech engine runs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AirPilot
{
    internal sealed class LoopbackWhisper
    {
        internal static Func<string> ReadHint;
        internal LoopbackWhisper(string endpoint,string key,string model,string language) {}
        internal string Transcribe(byte[] pcm,CancellationToken stop,bool preview=false)
        {
            stop.ThrowIfCancellationRequested();
            return preview?ReadHint():"Pause";
        }
    }

    static class ScrollPreviewTests
    {
        static void Check(bool ok,string message)
        {
            if(!ok)throw new Exception(message);
        }

        static void Progress(bool shared)
        {
            using(var detector=new SpeechSegments(true,a=>{})) {
                var sound=Enumerable.Repeat((byte)60,800).ToArray();
                for(int i=0;i<8;i++)detector.Add(sound);
                detector.Add(new byte[1600]);
                Check(detector.LastVoiced==6400,"A quiet frame advanced voiced progress.");
                detector.Add(sound);
                Check(detector.LastVoiced==8800,"Lost a fresh 25 ms frame.");
                for(int i=0;i<13;i++)detector.Add(new byte[1600]);
                Check(detector.LastVoiced==0,"Voiced progress crossed a phrase boundary.");
            }
            var queue=new WhisperQueue(!shared);
            var current=new byte[]{2};
            queue.Preview(new byte[]{1},1600);
            queue.Preview(current,2400);
            int voiced,id;
            int? preview;
            var data=shared?queue.Take(CancellationToken.None,out preview,out voiced):
                queue.TakePreview(CancellationToken.None,out id,out voiced);
            Check(data==current && voiced==2400,"Preview replacement mismatched audio and progress.");
        }

        // VoiceTests checks the sampling cadence. Here, synchronize each fake
        // reply to a real preview without assuming where the opening burst falls.
        static int[] ScrollSamples(bool shared,bool tail,int count)
        {
            var at=new List<int>();
            var sound=Enumerable.Repeat((byte)60,1600).ToArray();
            var quiet=new byte[sound.Length];
            int frame=0;
            using(var detector=new SpeechSegments(true,a=>{},a=>at.Add(frame),
                fastPreview:true,scrollControl:true,shareDecoder:shared)) {
                while(at.Count<count && frame<80) {
                    frame++;
                    detector.Add(tail && at.Count%2!=0?quiet:sound);
                }
            }
            Check(at.Count==count,"Missing opening scroll previews.");
            return at.ToArray();
        }

        static void Run(string mode,bool shared=false,bool failed=false,bool defer=false,string tail=null)
        {
            bool scroll=mode=="scroll";
            var motion=new ScrollMotion();
            var answers=tail!=null?new[]{"Scroll up","Scroll up","Scroll up",tail}:
                failed?new[]{"Scroll up","Scroll up",null}:
                new[]{"Scroll","Scroll up","","Scroll up","Scroll up"," \t ","Scroll up"};
            // Wait for each simulated response before emitting the next
            // preview. The normal latest-only queue must not skip the blank.
            int[] at=scroll?ScrollSamples(shared,tail!=null,answers.Length):
                mode=="dictation"?new[]{8,12,18,24,30,36,42}:new[]{10,16,22,28,34,40,46};
            int calls=0,finals=0,misses=0,trial=-1,opening=-1;
            string error=null;
            Action delayed=null;
            var shown=new List<string>();
            var tagged=new List<string>();
            var directions=new List<int>();
            using(var decoded=new AutoResetEvent(false))
            using(var delivered=new ManualResetEvent(false))
            using(var stopped=new ManualResetEvent(false))
            using(var input=new VoiceInput((send,stop,live)=>{
                var frame=Enumerable.Repeat((byte)60,1600).ToArray();
                var quiet=new byte[frame.Length];
                int count=0;
                for(int i=0;i<answers.Length;i++) {
                    while(count<at[i]) { send(tail!=null && i%2!=0?quiet:frame);count++; }
                    Check(decoded.WaitOne(3000),"Decoder did not receive a preview.");
                }
                Check(delivered.WaitOne(3000),"Missing final hint callback.");
            }) {
                Language="en-US",WhisperPartials=true,Endpoint="fixture",
                Model=shared?"sensevoice":"whisper-1",HintEndpoint=shared?null:"fixture-hints"
            }) {
                LoopbackWhisper.ReadHint=()=>{
                    var value=answers[Interlocked.Increment(ref calls)-1];
                    decoded.Set();
                    if(value==null)throw new VoiceProblem("Simulated preview failure");
                    return value;
                };
                if(defer)input.Post=callback=>{
                    // Queue the last, empty hint until its phrase has closed.
                    if(Volatile.Read(ref calls)==answers.Length && delayed==null) {
                        delayed=callback;delivered.Set();
                    } else callback();
                };
                input.Error+=message=>error=message;
                input.Stopped+=()=>stopped.Set();
                input.Partial+=text=>shown.Add(text);
                input.PhrasePartial+=(id,text)=>{
                    Check(id==1,"Preview lost its phrase ID.");
                    int slot=tagged.Count;
                    if(tail!=null && slot%2!=0)slot--; // Only silence since the preceding loud frame.
                    Check(input.ScrollVoiced==(scroll?at[slot]*1600:0),"Wrong voiced offset for preview.");
                    tagged.Add(text);
                    if(scroll) {
                        motion.Listen(id,ScrollSpeech.Control(text,true),false,voiced:input.ScrollVoiced);
                        int dir,version=motion.Plan(out dir);
                        directions.Add(dir);
                        if(text=="Scroll")opening=version;
                        if(dir!=0)trial=version;
                    }
                    if(Volatile.Read(ref calls)==answers.Length)delivered.Set();
                };
                input.PhraseMissed+=id=>misses++;
                input.PhraseReady+=(id,text)=>{if(id==1 && text=="Pause")finals++;};
                if(scroll)input.StartScrolling(CancellationToken.None,motion.Freeze);
                else if(mode=="dictation")input.StartDictation(CancellationToken.None);
                else input.Start(true);
                Check(stopped.WaitOne(10000) && error==null,"Session did not finish normally. "+error);
                if(defer) {
                    Check(delayed!=null,"Missing delayed callback.");
                    delayed();
                }
                var nonempty=answers.Where(a=>!string.IsNullOrWhiteSpace(a)).ToArray();
                Check(calls==answers.Length && input.OnsetVersion==1 && finals==1 && misses==0,
                    "A preview affected the onset or final transcript.");
                Check(input.ScrollVoiced==0,"Voiced offset escaped its callback.");
                Check(shown.SequenceEqual(nonempty),"An empty preview appeared in the public draft event.");
                if(!scroll || defer) {
                    Check(tagged.SequenceEqual(nonempty),"An empty preview escaped its live scrolling phrase.");
                    return;
                }
                Check(tagged.SequenceEqual(answers.Select(a=>(a??"").Trim())),"Lost or reordered empty scroll hint.");
                Check(directions.SequenceEqual(tail!=null?new[]{0,0,-1,0}:failed?new[]{0,-1,0}:new[]{0,0,0,0,-1,0,0}),
                    "Nonadjacent votes moved the page or a blank failed to revoke a pair.");
                Check(trial>=0 && !motion.Claim(trial),"An invalidated pair remained dispatchable.");
                if(!failed && tail==null)Check(motion.InspectedPair(ref opening)==0,"Old opening inspection survived a blank.");
            }
        }

        static int Main()
        {
            try {
                foreach(bool shared in new[]{false,true}) {
                    Progress(shared);
                    foreach(string tail in new[]{"","Scroll down","Stop","Pause"})Run("scroll",shared,tail:tail);
                    Run("scroll",shared);
                    Run("scroll",shared,true);
                    Run("scroll",shared,true,true);
                }
                Run("command");
                Run("dictation");
                Console.WriteLine("OK voiced scroll progress, quiet tails, revoked pairs, decoder failures, late callbacks, command and dictation isolation.");
                return 0;
            } catch(Exception error) { Console.Error.WriteLine(error.Message);return 1; }
        }
    }
}
