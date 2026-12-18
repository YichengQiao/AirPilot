using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AirPilot;

internal static partial class VoiceTests
{
    // 16 kHz mono. The seeded noise stays on through the speech, including
    // every byte of the real 650 ms tail. The harmonic signal is deliberately
    // weak enough to fall inside the candidate background band.
    static byte[] AmbientFrame(Random random,int hz,int frame,int amplitude=0)
    {
        var pcm=new byte[1600];
        for(int i=0;i<800;i++) {
            double t=2*Math.PI*(800*frame+i)/16000.0;
            double noise=hz<0?0:(2*random.NextDouble()-1)*Math.Sqrt(3)*(hz==0?215:45);
            if(hz>0)noise+=330*Math.Sin(hz*t+0.7);
            short sample=(short)Math.Round(noise+amplitude*(Math.Sin(147*t)+0.4*Math.Sin(294*t)));
            pcm[2*i]=(byte)sample;
            pcm[2*i+1]=(byte)(sample>>8);
        }
        return pcm;
    }

    static void BackgroundFrames(int hz)
    {
        var random=new Random(731+hz);
        var frames=new List<byte[]>();
        var finals=new List<byte[]>();
        int starts=0,drafts=0,predictions=0;
        using(var d=new SpeechSegments(true,finals.Add,_=>drafts++,()=>starts++,
            fastPreview:true,screenBackground:true)) {
            d.QuietTail+=_=>predictions++;
            Action<int> add=amplitude=>{
                byte[] pcm=AmbientFrame(random,hz,frames.Count,amplitude);
                frames.Add((byte[])pcm.Clone());
                d.Add(pcm);
            };
            for(int i=0;i<520;i++)add(0);
            Check(starts==0 && drafts==0 && finals.Count==0 && d.Remaining()==null,
                "Background alone started a command: "+hz);
            for(int phrase=1;phrase<=2;phrase++) {
                int begin=frames.Count-4;
                add(180);
                Check(starts==phrase-1,"One frame interrupted a command");
                add(180);
                Check(starts==phrase,"Delayed interruption under background: "+hz);
                for(int i=0;i<12;i++)add(0);
                Check(finals.Count==phrase-1,"Short gap split speech");
                for(int i=0;i<8;i++)add(180);
                int end=d.LastVoiced;
                for(int i=0;i<12;i++)add(0);
                Check(finals.Count==phrase-1 && d.LastVoiced==end && end==(frames.Count-begin-12)*1600,
                    "Background changed voiced progress or shortened the tail");
                add(0);
                Check(finals.Count==phrase && finals.Last().SequenceEqual(frames.Skip(begin).SelectMany(a=>a)) &&
                    d.Remaining()==null && predictions==0,"Changed PCM, predicted a nonzero tail or missed the boundary");
                for(int i=0;i<7;i++)add(0);
            }
            Check(starts==2 && drafts>0,"Lost a fresh command or produced extra onsets");
        }
    }

    // Feed the final emitted by the live detector to the actual pause parser.
    // Every background block exceeds the raw RMS threshold, including the
    // internal gap and all 13 frames of the real acoustic endpoint.
    static void BackgroundPause(int hz,int gap,bool multiple=false)
    {
        const int frame=1600,firstEnd=4+12;
        var random=new Random(731+hz);
        var blocks=new List<byte[]>();
        string label=hz+" Hz, gap="+(gap*50)+" ms, multiple="+multiple;
        Action<int,int> add=(count,volume)=>{
            for(int i=0;i<count;i++) {
                var block=AmbientFrame(random,hz,blocks.Count,volume);
                Check(SpeechAudio.MeanSquare(block)>=180*180,"Unexpected silent test frame "+label);
                blocks.Add(block);
            }
        };
        add(4,0);add(12,900);add(gap,0);add(10,900);
        if(multiple) { add(2,0);add(8,900); }
        add(13,0);
        var original=blocks.SelectMany(b=>b).ToArray();
        var finals=new List<byte[]>();
        int starts=0,predictions=0;
        using(var detector=new SpeechSegments(true,finals.Add,started:()=>starts++,screenBackground:true)) {
            detector.QuietTail+=_=>predictions++;
            foreach(var block in blocks) {
                Check(finals.Count==0,"Early noisy boundary "+label);
                detector.Add(block);
            }
            Check(starts==1 && predictions==0 && finals.Count==1 && finals[0].SequenceEqual(original) &&
                detector.Remaining()==null,"Noisy command changed PCM, predicted silence or missed closure "+label);
        }
        byte[] pcm=finals[0],left,right;
        bool split=SpeechAudio.SplitAtPause(pcm,out left,out right);
        const string first="在备注填入green。",next="改填标题。",full="在备注填入green改填标题。";
        int calls=0;
        if(gap<2 || multiple) {
            Check(!split && left==null && right==null &&
                SpokenCommand.CheckPause(full,pcm,clip=>++calls==1?first:next)==null &&
                calls==0 && pcm.SequenceEqual(original),"Ambiguous noisy command was split "+label);
            return;
        }
        int cut=(firstEnd+gap)*frame;
        var expectedLeft=original.Take(cut).Concat(new byte[(13-gap)*frame]).ToArray();
        var expectedRight=new byte[4*frame].Concat(original.Skip(cut)).ToArray();
        Check(split && left.SequenceEqual(expectedLeft) && right.SequenceEqual(expectedRight) &&
            pcm.SequenceEqual(original),"Live and pause detectors disagree on a background frame "+label);
        var result=SpokenCommand.CheckPause(full,pcm,clip=>{
            Check(clip.SequenceEqual(++calls==1?expectedLeft:expectedRight),"Changed noisy recheck PCM "+label);
            return calls==1?first:next;
        });
        Check(calls==2 && result!=null && result.First==first && result.Next==next,
            "A corroborated field correction was lost in background noise "+label);
        calls=0;
        Check(SpokenCommand.CheckPause("在备注填入green，不要改填标题。",pcm,clip=>++calls==1?first:next)==null &&
            calls==0,"A recheck could override a negated command "+label);
        Check(SpokenCommand.CheckPause(full,pcm,clip=>++calls==1?first:"不要改填标题。")==null &&
            calls==2 && pcm.SequenceEqual(original),"A negated second half became an edit "+label);
    }

