// Supervised mic acceptance. No desktop automation, saved settings, recordings
// or transcript log. The self-test never constructs a form or a recognizer.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using System.Windows.Forms;
using AirPilot;

internal static class MicTrial
{
    const string Sense="http://127.0.0.1:18244/v1/audio/transcriptions";
    const string Whisper="http://127.0.0.1:18237/v1/audio/transcriptions";
    const int CaptureLimit=12000, DecodeLimit=20000;

    sealed class Item
    {
        internal bool Zh, Live, Exact;
        internal string Prompt, Result;
        internal int Index;
        internal long Delay=-1;
        internal string Group { get { return (Zh?"zh-CN":"en-US")+(Live?" continuous":" hold"); } }
        internal bool Rated { get { return Result!=null && Result!="SKIP" && Result!="CANCEL"; } }

        internal void Score(string text,long boundary,long final)
        {
            var shot=new Shot { Surface="practice" };
            var title=new Node { Id=1, Name=Zh?"标题":"Title", Role="field", Editable=true, Enabled=true,
                Value=Zh?"周五例会":"Friday meeting",RuntimeKey="title" };
            shot.Nodes.Add(title);
            shot.Nodes.Add(new Node { Id=2, Name=Zh?"备注":"Notes", Role="field", Editable=true, Enabled=true });
            shot.Nodes.Add(new Node { Id=3, Name=Zh?"保存":"Save", Role="button", Enabled=true });
            var prior=Index==8?new Step { Op="scroll", Amount=-1, Surface=shot.Surface }:
                new Step { Op="set",Id=1,Text=title.Value,Why=title.Name,Surface=shot.Surface,RuntimeKey=title.RuntimeKey };
            Func<string,Step> parse=s=>Local.StopWord(s)?new Step { Op="stop" }:Local.Parse(shot,s,prior);
            var expected=parse(Prompt);
            if(expected==null)throw new InvalidOperationException("Invalid reference prompt.");
            Exact=String.Equals(text,Prompt,StringComparison.Ordinal);
            Delay=boundary>=0 && final>=boundary?final-boundary:-1;
            if(String.IsNullOrWhiteSpace(text)) { Result="REFUSE"; return; }
            string request=SpokenCommand.Review(text);
            if(Local.Commands(request).Length!=1) { Result="WRONG_ACTION"; return; }
            var actual=parse(request);
            if(actual==null)Result="REFUSE";
            else if(actual.Op!=expected.Op || actual.Id!=expected.Id || actual.Amount!=expected.Amount)
                Result="WRONG_ACTION";
            else if(actual.Text!=expected.Text)Result=actual.Op=="set"?"WRONG_VALUE":"WRONG_ACTION";
            else Result="MATCH";
        }
    }

    static List<Item> Plan(string language,string mode)
    {
        var result=new List<Item>();
        foreach(bool live in new[]{false,true})
        foreach(bool zh in new[]{true,false}) {
            if(language!="both" && language!=(zh?"zh":"en"))continue;
            if(mode!="both" && mode!=(live?"continuous":"hold"))continue;
            // Share the benchmark's fixed corpus without running its synthesis entry point.
            var prompts=LocalSpeech.Prompts(zh);
            if(prompts.Length!=20)throw new InvalidOperationException("Expected 20 prompts.");
            for(int i=0;i<prompts.Length;i++)
                result.Add(new Item { Zh=zh,Live=live,Prompt=prompts[i],Index=i+1 });
        }
        return result;
    }

    static string Timing(IEnumerable<Item> rows)
    {
        var times=rows.Where(x=>x.Rated && x.Delay>=0).Select(x=>x.Delay).OrderBy(x=>x).ToArray();
        int n=times.Length;
        return n==0?"n=0":String.Format("n={0} P50={1} P95={2} ms",n,
            (times[(n-1)/2]+times[n/2])/2.0,times[(int)Math.Ceiling(.95*n)-1]);
    }

