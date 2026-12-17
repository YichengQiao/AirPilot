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
        byte[] latest;
        int latestVoiced;
        int phrase;
        bool done;
        readonly bool separate;

        internal WhisperQueue(bool separatePreview = false) { separate = separatePreview; }

        internal void Preview(byte[] data)
        {
            Preview(data,0);
        }

        internal void Preview(byte[] data,int voiced)
        {
            lock (finals)
            {
                latest = data;
                latestVoiced = voiced;
                Monitor.PulseAll(finals);
            }
        }

        internal void Final(byte[] data)
        {
            lock (finals)
            {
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
                latest = null;
                ++phrase;
                Monitor.PulseAll(finals);
            }
        }

        internal bool Current(int id) { lock (finals) return id == phrase; }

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
            lock (finals)
            {
                // Produce always signals End, including on cancellation and errors.
                while (!done && finals.Count == 0 && (separate || latest == null)) Monitor.Wait(finals);
                stop.ThrowIfCancellationRequested();
                previewId = null;
                voiced = 0;
                if (finals.Count > 0) return finals.Dequeue();
                if (done) return null;
                previewId = phrase;
                voiced = latestVoiced;
                var snapshot = latest;
                latest = null;
                return snapshot;
            }
        }
    }
}
