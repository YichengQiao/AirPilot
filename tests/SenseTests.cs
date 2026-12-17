// Fixed synthetic recordings only. No microphone, desktop input or transcript logs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AirPilot;

internal static class SenseTests
{
    // Same fixed Mandarin and English prompts as the LocalSpeech benchmark.
    static readonly string[] Chinese = {
        "高亮标题", "在标题填入周五例会", "高亮备注", "点击保存", "聚焦备注",
        "向下滚动", "向上滚动一格", "再来一次", "撤销", "下一页",
        "下一个标签页", "放大", "取消", "刷新", "停止",
        "在备注填入明天上午十点", "在标题填入项目计划", "在备注填入三点开会", "改成周一早会", "向下滚动三格"
    };
    static readonly string[] English = {
        "Highlight Title", "Fill Title with Friday meeting", "Highlight Notes", "Click Save", "Focus Notes",
        "Scroll down", "Scroll up 1 step", "Again", "Undo", "Page down",
        "Next tab", "Zoom in", "Cancel", "Refresh", "Stop",
        "Fill Notes with tomorrow at ten in the morning", "Fill Title with Project plan",
        "Fill Notes with meeting at three", "Change to Monday morning meeting", "Scroll down 3 steps"
    };

    static readonly string[] Mixed = {
        "在标题填入 Blue","改成 Gold","在标题填入 Red","改成 A2","在标题填入 Old","在备注填入 New",
        "在备注填写 Project","填写 Project","在测试编号填入 B7","改成 B7",
        "在名称填入 Orange","在主题填写 Green","在状态填入 Pending","在标题填入 Report","改成 Z9","改成 K4",
        "在标题写入 Friday","改成 Monday","改成 Open","在备注输入 Team","在内容输入 Yellow"
    };

    // Protocol rejection tests use a new local TCP connection each time, without
    // allowing redirects, external host resolution or credential forwarding.
    static void Reject(Uri uri,string headers,int code,byte[] data=null,string route=null)
    {
        using(var client=new TcpClient(AddressFamily.InterNetwork)) {
            client.ReceiveTimeout=client.SendTimeout=5000;
            client.Connect(IPAddress.Loopback,uri.Port);
            using(var stream=client.GetStream()) {
                var request="POST "+(route??uri.AbsolutePath)+" HTTP/1.1\r\nHost: "+uri.Authority+
                    "\r\nConnection: close\r\nContent-Type: multipart/form-data; boundary=demo\r\n"+headers+
                    (data==null?"":"Content-Length: "+data.Length+"\r\n")+"\r\n";
                var head=Encoding.ASCII.GetBytes(request);
                stream.Write(head,0,head.Length);
                if(data!=null)stream.Write(data,0,data.Length);
                using(var reader=new StreamReader(stream,Encoding.ASCII)) {
                    var status=reader.ReadLine();
                    if(status==null || !status.StartsWith("HTTP/1.1 "+code+" ",StringComparison.Ordinal))
                        throw new Exception("Expected local refusal HTTP "+code);
                }
            }
        }
    }

