using System.Collections.Generic;
using System.Threading;

namespace AirPilot
{
    // At most three complete utterances plus the newest preview. An optional
    // second local decoder consumes previews only. A phrase boundary invalidates
    // even a preview that has already reached the UI dispatcher.
    internal sealed class WhisperQueue
    {
        readonly Queue<byte[]> finals = new Queue<byte[]>();
        byte[] latest,anticipated;
        int latestVoiced;
        int phrase;
        bool done;
        readonly bool separate,predictOnShared;

        internal WhisperQueue(bool separatePreview = false, bool predictOnShared = false)
        {
            separate=separatePreview;
            this.predictOnShared=!separatePreview && predictOnShared;
        }

        internal void Preview(byte[] data)
        {
            Preview(data,0);
        }

        internal void Preview(byte[] data,int voiced)
        {
            lock (finals)
            {
                // An unstarted guess must never queue ahead of resumed speech.
                if(predictOnShared)anticipated=null;
                latest = data;
                latestVoiced = voiced;
                Monitor.PulseAll(finals);
            }
        }

        // A dedicated decoder or the idle local command worker can get
        // ahead of a possible boundary. A real final always wins.
        internal void Anticipate(byte[] data)
        {
            lock(finals) {
                if(done || (!separate && !predictOnShared) || finals.Count!=0)return;
                anticipated=data;
                Monitor.PulseAll(finals);
            }
        }

        internal void Final(byte[] data)
        {
            lock (finals)
            {
                anticipated=null;
                latest = null;
                ++phrase;
                if (finals.Count >= 3)
                    throw new VoiceProblem("Whisper cannot keep up · 请缩短指令或使用更快的本地模型");
                finals.Enqueue(data);
                Monitor.PulseAll(finals);
            }
        }

        internal void End()
        {
            lock (finals)
            {
                done = true;
                anticipated=null;
                latest = null;
                ++phrase;
                Monitor.PulseAll(finals);
            }
        }

        internal bool Current(int id) { lock (finals) return id == phrase; }

        internal static bool SameAudio(byte[] predicted,byte[] captured)
        {
            if(predicted==null || captured==null || predicted.Length!=captured.Length)return false;
            for(int i=0;i<captured.Length;i++)if(predicted[i]!=captured[i])return false;
            return true;
        }

        // The only final reader is waiting for its own HTTP request. The
        // oldest complete recording, never a later queued command, can
        // justify waiting longer for that request. The arrays are immutable.
        // Compare outside the capture lock. Do not remove or publish anything.
        internal bool HasMatchingFinal(byte[] predicted)
        {
            byte[] captured;
            lock(finals) captured=finals.Count==0?null:finals.Peek();
            return SameAudio(predicted,captured);
        }

        internal byte[] TakePreview(CancellationToken stop, out int id)
        {
            int voiced;
            return TakePreview(stop,out id,out voiced);
        }

        internal byte[] TakePreview(CancellationToken stop, out int id,out int voiced)
        {
            lock (finals)
            {
                if (!separate) throw new System.InvalidOperationException("No separate preview reader.");
                while (!done && latest == null) Monitor.Wait(finals);
                stop.ThrowIfCancellationRequested();
                id = phrase;
                voiced = latest==null?0:latestVoiced;
                var snapshot = latest;
                latest = null;
                return snapshot;
            }
        }

        internal byte[] Take(CancellationToken stop, out int? previewId)
        {
            int voiced;
            return Take(stop,out previewId,out voiced);
        }

        internal byte[] Take(CancellationToken stop, out int? previewId,out int voiced)
        {
            // A reader unaware of predictions can never treat one as final.
            bool speculative;
            byte[] data;
            do { data=Take(stop,out previewId,out voiced,out speculative); } while(speculative);
            return data;
        }

        internal byte[] Take(CancellationToken stop,out int? previewId,out int voiced,out bool speculative)
        {
            lock (finals)
            {
                // Produce always signals End, including on cancellation and errors.
                while (!done && finals.Count == 0 && anticipated==null && (separate || latest == null)) Monitor.Wait(finals);
                stop.ThrowIfCancellationRequested();
                speculative=false;
                previewId = null;
                voiced = 0;
                if (finals.Count > 0) return finals.Dequeue();
                if (done) return null;
                if(anticipated!=null && (separate || latest==null)) {
                    var data=anticipated;
                    anticipated=null;
                    speculative=true;
                    return data;
                }
                previewId = phrase;
                voiced = latestVoiced;
                var snapshot = latest;
                latest = null;
                return snapshot;
            }
        }
    }
}