    // No HTTP listener, prewarm, partial decoder or final. Only give the
    // capture worker a few frames, then cancel before the first boundary.
    static void BackgroundRoute(bool english)
    {
        var random=new Random(91);
        using(var source=new BlockingCollection<Action<byte[]>>())
        using(var ui=new BlockingCollection<Action>())
        using(var input=new VoiceInput((send,stop,live)=>{
            source.Add(send);
            while(!stop())Thread.Sleep(1);
        }) {
            Endpoint="http://127.0.0.1:1",HintEndpoint=english?"http://127.0.0.1:2":null,
            Model=english?"whisper-1":"sensevoice",Language=english?"en-US":"zh-CN",
            LocalDictationPreviews=true,Post=ui.Add
        }) {
            int revoked=0,announced=0,frozen=0;
            input.RevokeInput=id=>()=>revoked++;
            input.PhraseStarted+=id=>announced++;
            for(int attempt=0;attempt<6;attempt++) {
                input.LocalDictationPreviews=attempt!=2;
                if(attempt==5)input.StartToggle(CancellationToken.None,_=>frozen++,(id,t,f,v)=>{});
                else if(attempt==4)input.StartScrolling(CancellationToken.None,_=>frozen++);
                else if(attempt==3)input.StartDictation(CancellationToken.None);
                else input.Start(true);
                Action<byte[]> send;
                Check(source.TryTake(out send,3000),"Missing in-memory capture");
                for(int i=0;i<4;i++)send(AmbientFrame(random,50,i));
                if(attempt<2) {
                    Check(input.OnsetVersion==attempt && revoked==attempt && ui.Count==0 && input.CommandLevel>0,
                        "Background revoked input or hid the real meter level");
                    send(AmbientFrame(random,-1,4,250));
                    Check(revoked==attempt,"Early interruption");
                    send(AmbientFrame(random,-1,5,250));
                }
                Check(input.OnsetVersion==attempt+1 && revoked==Math.Min(attempt+1,3) &&
                    frozen==Math.Max(0,attempt-3) && ui.Count==1,
                    "Lost synchronous revocation or changed custom/dictation/scroll/toggle behavior");
                if(attempt==1)Next(ui)();
                input.Cancel();
                Check(SpinWait.SpinUntil(()=>input.CaptureReleased,3000),"Capture remained open");
                while(ui.Count>0)Next(ui)();
                Check(announced==(attempt==0?0:1),"Canceled command escaped its generation");
            }
        }
    }

    // Four or more foreground frames end immediately before a 650 ms tail.
    // Use the same seeded white noise as the live tests. For hum, add just
    // the mains tone so that changing 50 to 60 Hz is an independent control.
    static byte[] AttenuationClip(int hz,int frames,int foreground)
    {
        const int frame=1600;
        var random=new Random(731);
        var pcm=new byte[frames*frame];
        for(int n=0;n<frames;n++) {
            bool strong=n>=frames-13-foreground && n<frames-13;
            var block=AmbientFrame(random,hz==0?0:-1,n,strong?4200:0);
            if(hz>0)for(int i=0;i<800;i++) {
                double t=(800*n+i)*2*Math.PI/16000;
                short sample=(short)(BitConverter.ToInt16(block,i*2)+Math.Round(330*Math.Sin(hz*t+0.7)));
                block[i*2]=unchecked((byte)sample);
                block[i*2+1]=unchecked((byte)(sample>>8));
            }
            Buffer.BlockCopy(block,0,pcm,n*frame,frame);
        }
        return pcm;
    }

    static void NoAttenuation(byte[] pcm,string label)
    {
        var copy=(byte[])pcm.Clone();
        var result=CommandNoise.ForRecognition(pcm,CancellationToken.None);
        Check(object.ReferenceEquals(result,pcm) && copy.SequenceEqual(pcm),
            "Expected the untouched original for "+label);
    }