    static void Report(IEnumerable<Item> plan)
    {
        foreach(var group in plan.GroupBy(x=>x.Group)) {
            int rated=group.Count(x=>x.Rated);
            Func<int,string> rate=n=>rated==0?"NA":String.Format("{0}/{1} ({2:P1})",n,rated,(double)n/rated);
            Console.WriteLine("MANUAL {0} | rated {1}/{2} | exact {3} | candidate {4} | {5}",
                group.Key,rated,group.Count(),rate(group.Count(x=>x.Rated && x.Exact)),
                rate(group.Count(x=>x.Result=="MATCH")),Timing(group));
            Console.WriteLine(String.Join("  ",group.GroupBy(x=>x.Result??"UNTESTED").Select(g=>g.Key+"="+g.Count())));
        }
    }

    static bool Expired(long now,long end)
    {
        return end<0?now>=CaptureLimit:end>=CaptureLimit || now-end>=DecodeLimit;
    }

    sealed class Attempt : IDisposable
    {
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly VoiceInput voice;
        readonly Action<Action<byte[]>,Func<bool>,bool> read;
        readonly Item item;
        volatile bool stopped,failed,timedOut,canceled;
        int capturing,finals;
        long boundary=-1,finalAt;
        string transcript;
        internal long End { get { return Interlocked.Read(ref boundary); } }

        internal Attempt(Item row,Action<Action<byte[]>,Func<bool>,bool> reader)
        {
            item=row;
            read=reader;
            voice=new VoiceInput(Capture) { Language=row.Zh?"zh-CN":"en-US",Endpoint=row.Zh?Sense:Whisper,
                Model=row.Zh?"sensevoice":"whisper-1",WhisperPartials=row.Live,HintEndpoint=row.Live&&!row.Zh?Sense:null };
            // Exercise the same rolling decoder without treating a hypothesis as a result.
            if(row.Live)voice.Partial+=delegate {};
            voice.Final+=text=>{ finalAt=clock.ElapsedMilliseconds; transcript=text; finals++; };
            voice.Error+=delegate { failed=true; };
            voice.Stopped+=delegate { stopped=true; };
            voice.Start(row.Live);
        }

        void Boundary()
        {
            Interlocked.CompareExchange(ref boundary,clock.ElapsedMilliseconds,-1);
            if(End>=CaptureLimit)timedOut=true;
        }
        internal void Release() { if(!item.Live && End<0) { Boundary(); voice.Finish(); } }

        void Capture(Action<byte[]> send,Func<bool> stop,bool live)
        {
            // Cancellation can win before the capture worker even starts.
            if(Interlocked.CompareExchange(ref capturing,1,0)!=0)return;
            try {
                // Mirror the production VAD to release the device at the first
                // actual segment, before HTTP inference completes.
                using(var gate=live?new SpeechSegments(true,_=>Boundary()):null) {
                    read(pcm=>{
                        if(canceled || timedOut || (live && End>=0))return;
                        if(live)gate.Add(pcm);
                        if(!timedOut)send(pcm);
                    },()=>{
                        if(canceled || stop() || End>=0)return true;
                        if(clock.ElapsedMilliseconds<CaptureLimit)return false;
                        timedOut=true;
                        return true;
                    },live);
                }
                if(timedOut)throw new VoiceProblem("Capture timeout");
            } finally { Interlocked.Exchange(ref capturing,2); }
        }

        internal void Cancel()
        {
            canceled=true;
            Interlocked.CompareExchange(ref capturing,2,0);
            voice.Cancel();
        }

        internal bool Poll()
        {
            if(!stopped && !canceled && (timedOut || Expired(clock.ElapsedMilliseconds,End))) {
                timedOut=true; Cancel();
            }
            if((!canceled && !stopped) || Volatile.Read(ref capturing)==1)return false;
            if(timedOut || (finals>0 && Expired(finalAt,End)))item.Result="TIMEOUT";
            else if(canceled)item.Result="CANCEL";
            else if(failed)item.Result="ERROR";
            else if(finals==0)item.Result="REFUSE";
            else if(finals!=1)item.Result="WRONG_ACTION";
            else item.Score(transcript,End,finalAt);
            return true;
        }

        public void Dispose() { voice.Dispose(); transcript=null; }
    }

    sealed class TrialWindow : Form
    {
        readonly List<Item> plan;
        readonly Label prompt=new Label(),status=new Label();
        readonly Button record=new Button(),skip=new Button(),cancel=new Button();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=35 };
        Attempt active;
        int current;
        bool closing;

