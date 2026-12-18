// Optional CPU microbenchmark. Only fixed, synthesized commands enter the
// recognizer. No microphone, desktop, worker IPC or scheduling changes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using AirPilot;

internal static partial class PortableSpeechTests
{
    sealed class Prefix
    {
        internal string Phrase,Digest,Baseline;
        internal bool Chinese,Toggle;
        internal int FrameMs,Target,Voiced,SourceAt;
        internal byte[] Pcm;
    }

    static Prefix[] ThreadPrefixes(bool cn,bool toggle,string phrase,int first,int second)
    {
        var audio=CommandAudio(cn?"zh-CN":"en-US",phrase,"",0,1);
        int bytes=toggle || !cn?Frame/2:Frame;
        int position=0,finals=0;
        var offers=new List<Prefix>();
        SpeechSegments detector=null;
        using(detector=new SpeechSegments(true,pcm=>finals++,pcm=>{
            offers.Add(new Prefix {Phrase=phrase,Chinese=cn,Toggle=toggle,FrameMs=bytes/32,
                Voiced=detector.LastVoiced/32,SourceAt=position/32,Pcm=pcm});
        },fastPreview:true,scrollControl:true,shareDecoder:true,fullDictation:toggle,
            shortFrames:bytes==Frame/2,toggleControl:toggle,padCommandLead:!cn,
            nativeScroll:!cn && !toggle,nativeEnglishDictation:!cn && toggle)) {
            // Same 100 ms of trailing samples as SpokenDesktop.Say(pcm,true).
            // Supply the idle blocks at virtual capture times before timing.
            const int idle=600*32;
            for(int start=-idle;start<audio.Length+1000*32;start+=bytes) {
                var block=new byte[bytes];
                if(start>=0 && start<audio.Length)Buffer.BlockCopy(audio,start,block,0,bytes);
                position=start+bytes;
                detector.AddAt(block,(long)(idle+position)*Stopwatch.Frequency/32000);
            }
        }
        Check(finals==1,"Expected one complete segment for "+phrase);
        // Voices can differ across systems. Prefer exact requested positions,
        // then the closest increasing pair of real callbacks. Report both.
        var pair=(from a in offers from b in offers where a.Voiced<b.Voiced
                  orderby (a.Voiced==first?0:1)+(b.Voiced==second?0:1),
                      Math.Abs(first-a.Voiced)+Math.Abs(second-b.Voiced),a.SourceAt,b.SourceAt
                  select new[]{a,b}).FirstOrDefault();
        Check(pair!=null,"Missing increasing preview pair for "+phrase);
        pair[0].Target=first;
        pair[1].Target=second;
        using(var hash=SHA256.Create())
            foreach(var p in pair)p.Digest=BitConverter.ToString(hash.ComputeHash(p.Pcm)).Replace("-","");
        return pair;
    }

    static void RunThreadStudy(string pack)
    {
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        var grid=new[]{
            ThreadPrefixes(false,false,"Scroll up",675,700),
            ThreadPrefixes(false,false,"Please scroll up",875,900),
            ThreadPrefixes(false,false,"Don't scroll up",675,700),
            ThreadPrefixes(true,false,"向上滚动",800,900),
            ThreadPrefixes(true,false,"请向上滚动",1150,1200),
            ThreadPrefixes(true,true,"勾选这个选项",1225,1375),
            ThreadPrefixes(false,true,"Check this box",825,975)
        };
        int[] order={4,5,6,6,5,4};
        int changes=0;
        var report=new StringBuilder();
        report.AppendLine("group\tthreads\tload_ms\tround_0_warmup\torder\tkind\tlang\tphrase\tpoint\t"+
            "frame_ms\trequested_ms\tvoiced_ms\tsource_ms\tpcm_ms\tsha256\twall_ms\tcpu_ms\ttext\tbaseline\tequal");
        using(SpeechPack.VerifyAndLock(pack,CancellationToken.None))
        using(var process=Process.GetCurrentProcess())
        for(int g=0;g<order.Length;g++) {
            var timer=Stopwatch.StartNew();
            using(var engine=new NativeSense(pack,order[g])) {
                double load=timer.Elapsed.TotalMilliseconds;
                for(int round=0;round<=6;round++) {
                    // Rotate commands, keep both snapshots in chronological
                    // order. CPU time is process-wide and coarse per sample.
                    int at=0;
                    for(int i=0;i<grid.Length;i++) {
                        var pair=grid[(i+round+g)%grid.Length];
                        for(int k=0;k<pair.Length;k++) {
                            var p=pair[k];
                            var before=process.TotalProcessorTime;
                            timer.Restart();
                            string text=engine.Transcribe(p.Pcm,p.Chinese);
                            timer.Stop();
                            double cpu=(process.TotalProcessorTime-before).TotalMilliseconds;
                            if(p.Baseline==null)p.Baseline=text;
                            bool same=p.Baseline==text;
                            if(!same)changes++;
                            report.AppendLine(string.Join("\t",g+1,order[g],load.ToString("F3"),round,++at,
                                p.Toggle?"toggle":"scroll",p.Chinese?"zh":"en",p.Phrase,k+1,p.FrameMs,p.Target,
                                p.Voiced,p.SourceAt,p.Pcm.Length/32,p.Digest,timer.Elapsed.TotalMilliseconds.ToString("F3"),
                                cpu.ToString("F3"),Cell(text),Cell(p.Baseline),same));
                        }
                    }
                }
            }
        }
        Console.Write(report.ToString());
        Check(changes==0,"A transcript differed from the first 4-thread reading. See the equal column.");
    }
}