    static void AttenuationChecks()
    {
        const int frame=1600,tail=13*frame;
        foreach(int hz in new[]{0,50,60}) {
            foreach(int frames in new[]{20,40,160}) {
                int voiced=frames==20?4:frames-17;
                var pcm=AttenuationClip(hz,frames,voiced);
                var original=(byte[])pcm.Clone();
                var output=CommandNoise.ForRecognition(pcm,CancellationToken.None);
                string label=hz+" Hz, "+frames+" frames";
                Check(output!=null && !object.ReferenceEquals(output,pcm) && output.Length==pcm.Length &&
                    pcm.SequenceEqual(original),"Missing independent full-size recognition copy "+label);
                int end=pcm.Length-tail,begin=end-voiced*frame;
                Func<byte[],long> floor=p=>SpeechAudio.MeanSquare(p.Skip(end).ToArray());
                Func<byte[],long> speech=p=>SpeechAudio.MeanSquare(p.Skip(begin).Take(end-begin).ToArray());
                // Require at least 3 dB less tail power and limit the loss
                // of foreground power to 3 dB. These checks do not score ASR.
                Check(floor(original)>0 && floor(output)*2<=floor(original),"No meaningful attenuation "+label);
                Check(speech(output)*2>=speech(original),"Strong foreground was suppressed "+label);
            }
            NoAttenuation(AttenuationClip(hz,40,0),"background alone "+hz);
            NoAttenuation(AttenuationClip(hz,20,3),"three foreground frames "+hz);
        }
        NoAttenuation(new byte[40*frame],"silence");
        NoAttenuation(AttenuationClip(-1,40,23),"clean command");
        NoAttenuation(AttenuationClip(0,19,4),"950 ms");
        NoAttenuation(AttenuationClip(0,161,144),"8050 ms");
        var hiss=AttenuationClip(0,40,23);
        NoAttenuation(hiss.Skip(2).ToArray(),"incomplete 50 ms frame");
        NoAttenuation(hiss.Skip(1).ToArray(),"incomplete PCM sample");
        NoAttenuation(hiss.Take(hiss.Length-frame).ToArray(),"only 600 ms of background");
        var quiet=(byte[])hiss.Clone();
        for(int i=quiet.Length-tail;i<quiet.Length;i+=2) {
            int sample=BitConverter.ToInt16(quiet,i)/5;
            quiet[i]=unchecked((byte)sample);
            quiet[i+1]=unchecked((byte)(sample>>8));
        }
        NoAttenuation(quiet,"quiet white tail");
        var transient=(byte[])hiss.Clone();
        int spike=transient.Length-6*frame+44;
        // One 2400-count impulse, still inside the low RMS band as a whole.
        transient[spike]=0x60;transient[spike+1]=0x09;
        NoAttenuation(transient,"transient within white tail");
        foreach(int from in new[]{0,50}) {
            var mixed=AttenuationClip(from,40,23);
            var other=AttenuationClip(60,40,23);
            int start=mixed.Length-7*frame;
            Buffer.BlockCopy(other,start,mixed,start,mixed.Length-start);
            NoAttenuation(mixed,"background changes from "+from+" to 60 Hz");
        }
        using(var stop=new CancellationTokenSource()) {
            var pcm=AttenuationClip(0,160,143);
            var original=(byte[])pcm.Clone();
            stop.Cancel();
            bool canceled=false;
            try { CommandNoise.ForRecognition(pcm,stop.Token); }
            catch(OperationCanceledException ex) { canceled=ex.CancellationToken==stop.Token; }
            Check(canceled && pcm.SequenceEqual(original),"Canceled recognition copy ignored the token or changed PCM");
        }
        Console.WriteLine("PASS bounded offline noise candidates, signal power, PCM identity, rejection and cancellation");
    }

    static void BackgroundChecks()
    {
        AttenuationChecks();
        foreach(int hz in new[]{0,50,60}) {
            BackgroundFrames(hz);
            foreach(int gap in new[]{0,1,2,7})BackgroundPause(hz,gap);
            BackgroundPause(hz,7,true);
        }
        Console.WriteLine("PASS noisy 100/350 ms correction gaps, unchanged PCM, ambiguous and negated edits refused");
        var random=new Random(19);
        var dc=Enumerable.Range(0,800).SelectMany(i=>BitConverter.GetBytes((short)180)).ToArray();
        foreach(var frame in new[]{dc,AmbientFrame(random,-1,0,250)}) {
            int onset=0;
            using(var d=new SpeechSegments(true,_=>{},started:()=>onset++,screenBackground:true)) {
                d.Add(frame);d.Add(frame);
                Check(onset==1,"Weak structured sound was treated as silence");
            }
        }
        BackgroundRoute(false);
        BackgroundRoute(true);
        Console.WriteLine("PASS low white noise, 50/60 Hz hum, weak speech, PCM, boundaries, cancellation and command scope");
    }
}
