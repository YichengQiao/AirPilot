using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Only observe an individual field already admitted by ReadTree.
        // A protected sibling may suppress images without hiding this field.
        // If there is no verifiable UIA anchor, Wait still supplies the timer.
        internal static FieldWake WatchChanges(Shot shot,Node node,CancellationToken stop)
        {
            var wake=new FieldWake(stop);
            Frame frame;
            Anchor anchor;
            if(stop.IsCancellationRequested || shot==null || shot.Target==null ||
                string.IsNullOrEmpty(shot.Surface) || node==null || !node.Enabled || node.ValueClipped ||
                node.Role!="field" || node.ValueHash==null ||
                !shot.Nodes.Contains(node) || Rules.Restricted(new Step {Op="set"},node) ||
                !Frames.TryGetValue(shot,out frame) || frame.Incomplete ||
                !frame.Anchors.TryGetValue(node.Id,out anchor) || anchor.Element==null ||
                anchor.ValueDigest==null || anchor.RuntimeId==null ||
                node.RuntimeKey!=string.Join(",",anchor.RuntimeId) ||
                node.ValueHash!=Convert.ToBase64String(anchor.ValueDigest))return wake;

            // Give the worker just the verified element and the identity and
            // geometry needed by GuardElement. Do not capture the original shot.
            var t=shot.Target;
            var bounds=new Shot {Left=shot.Left,Top=shot.Top,Width=shot.Width,Height=shot.Height,
                Target=new Target {Pid=t.Pid,Born=t.Born,Handle=t.Handle,Name=t.Name}};
            wake.Start(bounds,anchor.Element,anchor.RuntimeId);
            return wake;
        }

        internal sealed partial class FieldWake : IDisposable
        {
            // One MTA owns both registration and removal. Neither the caller
            // nor a subsequent watch waits for a blocked COM provider.
            static int occupied;
            readonly CancellationToken stop;
            readonly object closing=new object();
            readonly SemaphoreSlim signal=new SemaphoreSlim(0,1);
            int pending,waiting,disposed,registered;
            const int Spacing=80;
            int lastWake=unchecked(Environment.TickCount-Spacing);

            internal FieldWake(CancellationToken token) { stop=token; }
            bool Closed {get {return Volatile.Read(ref disposed)!=0 || stop.IsCancellationRequested;}}
            internal bool Registered {get {return !Closed && Volatile.Read(ref registered)!=0;}}

            internal void Start(Shot bounds,AutomationElement field,int[] runtime)
            {
                if(Closed || Interlocked.CompareExchange(ref occupied,1,0)!=0)return;
                try {
                    var worker=new Thread(()=>Observe(bounds,field,runtime)) { IsBackground=true };
                    worker.SetApartmentState(ApartmentState.MTA);
                    worker.Start();
                } catch(Exception) { Interlocked.Exchange(ref occupied,0); }
            }

            void Observe(Shot bounds,AutomationElement field,int[] runtime)
            {
                AutomationPropertyChangedEventHandler handler=Changed;
                bool attempted=false;
                try {
                    using(stop.Register(Dispose)) {
                        if(Closed)return;
                        GuardElement(bounds,field,stop);
                        if(!field.GetRuntimeId().SequenceEqual(runtime) ||
                            field.Current.ControlType!=ControlType.Edit || field.Current.IsPassword || Closed)return;
                        attempted=true;
                        Automation.AddAutomationPropertyChangedEventHandler(field,TreeScope.Element,
                            handler,ValuePattern.ValueProperty);
                        Volatile.Write(ref registered,1);
                        lock(closing)if(!Closed)Monitor.Wait(closing,30000);
                    }
                } catch(Exception) { /* Unsupported, stale or canceled. Keep polling. */ }
                finally {
                    Volatile.Write(ref registered,0);
                    bool released=!attempted;
                    if(attempted) {
                        try {
                            Automation.RemoveAutomationPropertyChangedEventHandler(field,handler);
                            released=true;
                        } catch(Exception) {
                            // An unconfirmed removal disables further subscriptions
                            // for this process. The old callback is already inert.
                        }
                    }
                    if(released)Interlocked.Exchange(ref occupied,0);
                }
            }

            // Never inspect or store the sender, event args, old or new value.
            // The caller always re-reads and validates the original binding.
            void Changed(object sender,AutomationPropertyChangedEventArgs args)
            {
                if(Registered)Pulse();
            }
            void Pulse()
            {
                if(Interlocked.Exchange(ref pending,1)==0)signal.Release();
            }

            internal async Task<bool> Wait(int milliseconds,CancellationToken token)
            {
                if(milliseconds<0 || milliseconds>30000)throw new ArgumentOutOfRangeException("milliseconds");
                stop.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
                if(Closed)throw new OperationCanceledException();
                if(Interlocked.CompareExchange(ref waiting,1,0)!=0)
                    throw new InvalidOperationException("Only one field read may wait at a time.");
                bool woke=false;
                try {
                    using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop,token)) {
                        int start=Environment.TickCount;
                        woke=await signal.WaitAsync(milliseconds,cancel.Token).ConfigureAwait(false);
                        if(woke && !Closed) {
                            // Coalesce noisy providers, without extending the timer.
                            int now=Environment.TickCount;
                            int delay=Math.Min(Spacing-unchecked(now-lastWake),milliseconds-unchecked(now-start));
                            if(delay>0)await Task.Delay(delay,cancel.Token).ConfigureAwait(false);
                            lastWake=Environment.TickCount;
                        }
                        cancel.Token.ThrowIfCancellationRequested();
                        if(Closed)throw new OperationCanceledException();
                        return woke;
                    }
                } finally {
                    if(woke)Interlocked.Exchange(ref pending,0);
                    Volatile.Write(ref waiting,0);
                }
            }

            public void Dispose()
            {
                if(Interlocked.Exchange(ref disposed,1)!=0)return;
                lock(closing)Monitor.Pulse(closing);
                // Do not destroy the semaphore under an in-flight callback.
                // Only WaitAsync is used, so no native wait handle is created.
                Pulse();
            }
        }
    }
}
