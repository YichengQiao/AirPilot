// Optional paired measurement. Only the fixed synthetic transcripts and
// scores are exported. No audio is read from or written to a file.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AirPilot;

internal static partial class PortableSpeechTests
{
    const int Frame=SpeechAudio.BytesPerSecond/20;
    // Kind, Chinese, English, optionally a second utterance and the gap in ms.
    static readonly string[][] Commands={
        new[]{"guide","高亮备注","Highlight the Notes field"},
        new[]{"switch","切换窗口","Switch windows"},
        new[]{"title","在标题填入晨会纪要","Fill Title with Morning Report"},
        new[]{"notes","在备注填入周三下午","Fill Notes with Wednesday afternoon"},
        new[]{"number","在备注填入四十二","Fill Notes with forty two"},
        new[]{"negative","不要点击保存","Do not click Save"},
        new[]{"negative","不要勾选置顶","Don't check Pin"},
        new[]{"stop","停止","Stop"},
        new[]{"cancel","取消","Cancel"},
        new[]{"change","改成十一月八日","Change to November eighth"},
        new[]{"revise","在标题填入周二","Fill Title with Tuesday","改成周四","Change to Thursday","100"},
        new[]{"redirect","在备注填入夏天","Fill Notes with Summer","改填标题","Use Title instead","350"}
    };

    // Same clean 50 ms block boundaries as QuickAudioLab and SpokenDesktop.
    static int Edge(byte[] audio,bool first)
    {
        int end=0;
        var block=new byte[Frame];
        for(int i=0;i+Frame<=audio.Length;i+=Frame) {
            Buffer.BlockCopy(audio,i,block,0,Frame);
            if(SpeechAudio.MeanSquare(block)<180*180)continue;
            if(first)return i;
            end=i+Frame;
        }
        Check(end!=0,"Silent synthetic command.");
        return end;
    }

    static byte[] CommandAudio(string locale,string first,string next,int gap,double gain)
    {
        var audio=Synthesize(locale,first,true);
        if(gap!=0) {
            byte[] other=Synthesize(locale,next,true);
            int left=Edge(audio,false),right=Edge(other,true);
            Array.Resize(ref audio,left+gap*32+other.Length-right);
            Array.Clear(audio,left,gap*32);
            Buffer.BlockCopy(other,right,audio,left+gap*32,other.Length-right);
        }
        for(int i=0;i<audio.Length;i+=2) {
            int sample=(int)Math.Round(BitConverter.ToInt16(audio,i)*gain);
            audio[i]=(byte)sample;
            audio[i+1]=(byte)(sample>>8);
        }
        Array.Resize(ref audio,Edge(audio,false)+2*Frame);
        return audio;
    }

    static byte[] CommandFinal(byte[] audio,bool chinese,string profile,int skip)
    {
        var noise=profile=="Clean"?null:new SpeechBackground(profile);
        int starts=0,finals=0;
        byte[] final=null;
        using(var detector=new SpeechSegments(true,x=>{finals++;final=x;},started:()=>starts++,
            fastPreview:true,shareDecoder:true,screenBackground:true,padCommandLead:!chinese)) {
            var silence=new byte[Frame];
            Action<byte[]> send=b=>detector.Add(noise==null?b:noise.Mix(b));
            for(int i=0;i<10;i++)send(silence);
            Check(starts==0,"Idle background opened a command.");
            if(noise!=null) {
                noise.BeginClip();
                // Vary the random sequence and hum phase without delaying speech.
                noise.Mix(new byte[skip*2]);
            }
            for(int i=0;i<audio.Length;i+=Frame) {
                var block=new byte[Frame];
                Buffer.BlockCopy(audio,i,block,0,Frame);
                send(block);
            }
            for(int i=0;i<20;i++)send(silence);
            Check(starts==1 && finals==1 && detector.Remaining()==null && (noise==null || noise.Clipped==0),
                "Expected one complete unclipped command for "+profile);
        }
        return final;
    }