        internal TrialWindow(List<Item> rows)
        {
            plan=rows;
            Text="AirPilot · 真人麦克风验收 / Manual microphone trial";
            Font=new Font("Microsoft YaHei UI",10);
            AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(675,305);
            FormBorderStyle=FormBorderStyle.FixedDialog; MaximizeBox=false; KeyPreview=true;
            var info=new Label { Text="每次只读一句。失焦或 Esc 取消，录音最长 12 秒。仅连接可信的本机识别服务。"+
                "\nOne prompt per start. Esc or loss of focus cancels. No desktop actions or recording files." };
            info.SetBounds(18,12,642,55);
            prompt.SetBounds(18,70,642,74); prompt.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
            status.SetBounds(18,148,642,67);
            record.SetBounds(18,225,330,52); skip.SetBounds(360,225,130,52); cancel.SetBounds(500,225,155,52);
            skip.Text="跳过 / Skip"; cancel.Text="取消 / Cancel";
            Controls.AddRange(new Control[]{info,prompt,status,record,skip,cancel});
            record.MouseDown+=(s,e)=>{
                if(active!=null || current>=plan.Count || e.Button!=MouseButtons.Left || e.Clicks!=1)return;
                active=new Attempt(plan[current],Microphone.Read); skip.Enabled=false; cancel.Enabled=true;
                status.Text="录音中 / Recording";
                timer.Start();
            };
            record.MouseUp+=(s,e)=>{ if(active!=null && e.Button==MouseButtons.Left)active.Release(); };
            record.MouseCaptureChanged+=delegate { if(active!=null && !record.Capture)active.Release(); };
            skip.Click+=delegate { if(active==null && current<plan.Count) { plan[current].Result="SKIP"; Next(); } };
            cancel.Click+=delegate { if(active!=null)active.Cancel(); };
            Deactivate+=delegate { if(active!=null)active.Cancel(); };
            KeyDown+=(s,e)=>{ if(e.KeyCode==Keys.Escape && active!=null)active.Cancel(); };
            FormClosing+=(s,e)=>{ if(active!=null) { closing=true; active.Cancel(); e.Cancel=true; } };
            FormClosed+=delegate { timer.Dispose(); };
            timer.Tick+=delegate {
                if(active.Poll()) {
                    timer.Stop(); active.Dispose(); active=null;
                    Next();
                    if(closing)Close();
                } else if(active.End>=0)status.Text="已结束采音，等待本机转写 / Waiting for local transcription";
            };
            status.Text="请确认本机识别服务可信后再开始。 / Start only with trusted local services.";
            ShowPrompt();
        }

        void Next()
        {
            var row=plan[current++];
            status.Text=String.Format("{0}  #{1:00}   exact={2}   {3}   final={4}",
                row.Group,row.Index,row.Rated?(row.Exact?"yes":"no"):"NA",row.Result,row.Delay<0?"NA":row.Delay+" ms");
            Console.WriteLine(status.Text);
            ShowPrompt();
        }

