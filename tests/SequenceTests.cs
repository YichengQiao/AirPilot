using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AirPilot
{
    // No native code, foreground activation, input or UI Automation.
    static class SequenceTests
    {
        static int checks;

        static void Check(bool value,string why)
        {
            checks++;
            if(!value)throw new Exception(why);
        }

        static void Write(Node node,string value)
        {
            node.Value=value;
            using(var sha=SHA256.Create())
                node.ValueHash=Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(value)));
        }

        static Node Field(int id,string name,string value="")
        {
            var n=new Node { Id=id,Name=name,Role="field",RuntimeKey="field-"+id,Editable=true,Enabled=true,
                X=40,Y=30*id,W=240,H=25 };
            Write(n,value);
            return n;
        }

        static Shot View(string title="",string notes="")
        {
            var s=new Shot { Target=new Target { Handle=500,Pid=22,Born=1234,Name="fixture",Title="Form" },
                Surface="tab A",Left=-970,Top=180,Width=820,Height=500 };
            s.Nodes.Add(Field(1,"Title",title));
            s.Nodes.Add(Field(2,"Notes",notes));
            s.Nodes.Add(new Node { Id=3,Name="Save",Role="button",Enabled=true,RuntimeKey="save",X=40,Y=95,W=65,H=28 });
            s.Nodes.Add(new Node { Id=4,Name="Title",Role="text",Enabled=true,RuntimeKey="label" });
            s.Nodes.Add(new Node { Id=5,Name="Events",Role="text",Enabled=true,RuntimeKey="events" });
            return s;
        }

        static Step[] Plan()
        {
            return new[]{new Step {Op="set",Id=1,Text="East"},new Step {Op="set",Id=2,Text="West"},
                new Step {Op="click",Id=3}};
        }

        static void Transitions()
        {
            var plan=Plan();
            var start=View();
            var g=LocalSequence.Create(start,plan,true);
            Check(g!=null && g.Foreground && g.Count==3,"Expected a bound foreground plan");
            Check(!g.Matches(start,0) && !g.MatchesStep(plan[0],0) && !g.MatchesPartial(start,0,""),"Missing approval");
            g.Approved=true;
            Check(g.Matches(start,0) && g.MatchesStep(plan[0],0) && !g.Matches(start,1),"Invalid starting state");
            Check(!g.Matches(start,-1) && !g.Matches(start,3) && !g.Matches(null,0) &&
                !g.MatchesPartial(start,0,null) && !g.MatchesStep(null,0),"Invalid arguments");
            for(int i=0;i<2;i++) {
                for(int k=0;k<=plan[i].Text.Length;k++) {
                    string prefix=plan[i].Text.Substring(0,k);
                    var now=i==0?View(prefix):View("East",prefix);
                    now.Nodes[4].Name="Events "+k;
                    Check(g.MatchesPartial(now,i,prefix),"Rejected an approved prefix");
                    Check(g.Matches(now,i)==(k==0),"Partial text accepted as an untouched field");
                    Check(g.Matches(now,i+1)==(k==plan[i].Text.Length),"Advanced before exact read-back");
                    now.Nodes[i].ValueHash=View("unrelated").Nodes[0].ValueHash;
                    Check(!g.MatchesPartial(now,i,prefix),"Untrusted partial digest");
                }
            }
            var complete=View("East","West");
            Check(g.Matches(complete,2) && !g.MatchesPartial(complete,2,""),"Button confused with text");
            Check(!g.MatchesPartial(View("X"),0,"X") && !g.MatchesPartial(View("East!"),0,"East!") &&
                !g.MatchesPartial(View("Ea"),0,"E") && !g.MatchesPartial(View("Ea","W"),0,"Ea"),"Unapproved prefix or future edit");
            Check(!g.MatchesPartial(View("EAST","W"),1,"W"),"Prior result changed");
            var altered=View("East","W");
            altered.Nodes[0].ValueHash=start.Nodes[0].ValueHash;
            Check(!g.MatchesPartial(altered,1,"W"),"Completed digest changed");
            g.Approved=false;
            Check(!g.Matches(complete,2) && !g.MatchesPartial(View("E"),0,"E"),"Revocation ignored");

            var two=LocalSequence.Create(View(),new[]{new Step{Op="set",Id=1,Text="North"},Plan()[2]},true);
            two.Approved=true;
            Check(two.Matches(View("North"),1),"Expected North then Save");
            var edits=LocalSequence.Create(View(),Plan().Take(2).ToArray(),true);
            edits.Approved=true;
            Check(edits.MatchesPartial(complete,1,"West"),"Final write could not be verified");
        }

        static void Scope()
        {
            foreach(var change in new Action<Shot>[] {
                s=>s.Target.Handle++, s=>s.Target.Pid++, s=>s.Target.Born++, s=>s.Target.Name="other",
                s=>s.Target.Title="Other", s=>s.Surface="tab B", s=>s.SheetName="other", s=>s.Left++, s=>s.Top++, s=>s.Width++, s=>s.Height++,
                s=>s.Sensitive=true, s=>s.Target=null, s=>s.Nodes[1].Id=77, s=>s.Nodes[1].Name="Note",
                s=>s.Nodes[1].Enabled=false, s=>s.Nodes[1].Editable=false, s=>s.Nodes[1].ValueClipped=true,
                s=>s.Nodes[1].RuntimeKey="new", s=>s.Nodes[1].Role="document", s=>s.Nodes[1].X++, s=>s.Nodes[1].Y++,
                s=>s.Nodes[1].W++, s=>s.Nodes[1].H++, s=>s.Nodes[1].ValueHash=null,
                s=>s.Nodes[0].Name="Replacement", s=>s.Nodes[2].RuntimeKey="other",
                s=>s.Nodes[2].Value="new", s=>s.Nodes[2].ValueHash="bad", s=>s.Nodes[2].Name="Submit",
                s=>s.Nodes.Add(Field(6,"NOTES:")), s=>s.Nodes.Add(Field(6,"N_o_t_e_s")),
                s=>s.Nodes.Add(Field(1,"Other")), s=>s.Nodes[4].RuntimeKey=s.Nodes[2].RuntimeKey,
                s=>s.Nodes.Add(null), s=>s.Nodes.RemoveAt(2)
            }) {
                var original=View();
                var g=LocalSequence.Create(original,Plan(),true);
                g.Approved=true;
                // Mutating the caller's old object must not move the baseline.
                change(original);
                Check(!g.Matches(original,0),"Mutable starting snapshot changed the approval");
                var now=View("East","W");change(now);
                Check(!g.MatchesPartial(now,1,"W"),"Identity changed during text input");
            }
            foreach(var bad in new Action<Shot>[] {
                s=>s.Sensitive=true,s=>s.Target.Handle=0,s=>s.Target.Born=0,s=>s.Target.Pid=0,s=>s.Surface="",
                s=>s.Nodes[0].RuntimeKey="",s=>s.Nodes[1].RuntimeKey=s.Nodes[0].RuntimeKey,
                s=>s.Nodes[0].X=-1,s=>s.Nodes[0].H=0,s=>s.Nodes[0].W=900,s=>s.Nodes[0].ValueHash="tampered",
                s=>s.Nodes[1].Role="combobox",s=>s.Nodes.Add(Field(6,"title")),
                s=>s.Nodes[2].Role="link",s=>s.Nodes[2].Editable=true,
                s=>s.Nodes[1].Name="Password",s=>s.Nodes[0].Name="API_key",s=>s.Nodes[0].Name="Security Code",
                s=>s.Nodes[1].Name="验证码",s=>s.Nodes[0].Name="Address and search bar",s=>s.Nodes[2].Name="SUBMIT",
                s=>s.Nodes[2].Name="支付",s=>s.Nodes[0].Name="Title\u202e",s=>s.Nodes[0].Name="Title…",
                s=>s.Target.Name="pwsh.exe",s=>s.Nodes[2].Name="Buy now",s=>s.Nodes[2].Name="发布"
            }) {
                var s=View();bad(s);
                Check(LocalSequence.Create(s,Plan(),true)==null,"Accepted an unsafe binding");
            }
        }

        static void ImmutablePlan()
        {
            foreach(var mutate in new Action<Step>[] {
                s=>s.Op="append",s=>s.Id=1,s=>s.Text="East",s=>s.Amount=2,s=>s.X=10,s=>s.Y=10,
                s=>s.X2=10,s=>s.Y2=10,s=>s.Why="other",s=>s.RuntimeKey="other",s=>s.Surface="other"
            }) {
                var plan=Plan();
                var g=LocalSequence.Create(View(),plan,true);
                g.Approved=true;
                var other=Plan()[1];mutate(other);
                Check(!g.MatchesStep(other,1),"Substituted dispatched step");
                mutate(plan[1]);
                Check(!g.MatchesStep(plan[0],0) && !g.Matches(View(),0) &&
                    !g.MatchesPartial(View("E"),0,"E"),"Mutated future plan accepted");
            }
            var swapped=Plan();
            var group=LocalSequence.Create(View(),swapped,true);group.Approved=true;
            swapped[0]=null;
            Check(!group.Matches(View("East","West"),2),"Discarded earlier action accepted");
        }

        static void BrowserScope()
        {
            var s=View();
            s.Sensitive=true;
            var plan=Plan();
            Func<Shot,int,bool> any=(scene,id)=>true;
            Check(LocalSequence.Create(s,plan,true,any)==null,"Override on another app");
            s.Target.Name="msedge";
            Check(LocalSequence.Create(s,plan,true)==null,"Unverified Edge pane");
            for(int denied=1;denied<=3;denied++)
                Check(LocalSequence.Create(s,plan,true,(scene,id)=>id!=denied)==null,"Missing page binding");
            bool safe=true;
            var group=LocalSequence.Create(s,plan,true,(scene,id)=>safe || id==1);
            Check(group!=null && s.Sensitive,"Scope changed export eligibility");
            group.Approved=true;
            Check(group.Matches(s,0),"Verified page controls blocked");
            safe=false;
            Check(!group.MatchesPartial(s,0,""),"Skipped recheck of a later control");
            safe=true;
            s.Sensitive=false;
            Check(!group.Matches(s,0),"Sensitivity changed");
        }

        static void Bounds()
        {
            foreach(var text in new[]{null,"","   ","x\n","x\r","x\t","x\0","x\u0085","x\u2028","x\u2029",
                "x\u202e","x\u2066","x\u200d","x\u200b","x\ufeff","x\u00ad","x\u034f","x\ufe0f","x\u2800",
                "\ud800","\udc00","a\ud800x","a\udc00x",new string('a',129)}) {
                var plan=Plan();plan[0].Text=text;
                Check(LocalSequence.Create(View(),plan,true)==null,"Unsafe text accepted");
            }
            var words=Plan();
            words[0].Text="中\U0001F600文";words[1].Text=new string('a',128);
            var g=LocalSequence.Create(View(),words,true);
            Check(g!=null,"Rejected valid UTF-16");
            g.Approved=true;
            Check(g.MatchesPartial(View("中\U0001F600"),0,"中\U0001F600") &&
                !g.MatchesPartial(View("中\ud83d"),0,"中\ud83d"),"Split Unicode scalar");
            foreach(string op in new[]{"keys","type","click","double","drag","scroll","append","focus","toggle"}) {
                var blocked=Plan();blocked[0].Op=op;
                Check(LocalSequence.Create(View(),blocked,true)==null,"Disallowed foreground action "+op);
            }
            for(int count=12;count<=13;count++) {
                var many=View();many.Nodes.Clear();
                var items=new Step[count];
                for(int i=0;i<count;i++) {
                    many.Nodes.Add(Field(i+1,"Field "+i));
                    items[i]=new Step{Id=i+1,Op="set",Text="ok"};
                }
                Check((LocalSequence.Create(many,items,true)!=null)==(count==12),"Incorrect group limit");
            }
            Check(LocalSequence.Create(View(),Plan().Take(1).ToArray(),true)==null,"Single step offered batch approval");
            Check(LocalSequence.Create(View("old"),Plan(),true)==null,"Nonempty replacement permitted");
            var legacy=Plan();legacy[0].Op="append";
            var background=LocalSequence.Create(View("old"),legacy);
            Check(background!=null && !background.Foreground,"Background policy changed");
            background.Approved=true;
            Check(background.Matches(View("oldEast"),1) && !background.MatchesPartial(View("oldE"),0,"E") &&
                !background.MatchesStep(legacy[0],0),"Background approval crossed into foreground");
        }

        static int Main()
        {
            try {
                Thread.CurrentThread.CurrentCulture=new CultureInfo("tr-TR");
                Transitions();Scope();ImmutablePlan();Bounds();BrowserScope();
                Console.WriteLine("Sequence policy OK. {0} checks, zero native input.",checks);
                return 0;
            } catch(Exception e) { Console.Error.WriteLine("Check {0}: {1}",checks,e.Message);return 1; }
        }
    }
}
