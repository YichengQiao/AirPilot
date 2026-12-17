using System;
using System.Reflection;

namespace AirPilot
{
    static class GuideAnchorTests
    {
        static int checks;
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception(reason);
            checks++;
        }
        static Shot Page()
        {
            var scene=new Shot {
                Left=-1620,Top=-110,Width=1200,Height=900,Sensitive=true,
                Surface="root|tab-5|doc-7|address-17",SheetName="Sheet 2",Jpeg=new byte[]{1,2,3},
                Target=new Target {Pid=41,Handle=99,Born=24680,Name="msedge",Title="Synthetic document"}
            };
            scene.Nodes.Add(new Node {Id=3,RuntimeKey="42,17",Name="Title",Role="field",Enabled=true,Editable=true,
                X=110,Y=230,W=200,H=52,Value="private-test-sample",ValueHash="original-digest"});
            scene.Nodes.Add(new Node {Id=2,RuntimeKey="42,12",Name="Title",Role="text",Enabled=true});
            scene.Nodes.Add(new Node {Id=1,RuntimeKey="42,10",Name="Save",Role="button",Enabled=true,
                X=25,Y=570,W=110,H=40});
            return scene;
        }
        static void Layout()
        {
            var first=Page();
            var anchor=GuideAnchor.Create(first,3);
            Check(anchor!=null && anchor.SamePlacement(first,first.Nodes[0]) && anchor.Unchanged(first,first.Nodes[0]),
                "A static label hid the named edit, or initial placement was lost");
            var next=Page();
            Check(!anchor.Moved(first.Target,-1620,-110,1200,900),"Stationary window reported as moving");
            Check(anchor.Moved(next.Target,15,15,1860,1200),"Cross-screen resize was lost");
            Check(!anchor.Moved(null,15,15,1860,1200) && !anchor.Moved(next.Target,15,15,0,1),
                "Invalid window accepted for relocation");
            foreach(Action<Target> replace in new Action<Target>[] {t=>t.Handle++,t=>t.Pid++,t=>t.Born++}) {
                var changed=Page().Target;
                replace(changed);
                Check(!anchor.Moved(changed,15,15,1860,1200),"Reused HWND or process accepted as relocation");
            }
            var n=next.Nodes[0];
            n.Id=12;
            next.Nodes.Add(new Node {Id=3,RuntimeKey="new",Name="Date",Role="field",Enabled=true,Editable=true});
            Check(anchor.Resolve(next)==n && anchor.SamePlacement(next,n),"Renumbering moved the marker to a reused ID");
            Check(!anchor.Unchanged(next,first.Nodes[0]),"A detached node represented the new frame");
            foreach(Action move in new Action[] {()=>next.Left=1520,()=>next.Top=-190,()=>next.Width=1800,
                ()=>next.Height=1250,()=>n.X+=130,()=>n.Y-=14,()=>n.W*=2,()=>n.H*=2}) {
                move();
                Check(anchor.Resolve(next)==n && !anchor.SamePlacement(next,n),"A changed coordinate was ignored");
                anchor.Placed(next,next.Nodes[2]);
                Check(!anchor.SamePlacement(next,n),"A different control updated the placement");
                anchor.Placed(next,n);
                Check(anchor.SamePlacement(next,n) && anchor.Unchanged(next,n),"Relayout changed the original value");
            }
            Check(!Rules.StillBound(first,next,new Step{Op="set",Id=3}),"The old write unexpectedly followed the guide");
            first.Nodes[0].Name="Other"; first.Target.Title="Changed"; first.Nodes.Clear();
            Check(anchor.Resolve(next)==n,"The original mutable scene was retained");
        }
        static void Identity()
        {
            foreach(Action<Shot> change in new Action<Shot>[] {
                s=>s.Target.Pid++,s=>s.Target.Handle++,s=>s.Target.Born++,s=>s.Target.Name="chrome",
                s=>s.Target.Title+=" copy",s=>s.Surface=s.Surface.Replace("tab-5","tab-6"),
                s=>s.Surface=s.Surface.Replace("address-17","address-18"),s=>s.SheetName="Sheet 3",
                s=>s.SheetName=null,s=>s.Sensitive=false,s=>s.Nodes[0].RuntimeKey="42,18",
                s=>s.Nodes[0].Name="TITLE",s=>s.Nodes[0].Role="combobox",s=>s.Nodes[0].Enabled=false,
                s=>s.Nodes[0].Editable=false,s=>s.Nodes[2].RuntimeKey="42,17",s=>s.Nodes[2].Id=3,
                s=>s.Nodes[2].Name="T_i.tle:",s=>s.Nodes[2].Name="Title",s=>s.Nodes.RemoveAt(0)
            }) {
                var anchor=GuideAnchor.Create(Page(),3);
                var next=Page(); change(next);
                Check(anchor.Resolve(next)==null && !anchor.SamePlacement(next,next.Nodes[0]) &&
                    !anchor.Unchanged(next,next.Nodes[0]),"A different, missing or ambiguous target was accepted");
            }
            var plain=Page(); plain.Sensitive=false; plain.SheetName=null;
            var a=GuideAnchor.Create(plain,3);
            plain.SheetName="";
            Check(a.Resolve(plain)==null,"Null and empty sheet identities collided");
            plain.SheetName=null; plain.Sensitive=true;
            Check(GuideAnchor.Create(Page(),1)!=null && a.Resolve(plain)==null,"New protected state was accepted");
            var b=Page(); b.Target.Title="A|B"; b.Surface="C";
            var escaped=GuideAnchor.Create(b,3); b.Target.Title="A"; b.Surface="B|C";
            Check(escaped.Resolve(b)==null,"Delimiters confused the identity");
        }
        static void Invalid()
        {
            Check(GuideAnchor.Create(null,3)==null && GuideAnchor.Create(Page(),0)==null &&
                GuideAnchor.Create(Page(),4)==null,"Unknown target accepted");
            foreach(Action<Shot> change in new Action<Shot>[] {
                s=>s.Target=null,s=>s.Target.Pid=0,s=>s.Target.Handle=0,s=>s.Target.Born=0,s=>s.Surface="",
                s=>s.Target.Name=null,s=>s.Target.Title=" ",s=>s.Nodes=null,s=>s.Nodes.Add(null),
                s=>s.Nodes[0].Name="",s=>s.Nodes[0].Name="...",s=>s.Nodes[0].Name=new string('x',180)+"…",
                s=>s.Nodes[0].Role=null,s=>s.Nodes[0].RuntimeKey="",s=>s.Nodes[0].Enabled=false,
                s=>s.Nodes[2].Name="Title",s=>s.Nodes[2].Id=3,s=>s.Nodes[2].RuntimeKey="42,17",
                s=>s.Nodes[0].X=-1,s=>s.Nodes[0].W=0,s=>s.Nodes[0].H=-1,s=>s.Nodes[0].Y=int.MaxValue,
                s=>s.Width=20,s=>s.Height=0,s=>s.Left=int.MaxValue
            }) {
                var page=Page();change(page);
                Check(GuideAnchor.Create(page,3)==null,"Invalid initial guide accepted");
            }
        }
        static void Values()
        {
            var sample=Page();
            var incomplete=GuideAnchor.Create(sample,3);
            incomplete.InvalidateReplies();
            incomplete.Placed(sample,sample.Nodes[0]);
            Check(incomplete.SamePlacement(sample,sample.Nodes[0]) && !incomplete.Unchanged(sample,sample.Nodes[0]),
                "A restored frame re-enabled replies after an incomplete walk.");
            foreach(Action<Node> change in new Action<Node>[] {
                n=>n.ValueHash="new digest",n=>n.ValueHash=null,n=>n.ValueClipped=true,
                n=>n.Value="different text",n=>n.Value=null
            }) {
                var a=GuideAnchor.Create(Page(),3);
                var now=Page();var n=now.Nodes[0];change(n);
                Check(a.Resolve(now)==n && !a.Unchanged(now,n),"A value edit lost the guide or inherited follow-up");
                a.Placed(now,n);
                Check(!a.Unchanged(now,n),"Redrawing approved the new value");
                var restored=Page();
                Check(a.Resolve(restored)==restored.Nodes[0] && !a.Unchanged(restored,restored.Nodes[0]),
                    "A value change followed by restoration was forgotten");
            }
            var page=Page(); var box=page.Nodes[0];
            box.Role="checkbox"; box.Editable=false; box.ValueHash=null; box.Value="Off";
            var check=GuideAnchor.Create(page,3);
            Check(check.Unchanged(page,box),"A checkbox without a provider digest lost its baseline");
            box.Value="On";
            Check(check.Resolve(page)==box && !check.Unchanged(page,box),"Missed a checkbox transition");
            var clipped=Page(); var field=clipped.Nodes[0];
            field.ValueClipped=true;
            var anchor=GuideAnchor.Create(clipped,3);
            field.ValueHash="different suffix";
            Check(!anchor.Unchanged(clipped,field),"A clipped preview hid a new suffix");
            field.ValueHash=null;
            Check(!GuideAnchor.Create(clipped,3).Unchanged(clipped,field),"Unverifiable clipped value accepted");
        }
        static void ExpectedWrite()
        {
            string hash;
            var before=Page();
            string value="周五 · Friday";
            var anchor=GuideAnchor.ExpectedEdit(before,before.Nodes[0],value,out hash);
            string independent;
            using(var sha=System.Security.Cryptography.SHA256.Create())
                independent=Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.Unicode.GetBytes(value)));
            Check(anchor!=null && hash==independent && before.Nodes[0].Value=="private-test-sample" &&
                before.Nodes[0].ValueHash=="original-digest","The proposed write changed its approved snapshot");
            var after=Page();
            var n=after.Nodes[0];
            n.Value=value;n.ValueHash=independent;
            Check(anchor.SamePlacement(after,n) && anchor.Unchanged(after,n),"Did not recognize a verified write");
            n.ValueHash="other";
            Check(!anchor.Unchanged(after,n),"Accepted a value with a different digest");
            n.ValueHash=independent;
            Check(!anchor.Unchanged(after,n),"Restoring a stale field revived the correction");
            Check(GuideAnchor.ExpectedEdit(before,after.Nodes[0],value,out hash)==null && hash==null &&
                GuideAnchor.ExpectedEdit(before,before.Nodes[2],value,out hash)==null &&
                GuideAnchor.ExpectedEdit(before,before.Nodes[0],"",out hash)==null,
                "An unrelated, non-editable or blank value produced a correction");
            foreach(var f in typeof(GuideAnchor).GetFields(BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance)) {
                var text=f.GetValue(anchor) as string;
                Check(text==null || (!text.Contains(value) && !text.Contains(independent)),
                    "Retained the replacement text or its plain value hash");
            }
        }
        static void Privacy()
        {
            var page=Page();var anchor=GuideAnchor.Create(page,3);
            foreach(var field in typeof(GuideAnchor).GetFields(BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance)) {
                Check(field.FieldType.IsPrimitive || field.FieldType==typeof(string),"Anchor retained an object graph");
                string text=field.GetValue(anchor) as string;
                if(text!=null)Check(!text.Contains(page.Nodes[0].Value) && !text.Contains(page.Nodes[0].ValueHash) &&
                    !text.Contains(page.Target.Title) && !text.Contains(page.Surface),"Anchor retained source text");
            }
        }
        static void Main()
        {
            Layout();Identity();Invalid();Values();ExpectedWrite();Privacy();
            Console.WriteLine("PASS {0} synthetic guide binding, layout, value and retention checks",checks);
        }
    }
}