    static byte[] Upload(byte[] wave,bool twice=false)
    {
        var head=Encoding.ASCII.GetBytes("--demo\r\nContent-Disposition: form-data; name=\"file\"; filename=\"fixture.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
        var tail=Encoding.ASCII.GetBytes("\r\n--demo--\r\n");
        using(var output=new MemoryStream()) {
            for(int i=0;i<(twice?2:1);i++) {
                if(i>0){output.WriteByte(13);output.WriteByte(10);}
                output.Write(head,0,head.Length);
                output.Write(wave,0,wave.Length);
            }
            output.Write(tail,0,tail.Length);
            return output.ToArray();
        }
    }

    static void Refusals(Uri endpoint)
    {
        Reject(endpoint,"Content-Length: 1\r\n",404,null,"/unexpected");
        Reject(endpoint,"Origin: https://example.invalid\r\nContent-Length: 1\r\n",403);
        Reject(endpoint,"Host: invalid\r\nContent-Length: 1\r\n",403);
        Reject(endpoint,"Transfer-Encoding: chunked\r\n",400);
        Reject(endpoint,"Content-Length: 3\r\nContent-Length: 3\r\n",400);
        Reject(endpoint,"Content-Length: 2097153\r\n",413);
        Reject(endpoint,"",400,Upload(new byte[64]));
        var wav=SpeechAudio.Wave(new byte[3200]);
        Reject(endpoint,"",400,Upload(wav,true));
        wav[22]=2;
        Reject(endpoint,"",400,Upload(wav));
        Reject(endpoint,"",400,Upload(SpeechAudio.Wave(new byte[SpeechAudio.BytesPerSecond*60+2])));
        Console.WriteLine("PASS 10 malformed, over-limit or non-local browser requests rejected.");
    }

    static byte[] Synthesize(SpeechSynthesizer synth,string phrase)
    {
        using(var output=new MemoryStream()) {
            synth.SetOutputToAudioStream(output,new SpeechAudioFormatInfo(16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
            synth.Speak(phrase);
            synth.SetOutputToNull();
            output.Write(new byte[32000],0,32000);
            return output.ToArray();
        }
    }

    static string Transcribe(string url,string locale,byte[] pcm,bool preRoll)
    {
        using(var stopped=new ManualResetEvent(false))
        using(var voice=new VoiceInput((send,stop,live)=>{
            // Listening already open. Feed the same initial silence as BrowserLab.
            if(preRoll)for(int i=0;i<8;i++)send(new byte[1600]);
            for(int at=0;at<pcm.Length && !stop();at+=1600) {
                var part=new byte[1600];
                Buffer.BlockCopy(pcm,at,part,0,Math.Min(1600,pcm.Length-at));
                send(part);
            }
        }) { Endpoint=url,Language=locale }) {
            var results=new List<string>();
            bool failed=false;
            voice.Final+=text=>results.Add(text);
            voice.Error+=text=>failed=true;
            voice.Stopped+=()=>stopped.Set();
            voice.Start(true);
            if(!stopped.WaitOne(50000))throw new TimeoutException("Local recognition timed out.");
            if(failed || results.Count>1)throw new Exception("Recognition failed or split one request.");
            return results.SingleOrDefault()??"";
        }
    }

    static string Compare(string input,string text,bool zh,bool mixed)
    {
        var scene=new Shot { Surface="fixture" };
        string name=zh?"标题":"Title";
        if(mixed) {
            var match=Regex.Match(input,@"^在(.+?)(?:填入|输入|填写|写入)");
            if(match.Success)name=match.Groups[1].Value;
        }
        var title=new Node { Id=1,Name=name,Enabled=true,Role="field",Editable=true,RuntimeKey="edit",Value="draft" };
        scene.Nodes.Add(title);
        if(!mixed) {
            scene.Nodes.Add(new Node { Id=2,Name=zh?"备注":"Notes",Enabled=true,Role="field",Editable=true });
            scene.Nodes.Add(new Node { Id=3,Name=zh?"保存":"Save",Enabled=true,Role="button" });
        }
        var previous=input=="再来一次" || input=="Again"?new Step { Op="scroll",Amount=-1,Surface=scene.Surface }:
            new Step { Op="set",Id=1,Text=title.Value,Why=title.Name,RuntimeKey=title.RuntimeKey,Surface=scene.Surface };
        Func<string,Step> parse=s=>Local.StopWord(s)?new Step {Op="stop"}:Local.Parse(scene,s,previous);
        var expected=parse(input);
        if(expected==null)throw new Exception("Invalid reference command.");
        var request=SpokenCommand.Review(text);
        var actual=parse(request);
        if(actual==null)return "refused";
        if(actual.Op!=expected.Op || actual.Id!=expected.Id || actual.Amount!=expected.Amount)return "wrong action";
        if(actual.Op=="set")actual.Text=SpokenCommand.DisplayValue(request,Rules.Bound(scene,actual),actual.Text);
        return actual.Text==expected.Text?"correct":"wrong value";
    }

    static int RunGroup(string url,bool zh,bool mixed,string[] phrases,bool preRoll=false)
    {
        string locale=zh?"zh-CN":"en-US";
        var times=new List<long>();
        var verdicts=new List<string>();
        int exact=0;
        using(var synth=new SpeechSynthesizer()) {
            var voice=synth.GetInstalledVoices().FirstOrDefault(v=>v.Enabled && v.VoiceInfo.Culture.Name==locale);
            if(voice==null)throw new Exception("Missing Windows "+locale+" synthesis voice.");
            synth.SelectVoice(voice.VoiceInfo.Name);
            foreach(var input in phrases) {
                var pcm=Synthesize(synth,input);
                var clock=Stopwatch.StartNew();
                string text=Transcribe(url,locale,pcm,preRoll);
                times.Add(clock.ElapsedMilliseconds);
                if(input==text)exact++;
                verdicts.Add(Compare(input,text,zh,mixed));
            }
        }
        times.Sort();
        int count=phrases.Length,correct=verdicts.Count(v=>v=="correct");
        Console.WriteLine("{0} {1} synthetic samples, exact text {2}, correct plans {3}, refused {4}, wrong values {5}, wrong actions {6}, P50/P95 {7}/{8} ms",
            mixed?"mixed":locale,count,exact,correct,verdicts.Count(v=>v=="refused"),verdicts.Count(v=>v=="wrong value"),
            verdicts.Count(v=>v=="wrong action"),times[(count-1)/2],times[(int)Math.Ceiling(.95*count)-1]);
        return count-correct;
    }

    static int Main(string[] args)
    {
        try {
            var url=new Uri(args[0]);
            if(url.Scheme!="http" || url.Host!="127.0.0.1" || url.AbsolutePath!="/v1/audio/transcriptions")
                throw new ArgumentException("Local endpoint required.");
            Refusals(url);
            int failures=RunGroup(args[0],true,false,new[]{"点击保存","向下滚动三格","停止"});
            failures+=RunGroup(args[0],false,false,new[]{"Click Save","Scroll down","Stop"});
            if(args.Contains("--benchmark")) {
                // The benchmark measures misses. Only the smoke tests gate readiness.
                foreach(bool preRoll in new[]{false,true}) {
                    Console.WriteLine("Synthetic leading silence before SpeechSegments: {0} ms",preRoll?400:0);
                    RunGroup(args[0],true,true,Mixed,preRoll);
                    RunGroup(args[0],true,false,Chinese,preRoll);
                    RunGroup(args[0],false,false,English,preRoll);
                }
            }
            return failures==0?0:1;
        } catch(Exception ex) { Console.Error.WriteLine(ex.Message);return 1; }
    }
}
