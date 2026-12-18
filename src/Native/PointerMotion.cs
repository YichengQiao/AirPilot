using System;
using System.Collections.Generic;
using System.Threading;

namespace AirPilot
{
    // Physical pixels and milliseconds. Shared with the in-panel demonstration.
    internal static class PointerPace
    {
        internal static int TravelMs(PointerSpeed speed,double pixels)
        {
            if(speed==PointerSpeed.Fast || pixels<=0)return 0;
            int normal=(int)Math.Round(Math.Min(720,160+pixels/3));
            return speed==PointerSpeed.Normal?normal:normal*2;
        }
        internal static int HoverMs(PointerSpeed speed)
        {
            return speed==PointerSpeed.Fast?35:speed==PointerSpeed.Normal?170:420;
        }
        internal static double Progress(double fraction)
        {
            double t=Math.Max(0,Math.Min(1,fraction));
            return t*t*(3-2*t);
        }
    }

    public static partial class Desktop
    {
        // The confirmation button is usually outside the approved window.
        // Cut the approach line at the client boundary, never send motion
        // samples to another app or to the non-client area on the way in.
        static PointPx EntryPoint(PointPx origin,PointPx target,NativeRect client)
        {
            if(target.X<client.Left || target.X>=client.Right || target.Y<client.Top || target.Y>=client.Bottom)
                return target;
            double dx=(double)origin.X-target.X,dy=(double)origin.Y-target.Y;
            double fraction=1;
            if(origin.X<client.Left)fraction=Math.Min(fraction,((double)client.Left-target.X)/dx);
            if(origin.X>=client.Right)fraction=Math.Min(fraction,((double)client.Right-1-target.X)/dx);
            if(origin.Y<client.Top)fraction=Math.Min(fraction,((double)client.Top-target.Y)/dy);
            if(origin.Y>=client.Bottom)fraction=Math.Min(fraction,((double)client.Bottom-1-target.Y)/dy);
            // Leave a small margin at the entry edge for borders and scrollbars.
            if(fraction<1)fraction=Math.Max(0,fraction-12/Math.Sqrt(dx*dx+dy*dy));
            return new PointPx((int)Math.Round(target.X+dx*fraction),(int)Math.Round(target.Y+dy*fraction));
        }

        struct MotionSample
        {
            internal PointPx Point;
            internal int Wait;
            internal MotionSample(PointPx point,int wait) { Point=point;Wait=wait; }
        }

        // WaitOne can overshoot by a Windows scheduler tick. Use deadlines for
        // consecutive short hops, but never rush through a delayed check, shorten
        // a hover or charge time already spent approving the first button down.
        static Action<int> PointerWait(CancellationToken token)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            long due=0;
            return ms=>{
                long now=clock.ElapsedMilliseconds;
                due=ms>=35 || due==0 || now-due>32 ? now+ms : Math.Max(now+(ms+1)/2,due+ms);
                Pause((int)(due-now),token);
                if(ms>=35)due=0;
            };
        }

        static IEnumerable<MotionSample> Approach(PointPx origin,PointPx target,NativeRect client,PointerSpeed speed)
        {
            var entry=speed==PointerSpeed.Fast?target:EntryPoint(origin,target,client);
            double dx=(double)target.X-entry.X,dy=(double)target.Y-entry.Y;
            int ms=PointerPace.TravelMs(speed,Math.Sqrt(dx*dx+dy*dy));
            if(ms==0) { yield return new MotionSample(target,0);yield break; }
            if(entry.X!=origin.X || entry.Y!=origin.Y)yield return new MotionSample(entry,0);
            int steps=(ms+15)/16,last=0;
            var previous=entry;
            for(int i=1;i<=steps;i++) {
                double t=PointerPace.Progress((double)i/steps);
                var p=new PointPx((int)Math.Round(entry.X+dx*t),(int)Math.Round(entry.Y+dy*t));
                if(i!=steps && ((previous.X==p.X && previous.Y==p.Y) || (p.X==target.X && p.Y==target.Y)))continue;
                int due=i*ms/steps;
                yield return new MotionSample(p,due-last);
                last=due;
                previous=p;
            }
        }

        // Retain every original drag checkpoint at every speed. A longer drag
        // adds intermediate points, never a shortcut around an unsafe pixel.
        static IEnumerable<PointPx> DragPath(PointPx start,PointPx end,int count=20)
        {
            for(int i=1;i<=count;i++)
                yield return new PointPx((int)(start.X+((long)end.X-start.X)*i/count),
                    (int)(start.Y+((long)end.Y-start.Y)*i/count));
        }

        static int DragSteps(PointerSpeed speed)
        {
            return speed==PointerSpeed.Fast?20:speed==PointerSpeed.Normal?40:60;
        }

        static void RunPointer(Step step,PointPx origin,PointPx start,PointPx end,NativeRect client,
            PointerSpeed speed,Action<PointPx> preflight,Action<PointPx,PointPx,bool> move,
            Action beforeDown,Action<PointPx> verifyEnd,Action<int> wait,Action authorize,
            CancellationToken token,uint doubleClickTime)
        {
            int steps=DragSteps(speed);
            int interval=speed==PointerSpeed.Fast?12:speed==PointerSpeed.Normal?16:21;
            var approach=new List<MotionSample>(Approach(origin,start,client,speed));
            var drag=step.Op=="drag"?new List<PointPx>(DragPath(start,end,steps)):null;
            Action current=delegate { token.ThrowIfCancellationRequested();authorize();token.ThrowIfCancellationRequested(); };
            current();
            foreach(var sample in approach)preflight(sample.Point);
            if(drag!=null)foreach(var p in drag)preflight(p);
            var previous=origin;
            foreach(var sample in approach) {
                if(sample.Wait!=0)wait(sample.Wait);
                current();
                move(previous,sample.Point,false);
                previous=sample.Point;
            }
            wait(PointerPace.HoverMs(speed));
            PointerButtons(step,delegate { current();beforeDown();current(); },delegate {
                foreach(var p in drag) {
                    wait(interval);
                    current();
                    move(previous,p,true);
                    previous=p;
                }
                wait(interval);
                current();
                verifyEnd(end);
                current();
            },token,doubleClickTime);
        }
    }
}
