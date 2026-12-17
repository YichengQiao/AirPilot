#if !AIRPILOT_DICTATION_LAB
#error Compile only with DictationGuardTests.ps1 and its in-memory providers.
#endif
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

// No reference to UIAutomationClient. A provider may report a live value
// different from the snapshot, even between approval and the final callback.
namespace System.Windows.Automation
{
    enum ControlType { Edit, Button }
    sealed class ValuePattern
    {
        internal static readonly object Pattern=new object();
        internal ValuePattern Current { get { return this; } }
        internal bool IsReadOnly;
        internal string Value="";
    }
    sealed class SelectionItemPattern
    {
        internal static readonly object Pattern=new object();
        internal SelectionItemPattern Current { get { return this; } }
        internal bool IsSelected=true;
    }
    sealed class FakeElement
    {
        internal FakeElement Current { get { return this; } }
        internal ValuePattern Text=new ValuePattern();
        internal SelectionItemPattern Selection=new SelectionItemPattern();
        internal bool IsPassword,IsOffscreen,IsEnabled=true;
        internal ControlType ControlType=ControlType.Edit;
        internal string Name="Title";
        internal int[] Identity={7,1};
        internal int[] GetRuntimeId() { return Identity; }
    }
}

namespace AirPilot
{
    public static partial class Desktop
    {
        // Test doubles for the edges of Dictation.cs. These tests check that
        // the guards are consulted, not the OS implementation of each guard.
        sealed class PhysicalPixels : IDisposable { public void Dispose() {} }
        struct NativeRect { public int Left,Top,Right,Bottom; }
        struct PointPx { public PointPx(int x,int y) {} }
        sealed class Anchor
        {
            public FakeElement Element=new FakeElement();
            public int[] RuntimeId={7,1};
            public byte[] ValueDigest=Digest("");
        }
        sealed class Frame
        {
            public bool Incomplete,NoArtwork,ArtworkOnly;
            public int SelectedBrowserTab;
            public string Caption="Fixture",Class="TestWindow";
            public int[] Root={1,2};
            public readonly Dictionary<int,Anchor> Anchors=new Dictionary<int,Anchor>();
            public readonly HashSet<int> DocumentControls=new HashSet<int>();
            public readonly List<string> Pages=new List<string>();
            public readonly List<Tuple<int,long>> Panes=new List<Tuple<int,long>>();
        }
        static readonly ConditionalWeakTable<Shot,Frame> Frames=new ConditionalWeakTable<Shot,Frame>();
        static readonly Regex SecretLabel=new Regex("^Protected fixture$");
        static readonly HashSet<string> Excluded=new HashSet<string>{"Excluded fixture"};
        const string Address="file:///C:/fixture.html";
        static string DriveOrigin(string address) { return address==Address?"file://":null; }
        static byte[] Digest(string value)
        {
            using(var sha=SHA256.Create())return sha.ComputeHash(Encoding.Unicode.GetBytes(value));
        }
        static Anchor Reference(Shot s,int id) { return Frames.GetOrCreateValue(s).Anchors[id]; }
        static T Pattern<T>(FakeElement e,object p) where T:class
        {
            if(p==ValuePattern.Pattern)return e.Text as T;
            if(p==SelectionItemPattern.Pattern)return e.Selection as T;
            throw new Exception("Unexpected automation pattern");
        }
        static bool DriveScope(Shot scene,int id) { return scope; }
        static bool GuideVisible(Shot scene,int id,CancellationToken stop) { return visible; }
        static bool GuideBox(FakeElement e,NativeRect box) { return sameBounds; }
        static bool GuideClear(Shot s,NativeRect box,PointPx p,IntPtr pane,CancellationToken stop) { return clear; }
        static IntPtr MonitorFromPoint(PointPx p,int options) { return new IntPtr(monitor); }
        static void Guard(Shot s,CancellationToken stop) { stop.ThrowIfCancellationRequested(); }
        static Receipt Result(bool verified,string detail) { return new Receipt { Verified=verified,Detail=detail }; }

        static Shot scene;
        static Frame frame;
        static Node field,other,document;
        static FakeElement live;
        static int checks,writes,reads,monitor;
        static bool visible,clear,scope,sameBounds,verified;
        static Action beforeApproval,beforeSend,afterSend;
        static readonly CancellationToken active=CancellationToken.None;
        static class EdgeProvider
        {
            public static Action<string> BindDictation(Shot s,int id,FakeElement element,string expected,CancellationToken stop)
            {
                Check(s==scene && id==field.Id && element==live && expected=="" && stop==active,
                    "Preflight did not inspect the approved empty field");
                throw new InvalidOperationException("Unsupported renderer");
            }
        }

        static Shot ReadTree(Target target,CancellationToken stop,string findButton,bool copySource)
        {
            stop.ThrowIfCancellationRequested();
            reads++;
            if(!copySource || findButton!=null)throw new Exception("Unexpected tree request");
            return scene;
        }

