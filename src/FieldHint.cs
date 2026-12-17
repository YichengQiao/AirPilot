using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // This object may outlive the first callback. Keep digests only.
        // In particular, never retain the overlay, a Shot or a transcript.
        internal sealed class FieldHint
        {
            internal int Serial,Phrase,Generation,Sequence,Id;
            internal long Created;
            internal string NameStamp;
            internal bool Confirmed,Invalid;
            internal GuideAnchor Anchor;
            internal Desktop.SpeechView First;

            internal bool Matches(Shot scene,Node node)
            {
                bool changed;
                return !Invalid && node!=null && node.Id==Id && Desktop.TrailCandidate(scene,Id) &&
                    Anchor.SamePlacement(scene,node) && Anchor.Unchanged(scene,node) &&
                    First.SameWindow(scene) && First.Known(node,out changed) && !changed;
            }
        }
        FieldHint fieldHint;
        int fieldHintSerial;

        FieldHint PrepareFieldHint(Shot scene,Node n,Step step,string partial)
        {
            if(!PendingSpeech || spokenTurn.Early!=null || spokenTurn.Interrupted ||
                (step.Op!="highlight" && step.Op!="point") || n.Role!="field" || !n.Editable ||
                mode=="drive" || !Desktop.TrailCandidate(scene,n.Id) ||
                GuideReply.Bind(new Step { Op="highlight" },n)==null)return null;
            Task<Desktop.SpeechView> baseline;
            if(!heardViews.TryGetValue(spokenTurn.Phrase,out baseline) ||
                baseline.Status!=TaskStatus.RanToCompletion || baseline.Result==null)return null;
            string stamp=SpokenField.Stamp(n.Name);
            if(!SpokenField.Names(partial,stamp))return null;
            if(fieldHint!=null && fieldHint.Sequence==dispatchSequence && fieldHint.Matches(scene,n) &&
                overlay!=null && overlay.HintSerial==fieldHint.Serial && overlay.InPlace)return fieldHint;
            var anchor=GuideAnchor.Create(scene,n.Id);
            if(anchor==null)return null;
            var item=new FieldHint { Serial=++fieldHintSerial,Phrase=spokenTurn.Phrase,
                Generation=voiceGeneration,Sequence=dispatchSequence,Id=n.Id,Created=Stopwatch.GetTimestamp(),
                NameStamp=stamp,Anchor=anchor,First=baseline.Result };
            return item.Matches(scene,n)?item:null;
        }

        bool PaintedHint(FieldHint hint,long at)
        {
            return hint!=null && !hint.Invalid && hint.Generation==voiceGeneration &&
                hint.Sequence==dispatchSequence && at>=hint.Created &&
                at-hint.Created<=Stopwatch.Frequency*26/10 &&
                overlay!=null && overlay.Painted && overlay.HintPaintedAt>0 && overlay.HintPaintedAt<=at && overlay.InPlace;
        }
        bool VisibleHint(FieldHint hint,long at)
        {
            return hint==fieldHint && PaintedHint(hint,at) && overlay.SpeechHint && overlay.HintSerial==hint.Serial;
        }
        bool ConfirmedLayer(FieldHint hint)
        {
            return hint.Confirmed && VisibleHint(hint,Stopwatch.GetTimestamp());
        }
        FieldHint AdjacentHint(int phrase,long detected)
        {
            if(input.Text.Length!=0)return null;
            // The dispatcher may have promoted the same outline while the
            // second loud frame was arriving. Use what was drawn at onset.
            var guide=CurrentGuide();
            if(guide!=null && guide.Promoted!=null &&
                (overlay.FollowingPaintedAt==0 || overlay.FollowingPaintedAt>detected)) {
                var prior=guide.Promoted;
                return prior.Confirmed && phrase==prior.Phrase+1 && PaintedHint(prior,detected)?prior:null;
            }
            var item=fieldHint;
            if(!VisibleHint(item,detected) || phrase!=item.Phrase+1)return null;
            if(item.Confirmed)return job!=null && !job.IsCancellationRequested?item:null;
            return PendingSpeech && spokenTurn.Phrase==item.Phrase && heardViews.ContainsKey(item.Phrase)?item:null;
        }
        static bool CanContinueField(SpokenTurn turn,Step intent)
        {
            return turn!=null && turn.Early!=null && !turn.Early.Invalid && turn.Early.Confirmed &&
                turn.Phrase==turn.Early.Phrase+1 && intent!=null && (intent.Op=="set" || intent.Op=="append") &&
                Stopwatch.GetTimestamp()-turn.Early.Created<20L*Stopwatch.Frequency;
        }
    }
}
