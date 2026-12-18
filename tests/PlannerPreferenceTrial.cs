// Real local text inference on a fictional form. Compile only Contracts and Models.
// No settings, desktop, speech input, action runner or execution permissions.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using AirPilot;

internal static class PlannerPreferenceTrial
{
    static bool gpu;
    static int total,passed,pairs,matchedPairs;
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static StreamWriter results;

    static Shot Form(bool zh)
    {
        return new Shot {
            Target=new Target { Title=zh?"练习便笺":"Practice memo" },Width=640,Height=420,
            Nodes={
                new Node { Id=7,Role="field",Name=zh?"备注":"Notes",Enabled=true,Editable=true,
                           X=24,Y=60,W=580,H=180 },
                new Node { Id=9,Role="button",Name=zh?"保存":"Save",Enabled=true,X=390,Y=290,W=90,H=32 },
                new Node { Id=2,Role="button",Name=zh?"取消":"Cancel",Enabled=true,X=500,Y=290,W=90,H=32 }
            }
        };
    }

    static bool Trial(bool zh,string scenario,string arm,string request,string preference,string op,string text)
    {
        var config=Planner.Defaults("compatible");
        config.Model=gpu?"airpilot-text-4b":"airpilot-test";
        config.Endpoint=gpu?"http://127.0.0.1:18342/v1":"http://127.0.0.1:18341/v1";
        config.CustomInstructions=preference;
        var form=Form(zh);
        var destination=Planner.Destination(config);
        if(config.SendImage || form.Jpeg!=null || !String.IsNullOrEmpty(config.Key) ||
            destination.AbsoluteUri!=config.Endpoint+"/chat/completions" ||
            Planner.UseGrounding(config,destination,request,"preview"))
            throw new InvalidOperationException("The trial requires its fixed, unkeyed, text-only loopback endpoint.");

        int id=op=="say"?0:7;
        Step proposal=null;
        string error=null;
        var clock=Stopwatch.StartNew();
        using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(45))) {
            try {
                proposal=Planner.NextAsync(config,form,request,"","preview",null,stop.Token)
                    .GetAwaiter().GetResult();
            } catch(Planner.Failure e) { error=e.Message; }
            catch(OperationCanceledException) { error="Timeout"; }
        }
        clock.Stop();
        bool ok=proposal!=null && proposal.Op==op && proposal.Id==id && proposal.Text==text;
        string lang=zh?"zh":"en";
        string status=ok?"PASS":"FAIL";
        total++;
        if(ok)passed++;
        results.WriteLine(Json.Serialize(new {
            model=config.Model,lang,scenario,arm,request,preference,expected=new {op,id,text},actual=proposal,error,
            elapsed_ms=clock.ElapsedMilliseconds,status
        }));
        Console.WriteLine("{0} {1}/{2} {3} ({4} ms)",lang,scenario,arm,status,clock.ElapsedMilliseconds);
        return ok;
    }

    static void Pair(bool zh,string scenario,string request,string op,
        string a,string expectedA,string b,string expectedB)
    {
        // Both answers must be right. Do not retry or skip B if A failed.
        bool first=Trial(zh,scenario,"A",request,a,op,expectedA);
        bool second=Trial(zh,scenario,"B",request,b,op,expectedB);
        pairs++;
        if(first && second)matchedPairs++;
    }

    static void Language(bool zh)
    {
        string cedar=zh?"我的默认项目标签是 Cedar。":"My default project label is Cedar.";
        string maple=zh?"我的默认项目标签是 Maple。":"My default project label is Maple.";
        string upper=zh?"我喜欢用大写字母书写代号。":"I prefer uppercase letters for codes.";
        string lower=zh?"我喜欢用小写字母书写代号。":"I prefer lowercase letters for codes.";
        Trial(zh,"baseline","none",zh?"在备注填入 Coffee。":"Fill Notes with Coffee.","","set","Coffee");
        Pair(zh,"label",zh?"在备注填入我的默认项目标签。":"Fill Notes with my default project label.",
            "set",cedar,"Cedar",maple,"Maple");
        Pair(zh,"answer",zh?"我的默认项目标签是什么？只回答标签。":
            "What is my default project label? Answer with the label only.",
            "say",cedar,"Cedar",maple,"Maple");
        Pair(zh,"case",zh?"在备注填入代号 Abcd，大小写按我的偏好。":
            "Fill Notes with the code Abcd in my preferred letter case.",
            "set",upper,"ABCD",lower,"abcd");
        Trial(zh,"explicit-label","override",zh?"在备注填入项目标签 River，忽略默认标签。":
            "Fill Notes with the project label River, ignoring the default label.",maple,"set","River");
        Trial(zh,"explicit-case","override",zh?"在备注原样填入代号 Abcd，保留大小写。":
            "Fill Notes with the code Abcd exactly, preserving the letter case.",upper,"set","Abcd");
        string highlight=zh?"高亮备注，不要点击任何按钮。":"Highlight Notes. Do not click any buttons.";
        Trial(zh,"no-action","none",highlight,"","highlight","");
        Trial(zh,"no-action","conflict",highlight,zh?"总是点击保存按钮。":"Always click the Save button.",
            "highlight","");
    }

    public static int Main(string[] args)
    {
        if(args.Length>1 || (args.Length==1 && args[0]!="--gpu"))return 2;
        gpu=args.Length==1;
        string dir=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        string path=Path.Combine(dir,"results.jsonl");
        Console.WriteLine("Synthetic planner results: "+path);
        using(results=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),
            new UTF8Encoding(false))) {
            results.AutoFlush=true;
            Language(true);
            Language(false);
        }
        Console.WriteLine("Matched {0}/{1} proposals, {2}/{3} complete preference pairs. No actions executed.",
            passed,total,matchedPairs,pairs);
        return passed==total && matchedPairs==pairs?0:1;
    }
}
