using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal static int CheckSequences()
        {
            var scene = new Shot { Left=-2350, Top=-240, Width=800, Height=600 };
            foreach(string name in new[]{"Title","Notes","标题","备注","Save","保存","Delete","Pin"})
            {
                bool field=scene.Nodes.Count<4;
                scene.Nodes.Add(new Node{Id=scene.Nodes.Count+1,Role=field?"field":name=="Pin"?"checkbox":"button",
                    X=31,Y=125,W=330,H=41,Name=name,Value=name=="Pin"?"Off":"",Editable=field,Enabled=true});
            }
            int f;
            var cases = new[]{
                "Fill Title with Studio, then fill Notes with 3 PM, then click Save",
                "Fill Title with Studio then fill Notes with 3 PM and then click Save",
                "在标题填入工作室，然后在备注填入下午三点，接着点击保存",
                "在标题填入工作室然后在备注填入下午三点再点击保存",
                "Fill Title with Monday, then toggle Pin, then click Save",
                "Highlight Title, then highlight Notes, then point at Save",
                "Fill Title with “Stop, then go”, then fill Notes with 1, then click Save",
                "在标题填入「现在，然后呢」，再在备注填入十点，然后点击保存"
            };
            foreach(string example in cases)
            {
                var plan=LocalSequence.Bind(scene,LocalSequence.Split(example),null,out f);
                Check(plan!=null && plan.Length==3 && f==0,"Three steps: "+example);
            }
            foreach(string one in new[]{"Fill Notes with alpha\r\nbeta","Fill Title with “Here, then there”",
                "在备注填入「早上吃饭，然后出门」","Set Title to Back then I lived in Shanghai", "在备注填入周五例会"})
                Check(LocalSequence.Split(one).Length==1,"Literal: "+one.Replace("\r\n","/"));
            foreach(string bad in new[]{"Fill Title with New, then click Delete","Fill Title with New, then click Missing",
                "Fill Title with New, then press ctrl+z","Click Save, then fill Title with New","Toggle Pin, then stop",
                "Fill Title with New, then append Title with more","Fill Notes with Done, then scroll down",
                "Fill Title with Stop, then","在标题填入会议，然后点击保存，然后在备注填入七点",
                "Highlight Notes, then highlight Notes","Point at Title, then toggle Save"})
                Check(LocalSequence.Bind(scene,LocalSequence.Split(bad),null,out f)==null,"Refused: "+bad);
            Check(LocalSequence.Bind(scene,new string[7],null,out f)==null,"Length cap");
            var spoken=Local.Parse(scene,"再备注填入明天上午 10 点",null);
            Check(spoken!=null && spoken.Id==4 && spoken.Text=="明天上午 10 点","Homophone preserves dictated text");
            Check(Local.Parse(scene,"再备填入周五",null)==null,"Homophone requires exact field name");
            scene.Nodes.Add(new Node {Id=9, Name="再备注",Editable=true, Enabled=true,Role="field"});
            Check(Local.Parse(scene,"再备注填入Hello",null).Id==9,"Literal field name wins");
            Check(Local.Parse(scene,"PageUp",null).Text=="pageup","Joined speech shortcut");
            foreach(double scale in new[]{1,1.25,1.5,2})
            {
                var n=scene.Nodes[0];
                var rect=Overlay.Marker(n,1/scale,1/scale);
                double x=scene.Left+(rect.X+rect.Width/2)*scale;
                double y=scene.Top+(rect.Y+rect.Height/2)*scale;
                Check(Math.Abs(x-(scene.Left+n.X+n.W*.5))<.01 && Math.Abs(y-(scene.Top+n.Y+n.H*.5))<.01,
                    "Negative screen origin at "+scale);
            }
            Console.WriteLine("PASS local sequence and marker checks");
            return 0;
        }

        async Task NextApproval()
        {
            var d=decision;
            Accept();
            await Until(()=>job==null || (decision!=null && decision!=d));
            Check(job!=null && decision!=null,"Waiting for another independent approval");
        }
        async Task ExerciseSequence()
        {
            string title=L("标题","Title"), notes=L("备注","Notes");
            string partial=L("在标题填入测试","Fill Title with Test");
            int saved=recent.Count;
            for(int i=0;i<20;i++)
            {
                input.Text=partial+i;
                Stop();
                input.Clear();
            }
            await Task.Delay(410);
            Check(overlay==null && pendingDraft==null && job==null,"Stopped drafts cannot reappear");
            suppressDraft=true;
            input.Text=partial;
            suppressDraft=false;
            await Task.Delay(350);
            Check(overlay==null && pendingDraft==null,"No automatic lookup for an external proposal");
            input.Clear();
            recording=true;
            input.Text=partial;
            await Until(()=>draftOverlay!=null);
            Check(overlay==draftOverlay && recent.Count==saved && decision==null && job==null,
                "Tentative voice text only showed a marker");
            Stop();
            Check(overlay==null,"Stop dismissed the local speech cue");
            string command=L("在标题填入项目复盘，然后在备注填入周五上午十点，然后点击保存",
                "Fill Title with Project review, then fill Notes with Friday at 10, then click Save");
            input.Text=command;
            await Until(()=>draftOverlay!=null);
            Check(overlay.MarkerCount==3 && job==null && recent.Count==saved,"Live draft marks all controls without submitting");
            await Snap("sequence-ready");
            await SendExample(command);
            Check(job==null && overlay!=null && overlay.MarkerCount==3,"Preview has three target markers");
            await Snap("sequence-preview");
            SelectMode("guide");
            await SendExample(command);
            Check(job==null && overlay!=null && overlay.MarkerCount==3,"Guide marks all three targets");
            var before=await Snapshot(target,false,CancellationToken.None);
            Check(before.Nodes.All(n=>!n.Editable || n.Value=="") && !before.Nodes.Any(n=>n.Name.Contains("·  1")),
                "Guide and preview left both fields blank and Save untouched");
            SelectMode("background");
            await SendExample(L("在标题填入错误，然后点击不存在的按钮","Fill Title with Wrong, then click Missing"));
            Check(decision==null && Local.Find(await Snapshot(target,false,CancellationToken.None),title,true).Value=="",
                "No partial edit or approval when a later command is invalid");
            await SendExample(command);
            await Snap("sequence-first");
            await NextApproval();
            await Snap("sequence-second");
            await NextApproval();
            await Snap("sequence-third");
            Accept();
            await Until(()=>job==null);
            var written=await Snapshot(target,false,CancellationToken.None);
            Check(Local.Find(written,title,true).Value==L("项目复盘","Project review") &&
                Local.Find(written,notes,true).Value==L("周五上午十点","Friday at 10") &&
                written.Nodes.Any(n=>n.Name.Contains("·  1")),"Exact field values and one save");
            await Snap("sequence-complete");
            string cancel=L("在备注填入下周见，然后点击保存","Fill Notes with See you next week, then click Save");
            await SendExample(cancel);
            await NextApproval();
            Stop();
            await Until(()=>job==null);
            var canceled=await Snapshot(target,false,CancellationToken.None);
            Check(Local.Find(canceled,notes,true).Value==L("下周见","See you next week") &&
                !canceled.Nodes.Any(n=>n.Name.Contains("·  2")),"Cancellation keeps only the accepted edit");
            await SendExample(command);
            Check(decision!=null,"Ready for stale-value test");
            var manual=Local.Parse(canceled,L("在标题填入手动编辑","Fill Title with Manual edit"),null);
            Check((await Task.Run(()=>Desktop.Execute(canceled,manual,false,CancellationToken.None))).Verified,
                "Simulated manual edit");
            Accept(); await Until(()=>job==null);
            var changed=await Snapshot(target,false,CancellationToken.None);
            Check(Local.Find(changed,title,true).Value==L("手动编辑","Manual edit") &&
                Local.Find(changed,notes,true).Value==L("下周见","See you next week") &&
                !changed.Nodes.Any(n=>n.Name.Contains("·  2")),"Stale approval stopped the whole remainder");
            await SendExample(cancel);
            await NextApproval();
            var earlier=await Snapshot(target,false,CancellationToken.None);
            var newText=Local.Parse(earlier,L("在备注填入已修改","Fill Notes with Latest edit"),null);
            Check((await Task.Run(()=>Desktop.Execute(earlier,newText,false,CancellationToken.None))).Verified,
                "Changed a previously approved field while Save was pending");
            Accept(); await Until(()=>job==null);
            var unsaved=await Snapshot(target,false,CancellationToken.None);
            Check(Local.Find(unsaved,notes,true).Value==L("已修改","Latest edit") &&
                !unsaved.Nodes.Any(n=>n.Name.Contains("·  2")),"Invalidated final Save after earlier field changed");
            await SendExample(L("在备注填入「先写，然后读」","Fill Notes with “Write, then read”"));
            Accept(); await Until(()=>job==null);
            Check(Local.Find(await Snapshot(target,false,CancellationToken.None),notes,true).Value==L("先写，然后读","Write, then read"),
                "Quoted separator preserved");
            await SendExample(L("在备注追加明天，然后切换开关置顶便笺，然后在标题填入完成",
                "Append Notes with tomorrow, then toggle Pin note, then fill Title with Complete"));
            await NextApproval();
            await NextApproval();
            Accept();await Until(()=>job==null);
            var mixed=await Snapshot(target,false,CancellationToken.None);
            Check(Local.Find(mixed,title,true).Value==L("完成","Complete") &&
                Local.Find(mixed,notes,true).Value==L("先写，然后读明天","Write, then readtomorrow") &&
                mixed.Nodes.Any(n=>n.Role=="checkbox" && n.Value=="On"),"Guard recognizes verified append and toggle");
            await ExerciseModelFollowUp();
        }
    }
}
