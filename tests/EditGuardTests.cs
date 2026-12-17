// Exercise the exact edit dispatcher with in-memory providers. No windows,
// hooks, native messages, speech sessions or automation elements are created.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    public static partial class Desktop
    {
        static void ExpectEdit(bool condition,string message)
        {
            if(!condition)throw new Exception(message);
        }

        static void CanceledEdit(Action edit,CancellationToken token)
        {
            try { edit(); }
            catch(OperationCanceledException e) {
                ExpectEdit(e.CancellationToken==token,"Lost the job cancellation token.");
                return;
            }
            throw new Exception("Stale edit was accepted.");
        }

        static void EditOrder()
        {
            var live=CancellationToken.None;
            string events="";
            Action notify=()=>events+="N";
            Action select=()=>events+="S";
            Action write=()=>events+="W";
            Func<bool> check=()=>{events+="?";return true;};
            ApplyEdit(live,notify,check,select,write);
            ExpectEdit(events=="?N?S?W","Expected a fresh guard before both native messages and one notification.");
            events="";
            ApplyEdit(live,null,check,select,write);
            ExpectEdit(events=="?S?W","The native guard must also work without a send notification.");
            events="";
            ApplyEdit(live,notify,check,null,write);
            ExpectEdit(events=="?N?W","The UIA provider needs one send and a final check.");
            events="";
            ApplyEdit(live,notify,null,null,write);
            ExpectEdit(events=="NW","An existing one-shot callback was replayed.");
            events="";
            ApplyEdit(live,null,null,select,write);
            ExpectEdit(events=="SW","The token-only classic path changed.");
            events="";
            CanceledEdit(()=>ApplyEdit(live,notify,()=>false,select,write),live);
            ExpectEdit(events=="","Revoked approval reached a send notification or selection.");
            bool active=true;
            CanceledEdit(()=>ApplyEdit(live,()=>{notify();active=false;},()=>active,null,write),live);
            ExpectEdit(events=="N","Approval changed during the UIA send notification.");
        }

        static void EditDuringRead()
        {
            // Model a new audio onset while dispatch is blocked in the
            // post-selection value check. UI cancellation has not run yet.
            using(var reading=new ManualResetEventSlim())
            using(var changed=new ManualResetEventSlim())
            using(var job=new CancellationTokenSource()) {
                int version=7,sent=0,selected=0,written=0;
                var audio=Task.Run(()=>{
                    ExpectEdit(reading.Wait(3000),"Selection did not reach read-back.");
                    Interlocked.Increment(ref version);
                    changed.Set();
                });
                CanceledEdit(()=>ApplyEdit(job.Token,()=>sent++,()=>Volatile.Read(ref version)==7,()=>{
                    selected++;
                    reading.Set();
                    ExpectEdit(changed.Wait(3000),"No onset during read-back.");
                },()=>written++),job.Token);
                audio.GetAwaiter().GetResult();
                ExpectEdit(!job.IsCancellationRequested && sent==1 && selected==1 && written==0,
                    "A late onset allowed EM_REPLACESEL or repeated the send notification.");
            }
        }

        static void EditFailures()
        {
            int calls=0;
            using(var job=new CancellationTokenSource()) {
                CanceledEdit(()=>ApplyEdit(job.Token,null,()=>true,job.Cancel,()=>calls++),job.Token);
                CanceledEdit(()=>ApplyEdit(job.Token,()=>calls++,()=>true,null,()=>calls++),job.Token);
                ExpectEdit(calls==0,"Cancellation failed before selection or between selection and writing.");
            }
            using(var job=new CancellationTokenSource()) {
                CanceledEdit(()=>ApplyEdit(job.Token,null,()=>{job.Cancel();return true;},null,()=>calls++),job.Token);
                ExpectEdit(calls==0,"Cancellation during a version check reached the provider.");
            }
            var failure=new InvalidOperationException("Synthetic provider failure");
            try {
                ApplyEdit(CancellationToken.None,null,()=>true,()=>{throw failure;},()=>calls++);
                throw new Exception("Lost the selection error.");
            } catch(InvalidOperationException e) {
                ExpectEdit(e==failure && calls==0,"An unverified selection reached the provider.");
            }
            try {
                ApplyEdit(CancellationToken.None,null,()=>true,null,()=>{calls++;throw failure;});
                throw new Exception("Lost the provider error.");
            } catch(InvalidOperationException e) {
                ExpectEdit(e==failure && calls==1,"An uncertain edit was retried.");
            }
        }

        static int Main()
        {
            try {
                EditOrder();
                EditDuringRead();
                EditFailures();
                Console.WriteLine("OK edit guard: UIA, classic selection, concurrent onset, cancellation and no retry.");
                return 0;
            } catch(Exception error) { Console.Error.WriteLine(error.Message);return 1; }
        }
    }
}
