#if !AIRPILOT_TOGGLE_GUARD
#error Compile only with ToggleGuardTests.ps1 and its in-memory providers.
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace System.Windows.Automation
{
    enum ControlType { Window,CheckBox,ListItem,TreeItem }
    enum ToggleState { Off,On,Indeterminate }
    sealed class TogglePattern
    {
        internal static readonly object Pattern=new object();
        internal TogglePattern Current { get { return this; } }
        internal Func<ToggleState> Echo;
        ToggleState value;
        internal ToggleState ToggleState { get { return Echo==null?value:Echo(); } set { this.value=value; } }
        internal Action Toggle;
    }
    sealed class AutomationElement
    {
        internal AutomationElement Cached { get { return this; } }
        internal AutomationElement Current { get { return this; } }
        internal AutomationElement CachedParent;
        internal readonly List<AutomationElement> CachedChildren=new List<AutomationElement>();
        internal int ProcessId=7;
        internal bool IsPassword,IsEnabled=true,IsOffscreen;
        internal string Name="Pin";
        internal ControlType ControlType=ControlType.CheckBox;
        internal int[] GetRuntimeId() { return new[]{7,ControlType==ControlType.Window?1:ControlType==ControlType.CheckBox?2:8}; }
    }
}

namespace AirPilot
{
    public static partial class Desktop
    {
        // Test the production transaction with independent captures and a
        // mutable provider. All dependencies at the OS boundary are doubles.
        sealed class PhysicalPixels : IDisposable { public void Dispose() {} }
        struct NativeRect { public int Left,Top,Right,Bottom; }
        struct PointPx { public PointPx(int x,int y) {} }
        sealed class Anchor { internal AutomationElement Element; }
        sealed class Frame
        {
            public readonly int[] Root={7,1};
            public readonly List<Tuple<int,long>> Panes=new List<Tuple<int,long>>();
            public readonly List<string> Pages=new List<string>();
            public int SelectedBrowserTab;
            public bool ToggleOnly;
            public readonly object Scroll=null;
            public readonly Anchor Box=new Anchor();
            public Anchor Row;
        }
        static readonly ConditionalWeakTable<Shot,Frame> Frames=new ConditionalWeakTable<Shot,Frame>();
        static readonly Regex SecretLabel=new Regex("Secret");
        static readonly Regex DictationSecrets=new Regex("pin|token",RegexOptions.IgnoreCase);
        static void OnGuideCheck(string reason) {}
        static byte[] Digest(string value) { return new byte[]{1}; }
        static bool TrailCandidate(Shot s,int id) { return s!=null && id==1 && complete; }
        static bool GuideVisible(Shot s,int id,CancellationToken stop) { return visible && (!s.Sensitive || compositor); }
        static NativeRect GuideRect(Shot s,Node n) { return new NativeRect { Left=n.X,Top=n.Y,Right=n.X+n.W,Bottom=n.Y+n.H }; }
        static object ToggleBoxRequest() { return new object(); }
        static bool FreshToggleBox(Shot s,Anchor anchor,NativeRect box,object fields)
        {
            var e=anchor.Element;
            return fields!=null && e.ProcessId==s.Target.Pid && !e.IsPassword && e.IsEnabled && !e.IsOffscreen &&
                e.ControlType==ControlType.CheckBox && box.Left==20 && box.Top==140 && box.Right==40 && box.Bottom==160;
        }
        static IntPtr MonitorFromPoint(PointPx p,int flags) { return new IntPtr(monitor); }
        static bool SameSurface(Shot a,Shot b) { return a.Surface==b.Surface && a.Target.Title==b.Target.Title; }
        static bool SameReference(Anchor a,Anchor b) { return a.Element.GetRuntimeId().SequenceEqual(b.Element.GetRuntimeId()); }
        static Anchor Reference(Shot s,int id)
        {
            var frame=Frames.GetOrCreateValue(s);
            if(id==1)return frame.Box;
            if(id==8 && frame.Row!=null)return frame.Row;
            throw new InvalidOperationException("Missing anchor");
        }
        static bool SafeElement(AutomationElement e,Target t) { return e.ProcessId==t.Pid && !e.IsPassword; }
        static T Pattern<T>(AutomationElement e,object pattern) where T:class { return provider as T; }
        static Receipt Result(bool verified,string detail) { return new Receipt { Verified=verified,Detail=detail }; }
        static class EdgeProvider
        {
            internal static Action BindToggle(Shot s,AutomationElement e,ToggleState state,CancellationToken stop,
                out Func<bool> ready)
            {
                if(!direct)throw new InvalidOperationException();
                bindings++;
                ready=()=>provider.ToggleState==state;
                return ()=>{ directCalls++;provider.Toggle(); };
            }
        }

