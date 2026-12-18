#if !AIRPILOT_DRIVE_LAB
#error This harness must never compile with native input enabled.
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace AirPilot
{
    public static partial class Desktop
    {
        static readonly List<Input[]> batches=new List<Input[]>();
        static readonly CancellationToken live=CancellationToken.None;

        static void LabSend(CancellationToken token,Input[] records)
        {
            token.ThrowIfCancellationRequested();
            batches.Add(records);
        }
        static void Check(bool ok,string message)
        {
            if(!ok)throw new Exception(message);
        }
        static void Refuse<T>(Action act) where T:Exception
        {
            try { act(); }
            catch(T) { return; }
            throw new Exception("Expected "+typeof(T).Name);
        }
        static Shot Scene(int focus=1)
        {
            var s=new Shot {Target=new Target {Pid=17,Handle=20,Born=12,Title="Fixture"},
                Width=600,Height=400,Surface="tab A"};
            var frame=Frames.GetOrCreateValue(s);
            frame.Root=new[]{1,2}; frame.FocusedId=focus;
            for(int id=1;id<=2;id++) {
                var n=new Node {Id=id,RuntimeKey="7,"+id,Name=id==1?"Title":"Notes",Role="field",
                    Enabled=true,Editable=true,ValueHash="original",Y=30*id,W=100,H=20};
                s.Nodes.Add(n);
                frame.Anchors.Add(id,new Anchor {RuntimeId=new[]{7,id},ValueDigest=Digest("")});
            }
            return s;
        }
        static void BindingChecks()
        {
            var type=new Step {Op="type",Text="Draft"};
            var a=Scene();
            var moved=Scene(2);
            Check(Rules.StillBound(a,moved,type) && !DriveBinding(a,moved,type),
                "Same-window focus drift was invisible to the Drive guard");
            Check(DriveBinding(a,Scene(),type) && !DriveBinding(Scene(0),Scene(0),type),
                "Raw typing needs a verified initial focus");
            var ambiguous=Scene();
            Frames.GetOrCreateValue(ambiguous).AmbiguousFocus=true;
            Check(!DriveBinding(a,ambiguous,type),"Two focused controls accepted");
            var protectedScene=Scene(); protectedScene.Sensitive=true;
            Check(!DriveBinding(a,protectedScene,type),"Protected content accepted");
            var field=a.Nodes[0];
            Check(SameKeyboardTarget(type,field,"7,1","Title","field") &&
                !SameKeyboardTarget(type,field,"7,2","Title","field") &&
                !SameKeyboardTarget(type,field,"7,1","Password","field") &&
                !SameKeyboardTarget(type,field,"7,1","Title","button"),
                "Lost identity, a protected label or a role change went unnoticed");
            foreach(string key in new[]{"Ctrl+Tab","Control + Shift + Tab","F5","Alt+Left","Ctrl+-"}) {
                var step=new Step {Op="keys",Text=key};
                Check(DriveBinding(Scene(0),moved,step) && Chord(key).Length>0 &&
                    !SameKeyboardTarget(step,null,"7,1","验证码","field"),"Window shortcut scope: "+key);
                var other=Scene(); other.Surface="tab B";
                Check(!DriveBinding(a,other,step),"Shortcut crossed tabs before dispatch");
            }
            foreach(string key in new[]{"Ctrl+A","Ctrl+Z","Backspace","Enter","x"}) {
                var step=new Step {Op="keys",Text=key};
                Check(!DriveBinding(a,moved,step) && !DriveBinding(Scene(0),Scene(0),step),
                    "An editing key lost its focus binding: "+key);
            }
            Check(batches.Count==0,"Binding checks dispatched input");
            Console.WriteLine("OK approved focus, drift, ambiguous focus, window and editing shortcuts");
        }
        static void TextChecks()
        {
            var checks=new List<int>();
            string data="X"+string.Concat(Enumerable.Repeat("\U0001F680",32));
            SendText(data,full=>{ if(full)checks.Add(batches.Count); },live);
            Check(checks.SequenceEqual(new[]{0,16,32}) && batches.Count==33 &&
                batches[0].Length==2 && batches.Skip(1).All(b=>b.Length==4),
                "Checks were skipped or split a surrogate pair");
            var result=new StringBuilder();
            foreach(var batch in batches)for(int n=0;n<batch.Length;n++) {
                var key=batch[n].Payload.Keyboard;
                Check(batch[n].Type==1 && key.Flags==(n%2==0?4u:6u) && key.Tag.ToInt64()==InputTag &&
                    key.Scan==batch[n-(n%2)].Payload.Keyboard.Scan,"Invalid key pair");
                if(n%2==0)result.Append((char)key.Scan);
            }
            Check(result.ToString()==data,"The emitted Unicode text changed");
            batches.Clear();
            Refuse<EncoderFallbackException>(()=>SendText("prefix\ud800",full=>{},live));
            Refuse<InvalidOperationException>(()=>SendText("prefix\n",full=>{},live));
            Check(batches.Count==0,"Invalid text emitted a partial prefix");
            using(var stop=new CancellationTokenSource()) {
                Refuse<OperationCanceledException>(()=>SendText("ab\U0001F680",full=>{
                    if(batches.Count==2)stop.Cancel();
                },stop.Token));
                Check(batches.Count==2,"A batch escaped cancellation immediately before dispatch");
            }
            batches.Clear();
            var original=Scene().Nodes[0];
            var type=new Step {Op="type"};
            Refuse<InvalidOperationException>(()=>SendText("abc",full=>{
                if(!SameKeyboardTarget(type,original,batches.Count==0?"7,1":"7,2","Title","field"))
                    throw new InvalidOperationException();
            },live));
            Check(batches.Count==1,"A later scalar went to the replacement target");
            Console.WriteLine("OK scalar boundaries, malformed input, cancellation and mid-string focus loss");
        }
        static void PointerChecks()
        {
            batches.Clear();
            var twice=new Step {Op="double",Id=1};
            var a=Scene(); var replacement=Scene();
            Reference(replacement,1).RuntimeId=new[]{7,99};
            Action<Shot> verify=next=>{
                if(!DriveBinding(a,next,twice))throw new InvalidOperationException();
            };
            Refuse<InvalidOperationException>(()=>PointerButtons(twice,()=>verify(replacement),null,live,500));
            Check(batches.Count==0,"Hover replacement received a pointer down");
            int attempts=0;
            Refuse<InvalidOperationException>(()=>PointerButtons(twice,
                ()=>verify(++attempts==1?Scene():replacement),null,live,500));
            Check(attempts==2 && batches.Select(b=>b.Single().Payload.Mouse.Flags).SequenceEqual(new[]{2u,4u}),
                "Double click was not rechecked before the second down");
            batches.Clear();
            Refuse<InvalidOperationException>(()=>PointerButtons(twice,()=>verify(Scene()),null,live,1));
            Check(batches.Select(b=>b.Single().Payload.Mouse.Flags).SequenceEqual(new[]{2u,4u}),
                "Slow revalidation emitted a late second click");
            batches.Clear();
            using(var stop=new CancellationTokenSource()) {
                Refuse<OperationCanceledException>(()=>PointerButtons(new Step{Op="drag"},()=>{},()=>{
                    stop.Cancel();
                    Send(stop.Token,Mouse(0xC001));
                },stop.Token,0));
                Check(batches.Select(b=>b.Single().Payload.Mouse.Flags).SequenceEqual(new[]{2u,4u}),
                    "Canceled drag did not release exactly once");
            }
            Console.WriteLine("OK hover replacement, second click and drag release");
        }
        static void Main()
        {
            Check(typeof(Desktop).GetMethod("SendInput",BindingFlags.Static|BindingFlags.NonPublic)==null,
                "Native SendInput must be absent from this assembly");
            BindingChecks();
            TextChecks();
            PointerChecks();
            PointerMotionChecks();
            Console.WriteLine("PASS synthetic Drive guards. No windows, hooks or system input.");
        }
    }
}
