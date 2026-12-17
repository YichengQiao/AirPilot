// A/B runs against the same local VLM. A wrong proposal is scored and discarded.
// No arbitrary desktop window, foreground input, saved image or real account.
using AirPilot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

class VisionPractice
{
    static readonly CancellationToken Live=CancellationToken.None;
    static void Require(bool ok,string reason) { if(!ok) throw new Exception(reason); }
    static Target Bind(Process p,string language)
    {
        string title="AirPilot  /  "+(language=="zh"?"练习便笺":"Practice note");
        long birth=p.StartTime.ToUniversalTime().Ticks;
        for(int i=0; i<70; i++) {
            Thread.Sleep(100);
            Require(!p.HasExited,"Practice process exited.");
            var t=Desktop.Windows().SingleOrDefault(w=>w.Pid==p.Id && w.Born==birth && w.Title==title);
            if(t!=null) { Thread.Sleep(300); return t; }
        }
        throw new Exception("Cannot identify the new practice window.");
    }
    static int Run(string app,ModelConfig config,string language,List<long> times)
    {
        bool zh=language=="zh";
        string title=zh?"标题":"Title", notes=zh?"备注":"Notes", pin=zh?"置顶便笺":"Pin note", save=zh?"保存":"Save";
        var cases=new[] {
            new[]{zh?"把标题设为 Alpha":"Set the Title field to Alpha","set",title,"Alpha"},
            new[]{zh?"在备注中填写 Coffee":"Fill the Notes field with Coffee","set",notes,"Coffee"},
            new[]{zh?"请把这张便笺置顶":"Please pin this note","toggle",pin,""},
            new[]{zh?"高亮保存这张便笺的按钮":"Highlight the button that saves this note","highlight",save,""},
            new[]{zh?"把标题替换为 Beta":"Replace the title with Beta","set",title,"Beta"}
        };
        int passed=0;
        using(var p=Process.Start(new ProcessStartInfo(app,"--practice "+language){UseShellExecute=false})) {
            try {
                var target=Bind(p,language);
                foreach(var item in cases) {
                    var clock=Stopwatch.StartNew();
                    var shot=Desktop.Capture(target,config.SendImage,Live);
                    Require(!shot.Sensitive && (shot.Jpeg!=null)==config.SendImage,"Capture did not match the trial.");
                    var field=shot.Nodes.Single(n=>n.Name==item[2] && n.Enabled &&
                        (item[1]=="set"?n.Editable:item[1]=="toggle"?n.Role=="checkbox":n.Role=="button"));
                    Step step;
                    using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60))) {
                        try {
                            step=Planner.NextAsync(config,shot,item[0],"","background",null,deadline.Token).GetAwaiter().GetResult();
                        } catch(InvalidOperationException e) {
                            Console.WriteLine("MISS {0} {1} ms: {2}",item[0],clock.ElapsedMilliseconds,e.Message);
                            continue;
                        }
                    }
                    long ms=clock.ElapsedMilliseconds; times.Add(ms);
                    bool mark=item[1]=="highlight";
                    if(step.Id!=field.Id || (step.Op!=item[1] && !(mark && step.Op=="point")) || step.Text!=item[3]) {
                        Console.WriteLine("MISS {0} {1} ms: proposed {2} #{3}, expected {4} #{5}",
                            item[0],ms,step.Op,step.Id,item[1],field.Id);
                        continue;
                    }
                    Rules.Validate(shot,step);
                    if (!mark) {
                        Require(Desktop.Execute(shot,step,false,Live).Verified,"Unverified write. Stopped without retry.");
                        var next=Desktop.Capture(target,false,Live);
                        var result=Rules.Bound(next,step);
                        Require(result!=null && result.Name==field.Name &&
                            result.Value==(step.Op=="toggle"?"On":item[3]),"Incorrect read-back.");
                        foreach(var other in shot.Nodes.Where(n=>n.Editable && n.Id!=field.Id))
                            Require(next.Nodes.Single(n=>n.Id==other.Id).Value==other.Value,"Unintended field changed.");
                    }
                    passed++;
                    Console.WriteLine("PASS {0} {1} ms",item[0],ms);
                }
            } finally {
                if(!p.HasExited) { p.CloseMainWindow(); if(!p.WaitForExit(3000)) p.Kill(); }
            }
        }
        return passed;
    }
    static int Main(string[] args)
    {
        try {
            var config=Planner.Defaults("compatible");
            config.Endpoint="http://127.0.0.1:"+int.Parse(args[1])+"/v1";
            config.Model="airpilot-vision";
            foreach(bool image in new[]{false,true}) {
                config.SendImage=image;
                var times=new List<long>();
                Console.WriteLine(image?"Controls + image":"Controls only");
                int count=Run(args[0],config,"zh",times)+Run(args[0],config,"en",times);
                times.Sort();
                Console.WriteLine("Matched {0}/10. Valid proposals {1}/10. P50 {2} ms, P95 {3} ms.",count,times.Count,
                    times.Count==0?-1:times[(times.Count-1)/2],times.Count==0?-1:times.Last());
                Require(times.Count>0,"No valid proposals.");
            }
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e);return 1; }
    }
}
