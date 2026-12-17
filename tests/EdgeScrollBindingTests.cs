// Synthetic fragments only. No UIA clients, browser processes or input.
using System;
using System.Threading;

namespace AirPilot
{
    public static partial class Desktop
    {
        sealed class MockFragment
        {
            internal int Index;
            internal int[] Relative;
        }

        sealed class Siblings
        {
            internal readonly MockFragment Root=new MockFragment { Index=-1 };
            internal readonly MockFragment[] Items;
            internal int[] Host={42,117,4,0,0,765};
            internal int Hwnd=117;
            internal int Visits,Ids;
            internal bool Cycle;
            internal Action OnNavigate,OnRuntime;
            internal Siblings(int n)
            {
                Items=new MockFragment[n];
                for(int i=0;i<n;i++)Items[i]=new MockFragment { Index=i,Relative=new[]{3,5,1,1000+i} };
            }

            internal int[] Identity(int index)
            {
                var id=Items[index].Relative;
                return new[]{42,117,4,id[1],id[2],id[3]};
            }

            MockFragment Navigate(MockFragment item,int direction)
            {
                Visits++;
                if(OnNavigate!=null)OnNavigate();
                int next;
                if(item==Root && direction==3)next=0;
                else if(item==Root && direction==4)next=Items.Length-1;
                else if(item!=Root && direction==1)next=item.Index+1;
                else if(item!=Root && direction==2)next=item.Index-1;
                else throw new Exception("Unexpected navigation direction or parent.");
                if(Cycle && item!=Root)return item;
                return next<0 || next>=Items.Length?null:Items[next];
            }

            int[] Runtime(MockFragment item)
            {
                Ids++;
                if(OnRuntime!=null)OnRuntime();
                return item.Relative;
            }

            internal MockFragment Locate(int[] id,int budget,int order,CancellationToken stop=default(CancellationToken))
            {
                Visits=Ids=0;
                return EdgeProvider.ScrollChild(Root,Hwnd,Host,id,budget,order,stop,Navigate,Runtime);
            }
        }

        static void AssertBinding(bool ok,string detail)
        {
            if(!ok)throw new Exception(detail);
        }

        static void RejectBinding<T>(Action action) where T:Exception
        {
            try { action(); }
            catch(T) { return; }
            throw new Exception("Expected "+typeof(T).Name);
        }

        static void Orders()
        {
            int checkedPaths=0;
            for(int count=1;count<=96;count++) {
                var row=new Siblings(count);
                for(int i=0;i<count;i++) {
                    var id=row.Identity(i);
                    int predicted=EdgeProvider.ProbeOrder(i,count,96);
                    int near=Math.Min(i+1,count-i);
                    AssertBinding(row.Locate(id,96,predicted)==row.Items[i] && row.Visits==near && row.Ids==near,
                        "Correct cached order did not start at the nearer end.");
                    // Control view can omit or flatten a raw fragment. A
                    // missing, reversed or inaccurate hint can affect cost only.
                    foreach(var order in new[]{0,-predicted,1,-1}) {
                        AssertBinding(row.Locate(id,96,order)==row.Items[i] &&
                            row.Visits<=count && row.Ids==row.Visits,"Hint changed identity or exceeded the row.");
                        checkedPaths++;
                    }
                }
            }
            // Representative late group in a form, plus two status outputs.
            var form=new Siblings(14);
            var target=form.Identity(11);
            AssertBinding(form.Locate(target,96,EdgeProvider.ProbeOrder(11,14,96))==form.Items[11] &&
                form.Visits==3,"Late embedded list did not use the back of the row.");
            int predictedProbes=form.Visits;
            AssertBinding(form.Locate(target,96,0)==form.Items[11] && form.Visits==6,
                "Unhinted walk did not alternate ends.");
            Console.WriteLine("OK {0} mismatched or absent hints. Synthetic slot 12/14: forward=12, hinted={1}, alternating={2}.",
                checkedPaths,predictedProbes,form.Visits);
        }

        static void Boundaries()
        {
            var wide=new Siblings(140);
            foreach(int budget in new[]{1,4,23,96}) {
                int order=EdgeProvider.ProbeOrder(139,140,budget);
                AssertBinding(wide.Locate(wide.Identity(139),budget,order)==null &&
                    wide.Visits==budget && wide.Ids==budget,"Wide row bypassed the original forward budget.");
                AssertBinding(wide.Locate(wide.Identity(budget-1),budget,order)==wide.Items[budget-1] &&
                    wide.Visits==budget,"Lost the last permitted forward probe.");
                AssertBinding(wide.Locate(wide.Identity(68),budget,0)==null &&
                    wide.Visits==budget && wide.Ids==budget,"Both ends received separate budgets.");
            }
            var row=new Siblings(10);
            int[] missing={42,117,4,5,1,999};
            RejectBinding<InvalidOperationException>(()=>row.Locate(missing,96,0));
            AssertBinding(row.Visits==11,"Crossing did not stop the walk.");
            row.Cycle=true;
            RejectBinding<InvalidOperationException>(()=>row.Locate(missing,96,6));
            AssertBinding(row.Visits==2,"A sibling cycle was not rejected.");
            var empty=new Siblings(0);
            RejectBinding<InvalidOperationException>(()=>empty.Locate(missing,96,0));
            row.Cycle=false;
            var target=row.Identity(8);
            for(int i=0;i<target.Length;i++) {
                var wrong=(int[])target.Clone();
                wrong[i]+=10000;
                RejectBinding<InvalidOperationException>(()=>row.Locate(wrong,96,-2));
            }
            row.Hwnd++;
            RejectBinding<InvalidOperationException>(()=>row.Locate(target,96,-2));
            row.Hwnd--;
            row.Items[9].Relative=new[]{3,4,1,target[5]};
            AssertBinding(row.Locate(target,96,-2)==row.Items[8],"Another frame reused a node number.");
            foreach(var bad in new int[][] { null,new[]{3,5},new[]{2,5,1,target[5]} }) {
                row.Items[9].Relative=bad;
                RejectBinding<InvalidOperationException>(()=>row.Locate(target,96,-2));
            }
        }

        static void Interruptions()
        {
            var row=new Siblings(8);
            int[] id=row.Identity(7);
            RejectBinding<OperationCanceledException>(()=>row.Locate(id,96,-1,new CancellationToken(true)));
            AssertBinding(row.Visits==0 && row.Ids==0,"Canceled search called the provider.");
            using(var stop=new CancellationTokenSource()) {
                row.OnNavigate=stop.Cancel;
                RejectBinding<OperationCanceledException>(()=>row.Locate(id,96,-1,stop.Token));
                AssertBinding(row.Visits==1 && row.Ids==0,"Cancellation after Navigate read another identity.");
            }
            using(var stop=new CancellationTokenSource()) {
                row.OnNavigate=null;
                row.OnRuntime=stop.Cancel;
                RejectBinding<OperationCanceledException>(()=>row.Locate(id,96,-1,stop.Token));
                AssertBinding(row.Visits==1 && row.Ids==1,"Canceled final identity was accepted.");
            }
            row.OnRuntime=()=>{throw new ApplicationException("Synthetic provider error.");};
            RejectBinding<ApplicationException>(()=>row.Locate(id,96,0));
            AssertBinding(row.Visits==1,"A provider failure triggered a second route.");
        }

        static int Main()
        {
            try {
                Orders();Boundaries();Interruptions();
                Console.WriteLine("OK complete fragment IDs, shared budget, missing and cyclic siblings, cancellation and errors.");
                return 0;
            } catch(Exception error) { Console.Error.WriteLine(error.Message);return 1; }
        }
    }
}
