using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AirPilot
{
    static class TrailPlanTests
    {
        const string Goal="蓝色 \U0001F680";
        const string Initial="Base ";
        const string Suffix="note.";
        static int checks,failures;

        static void Check(bool ok,string why)
        {
            checks++;
            if(!ok) { failures++; Console.Error.WriteLine("FAIL "+why); }
        }
        static Node Control(int id,string name,string role="field",string value="")
        {
            var n=new Node { Id=id,Name=name,Role=role,Enabled=true,Editable=role=="field",Value=value,
                RuntimeKey="provider,"+id,X=20,Y=30*id,W=200,H=24 };
            if(n.Editable)using(var sha=SHA256.Create())
                n.ValueHash=Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(value)));
            return n;
        }
        static Shot Form(string title="",string notes=Initial,string pin="Off")
        {
            var s=new Shot { Target=new Target { Pid=17,Born=99,Handle=20,Name="fixture",Title="Form" },
                Surface="tab A | page 1",Left=-700,Top=100,Width=600,Height=480 };
            s.Nodes.Add(Control(1,"Title","field",title));
            s.Nodes.Add(Control(2,"Notes","field",notes));
            s.Nodes.Add(Control(3,"Pin note","checkbox",pin));
            s.Nodes.Add(Control(4,"Save","button"));
            s.Nodes.Add(Control(5,"Title","text")); // associated static label
            var code=Control(6,"Code","field","K7");code.Editable=false;
            s.Nodes.Add(code);
            return s;
        }
        static Step[] Goals()
        {
            return new[]{new Step { Op="set",Id=1,Text=Goal },new Step { Op="append",Id=2,Text=Suffix },
                new Step { Op="toggle",Id=3 },new Step { Op="click",Id=4 }};
        }
        static TrailPlan Plan(Shot scene,Step[] goals)
        {
            return TrailPlan.Create(scene,scene.Nodes.Take(4).ToArray(),goals);
        }
        static void Observe(TrailPlan plan,Shot scene,int focus=0,bool active=true)
        {
            var members=plan.Resolve(scene);
            if(members==null)throw new Exception("Lost a valid form");
            plan.Observe(members,focus,active);
        }

        static void Selection()
        {
            var s=Form();
            var automatic=new string[0];
            Func<Node,bool> eligible=n=>true;
            var fields=TrailPlan.Select(s,automatic,eligible);
            Check(fields.SequenceEqual(s.Nodes.Take(3)),"Automatic order, static label, read-only field or button");
            Check(TrailPlan.Select(s,automatic,n=>n.Id!=1).SequenceEqual(s.Nodes.Skip(1).Take(2)),
                "Did not honor provider scope");
            Check(TrailPlan.Select(s,automatic,n=>n.Id==2)==null,"Only one eligible field");
            var names=new[]{"No_tes：","&TITLE","Save"};
            var ordered=TrailPlan.Select(s,names,eligible);
            Check(ordered.SequenceEqual(new[]{s.Nodes[1],s.Nodes[0],s.Nodes[3]}),"Explicit order or label matching");
            Check(TrailPlan.Select(s,names,n=>n.Id!=2)==null,"Replaced an excluded explicit target");
            foreach(var invalid in new[]{null,new[]{"Title"},new[]{"Title","Unknown"},new[]{"Title","  "},
                new[]{"Title","Ti_tle:"},new[]{"Title","Notes","Save","Code","A","B","C"}})
                Check(TrailPlan.Select(s,invalid,eligible)==null,"Invalid explicit trail");
            s.Nodes.Add(Control(7,"Ti_tle:"));
            Check(TrailPlan.Select(s,names,eligible)==null,"Ambiguous normalized label");
            Check(TrailPlan.Select(s,automatic,eligible).SequenceEqual(s.Nodes.Skip(1).Take(2)),
                "Automatically selected one of two ambiguous fields");
            s=Form();s.Nodes[0].Name="标题";s.Nodes[1].Name="备注";s.Nodes[3].Name="保存";
            Check(TrailPlan.Select(s,new[]{"备注","标题","保存"},eligible).Select(n=>n.Id)
                .SequenceEqual(new[]{2,1,4}),"Chinese trail order");
            s=Form();
            for(int i=7;i<=11;i++)s.Nodes.Add(Control(i,"Field "+i));
            fields=TrailPlan.Select(s,automatic,eligible);
            Check(fields.Length==6 && fields.Select(n=>n.Id).SequenceEqual(new[]{1,2,3,7,8,9}),"Automatic six-item limit");
            Check(TrailPlan.Create(s,fields,null)!=null,"Rejected maximum size");
            Check(TrailPlan.Create(s,fields.Concat(new[]{s.Nodes.Last()}).ToArray(),null)==null,"Oversized plan");
        }

        static void Reject(string reason,Action<Shot> change)
        {
            var bad=Form();change(bad);
            Check(Plan(bad,null)==null,"Created trail with "+reason);
            Check(Plan(Form(),Goals()).Resolve(bad)==null,"Kept trail after "+reason);
        }
        static void Rejections()
        {
            var s=Form();
            Check(TrailPlan.Create(null,s.Nodes.Take(2).ToArray(),null)==null,"Missing scene");
            Check(TrailPlan.Create(s,null,null)==null && TrailPlan.Create(s,new[]{s.Nodes[0]},null)==null,"Missing members");
            Check(TrailPlan.Create(s,new[]{s.Nodes[0],s.Nodes[0]},null)==null,"Repeated member");
            Check(TrailPlan.Create(s,new[]{s.Nodes[0],Form().Nodes[1]},null)==null,"Member from another shot");
            Check(Plan(s,Goals().Take(3).ToArray())==null,"Mismatched step count");
            foreach(var label in new[]{"Password","API key","地址栏","验证码","Token","Pay","Submit","删除","Send"})
                Reject("protected label "+label,f=>f.Nodes[1].Name=label);
            Reject("empty label",f=>f.Nodes[1].Name="  ");
            Reject("malformed label",f=>f.Nodes[1].Name="N\ud800tes");
            Reject("bad digest",f=>f.Nodes[1].ValueHash=f.Nodes[0].ValueHash);
            Reject("clipped value",f=>f.Nodes[1].ValueClipped=true);
            Reject("missing runtime identity",f=>f.Nodes[2].RuntimeKey="");
            Reject("duplicate runtime identity",f=>f.Nodes[4].RuntimeKey=f.Nodes[3].RuntimeKey);
            Reject("duplicate ID",f=>f.Nodes[4].Id=2);
            Reject("duplicate label",f=>f.Nodes.Add(Control(7,"No_tes:")));
            Reject("disabled future member",f=>f.Nodes[3].Enabled=false);
            Reject("indeterminate toggle",f=>f.Nodes[2].Value="Indeterminate");
            Reject("off-window geometry",f=>f.Nodes[3].X=f.Width);
            Reject("zero-width field",f=>f.Nodes[0].W=0);
            Reject("unknown surface",f=>f.Surface=null);
            var steps=Goals();steps[0]=null;
            Check(Plan(s,steps)==null,"Missing goal");
            steps=Goals();steps[1].Id=1;
            Check(Plan(s,steps)==null,"Wrong goal identity");
            foreach(string op in new[]{"click","read","keys","highlight","toggle","type","scroll","drag"}) {
                steps=Goals();steps[0].Op=op;
                Check(Plan(s,steps)==null,"Invalid goal on editable field: "+op);
            }
            Check(TrailPlan.Create(s,new[]{s.Nodes[3],s.Nodes[0]},new[]{Goals()[3],Goals()[0]})==null,
                "Button before end");
            Check(Plan(Form("",new string('x',510)),Goals())==null,"Append beyond the snapshot limit");
            foreach(string text in new[]{"","   ","a\0b","a\nb","a\u202eb",new string('a',513)}) {
                steps=Goals();steps[0].Text=text;
                Check(Plan(s,steps)==null,"Unsafe goal text");
            }
        }

        static void Identity()
        {
            var plan=Plan(Form(),Goals());
            foreach(Action<Shot> change in new Action<Shot>[] {s=>s.Target.Handle++,s=>s.Target.Pid++,s=>s.Target.Born++,
                s=>s.Target.Title="Other",s=>s.Target.Name="Other",s=>s.Surface="tab B | page 1",
                s=>s.Surface="tab A | page 2",s=>s.Sensitive=true,s=>s.Nodes[0].Editable=false,
                s=>s.Nodes[1].RuntimeKey="replacement",s=>s.Nodes[3].Name="Archive",s=>s.Nodes.RemoveAt(3)}) {
                var bad=Form();change(bad);
                Check(plan.Resolve(bad)==null,"Window, page or future member changed");
            }
            var now=Form();
            now.Nodes.Reverse();
            foreach(var n in now.Nodes)n.Id+=20;
            var members=plan.Resolve(now);
            Check(members.Select(n=>n.Id).SequenceEqual(new[]{21,22,23,24}),"Bound by ordinal after reordering");
            Check(!plan.Place(now,members),"Renumbering moved a marker");
            now.Left-=30;now.Width+=40;members[1].Y+=3;
            Check(plan.Place(now,members) && !plan.Place(now,members),"Failed to remember new placement");
            Check(plan.Index==0 && plan.Revision==0,"A layout change navigated the trail");
            plan=Plan(Form(),Goals());
            Observe(plan,Form(Goal));
            var anchor=plan.Current;
            plan.Recheck();
            Observe(plan,Form(Goal));
            Check(plan.Index==0 && plan.Revision==1 && plan.Current==anchor,
                "An old utterance or match survived an interrupted observation");
            Observe(plan,Form(Goal));
            Check(plan.Index==1 && plan.Revision==2,"Fresh matches after relocation did not advance");
        }

        static void Matches()
        {
            var steps=Goals();
            var plan=Plan(Form(),steps);
            Check(plan.HasGoals && plan.Index==0 && plan.ChecksValue && !plan.Matched,"Initial goal");
            steps[0].Text="changed"; // navigation must use the originally reviewed goal
            Observe(plan,Form(Goal),4);
            Check(plan.Matched && plan.Index==0,"One transient sample or focus jumped a goal");
            Observe(plan,Form(Goal+"!"));
            Observe(plan,Form(Goal));
            Check(plan.Index==0,"Non-consecutive matches advanced");
            Observe(plan,Form(Goal),0,false);
            Observe(plan,Form(Goal));
            Check(plan.Index==0,"Paused sample counted toward confirmation");
            Observe(plan,Form(Goal));
            Check(plan.Index==1 && plan.Revision==1 && !plan.Matched,"Two fresh matches did not advance exactly once");
            Observe(plan,Form(Goal,Suffix));
            Observe(plan,Form(Goal,Suffix));
            Check(plan.Index==1 && !plan.Matched,"Append accepted only its suffix");
            Observe(plan,Form(Goal,Initial+Suffix));
            Observe(plan,Form(Goal,Initial+Suffix));
            Check(plan.Index==2 && !plan.Matched,"Exact append did not advance");
            Observe(plan,Form(Goal,Initial+Suffix,"On"));
            Check(plan.Index==2 && plan.Matched,"Toggle advanced early");
            Observe(plan,Form(Goal,Initial+Suffix,"On"));
            Check(plan.Index==3 && !plan.ChecksValue && !plan.Matched,"Final button inferred a click");
            Observe(plan,Form(Goal,Initial+Suffix,"On"),1);
            Check(plan.Index==3 && plan.Revision==3,"Final action wrapped around");
            plan.Seek(2);
            for(int i=0;i<3;i++)Observe(plan,Form(Goal,Initial+Suffix,"On"));
            Check(plan.Index==2 && plan.Matched,"Back immediately bounced to next");
            Observe(plan,Form(Goal,Initial+Suffix,"Off"));
            Observe(plan,Form(Goal,Initial+Suffix,"On"));
            Observe(plan,Form(Goal,Initial+Suffix,"On"));
            Check(plan.Index==3,"New edit did not re-arm a revisited goal");
            plan=Plan(Form(Goal),Goals());
            Observe(plan,Form(Goal));Observe(plan,Form(Goal));
            Check(plan.Index==0 && plan.Matched && plan.Revision==0,"Initial match skipped step one");
            Observe(plan,Form("editing"));Observe(plan,Form(Goal));Observe(plan,Form(Goal));
            Check(plan.Index==1,"Initial match did not re-arm after a real change");
            plan=Plan(Form(),Goals());
            for(int i=0;i<5;i++)Observe(plan,Form(Goal,Initial+Suffix));
            Check(plan.Index==1 && plan.Matched,"Skipped an already complete future step");
            plan.Seek(0);plan.Seek(2);plan.Seek(1);
            Observe(plan,Form(Goal,Initial+Suffix));Observe(plan,Form(Goal,Initial+Suffix));
            Check(plan.Index==1 && plan.Revision==4,"Manual reordering lost its selected goal");

            var on=Form("",Initial,"On");
            plan=TrailPlan.Create(on,new[]{on.Nodes[2],on.Nodes[0]},new[]{Goals()[2],Goals()[0]});
            Observe(plan,Form());Observe(plan,Form());
            Check(plan.Index==1 && plan.ChecksValue && !plan.Matched,"Toggle from On to Off or manual goal order");
            Observe(plan,Form(Goal));Observe(plan,Form(Goal));
            Check(plan.Index==1 && plan.Matched && plan.Revision==1,"Final value goal must not wrap or finish itself");
        }

        static void Focus()
        {
            var s=Form();
            var nodes=TrailPlan.Select(s,new[]{"Notes","Save","Title"},n=>true);
            var plan=TrailPlan.Create(s,nodes,null);
            Check(!plan.HasGoals && !plan.ChecksValue && plan.Current.Resolve(s)==s.Nodes[1],"Manual starting order");
            Observe(plan,Form(),4,false);Observe(plan,Form(),4);
            Check(plan.Index==0,"Existing focus overrode explicit order");
            Observe(plan,Form(),1);
            Check(plan.Index==2,"New focus ignored");
            plan.Seek(1);Observe(plan,Form(),1);
            Check(plan.Index==1,"Manual navigation overridden by unchanged focus");
            Observe(plan,Form(),2,false);Observe(plan,Form(),2);
            Check(plan.Index==1,"Paused focus replayed on resume");
            Observe(plan,Form(),0);Observe(plan,Form(),6);
            Check(plan.Index==1,"Unknown or unmarked focus jumped");
            var revised=Form();
            foreach(var n in revised.Nodes)n.Id+=40;
            Observe(plan,revised,42);
            Check(plan.Index==0 && plan.Current.Resolve(revised).Id==42,"Fresh focus ignored after renumbering");
            int revision=plan.Revision;
            plan.Seek(-1);plan.Seek(plan.Count);
            Check(plan.Index==0 && plan.Revision==revision,"Invalid manual navigation");
        }

        static void BackBeforeRefresh()
        {
            var plan=Plan(Form(),Goals());
            plan.Seek(1);
            Observe(plan,Form(),0,false);
            // The user finishes Title and clicks Back before a poll notices
            // the change. The first validated frame is still being painted.
            plan.Seek(0);
            Observe(plan,Form(Goal),0,false);
            Check(plan.Index==0 && plan.Matched,"Back did not see the freshly completed field");
            Observe(plan,Form(Goal));Observe(plan,Form(Goal));
            Check(plan.Index==0 && plan.Revision==2,"Back bounced from a value completed just before refresh");
            Observe(plan,Form("revising"));Observe(plan,Form(Goal));
            Check(plan.Index==0,"A new edit advanced on its first match after Back");
            Observe(plan,Form(Goal));
            Check(plan.Index==1 && plan.Revision==3,"Back permanently blocked progress after a new edit");
        }

        static void InvalidUnicode()
        {
            // The default UTF-16 hash replaces an unpaired surrogate with
            // U+FFFD. Never count that collision as evidence of exact text.
            foreach(string text in new[]{"A\ud800","\udc00A"}) {
                var steps=Goals();steps[0].Text=text;
                var plan=Plan(Form(),steps);
                if(plan!=null) {
                    string replacement=Encoding.Unicode.GetString(Encoding.Unicode.GetBytes(text));
                    Observe(plan,Form(replacement));Observe(plan,Form(replacement));
                    Check(plan.Index==0 && !plan.Matched,"An isolated surrogate matched a replacement character");
                }
                Check(plan==null,"Accepted an invalid UTF-16 set goal");
                steps=Goals();steps[1].Text=text;
                Check(Plan(Form(),steps)==null,"Accepted an invalid UTF-16 append suffix");
                Check(Plan(Form("",text),Goals())==null,"Accepted a malformed append source value");
                Check(Plan(Form(),Goals()).Resolve(Form(text))==null,"Accepted an invalid observed field value");
            }
        }

        static int Main()
        {
            Selection();Rejections();Identity();Matches();Focus();BackBeforeRefresh();InvalidUnicode();
            Console.WriteLine("{0} {1} in-memory walkthrough checks, {2} failures.",failures==0?"PASS":"FAIL",checks,failures);
            return failures==0?0:1;
        }
    }
}