        // Model Execute's independent re-read, last dispatch boundary and
        // exact provider echo. No keyboard or classic edit fallback.
        static Receipt Execute(Shot first,Step step,bool drive,CancellationToken stop,
            Func<Shot,bool> approve,object listItem,Action sending,bool requireValuePattern)
        {
            if(!requireValuePattern || first!=scene || drive || listItem!=null ||
                step.Op!="set" || step.Id!=field.Id || approve==null || sending==null)
                throw new Exception("Expected a single guarded background set");
            if(beforeApproval!=null)beforeApproval();
            reads++;
            if(!approve(scene))throw new InvalidOperationException();
            if(beforeSend!=null)beforeSend();
            sending();
            stop.ThrowIfCancellationRequested();
            writes++;
            Put(step.Text);
            if(afterSend!=null)afterSend();
            return Result(verified,"fake echo");
        }

        static void Put(string value)
        {
            var digest=Digest(value);
            frame.Anchors[field.Id].ValueDigest=digest;
            field.ValueHash=Convert.ToBase64String(digest);
            live.Text.Value=field.Value=value;
        }

        static void Reset(bool edge=false)
        {
            reads=writes=0;
            monitor=1;
            visible=clear=scope=sameBounds=verified=true;
            beforeApproval=beforeSend=afterSend=null;
            scene=new Shot { Target=new Target { Pid=17,Handle=20,Born=12,Name=edge?"msedge":"Practice",Title="Fixture" },
                Surface="page A",Left=-800,Top=100,Width=600,Height=400 };
            frame=Frames.GetOrCreateValue(scene);
            frame.Anchors.Add(1,new Anchor());
            live=frame.Anchors[1].Element;
            field=new Node { Id=1,Role="field",Name="Title",RuntimeKey="7,1",X=10,Y=30,W=100,H=20,Enabled=true,Editable=true };
            other=new Node { Id=2,Role="field",Name="Notes",RuntimeKey="7,2",X=10,Y=60,W=100,H=20,Enabled=true,Editable=true };
            scene.Nodes.Add(field);scene.Nodes.Add(other);
            Put("");
            if(!edge)return;
            document=new Node { Id=3,Role="document",RuntimeKey="9,1",Name="Fixture",Value=Address,
                ValueHash=Convert.ToBase64String(Digest(Address)) };
            scene.Nodes.Add(document);
            scene.Nodes.Add(new Node { Id=4,Role="tabitem",Name="Fixture",RuntimeKey="8,1" });
            frame.Anchors.Add(4,new Anchor { RuntimeId=new[]{8,1} });
            frame.SelectedBrowserTab=4;
            frame.Pages.AddRange(new[]{"doc:9,1","tab:8,1","address:"+document.ValueHash});
            frame.DocumentControls.Add(field.Id);
        }

        static void Check(bool value,string reason)
        {
            if(!value)throw new Exception(reason);
            checks++;
        }
        static void Refuse<T>(Action action,string reason) where T:Exception
        {
            try { action(); } catch(T) { checks++;return; }
            throw new Exception(reason);
        }
        static void Exclude(string reason,Action change,bool edge=false)
        {
            Reset(edge);
            change();
            Check(!DictationCandidate(scene,field) && reads==0 && writes==0,"Offered "+reason);
        }
        static void Candidates()
        {
            Reset();
            Check(DictationCandidate(scene,field),"Empty Title");
            other.Name=field.Name="备注";other.Role="text";other.Editable=false;
            Check(DictationCandidate(scene,field),"Ordinary static Chinese label");
            foreach(string name in new[]{"密码","PIN码","PIN","安全码","CVV2","OTP","API_Key","Pay","支付","Token",
                "passcode","Pass Word","ＳＥＣＲＥＴ","One-time code","信用卡","   ","Title…","Send","Protected fixture"})
                Exclude("label "+name,()=>field.Name=name);
            Exclude("duplicate label",()=>other.Name="Ti_TLE:");
            Exclude("duplicate identity",()=>other.RuntimeKey=field.RuntimeKey);
            Exclude("overlapping edit",()=>other.Y=34);
            Exclude("pre-filled text",()=>Put(" "));
            Exclude("clipped value",()=>field.ValueClipped=true);
            Exclude("disabled",()=>field.Enabled=false);
            Exclude("read-only",()=>field.Editable=false);
            Exclude("outside window",()=>field.W=610);
            Exclude("excluded app",()=>scene.Target.Name="Excluded fixture");
            Exclude("sensitive",()=>scene.Sensitive=true);
            Exclude("private branch",()=>frame.NoArtwork=true);
            Exclude("incomplete tree",()=>frame.Incomplete=true);
            Exclude("image-only tree",()=>frame.ArtworkOnly=true);
            Exclude("unavailable provider",()=>frame.Anchors[1].Element=null);
            Exclude("detached node",()=>scene.Nodes.Remove(field));
            Exclude("missing document",()=>scene.Target.Name="msedge");
            Exclude("address bar",()=>frame.DocumentControls.Clear(),true);
            Exclude("wrong tab",()=>frame.SelectedBrowserTab=3,true);
            Exclude("address changed",()=>document.Value="file:///C:/other.html",true);
            Exclude("wrong document",()=>frame.Pages.Remove("doc:9,1"),true);
            Exclude("unexplained protected page",()=>scene.Sensitive=true,true);
            Reset(true);
            Check(DictationCandidate(scene,field),"Ordinary page field");
            scene.Sensitive=true;
            frame.Panes.Add(Tuple.Create(19,100L));
            Check(DictationCandidate(scene,field),"Single GPU pane in shortlist");
            Refuse<InvalidOperationException>(()=>Dictation(scene,field,active),"Unverified Edge renderer");
            Check(reads==1 && writes==0,"Unchecked provider accepted before recording");
            frame.Panes.Add(Tuple.Create(19,101L));
            Check(!DictationCandidate(scene,field),"Secondary browser popup");
        }

