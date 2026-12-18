using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // The next utterance may already be in progress when the first final
        // arrives. Only combine two complete local phrases. Never carry the
        // previous UIA tree, a partial hypothesis or an input authorization.
        sealed class QuickFillOffer
        {
            internal int Phrase,Sound,Voice,Sequence;
            internal long Draft;
            internal string Mode,Field,Literal,Request;
            internal Target Window;
            internal ListeningPair Pair;
            internal VoiceRoute Route;
            internal Desktop.SpeechView First;
            internal CancellationTokenSource Owner;
            bool finished;

            internal void Finish(string text)
            {
                if(finished)return;
                finished=true;
                string label,value;
                if(!SpokenCommand.QuickFill(text,out label,out value) || Desktop.ProtectedTransferLabel(label))return;
                Field=label;Literal=value;Request=text;
            }

            internal ValueReply Reply(string correction,string replacement)
            {
                if(Field==null || First==null)return null;
                string text=replacement??Literal;
                return new ValueReply { Mode=Mode,Heard=text,Suggested=text,Baseline=First,
                    QuickSource=Field,KeepField=replacement!=null,FormatRequest=replacement==null?Request:correction,
                    Field=new Step { Op="set",Text=text } };
            }
        }
        QuickFillOffer resolvingFill;

        // The visible card and its editor have different rules. Do not let
        // the initial literal reappear after editing, dismissal or consent.
        void RetireResolvingFill(CancellationTokenSource owner)
        {
            if(resolvingFill==null || resolvingFill.Owner!=owner)return;
            resolvingFill.Owner=null;
            resolvingFill=null;
        }

        QuickFillOffer TakeInterruptedFill(int phrase,long detected)
        {
            if(!ListeningForCommands || !voice.CommandSession(phrase) || picker || decision!=null ||
                input.Text.Length!=0 || draftChangedAt>=detected)return null;
            QuickFillOffer prior;
            if(PendingSpeech) {
                prior=spokenTurn.Opening;
                Task<Desktop.SpeechView> onset;
                if(prior==null || spokenTurn.Typed || !heardViews.TryGetValue(prior.Phrase,out onset) ||
                    onset.Status!=TaskStatus.RanToCompletion || onset.Result==null)return null;
                prior.First=onset.Result;
            } else if(job!=null) {
                prior=resolvingFill;
                if(prior==null || prior.Owner!=job || job.IsCancellationRequested)return null;
            } else {
                // A notification can be queued behind the first paint. Use
                // the start of the actual audio, not the dispatcher time.
                prior=spokenPreview==null?null:spokenPreview.Opening;
                if(prior==null || overlay==null || !overlay.InPlace ||
                    (overlay.EditPaintedAt>0 && overlay.EditPaintedAt<=detected))return null;
            }
            if(prior.Phrase+1!=phrase || prior.Sound+1!=voice.OnsetVersion || prior.Voice!=voiceGeneration ||
                prior.Sequence!=dispatchSequence || prior.Mode!=mode || prior.Window!=target ||
                prior.Pair!=windowPair || prior.Draft!=draftChangedAt || prior.Route!=commandRoute)return null;
            return prior;
        }
    }
}