    static string LettersAndDigits(string text)
    {
        return new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    sealed class Score
    {
        internal int Raw,Processed,Filtered,Recovered,Regressed;
    }

    static void StudyLanguage(PortableSpeech client,bool cn,StringBuilder report)
    {
        string locale=cn?"zh-CN":"en-US",lang=cn?"zh":"en";
        var profiles=new[]{"Clean","Hiss","Hum"};
        var scores=profiles.Select(p=>new Score()).ToArray();
        for(int i=0;i<Commands.Length;i++) {
            var row=Commands[i];
            int col=cn?1:2;
            string first=row[col],next=row.Length>3?row[col+2]:"";
            int gap=next.Length==0?0:int.Parse(row[5],CultureInfo.InvariantCulture);
            string expected=first+(gap==0?"":(cn?"":" ")+next);
            // Balance all twelve combinations per language. Synthesize once
            // so each profile gets exactly the same speech and gain.
            double gain=new[]{1.0,0.75,0.50}[(i+(cn?0:1))%3];
            int skip=new[]{0,71,181,263}[(i+(cn?0:2))%4];
            var audio=CommandAudio(locale,first,next,gap,gain);
            for(int j=0;j<profiles.Length;j++) {
                string profile=profiles[j];
                var pcm=CommandFinal(audio,cn,profile,skip);
                var copy=(byte[])pcm.Clone();
                var filtered=CommandNoise.ForRecognition(pcm,CancellationToken.None);
                bool applied=!ReferenceEquals(pcm,filtered);
                Check(filtered.Length==pcm.Length && (profile!="Clean" || !applied),"Unexpected command processing.");
                // Even an unchanged clip gets two real worker requests.
                string raw=client.Transcribe(pcm,locale,CancellationToken.None);
                string processed=client.Transcribe(filtered,locale,CancellationToken.None);
                Check(copy.SequenceEqual(pcm),"Command processing mutated the original recording.");
                bool before=LettersAndDigits(raw)==LettersAndDigits(expected);
                bool after=LettersAndDigits(processed)==LettersAndDigits(expected);
                var score=scores[j];
                if(applied)score.Filtered++;
                if(before)score.Raw++;
                if(after)score.Processed++;
                if(!before && after)score.Recovered++;
                if(before && !after)score.Regressed++;
                report.AppendLine(string.Join("\t",lang+(i+1).ToString("00"),lang,profile,
                    gain.ToString("0.00",CultureInfo.InvariantCulture),skip,row[0],gap,pcm.Length/32,
                    applied?1:0,before?1:0,after?1:0,expected,Cell(raw),Cell(processed)));
            }
        }
        for(int j=0;j<profiles.Length;j++) {
            var s=scores[j];
            Console.WriteLine("Synthetic {0} {1} n={2} filtered={3} raw_match={4} processed_match={5} recovered={6} regressed={7}",
                lang,profiles[j],Commands.Length,s.Filtered,s.Raw,s.Processed,s.Recovered,s.Regressed);
        }
    }

    static string Cell(string text)
    {
        return text.Replace('\t',' ').Replace('\r',' ').Replace('\n',' ');
    }

    static void RunNoiseStudy(string app,string pack)
    {
        var report=new StringBuilder();
        report.AppendLine("id\tlang\tprofile\tgain\tnoise_skip\tkind\tgap_ms\tfinal_ms\tapplied\traw_match\tprocessed_match\texpected\traw\tprocessed");
        using(var client=new PortableSpeech(pack,CancellationToken.None,app))
        using(var worker=Process.GetProcessById(client.ProcessId)) {
            CheckChild(worker,app);
            NoListener(worker);
            StudyLanguage(client,true,report);
            StudyLanguage(client,false,report);
            CheckChild(worker,app);
            NoListener(worker);
            client.Dispose();
            Check(worker.WaitForExit(5000),"Speech worker did not stop.");
        }
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CommandNoiseStudy.tsv");
        File.WriteAllText(path,report.ToString(),new UTF8Encoding(false));
        Console.WriteLine("Synthetic command transcripts and whole-phrase scores: "+path);
    }
}