        static DictationWriter Start(bool edge=false)
        {
            Reset(edge);
            return Dictation(scene,field,active);
        }
        static void Revoked(DictationWriter write,string why)
        {
            int previousWrites=writes,previousReads=reads;
            Refuse<InvalidOperationException>(()=>write("another phrase",active),"Reused "+why);
            Check(reads==previousReads && writes==previousWrites,"Contacted revoked provider after "+why);
        }
        static void Drift(string why,Action change,bool edge=false)
        {
            var write=Start(edge);
            change();
            Refuse<InvalidOperationException>(()=>write("Draft",active),"Allowed "+why);
            Check(writes==0,"Wrote after "+why);
            Revoked(write,why);
        }
        static void Binding()
        {
            Drift("field movement",()=>field.X++);
            Drift("field rename",()=>field.Name="Other");
            Drift("window movement",()=>scene.Left++);
            Drift("process restart",()=>scene.Target.Born++);
            Drift("window replacement",()=>scene.Target.Handle++);
            Drift("root replacement",()=>frame.Root[0]++);
            Drift("window class changed",()=>frame.Class="Other");
            Drift("same-caption tab change",()=>scene.Surface="page B",true);
            Drift("manual edit",()=>Put("edited"));
            Drift("bad digest",()=>frame.Anchors[1].ValueDigest[0]++);
            Drift("replacement",()=>{ field.RuntimeKey="7,8";frame.Anchors[1].RuntimeId=new[]{7,8}; });
            Drift("duplicate before dispatch",()=>beforeApproval=()=>other.Name="Title");
            Drift("missing scope",()=>scope=false,true);
            Drift("lost visibility",()=>visible=false);
            Drift("covered field",()=>beforeSend=()=>clear=false);
            Drift("missing monitor",()=>monitor=0);
            Drift("new location",()=>beforeSend=()=>sameBounds=false);
            Drift("unselected tab",()=>beforeSend=()=>frame.Anchors[4].Element.Selection.IsSelected=false,true);
            Drift("password",()=>beforeSend=()=>live.IsPassword=true);
            Drift("disabled",()=>beforeSend=()=>live.IsEnabled=false);
            Drift("hidden",()=>beforeSend=()=>live.IsOffscreen=true);
            Drift("changed role",()=>beforeSend=()=>live.ControlType=ControlType.Button);
            Drift("live replacement",()=>beforeSend=()=>live.Identity=new[]{7,2});
            Drift("no value pattern",()=>beforeSend=()=>live.Text=null);
            Drift("read-only",()=>beforeSend=()=>live.Text.IsReadOnly=true);
            Drift("last-moment edit",()=>beforeSend=()=>live.Text.Value="typed");
        }
        static void Updates()
        {
            var write=Start(true);
            Check(reads==1 && writes==0,"Initialization wrote or skipped revalidation");
            var approved=field;
            Reset(true); // a fresh provider tree with the same window, page and runtime IDs
            Check(write("Draft",active).Verified && field.Value=="Draft" && writes==1 && approved.Value=="" && reads==3,
                "Did not bind a fresh tree, or mutated the approval");
            Check(write("Draft",active).Verified && writes==1 && reads==4,"Replayed identical draft");
            Check(write("Final phrase.",active).Verified && field.Value=="Final phrase." && writes==2 && reads==7,"Full replacement");
            Put("Final phrase. ");
            Refuse<InvalidOperationException>(()=>write("Correction",active),"Ignored an extra space");
            Check(writes==2,"Overwrote a manual correction");
            Revoked(write,"changed prior draft");

            write=Start();
            verified=false;
            Check(!write("Draft",active).Verified && writes==1,"Retried unverified write");
            Revoked(write,"unverified echo");
            write=Start();
            afterSend=()=>Put("Truncated");
            Check(!write("Truncated at provider",active).Verified && writes==1,"Trusted a stale provider echo");
            Revoked(write,"partial write");
            write=Start();
            afterSend=()=>{throw new InvalidOperationException();};
            Check(!write("Draft",active).Verified && writes==1,"Lost dispatch status");
            Revoked(write,"provider error");
            write=Start();
            Refuse<OperationCanceledException>(()=>write("Draft",new CancellationToken(true)),"Ignored cancellation");
            Check(writes==0,"Wrote after cancellation");
            Revoked(write,"cancellation");
            using(var cancel=new CancellationTokenSource()) {
                write=Start();
                afterSend=cancel.Cancel;
                Refuse<OperationCanceledException>(()=>write("Draft",cancel.Token),"Ignored cancellation during dispatch");
                Check(writes==1 && field.Value=="Draft","Retried or undid an in-flight write");
                Revoked(write,"post-dispatch cancellation");
            }
            write=Start();
            beforeSend=()=>Refuse<InvalidOperationException>(()=>write("second",active),"Concurrent draft");
            Refuse<InvalidOperationException>(()=>write("first",active),"Outer write survived re-entry");
            Check(writes==0,"Concurrent writes");
            Revoked(write,"concurrent call");
            write=Start();
            Refuse<InvalidOperationException>(()=>write("first",active,delegate {
                Refuse<InvalidOperationException>(()=>write("second",active),"Re-entry during draft check");
                return true;
            }),"Outer write survived re-entry during draft check");
            Check(writes==0,"Concurrent draft escaped final check");
            Revoked(write,"re-entry in draft check");
            foreach(bool draft in new[]{true,false}) {
                write=Start();
                Func<bool> retired=draft?(Func<bool>)(()=>false):null;
                Refuse<InvalidOperationException>(()=>write("late",active,retired,()=>false),"Revoked owner");
                Check(writes==0,"Dispatched after owner was detached");
                Revoked(write,"owner detached before cancellation");
            }
        }
        static void WithdrawnDraft()
        {
            var write=Start(true);
            bool current=true;
            beforeSend=()=>current=false;
            Check(write("Late draft",active,()=>current)==null && writes==0 && reads==3 &&
                field.Value=="","A retired draft reached the provider");
            beforeSend=null;
            Check(write("Complete phrase",active).Verified && writes==1 && reads==6 &&
                field.Value=="Complete phrase","The final did not bind to the original empty field");

            write=Start();
            Check(write("First",active).Verified,"Expected a verified draft");
            Check(write("First stale",active,()=>false)==null && writes==1 && field.Value=="First",
                "Stale draft replaced prior text");
            Put("User edit");
            Refuse<InvalidOperationException>(()=>write("Final",active),"Final overwrote an external edit");
            Check(field.Value=="User edit" && writes==1,"Retired draft lost field protection");
            Revoked(write,"external edit after a retired draft");

            write=Start();
            current=true;
            afterSend=()=>current=false;
            Check(write("In flight",active,()=>current).Verified && reads==4 && writes==1 && !current,
                "A draft already dispatched must be independently verified");
            afterSend=null;
            Check(write("Final",active).Verified && writes==2 && field.Value=="Final",
                "The final failed to replace the verified draft");

            write=Start();
            beforeSend=()=>live.Text.Value="Updated";
            Refuse<InvalidOperationException>(()=>write("Draft",active,()=>false),"Stale grant mistaken for withdrawal");
            Revoked(write,"manual edit during withdrawal");
        }

        static void TextChecks()
        {
            foreach(var text in new[]{"hello  world","  中文！ ","🚀",new string('a',512),"i\u0301","❤️","👩‍💻"}) {
                var write=Start();
                Check(write(text,active).Verified && field.Value==text && writes==1,"Changed Unicode or whitespace");
            }
            foreach(var text in new[]{null,"","  ",new string('a',513),"\u034f","\u0301","\udead","a\u202eb",
                "a\nb","a\rb","a\0b","a\ufe0f","a\ufeffb","a\u200db","\ufe0f","\ufffd"}) {
                var write=Start();
                Refuse<InvalidOperationException>(()=>write(text,active),"Unsafe text");
                Check(writes==0,"Dispatched invalid text");
                Revoked(write,"invalid text");
            }
        }
        static int Main()
        {
            try {
                Candidates();Binding();Updates();WithdrawnDraft();TextChecks();
                Console.WriteLine("PASS {0} in-memory dictation guard checks. No desktop, microphone or input.",checks);
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine("FAIL after {0} checks: {1}",checks,e);
                return 1;
            }
        }
    }
}
