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
        int phrase;
        bool done;
        readonly bool separate;

        internal WhisperQueue(bool separatePreview = false) { separate = separatePreview; }

        internal void Preview(byte[] data)
        {
            lock (finals)
            {
                latest = data;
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
            lock (finals)
            {
                if (!separate) throw new System.InvalidOperationException("No separate preview reader.");
                while (!done && latest == null) Monitor.Wait(finals);
                stop.ThrowIfCancellationRequested();
                id = phrase;
                var snapshot = latest;
                latest = null;
                return snapshot;
            }
        }

        internal byte[] Take(CancellationToken stop, out int? previewId)
        {
            lock (finals)
            {
                // Produce always signals End, including on cancellation and errors.
                while (!done && finals.Count == 0 && (separate || latest == null)) Monitor.Wait(finals);
                stop.ThrowIfCancellationRequested();
                previewId = null;
                if (finals.Count > 0) return finals.Dequeue();
                if (done) return null;
                previewId = phrase;
                var snapshot = latest;
                latest = null;
                return snapshot;
            }
        }
    }
}
