using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Task liveInputFlight;
        bool LiveInputActive { get { return scrolling!=null || dictation!=null || toggling!=null; } }
        void CheckLiveTarget(Target chosen,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(target!=chosen || !takeover.Armed || overlay==null || !overlay.InPlace || !overlay.Painted ||
                input.Text.Length!=0 || quitting)throw new OperationCanceledException(stop);
        }
        void CloseLiveAudio()
        {
            ForgetWindowPair();
            recording=heldMic=live=false;
            voiceGeneration++;
            voice.Cancel();
            EndListeningViews();
        }

        // A canceled COM operation may return later. Keep a single native
        // operation in flight and retire its result without retrying the edit.
        async Task<T> LiveInputWork<T>(Func<CancellationToken,T> action,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(liveInputFlight!=null && !liveInputFlight.IsCompleted)
                throw new InvalidOperationException(L("上次语音操作仍在结束。","The previous voice action is still ending."));
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                timeout.CancelAfter(6000);
                var token=timeout.Token;
                var work=Task.Run(()=>action(token),token);
                liveInputFlight=work;
                try {
                    var limit=Task.Delay(Timeout.Infinite,token);
                    if(await Task.WhenAny(work,limit)!=work || token.IsCancellationRequested) {
                        RetireLiveInputWork(work);
                        takeover.Interrupt();
                        throw new OperationCanceledException(stop);
                    }
                    var value=await work;
                    stop.ThrowIfCancellationRequested();
                    return value;
                } finally {
                    timeout.Cancel();
                    if(work.IsCompleted && liveInputFlight==work)liveInputFlight=null;
                }
            }
        }
        async void RetireLiveInputWork(Task work)
        {
            try { await work; } catch(Exception) {}
            finally { if(liveInputFlight==work)liveInputFlight=null; }
        }

    }
}
