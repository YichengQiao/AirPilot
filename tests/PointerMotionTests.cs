#if !AIRPILOT_DRIVE_LAB
#error Pointer motion tests require the assembly without native SendInput.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Run the production route and button dispatcher. Only geometry, clock,
        // cursor feedback and the final input sink belong to the fixture.
        sealed class PointerTrace
        {
            public PointPx Origin=new PointPx(-860,-440), Start=new PointPx(-362,-139),
                End=new PointPx(89,178), Cursor;
            public NativeRect Client=new NativeRect{Left=-960,Top=-550,Right=320,Bottom=420};
            public readonly List<PointPx> Checked=new List<PointPx>(), Approach=new List<PointPx>(),
                Drag=new List<PointPx>();
            public readonly List<int> ApproachWait=new List<int>(), DragWait=new List<int>();
            public int DownChecks,EndChecks;
            public bool Revoked,RealTime;
            public Action<PointPx> Inspect;
            public Action AfterMove, OnWait, OnDownCheck, OnEndCheck;
            int allowedAt=-1;

            public uint[] Buttons
            {
                get { return batches.Select(b=>b.Single().Payload.Mouse.Flags).Where(f=>f!=0xC001u).ToArray(); }
            }
            bool Held { get { return Buttons.LastOrDefault()==2u; } }
            public bool Inside(PointPx p)
            {
                return p.X>=Client.Left && p.X<Client.Right && p.Y>=Client.Top && p.Y<Client.Bottom;
            }
            void Authorize()
            {
                if(Revoked)throw new OperationCanceledException();
                allowedAt=batches.Count;
            }
            void Preflight(PointPx p)
            {
                Check(batches.Count==0,"Preflight ran after initial motion");
                Checked.Add(p);
                if(Inspect!=null)Inspect(p);
            }
            void MovePoint(PointPx previous,PointPx next,bool held)
            {
                Check(allowedAt==batches.Count && !Revoked,"Move without a fresh lease");
                Check(held==Held && Checked.Contains(next),"Wrong button state or unchecked route point");
                if(!previous.Equals(Cursor))throw new InvalidOperationException("Synthetic cursor drift");
                (held?Drag:Approach).Add(next);
                Send(live,Mouse(0xC001,Absolute(next.X,-1920,3840),Absolute(next.Y,-1080,2160)));
                Cursor=next;
                if(AfterMove!=null)AfterMove();
            }
            void BeforeDown()
            {
                Check(!Held && Cursor.Equals(Start),"Button check missed the destination");
                DownChecks++;
                if(OnDownCheck!=null)OnDownCheck();
            }
            void VerifyEnd(PointPx point)
            {
                Check(Held && point.Equals(End) && Cursor.Equals(End),"Drag endpoint was not verified while held");
                EndChecks++;
                if(OnEndCheck!=null)OnEndCheck();
            }
            public void Run(PointerSpeed speed,string op="click",CancellationToken stop=default(CancellationToken),
                uint interval=1500)
            {
                batches.Clear();
                Cursor=Origin;
                Action<int> pause=null;
                if(RealTime)pause=speed==PointerSpeed.Fast?new Action<int>(ms=>Pause(ms,stop)):PointerWait(stop);
                RunPointer(new Step{Op=op},Origin,Start,op=="drag"?End:Start,Client,speed,Preflight,
                    MovePoint,BeforeDown,VerifyEnd,ms=>{
                        Check(ms>=0,"Negative motion delay");
                        (Held?DragWait:ApproachWait).Add(ms);
                        if(OnWait!=null)OnWait();
                        if(pause!=null)pause(ms);
                    },Authorize,stop,interval);
                Check(batches.All(b=>b.Length==1 && b[0].Type==0 &&
                    b[0].Payload.Mouse.Tag.ToInt64()==InputTag),"Untagged or unexpected pointer batch");
            }
        }

        static void CheckMotion(PointerSpeed speed,int settle,int points,int interval)
        {
            var click=new PointerTrace{RealTime=true};
            var timer=Stopwatch.StartNew();
            click.Run(speed);
            timer.Stop();
            Check(click.Buttons.SequenceEqual(new[]{2u,4u}) && click.DownChecks==1 && click.EndChecks==0 &&
                click.Approach.Last().Equals(click.Start) && click.ApproachWait.Last()==settle &&
                click.Approach.All(click.Inside) && click.Drag.Count==0,"Click did not settle on the point");
            Check(speed==PointerSpeed.Fast?click.Approach.Count==1:click.Approach.Count>2,
                "Wrong approach profile");
            int travel=speed==PointerSpeed.Fast?0:speed==PointerSpeed.Normal?354:708;
            Check(click.ApproachWait.Sum()==travel+settle &&
                click.Checked.SequenceEqual(click.Approach) && click.Approach.Distinct().Count()==click.Approach.Count,
                "Approach skipped a check, repeated a sample or used the wrong pace");
            if(speed!=PointerSpeed.Fast) {
                var previous=click.Origin;
                var strides=new List<int>();
                foreach(var p in click.Approach) {
                    Check(p.X>=previous.X && p.Y>=previous.Y,"Approach reversed direction");
                    strides.Add(p.X-previous.X+p.Y-previous.Y);
                    previous=p;
                }
                Check(strides.First()<strides[strides.Count/2] && strides.Last()<strides[strides.Count/2],
                    "Approach did not ease in and out");
            }
            Check(timer.ElapsedMilliseconds+10>=click.ApproachWait.Sum(),"Recorded wait was not applied");
            Console.WriteLine("OK {0} simulated click, {1} moves, planned {2} ms, measured {3} ms",
                speed,click.Approach.Count,click.ApproachWait.Sum(),timer.ElapsedMilliseconds);
            var drag=new PointerTrace{RealTime=true};
            // Start over the drag handle to time the held portion separately.
            // A slow hit test before button down must not consume this budget.
            drag.Origin=drag.Start;
            drag.OnDownCheck=()=>{ if(speed==PointerSpeed.Normal)Pause(180,live);timer.Restart(); };
            drag.Run(speed,"drag");
            timer.Stop();
            Check(drag.Buttons.SequenceEqual(new[]{2u,4u}) && drag.DownChecks==1 && drag.EndChecks==1 &&
                drag.Drag.Count==points && drag.Drag.Last().Equals(drag.End) &&
                drag.DragWait.SequenceEqual(Enumerable.Repeat(interval,points+1)),
                "Wrong drag pace or number of button events");
            var anchors=Enumerable.Range(1,20).Select(i=>new PointPx(
                drag.Start.X+(drag.End.X-drag.Start.X)*i/20,drag.Start.Y+(drag.End.Y-drag.Start.Y)*i/20));
            Check(drag.Checked.SequenceEqual(drag.Approach.Concat(drag.Drag)) &&
                drag.Drag.Where((p,i)=>(i+1)%(points/20)==0).SequenceEqual(anchors),
                "A faster or slower drag missed an original route anchor");
            Check(timer.ElapsedMilliseconds+35>=drag.DragWait.Sum(),"Slow hit testing compressed the drag");
            Console.WriteLine("OK {0} simulated drag, {1} moves, planned {2} ms held, measured {3} ms",
                speed,drag.Drag.Count,drag.DragWait.Sum(),timer.ElapsedMilliseconds);
        }

        static void CheckMotionBounds()
        {
            foreach(var speed in new[]{PointerSpeed.Normal,PointerSpeed.Slow}) {
                foreach(var outside in new[]{new PointPx(-1210,60),new PointPx(320,-50),new PointPx(-20,420)}) {
                    var cross=new PointerTrace{Origin=outside};
                    cross.Run(speed);
                    Check(cross.Approach.Count>1 && cross.Approach.All(cross.Inside) &&
                        cross.Checked.All(cross.Inside) && cross.Cursor.Equals(cross.Start),
                        "A cross-window approach traversed a foreign point");
                }
                var close=new PointerTrace{Origin=new PointPx(-363,-138)};
                close.Run(speed);
                Check(close.Cursor.Equals(close.Start) && close.Approach.All(p=>p.X>=-363 && p.X<=-362 &&
                    p.Y>=-139 && p.Y<=-138),"Short motion overshot its target");
                foreach(var trace in new[]{new PointerTrace{Origin=new PointPx(-362,-139)},
                    new PointerTrace{Client=new NativeRect()},new PointerTrace{Start=new PointPx(320,0)}}) {
                    trace.Run(speed);
                    Check(trace.Approach.Count==1 && trace.Cursor.Equals(trace.Start) &&
                        trace.ApproachWait.Last()==(speed==PointerSpeed.Normal?170:420),
                        "Unsafe or redundant interpolation at the client boundary");
                }
            }
        }

        static void CheckMotionStops()
        {
            var blocked=new PointerTrace();
            blocked.Inspect=p=>{ if(p.Equals(blocked.End))throw new InvalidOperationException(); };
            Refuse<InvalidOperationException>(()=>blocked.Run(PointerSpeed.Slow,"drag"));
            Check(batches.Count==0,"Blocked drag moved before route preflight finished");
            var stopped=new PointerTrace();
            Refuse<OperationCanceledException>(()=>stopped.Run(PointerSpeed.Normal,"click",new CancellationToken(true)));
            Check(stopped.Checked.Count==0 && batches.Count==0,"Started a canceled route");
            var drift=new PointerTrace();
            drift.AfterMove=()=>drift.Cursor.X++;
            Refuse<InvalidOperationException>(()=>drift.Run(PointerSpeed.Normal));
            Check(drift.Approach.Count==1 && drift.Buttons.Length==0,"Cursor drift was overwritten");
            using(var cancel=new CancellationTokenSource()) {
                var interrupted=new PointerTrace{AfterMove=cancel.Cancel};
                Refuse<OperationCanceledException>(()=>interrupted.Run(PointerSpeed.Slow,"click",cancel.Token));
                Check(interrupted.Approach.Count==1 && interrupted.Buttons.Length==0,"Moved after cancellation");
            }
            var stale=new PointerTrace();
            stale.AfterMove=()=>stale.Revoked=true;
            Refuse<OperationCanceledException>(()=>stale.Run(PointerSpeed.Normal));
            Check(stale.Approach.Count==1 && stale.Buttons.Length==0,"Moved after lease loss");
            var hover=new PointerTrace();
            hover.OnDownCheck=()=>hover.Revoked=true;
            Refuse<OperationCanceledException>(()=>hover.Run(PointerSpeed.Fast));
            Check(hover.Buttons.Length==0,"Lease revoked in final hit check still pressed the button");
            var settling=new PointerTrace();
            settling.OnWait=()=>{ if(settling.Cursor.Equals(settling.Start))settling.Revoked=true; };
            Refuse<OperationCanceledException>(()=>settling.Run(PointerSpeed.Slow));
            Check(settling.DownChecks==0 && settling.Buttons.Length==0,"Hover interruption arrived too late");
            var held=new PointerTrace();
            held.OnWait=()=>{ if(held.Drag.Count==1)held.Revoked=true; };
            Refuse<OperationCanceledException>(()=>held.Run(PointerSpeed.Normal,"drag"));
            Check(held.Drag.Count==1 && held.Buttons.SequenceEqual(new[]{2u,4u}),
                "Interrupted drag moved again or failed to release once");
            using(var cancel=new CancellationTokenSource()) {
                var midDrag=new PointerTrace();
                midDrag.AfterMove=()=>{ if(midDrag.Drag.Count==2)cancel.Cancel(); };
                Refuse<OperationCanceledException>(()=>midDrag.Run(PointerSpeed.Slow,"drag",cancel.Token));
                Check(midDrag.Drag.Count==2 && midDrag.Buttons.SequenceEqual(new[]{2u,4u}),
                    "Canceled route sent another drag sample or lost release");
            }
            var end=new PointerTrace{OnEndCheck=()=>{ throw new InvalidOperationException(); }};
            Refuse<InvalidOperationException>(()=>end.Run(PointerSpeed.Slow,"drag"));
            Check(end.EndChecks==1 && end.Buttons.SequenceEqual(new[]{2u,4u}),"Drag end failure lost release");
            var twice=new PointerTrace();
            twice.Run(PointerSpeed.Slow,"double");
            Check(twice.DownChecks==2 && twice.Approach.Count(p=>p.Equals(twice.Start))==1 &&
                twice.Buttons.SequenceEqual(new[]{2u,4u,2u,4u}),
                "Double click lost a check or repeated the approach");
            var changed=new PointerTrace();
            changed.OnDownCheck=()=>{ if(changed.DownChecks==2)throw new InvalidOperationException(); };
            Refuse<InvalidOperationException>(()=>changed.Run(PointerSpeed.Normal,"double"));
            Check(changed.DownChecks==2 && changed.Buttons.SequenceEqual(new[]{2u,4u}),
                "Replaced control received a second click");
            var elapsed=new PointerTrace();
            Refuse<InvalidOperationException>(()=>elapsed.Run(PointerSpeed.Fast,"double",interval:1));
            Check(elapsed.Buttons.SequenceEqual(new[]{2u,4u}),"Dispatcher ignored the system double-click limit");
        }

        static void PointerMotionChecks()
        {
            CheckMotion(PointerSpeed.Fast,35,20,12);
            CheckMotion(PointerSpeed.Normal,170,40,16);
            CheckMotion(PointerSpeed.Slow,420,60,21);
            CheckMotionBounds();
            CheckMotionStops();
            Console.WriteLine("OK pointer paths, client edges, interruption, drag release and double click");
        }
    }
}