        static int assertions,reads,claims,writes,directCalls,monitor,bindings;
        static bool complete,compositor,visible,direct,edge;
        static readonly List<string> stages=new List<string>();
        static CancellationTokenSource lease;
        static TogglePattern provider;
        static ToggleBinding binding;
        static Shot approved;
        static Node field;
        static Action<Shot> change;
        static Action<string> hook;
        static partial void OnToggleStage(string stage)
        {
            stages.Add(stage);
            if(hook!=null)hook(stage);
        }
        static Shot Snapshot()
        {
            var s=new Shot { Width=900,Height=700,Surface="same",Sensitive=edge,
                Target=new Target { Name=edge?"msedge":"Fixture",Pid=7,Handle=9,Born=2,Title="Form" } };
            var frame=Frames.GetOrCreateValue(s);
            s.Nodes.Add(new Node { Enabled=true,Id=1,RuntimeKey="7,2",Name="Pin",Role="checkbox",
                Value=provider.ToggleState.ToString(),X=20,Y=140,W=20,H=20 });
            var root=new AutomationElement { ControlType=ControlType.Window };
            frame.Box.Element=new AutomationElement { CachedParent=root };
            root.CachedChildren.Add(frame.Box.Element);
            if(edge) {
                frame.Panes.Add(Tuple.Create(12,13L));
                frame.SelectedBrowserTab=2;
                frame.Pages.Add("tab:tab1");
                s.Nodes.Add(new Node { Id=2,Role="tabitem",Name="Form",RuntimeKey="tab1" });
                s.Nodes.Add(new Node { Id=3,Role="document",Name="Form",RuntimeKey="doc",ValueHash="AQ==" });
            }
            return s;
        }
        static void AddRow(Shot s,string role,int x,int y,bool parent=false)
        {
            var frame=Frames.GetOrCreateValue(s);
            var box=frame.Box.Element;
            var root=box.CachedParent;
            var row=new AutomationElement { CachedParent=root,Name="Row",
                ControlType=role=="listitem"?ControlType.ListItem:ControlType.TreeItem };
            root.CachedChildren.Add(row);
            if(parent) {
                root.CachedChildren.Remove(box);
                box.CachedParent=row;
                row.CachedChildren.Add(box);
            }
            frame.Row=new Anchor { Element=row };
            s.Nodes.Add(new Node { Id=8,RuntimeKey="7,8",Role=role,Name=row.Name,X=x,Y=y,W=60,H=40 });
        }
        static Shot ReadTree(Target target,CancellationToken stop,string findButton,bool copySource,bool toggleOnly)
        {
            stop.ThrowIfCancellationRequested();
            if(target.Handle!=9 || target.Pid!=7 || target.Born!=2 || findButton!=null || !copySource || !toggleOnly)
                throw new Exception("Unexpected capture");
            reads++;
            var s=Snapshot();
            Frames.GetOrCreateValue(s).ToggleOnly=toggleOnly;
            if(change!=null)change(s);
            return s;
        }
        static void Reset(bool browser=false,ToggleState state=ToggleState.Off)
        {
            if(lease!=null)lease.Dispose();
            lease=new CancellationTokenSource();
            stages.Clear();hook=null;change=null;edge=browser;
            visible=complete=direct=compositor=true;
            reads=claims=writes=directCalls=bindings=0;monitor=1;binding=null;
            provider=new TogglePattern { ToggleState=state,Toggle=()=>{
                writes++;provider.ToggleState=provider.ToggleState==ToggleState.On?ToggleState.Off:ToggleState.On;
            } };
            approved=Snapshot();field=approved.Nodes[0];
        }
        static Receipt Run(Func<bool> allow=null,Action dispatched=null)
        {
            if(binding==null)binding=CheckToggle(approved,field,lease.Token);
            return LiveToggle(binding,lease.Token,()=>{ claims++;return allow==null || allow(); },dispatched);
        }
        static void Check(bool ok,string why)
        {
            if(!ok)throw new Exception(why);
            assertions++;
        }
        static void Reject(Action action,int allowedClaims=0)
        {
            try { action(); }
            catch(InvalidOperationException) {
                Check(claims==allowedClaims && writes==0 && !stages.Contains("sent"),"Unsafe dispatch");
                return;
            }
            throw new Exception("Expected pre-dispatch rejection");
        }
        static void Closed()
        {
            int votes=claims,calls=writes,captures=reads;
            try { LiveToggle(binding,CancellationToken.None,()=>{ claims++;return true; }); }
            catch(InvalidOperationException) {
                Check(binding!=null && votes==claims && calls==writes && captures==reads,"Closed binding reused");
                return;
            }
            throw new Exception("Binding unexpectedly remained usable");
        }
        static void Main()
        {
            Reset();
            foreach(var name in new[]{"置顶","Pin","Show grid","高对比度"}) {
                field.Name=name;Check(ToggleCandidate(approved,field),"Unexpected rejection: "+name);
            }
            foreach(var name in new[]{""," ","Secret","Token","PIN","Show PIN","授 权","支付","删除","同 意","已阅读并接受",
                "P-r-i-v-a-c-y","Accept terms","Allow camera","Cookies","Grant access","I agree","TＥＲＭＳ","Remember me",
                "Confirm","Share personal data","Opt-in","上传数据","Stay signed in","诊断信息采集","Send","Pin\u200b","Pin…","Pin..."}) {
                field.Name=name;Check(!ToggleCandidate(approved,field),"Unsafe label: "+name);
            }
            Reset();
            var editor=new Node { Id=2,Role="document",RuntimeKey="editor",Name="Body",X=50,Y=120,W=80,H=60 };
            approved.Nodes.Add(editor);
            Check(!ToggleCandidate(approved,field),"Unidentified document admitted");
            editor.Editable=true;
            Check(ToggleCandidate(approved,field),"Unrelated ordinary editor blocked");
            editor.X=30;
            Check(!ToggleCandidate(approved,field),"Overlapping editor admitted");
            foreach(var role in new[]{"listitem","treeitem"}) {
                // The checkbox occupies [20,40) x [140,160). Adjacency is
                // safe, even a one-pixel intersection with a sibling is not.
                foreach(var pos in new[]{new[]{40,140},new[]{20,160},new[]{20,100}}) {
                    Reset(true);
                    change=s=>AddRow(s,role,pos[0],pos[1]);
                    Check(Run().Verified && claims==1 && writes==1,"Adjacent row blocked");
                }
                foreach(var pos in new[]{new[]{39,140},new[]{20,159},new[]{20,101},new[]{0,130}}) {
                    Reset(true);
                    hook=stage=>{ if(stage=="bound")change=s=>AddRow(s,role,pos[0],pos[1]); };
                    Reject(()=>Run());
                    Closed();
                }
                Reset(true);AddRow(approved,role,0,130,true);
                change=s=>AddRow(s,role,0,130,true);
                Check(Run().Verified && writes==1,"Verified ancestor blocked");
                Reset(true);AddRow(approved,role,39,140,true);
                Reject(()=>Run());
                Reset(true);AddRow(approved,role,0,130,true);
                Frames.GetOrCreateValue(approved).Row=null;
                Reject(()=>Run());
                // Identical role, name, runtime ID and rectangle are not
                // sufficient once a row stops being the checkbox's parent.
                foreach(var stage in new[]{"bound","sent"}) {
                    Reset(true);AddRow(approved,role,0,130,true);
                    change=s=>AddRow(s,role,0,130,!stages.Contains(stage));
                    if(stage=="bound")Reject(()=>Run());
                    else Check(!Run().Verified && claims==1 && writes==1 && !stages.Contains("verified"),
                        "Overlapping sibling accepted at read-back");
                    Closed();
                }
            }
            foreach(var browser in new[]{false,true})foreach(var state in new[]{ToggleState.Off,ToggleState.On}) {
                Reset(browser,state);
                binding=CheckToggle(approved,field,lease.Token);
                Check(reads==1 && writes==0 && stages.Count==0,"Preflight wrote or consumed an authorization");
                var result=Run();
                Check(result.Verified && claims==1 && writes==1 && directCalls==(browser?1:0) && reads==3 &&
                    provider.ToggleState!=state && string.Join(" ",stages)=="bound sent verified","Wrong approval or read-back sequence");
                Closed();
            }
            foreach(Action<Shot> mutation in new Action<Shot>[] {
                s=>s.Left++,s=>s.Width++,s=>s.Surface="changed",s=>s.Target.Pid++,s=>s.Target.Born++,s=>s.Target.Handle++,
                s=>s.Target.Title="Other",s=>s.Target.Name="Other",s=>s.Nodes[0].RuntimeKey="7,3",s=>s.Nodes[0].Y++,
                s=>s.Nodes[0].Name="Other",s=>s.Nodes[0].Enabled=false,s=>s.Nodes[0].Role="radio",
                s=>s.Nodes[0].Value="On",s=>s.Nodes[0].Value="Indeterminate",s=>s.Nodes[0].Value="",
                s=>s.Nodes.Add(new Node { Id=8,RuntimeKey="other",Role="checkbox",Name="P-I-N" }),
                s=>s.Nodes.Add(new Node { Id=8,RuntimeKey="other",Role="button",Name="Other",X=21,Y=141,W=5,H=6 }),
                s=>s.Nodes.Add(new Node { Id=8,RuntimeKey="other",Role="document",Name="Other page" }),
                s=>s.Nodes.Single(n=>n.Role=="document").ValueHash="changed",
                s=>Reference(s,1).Element.IsPassword=true,
                s=>Reference(s,1).Element.CachedParent.CachedChildren.Add(new AutomationElement { IsOffscreen=true,Name="PIN" }),
                s=>Frames.GetOrCreateValue(s).Pages.Add("tab:tab2"),s=>Frames.GetOrCreateValue(s).Panes.Clear(),
                s=>Frames.GetOrCreateValue(s).SelectedBrowserTab=3,
                s=>Frames.GetOrCreateValue(s).Panes[0]=Tuple.Create(12,14L),s=>visible=false,s=>complete=false,
                s=>monitor=0,s=>compositor=false,s=>provider.ToggleState=ToggleState.On
            }) {
                Reset(true);hook=stage=>{ if(stage=="bound")change=mutation; };
                Reject(()=>Run());
                Closed();
            }
            Reset();approved.Sensitive=true;Reject(()=>Run());
            Reset(true);direct=false;Reject(()=>Run());
            Reset();binding=CheckToggle(approved,field,lease.Token);
            Reject(()=>LiveToggle(binding,lease.Token,null));Closed();
            Reset(true);
            Check(Run(()=>false)==null && reads==2 && writes==0 && claims==1 && bindings==1,"Lost vote was sent");
            Check(Run().Verified && claims==2 && writes==1 && reads==4 && bindings==1 &&
                string.Join(" ",stages)=="bound bound sent verified","Fresh evidence did not reuse just the binding");
            Closed();
            Reset();Check(Run(()=>false)==null,"Lost vote did not withdraw");
            visible=false;Reject(()=>Run(),1);Closed();
            Reset();Reject(()=>Run(()=>{ throw new InvalidOperationException(); }),1);Closed();
            Reset();Reject(()=>Run(()=>{ Closed();return true; }),1);Closed();
            Reset();lease.Cancel();
            try { Run();throw new Exception("Canceled job ran"); }
            catch(OperationCanceledException) { Check(claims==0 && writes==0,"Cancellation consumed approval"); }
            Reset();
            try { Run(()=>{ lease.Cancel();return true; });throw new Exception("Late cancellation ignored"); }
            catch(OperationCanceledException) { Check(claims==1 && writes==0,"Cancellation sent a toggle"); }
            Closed();
            Reset();
            try { Run(()=>{ lease.Cancel();return false; });throw new Exception("Withdrawal reopened canceled binding"); }
            catch(OperationCanceledException) { Check(claims==1 && writes==0,"Canceled withdrawal sent a toggle"); }
            Closed();
            foreach(var stage in new[]{"bound","sent","verified"}) {
                Reset();hook=s=>{ if(s==stage)lease.Cancel(); };
                try { Run();throw new Exception("Canceled job succeeded"); }
                catch(OperationCanceledException) {
                    Check(writes==(stage=="bound"?0:1) && claims==writes,"Cancellation replayed the action");
                }
                Closed();
            }
            foreach(Action<Shot> mutation in new Action<Shot>[] {
                s=>s.Surface="changed",s=>s.Nodes[0].X++,s=>s.Nodes[0].Value="Off",s=>visible=false,
                s=>s.Nodes[0].Value="Indeterminate",s=>s.Nodes[0].RuntimeKey="replaced",s=>s.Target.Born++
            }) {
                Reset();hook=stage=>{ if(stage=="sent")change=mutation; };
                Check(!Run().Verified && claims==1 && writes==1 && !stages.Contains("verified"),"Unverified or repeated write");
                Closed();
            }
            Reset(true);
            int echoes=0,atRead=0;
            hook=stage=>{ if(stage=="sent") {
                provider.Echo=()=>++echoes==1?ToggleState.Off:ToggleState.On;
                change=s=>atRead=echoes;
            } };
            Check(Run().Verified && reads==3 && atRead>=3 && writes==1,"Independent capture preceded the bound echo");
            Closed();
            foreach(Action<AutomationElement> mutate in new Action<AutomationElement>[] {
                e=>e.IsPassword=true,e=>e.IsEnabled=false,e=>e.IsOffscreen=true,
                e=>e.ProcessId++,e=>e.ControlType=ControlType.TreeItem
            }) {
                Reset(true);
                AutomationElement selected=null;
                change=s=>{ if(reads==1)selected=Reference(s,1).Element; };
                int queries=0;
                hook=stage=>{ if(stage=="sent")provider.Echo=()=>{
                    if(++queries==1) { mutate(selected);return ToggleState.Off; }
                    return ToggleState.On;
                }; };
                Check(!Run().Verified && writes==1 && claims==1 && reads==2 && queries==1,
                    "Echo reused guard data or read a changed element");
                Closed();
            }
            foreach(var stale in new[]{ToggleState.Off,ToggleState.Indeterminate}) {
                Reset();hook=stage=>{ if(stage=="sent")provider.Echo=()=>stale; };
                Check(!Run().Verified && writes==1 && claims==1 && reads==2,"Stale or indeterminate echo accepted");
                Closed();
            }
            int notices=0;
            Reset();
            Check(Run(()=>false,()=>notices++)==null && notices==0,"A withdrawn proposal reported a click");
            var sent=Run(dispatched:()=>{
                notices++;
                Check(writes==1 && reads==3 && stages.Last()=="sent","Progress arrived outside the write/read interval");
                throw new InvalidOperationException("Dispatcher closed");
            });
            Check(sent.Verified && notices==1 && writes==1 && reads==4,"UI shutdown skipped readback or repeated a write");
            Closed();
            Reset();provider.Toggle=()=>{ writes++;throw new InvalidOperationException(); };
            Check(!Run(dispatched:()=>notices++).Verified && claims==1 && writes==1 && notices==1,
                "Provider failure retried or reported a successful dispatch");
            Closed();
            Console.WriteLine("Toggle guard: {0} in-memory assertions passed.",assertions);
        }
    }
}
