using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // The gap between two approved steps is the only time a spoken
        // correction may refer to a verified write in an unfinished run.
        // No text, plan, screen capture or input authority crosses the gap.
        sealed class VerifiedRevision
        {
            internal int Id,Phrase,Sequence,Generation;
            internal GuideAnchor Anchor;
            internal Desktop.SpeechView Original;
        }

        readonly object revisionGate=new object();
        CancellationTokenSource revisionOwner;
        VerifiedRevision offeredRevision,heardRevision;

        async Task BetweenSteps(Shot scene,LocalSequence group,int index,Step last,bool sent,CancellationToken stop)
        {
            // Use the guide's document and compositor checks. Edge's separate
            // rendering pane can suppress screenshots even for a normal edit.
            if(sent && live && recording && mode=="background" && !group.Foreground &&
                last.Op=="set" && Desktop.TrailCandidate(scene,last.Id) &&
                group.Matches(scene,index)) {
                var field=Rules.Bound(scene,last);
                var anchor=GuideAnchor.Create(scene,last.Id);
                if(anchor!=null && GuideReply.Bind(last,field)!=null) {
                    var offer=new VerifiedRevision { Id=last.Id,Sequence=dispatchSequence,Generation=voiceGeneration,
                        Anchor=anchor,Original=new Desktop.SpeechView(scene,field) };
                    lock(revisionGate) {
                        if(takeover.Armed && !stop.IsCancellationRequested) {
                            revisionOwner=job;
                            offeredRevision=offer;
                        }
                    }
                }
            }
            try { await Task.Delay(650,stop); }
            finally {
                lock(revisionGate) {
                    revisionOwner=null;
                    offeredRevision=null;
                }
            }
        }

        // Called under the audio session lock. Only detach the current lease
        // and pair a verified field with this onset. Cancellation runs outside
        // both locks and can finish the old job before SpeechBegan runs.
        Action RevokeForSpeech(int phrase)
        {
            lock(revisionGate) {
                CancellationTokenSource owner;
                var cancel=takeover.Revoke(out owner);
                heardRevision=null;
                if(owner!=null && owner==revisionOwner && !owner.IsCancellationRequested && offeredRevision!=null) {
                    heardRevision=offeredRevision;
                    heardRevision.Phrase=phrase;
                    offeredRevision=null;
                    revisionOwner=null;
                }
                return cancel;
            }
        }

        VerifiedRevision TakeRevision(int phrase)
        {
            lock(revisionGate) {
                var found=heardRevision;
                heardRevision=null;
                return found!=null && found.Phrase==phrase && found.Generation==voiceGeneration &&
                    found.Sequence==dispatchSequence && mode=="background" ? found:null;
            }
        }

        void ClearRevisions()
        {
            lock(revisionGate) {
                revisionOwner=null;
                offeredRevision=heardRevision=null;
            }
        }
    }
}
