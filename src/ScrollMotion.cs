using System;
using System.Collections.Generic;

namespace AirPilot
{
    // Only the current utterance may issue a step. Recognition, the dispatcher
    // and the UIA worker run independently. No I/O or callback under this lock.
    internal sealed class ScrollMotion
    {
        readonly object gate=new object();
        // The hint decoder can outrun a previous final (including Stop).
        // Track actual onsets only. Pausing or reaching an edge closes motion,
        // but neither settles what the user said. Never retain transcripts.
        readonly HashSet<int> pending=new HashSet<int>();
        int phrase,revision,running,last,interrupted,candidate,provisional,trialVersion=-1,rate=1,lastVoiced;
        bool open,issued,frozen,once,ended,preparing;

        // Called directly from the audio worker, ahead of any posted callbacks.
        internal void Freeze(int id)
        {
            lock(gate) {
                if(ended || id<=phrase)return;
                phrase=id;
                pending.Add(id);
                interrupted=open || once?0:running;
                running=candidate=provisional=0;
                lastVoiced=0;
                trialVersion=-1;
                open=true;
                issued=frozen=once=preparing=false;
                revision++;
            }
        }
        internal void End()
        {
            lock(gate) { ended=true;open=false;running=0;pending.Clear();revision++; }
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
        internal bool ContinuingTrial { get { lock(gate)return !ended && !open && issued && running!=0; } }
        internal bool PausedAt(int version) { lock(gate)return !ended && revision==version && running==0; }
        internal int Speed { get { lock(gate)return rate; } }
        internal int Interval { get { lock(gate)return rate==0?1400:rate==1?760:360; } }

        // A pair of matching hypotheses authorizes at most one viewport
        // increment. A correction never automatically undoes an earlier step.
        internal bool Listen(int id,string word,bool final,bool single=false,int pace=0,int voiced=0)
        {
            lock(gate) {
                if(ended)return false;
                if(word=="stop")return pending.Contains(id) && TryStop(id,final);
                // A stale final or rejection settles its own ID without
                // changing the current direction or replaying a command.
                if(final)pending.Remove(id);
                if(!open || id!=phrase)return false;
                int dir=word=="down"?1:word=="up"?-1:0;
                if(!final) {
                    if(word=="pause") {
                        open=issued=false;running=0;trialVersion=-1;revision++;return true;
                    }
                    // More trailing silence can change the recognizer's text,
                    // but cannot add a vote. Contrary or empty results still
                    // revoke a candidate. SAPI has no PCM position.
                    if(voiced>0) {
                        if(voiced<=lastVoiced) {
                            if(dir!=0 && dir==candidate)return false;
                            dir=0;
                        } else lastVoiced=voiced;
                    }
                    // Do not bank even one tentative vote across a pending
                    // predecessor. Two fresh matches are needed after it settles.
                    if(pending.Count>1)return true;
                    if(dir!=candidate && provisional==0) {
                        // Invalidate any read started for the previous hint,
                        // even if the same direction is heard again later.
                        preparing=false;revision++;
                    }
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
                // Finals normally arrive in order. If they do not, stay
                // paused and discard this one instead of deferring it.
                if(pending.Count!=0)return true;
                if(dir==0 || dir!=provisional)trialVersion=-1;
                if((issued && dir!=provisional) || (frozen && dir!=0 && dir!=provisional)) {
                    issued=false;
                    return true;
                }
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
        // An incomplete opening verb only permits a read. No direction is
        // inferred. In this generation the first candidate advances the
        // revision once and its matching trial advances it once more.
        internal bool CanInspect(int version)
        {
            lock(gate)return !ended && phrase==1 && open && !frozen && !issued && !preparing &&
                pending.Count==1 && candidate==0 && provisional==0 && revision==version;
        }
        // null means exactly one complete, still-current direction. A reader
        // may check the live surface one more time. Zero ends this inspection.
        internal int? InspectedPair(ref int version)
        {
            lock(gate) {
                if(ended || phrase!=1 || !open || frozen || issued || pending.Count!=1)return 0;
                if(candidate!=0 && provisional==0 && revision==version+1)return null;
                if(!once || provisional==0 || provisional!=running || trialVersion!=revision || revision!=version+2)return 0;
                version=revision;
                return running;
            }
        }
        // A first vote may overlap one read-only inspection with recognition.
        // Nothing waits for speech with a verified handle in hand. If the
        // second vote is too late, the next iteration checks from scratch.
        internal bool Prepare(int version,ref int direction)
        {
            lock(gate) {
                if(ended || !open || revision!=version || pending.Count!=1 || frozen ||
                    candidate==0 || provisional!=0 || preparing)return false;
                preparing=true;direction=candidate;
                return true;
            }
        }
        internal bool ClaimPrepared(ref int version,int direction)
        {
            lock(gate) {
                if(ended || !open || frozen || !preparing || revision!=version+1 ||
                   trialVersion!=revision || direction==0 || provisional!=direction ||
                   running!=direction || !once || pending.Count!=1)return false;
                version=revision;
                return Claim(version);
            }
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
        internal bool Boundary(int version)
        {
            lock(gate) {
                // Reaching an edge can race the final of this same utterance.
                // A new onset has already discarded the previous trialVersion.
                if(ended || (running==0 && !issued))return false;
                if(version!=revision && !(trialVersion>=0 && version==trialVersion &&
                    (issued || running==provisional)))return false;
                // A reverse trial can hit the edge before its final. Do not
                // let Resume revive the older direction away from that edge.
                open=issued=once=false;running=last=0;trialVersion=-1;revision++;
                return true;
            }
        }
    }
}
