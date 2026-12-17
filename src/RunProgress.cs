using System;

namespace AirPilot
{
    // One sequential run. Keep only the verified prefix and the state of its
    // next step. Never retain a command, control, window or field value here.
    internal sealed class RunProgress
    {
        enum Phase { Idle, Ready, Sending, Unverified }
        readonly object gate = new object();
        readonly int count;
        int verified;
        Phase phase;

        internal RunProgress(int count)
        {
            if (count < 1) throw new ArgumentOutOfRangeException("count");
            this.count = count;
        }

        internal int Verified { get { lock (gate) return verified; } }
        internal bool Uncertain { get { lock (gate) return phase == Phase.Sending || phase == Phase.Unverified; } }

        internal void Begin(int index)
        {
            lock (gate) {
                if (index < 0 || index >= count) throw new ArgumentOutOfRangeException("index");
                if (phase != Phase.Idle || index != verified)
                    throw new InvalidOperationException("Steps must be verified in order.");
                phase = Phase.Ready;
            }
        }

        // Called immediately before a native operation. Several input events
        // can belong to the same step. Cancellation cannot prove none landed.
        internal void Sending()
        {
            lock (gate) {
                RequireActive();
                phase = Phase.Sending;
            }
        }

        // Return true only for a verified operation that reached Sending.
        // An already matching value still advances the verified prefix.
        internal bool Finish(bool verified)
        {
            lock (gate) {
                RequireActive();
                if (!verified) {
                    phase = Phase.Unverified;
                    return false;
                }
                bool sent = phase == Phase.Sending;
                this.verified++;
                phase = Phase.Idle;
                return sent;
            }
        }

        void RequireActive()
        {
            if (phase != Phase.Ready && phase != Phase.Sending)
                throw new InvalidOperationException("No active step.");
        }

        internal string Summary(bool chinese)
        {
            int done;
            Phase current;
            lock (gate) { done = verified; current = phase; }
            bool pending = current == Phase.Sending || current == Phase.Unverified;
            int remaining = count - done - (pending ? 1 : 0);
            if (count == 1 && !pending) {
                if (done == 1) return chinese ? "已核验此步。" : "Step verified.";
                return chinese ? "此步未执行。" : "The step did not run.";
            }
            string text = count == 1 ? "" : chinese ? "共 " + count + " 步，已核验 " + done + " 步。" :
                "Verified " + done + " of " + count + " steps.";
            if (pending) {
                bool sent = current == Phase.Unverified;
                text += chinese ? "第 " + (done + 1) + " 步" + (sent ? "已发出" : "可能已发出") +
                    "，结果未核实。请检查目标窗口，不要重复执行。" :
                    " Step " + (done + 1) + (sent ? " was sent." : " may have been sent.") +
                    " Its result is unverified. Check the target window. Do not repeat this step.";
            }
            if (remaining > 0) {
                if (remaining == count) text += chinese ? "所有步骤均未执行。" : " No steps ran.";
                else text += chinese ? "剩余 " + remaining + " 步未执行。" :
                    (remaining == 1 ? " The last step did not run." : " The remaining " + remaining + " steps did not run.");
            }
            return text.TrimStart();
        }
    }
}