        void ShowPrompt()
        {
            cancel.Enabled=false; record.Enabled=skip.Enabled=current<plan.Count;
            if(current==plan.Count) { prompt.Text="完成。关闭查看汇总。 / Done. Close for the console summary."; return; }
            var row=plan[current];
            prompt.Text=row.Group+"    "+row.Index+"/20\n"+row.Prompt;
            record.Text=row.Live?"点击开始，停顿后自动结束 / Start one phrase":"按住说话，松开结束 / Hold to talk";
        }
    }

    static void Check(bool ok) { if(!ok)throw new Exception("MicTrial self-test failed."); }

    static void SelfTest()
    {
        var rows=Plan("both","both");
        Check(rows.Count==80 && rows.All(x=>!x.Rated) && Timing(rows)=="n=0");
        foreach(var row in rows) { row.Score(row.Prompt,110,130); Check(row.Exact && row.Result=="MATCH" && row.Delay==20); }
        var one=rows[20];
        one.Score("Highlight Notes",10,14); Check(!one.Exact && one.Result=="WRONG_ACTION");
        one.Score("Highlight Title then click Save",10,13); Check(one.Result=="WRONG_ACTION");
        one.Score("Highlight Title.",10,18); Check(!one.Exact && one.Result=="MATCH");
        one.Score("",10,9); Check(one.Result=="REFUSE" && one.Delay==-1);
        rows[1].Score("在标题填入周日例会",1,2); Check(rows[1].Result=="WRONG_VALUE");
        rows[6].Score("向上滚动二格",1,8); Check(rows[6].Result=="WRONG_ACTION");
        rows[7].Score("再来一次",1,4); Check(rows[7].Result=="MATCH");
        rows[14].Score("点击保存",1,4); Check(rows[14].Result=="WRONG_ACTION");
        rows[0].Result="CANCEL"; rows[2].Result="SKIP";
        Check(!rows[0].Rated && !rows[2].Rated && Timing(new[]{rows[0],rows[1],rows[2],rows[6]})=="n=2 P50=4 P95=7 ms");
        Check(!Expired(11999,-1) && Expired(12000,-1) && Expired(12001,12000));
        Check(!Expired(23299,3300) && Expired(23300,3300));
        Console.WriteLine("PASS in-memory scoring, refusals, exclusions and timing. No microphone or human results.");
    }

    // Run the actual trial segmenter, loopback decoders, and scoring path
    // without creating a window or obtaining a microphone handle.
    static void Synthetic()
    {
        foreach(var row in Plan("both","both").Where(r=>r.Index==4)) {
            byte[] pcm;
            using(var synth=new SpeechSynthesizer())
            using(var buffer=new MemoryStream()) {
                var locale=row.Zh?"zh-CN":"en-US";
                synth.SelectVoice(synth.GetInstalledVoices().First(v=>v.Enabled && v.VoiceInfo.Culture.Name==locale).VoiceInfo.Name);
                synth.SetOutputToAudioStream(buffer,new SpeechAudioFormatInfo(16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                synth.Speak(row.Prompt);
                synth.SetOutputToNull();
                buffer.Write(new byte[32000],0,32000);
                pcm=buffer.ToArray();
            }
            using(var sent=new ManualResetEventSlim())
            using(var attempt=new Attempt(row,(send,stop,live)=>{
                for(int offset=0;offset<pcm.Length && !stop();offset+=1600) {
                    var block=new byte[1600];
                    Buffer.BlockCopy(pcm,offset,block,0,Math.Min(1600,pcm.Length-offset));
                    Thread.Sleep(50);
                    if(!stop())send(block);
                }
                sent.Set();
                while(!live && !stop())Thread.Sleep(10);
            })) {
                while(!attempt.Poll()) {
                    if(sent.IsSet && !row.Live)attempt.Release();
                    Thread.Sleep(15);
                }
                Console.WriteLine("SYNTHETIC {0} {1} {2} ms",row.Group,row.Result,row.Delay);
                Check(row.Result=="MATCH" && row.Delay>=0 && attempt.End>0 && attempt.End<CaptureLimit);
            }
        }
        Console.WriteLine("PASS synthetic hold and continuous trials. No human results.");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try {
            if(args.Length==1 && args[0]=="--self-test") { SelfTest(); return 0; }
            if(args.Length==1 && args[0]=="--synthetic") { Synthetic(); return 0; }
            if(args.Length!=3 || args[0]!="--manual" || !new[]{"zh","en","both"}.Contains(args[1]) ||
                !new[]{"hold","continuous","both"}.Contains(args[2])) {
                Console.WriteLine("No microphone access. Use MicTrial.ps1 for trial options."); return args.Length==0?0:2;
            }
            var plan=Plan(args[1],args[2]);
            var ports=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Where(e=>e.Address.Equals(IPAddress.Loopback)).Select(e=>e.Port).ToArray();
            if((plan.Any(x=>x.Zh || x.Live) && !ports.Contains(18244)) ||
                (plan.Any(x=>!x.Zh) && !ports.Contains(18237))) {
                Console.Error.WriteLine("Required loopback service missing. See MicTrial.ps1 help. No capture started.");
                return 1;
            }
            Application.EnableVisualStyles();
            using(var window=new TrialWindow(plan))Application.Run(window);
            Report(plan);
            return 0;
        } catch(Exception) { Console.Error.WriteLine("MicTrial could not complete. No transcript is logged."); return 1; }
    }
}
