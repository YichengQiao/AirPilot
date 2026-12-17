using System;

namespace AirPilot
{
    // Only the current utterance may issue a step. Recognition, the dispatcher
    // and the UIA worker run independently. No I/O or callback under this lock.
    internal sealed class ScrollMotion
    {
        readonly object gate=new object();
        int phrase,revision,running,last,interrupted,candidate,provisional,trialVersion=-1,rate=1;
        bool open,issued,frozen,once,ended;

        // Called directly from the audio worker, ahead of any posted callbacks.
        internal void Freeze(int id)
        {
            lock(gate) {
                if(ended || id<=phrase)return;
                phrase=id;
                interrupted=open || once?0:running;
                running=candidate=provisional=0;
                trialVersion=-1;
                open=true;
                issued=frozen=once=false;
                revision++;
            }
        }
        internal void End()
        {
            lock(gate) { ended=true;open=false;running=0;revision++; }
        }
        // VoiceInput checks the recording generation before delivery. A final
        // Stop within this recording can arrive after a new speech onset.
        // Seal pending native work before the dispatcher closes the source.
        internal bool TryStop(int id,bool final)
        {
            lock(gate) {
                if(ended || id<=0 || id>phrase || (!final && id!=phrase))return false;
                End();
                return true;
            }
        }
        internal bool Hearing(int id) { lock(gate)return open && phrase==id; }
        internal bool Current(int id) { lock(gate)return !ended && id>0 && phrase==id; }
        internal int Direction { get { lock(gate)return running; } }
        internal int Speed { get { lock(gate)return rate; } }
        internal int Interval { get { lock(gate)return rate==0?1400:rate==1?760:360; } }

        // A pair of matching hypotheses authorizes at most one viewport
        // increment. A correction never automatically undoes an earlier step.
        internal bool Listen(int id,string word,bool final,bool single=false,int pace=0)
        {
            lock(gate) {
                if(!open || id!=phrase || ended)return false;
                int dir=word=="down"?1:word=="up"?-1:0;
                if(word=="stop") { End();return true; }
                if(!final) {
                    if(word=="pause") { open=false;running=0;revision++;return true; }
                    if(provisional!=0 && dir!=provisional) {
                        frozen=true;running=0;revision++;
                    }
                    if(!frozen && dir!=0 && candidate==dir && provisional==0) {
                        provisional=running=dir;
                        once=true;
                        trialVersion=++revision;
                    }
                    candidate=dir;
                    return true;
                }
                open=false;
                running=0;
                revision++;
                once=false;
                if((issued && dir!=provisional) || (frozen && dir!=0 && dir!=provisional))return true;
                if(dir!=0) {
                    if(pace!=0)rate=pace<0?0:2;
                    last=dir;
                    if(!single || !issued) { running=dir;once=single; }
                } else if(word=="resume")running=last;
                else if(word=="faster" || word=="slower") {
                    rate=Math.Max(0,Math.Min(2,rate+(word=="faster"?1:-1)));
                    running=interrupted;
                }
                return true;
            }
        }

        internal int Plan(out int direction)
        {
            lock(gate) { direction=running;return revision; }
        }
        // Called once, immediately before the targeted UIA scroll. A new
        // onset or revised transcript invalidates a queued native operation.
        internal bool Claim(int version)
        {
            lock(gate) {
                if(ended || revision!=version || running==0)return false;
                if(once) {
                    issued=true;running=0;
                }
                return true;
            }
        }
        internal void Boundary(int version)
        {
            lock(gate) {
                // Reaching an edge can race the final of this same utterance.
                // A new onset has already discarded the previous trialVersion.
                if(version!=revision && !(trialVersion>=0 && version==trialVersion &&
                    (issued || running==provisional)))return;
                open=false;running=0;revision++;
            }
        }
    }
}
