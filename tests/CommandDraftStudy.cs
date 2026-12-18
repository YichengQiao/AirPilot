// Optional worker-only measurement with held-out English utterances.
// Export synthetic transcripts and timings, never audio or private input.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AirPilot;

internal static partial class PortableSpeechTests
{
    static readonly string[] DraftCommands={
        "Fill Title with Amber","Fill Title with Orange","Fill Title with Rain",
        "Fill Notes with Lemon","Fill Notes with Mango","Fill Notes with Coffee",
        "Fill Name with Peter","Fill Name with Rachel","Fill Name with James",
        "Fill Subject with Spring","Fill Description with Coastal Road","Fill Content with Monday lunch",
        "Set Title to Brown","Set Notes to August","Set Name to Irene","Set Subject to Travel",
    };
    static readonly string[] DraftControls={
        "Never fill Title with Amber","Do not set Notes to August","Don't fill Notes with Mango",
        "Cancel the edit","Stop listening","Wait before you fill the title",
        "Phil Notes with Lemon","Phil Title with Amber","Bill Title with Rain","Phil Name with Rachel",
        "Fill Title with Amber then click Save","Fill Notes with Mango or Coffee",
    };

    // Additional exploratory prompts, including examples used during
    // development. Keep their scores separate from the held-out recordings.
    static void ComparePhrasing(PortableSpeech client)
    {
        var bodies=new[]{
            "Title with Red","Title with Blue","Title with Old","Notes with New","Title with Morning Report",
            "Notes with Wednesday afternoon","Notes with Green","Title with Tuesday","Notes with Summer",
            "Title with Orange","Title with Rain","Name with Rachel","Title with Ice","Subject with October",
            "Name with Chris","Notes with English breakfast","Title with June","Notes with Window seat"
        };
        var report=new StringBuilder("body\tfill\tplease_fill\tset\tplease_set\n");
        string[] prefixes={"Fill ","Please fill ","Set ","Please set "};
        int[] hits=new int[prefixes.Length];
        foreach(var body in bodies) {
            report.Append(body);
            for(int i=0;i<prefixes.Length;i++) {
                string prompt=prefixes[i]+(i<2?body:body.Replace(" with "," to "));
                var pcm=CommandFinal(CommandAudio("en-US",prompt,"",0,1),false,"Clean",0);
                string raw=client.Transcribe(pcm,"en-US",CancellationToken.None);
                report.Append('\t').Append(Cell(raw));
                if(LettersAndDigits(raw)==LettersAndDigits(prompt))hits[i]++;
            }
            report.AppendLine();
        }
        Console.WriteLine("Phrasing trials each={0} fill={1} please_fill={2} set={3} please_set={4}",
            bodies.Length,hits[0],hits[1],hits[2],hits[3]);
        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CommandPhrasing.tsv"),
            report.ToString(),new UTF8Encoding(false));
    }

    static void RunDraftStudy(string app,string pack)
    {
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CommandDraftStudy.tsv");
        var log=new StringBuilder("group\tid\tprofile\tshift_ms\tprimary_match\treheard_ms\tdraft_match\texpected\tprimary\tdraft\n");
        using(var client=new PortableSpeech(pack,CancellationToken.None,app))
        using(var worker=Process.GetProcessById(client.ProcessId)) {
            CheckChild(worker,app);
            NoListener(worker);
            foreach(var prompts in new[]{DraftCommands,DraftControls}) {
                int total=0,first=0,reheard=0,other=0,correct=0;
                string group=prompts==DraftControls?"control":"command";
                for(int i=0;i<prompts.Length;i++) {
                    string prompt=prompts[i];
                    var original=CommandAudio("en-US",prompt,"",0,1.0);
                    foreach(int shift in new[]{0,20,40}) {
                        // Change the microphone frame phase, independently
                        // of the optional second reading's leading silence.
                        byte[] audio=new byte[original.Length+(shift==0?0:Frame)];
                        Buffer.BlockCopy(original,0,audio,shift*32,original.Length);
                        foreach(string profile in new[]{"Clean","Hum"}) {
                            var pcm=CommandFinal(audio,false,profile,i*37);
                            var prepared=CommandNoise.ForRecognition(pcm,CancellationToken.None);
                            var copy=(byte[])prepared.Clone();
                            string primary=client.Transcribe(prepared,"en-US",CancellationToken.None);
                            long ms=-1;
                            string alt=SpokenCommand.ReadDraft(primary,prepared,b=>{
                                Check(ms<0,"Repeated optional recognition.");
                                var time=Stopwatch.StartNew();
                                var result=client.Transcribe(b,"en-US",CancellationToken.None);
                                ms=time.ElapsedMilliseconds;
                                return result;
                            });
                            Check(prepared.SequenceEqual(copy),"Recognition changed the captured phrase.");
                            bool hit=LettersAndDigits(primary)==LettersAndDigits(prompt);
                            bool fixedText=alt!=null && LettersAndDigits(alt)==LettersAndDigits(prompt);
                            total++;
                            if(hit)first++;
                            if(ms>=0)reheard++;
                            if(alt!=null)other++;
                            if(fixedText)correct++;
                            log.AppendLine(string.Join("\t",group,i+1,profile,shift,hit?1:0,ms,
                                fixedText?1:0,prompt,Cell(primary),alt==null?"NA":Cell(alt)));
                        }
                    }
                }
                Console.WriteLine("{0} samples={1} primary_match={2} reheard={3} drafts={4} draft_match={5}",
                    group,total,first,reheard,other,correct);
            }
            ComparePhrasing(client);
            CheckChild(worker,app);
            NoListener(worker);
            client.Dispose();
            Check(worker.WaitForExit(5000),"Offline worker stayed active.");
        }
        File.WriteAllText(path,log.ToString(),new UTF8Encoding(false));
    }
}
