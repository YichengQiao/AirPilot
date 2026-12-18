using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        ValueReply RefuseFieldChange()
        {
            Notice(L("请重新指定字段和文字。","Name the field and value again."),true);
            return null;
        }

        // A follow-up can reuse a proposed literal, never an old approval.
        // Resolve it locally before normal dispatch creates a fresh guided
        // preview or review. No UIA object crosses the two utterances.
        async Task<ValueReply> ResolveFieldChange(ValueReply before,string name,bool review,
            Task<Desktop.SpeechView> heard,SpokenTurn spoken)
        {
            previous=null;
            lastTyped="";
            int sequence=++dispatchSequence,sound=voice.OnsetVersion,generation=voiceGeneration;
            int selection=selectionGeneration,phrase=spoken==null?0:spoken.Phrase;
            var chosen=target;
            var pair=windowPair;
            var route=commandRoute;
            var priorMode=mode;
            if(spoken==null)input.Clear();
            long draft=draftChangedAt;
            Func<bool> current=()=>!quitting && !picker && target==chosen && selectionGeneration==selection &&
                dispatchSequence==sequence && priorMode==mode && windowPair==pair && commandRoute==route &&
                voiceGeneration==generation && voice.OnsetVersion==sound && draft==draftChangedAt && input.Text.Length==0;
            var running=job;
            if(running!=null) {
                CancelTask();
                for(int i=0;i<160 && running==job;i++)await Task.Delay(25);
            }
            if(!current())return null;
            Unmark();
            bool typedPreview=spoken==null && before!=null && before.TypedOrdinal>0;
            if(job!=null || chosen==null || !ListeningForCommands || !voice.CommandSession(phrase) ||
                (typedPreview && (before.Sound!=sound || mode!="preview")) ||
                before==null || before.Field.Op!="set" || (mode!="preview" && mode!="background") ||
                (before.Pair!=null && !AtPairedField(before.Pair)) ||
                (review?(mode!="preview" || (!typedPreview && (spoken==null || !spoken.RevisingPreview))):name==null && !before.KeepField))
                return RefuseFieldChange();
            Desktop.SpeechView onset;
            Shot scene;
            using(var owner=new CancellationTokenSource(TimeSpan.FromSeconds(8))) {
                job=spokenReviewJob=owner;
                Refresh();
                try {
                    onset=heard==null?null:await heard;
                    if(!current() || owner.IsCancellationRequested)return null;
                    if(spoken!=null && onset==null)return RefuseFieldChange();
                    scene=await Snapshot(chosen,false,owner.Token,before.Pair!=null);
                    if(!current() || owner.IsCancellationRequested || !voice.CommandSession(phrase))return null;
                    if(before.Anchor!=null && before.Anchor.ListStamp!=null) {
                        // Validate the source of the proposed text even when
                        // the next request explicitly names a different field.
                        bool bound=await CheckListReply(before.Anchor,scene,owner.Token);
                        if(!current() || owner.IsCancellationRequested || !voice.CommandSession(phrase))return null;
                        if(!bound)return RefuseFieldChange();
                    }
                } catch(OperationCanceledException) {
                    return null;
                } catch(Exception) {
                    return current()?RefuseFieldChange():null;
                } finally {
                    if(spokenReviewJob==owner)spokenReviewJob=null;
                    if(job==owner)job=null;
                    Refresh();
                }
            }
            return BindFieldChange(before,name,review,onset,scene,sound,phrase);
        }

        ValueReply BindFieldChange(ValueReply before,string name,bool review,Desktop.SpeechView onset,
            Shot scene,int sound,int phrase)
        {
            if((before.Expires>0 && System.Diagnostics.Stopwatch.GetTimestamp()>before.Expires) ||
                !Desktop.CompleteControlTree(scene) || (before.Pair!=null && !AtPairedField(before.Pair)))
                return RefuseFieldChange();

            // Check both fields against the first offer and against the
            // second onset. A missing label has no source field to check.
            var old=before.Field;
            if(before.QuickSource!=null) {
                // There was no visible original offer. Require the complete
                // control list at both onsets, including all sampled edits.
                var stamp=Desktop.ChoiceStamp(scene);
                var source=PairedCommand.FindField(scene,before.QuickSource);
                if(source==null || onset==null || !before.Baseline.SameChoices(stamp) || !onset.SameChoices(stamp) ||
                    GuideAnchor.Create(scene,source.Id)==null)return RefuseFieldChange();
                old.Id=source.Id;
            }
            var from=old.Id>0?Rules.Bound(scene,old):null;
            if(old.Id>0 && (from==null || !Desktop.TransferField(scene,from,false) ||
                !before.Baseline.Unchanged(scene,old) || (onset!=null && !onset.Unchanged(scene,old)) ||
                (before.Anchor!=null && (!before.Anchor.SamePlacement(scene,from) || !before.Anchor.Unchanged(scene,from)))))
                return RefuseFieldChange();
            bool keep=review || before.KeepField;
            var field=keep?from:PairedCommand.FindField(scene,name);
            if(field==null || (!keep && field==from) || !Desktop.TransferField(scene,field,false))
                return RefuseFieldChange();
            // Keeping the field must keep its original scope and invalidation
            // state. A newly named target cannot inherit the list grant.
            var anchor=keep && before.Anchor!=null && before.Anchor.ListStamp!=null?
                before.Anchor:GuideAnchor.Create(scene,field.Id);
            var step=new Step { Op="set",Id=field.Id,Text=old.Text };
            if(anchor==null || !before.Baseline.Unchanged(scene,step) ||
                (onset!=null && !onset.Unchanged(scene,step)) ||
                (before.Initial!=null && !before.Initial.Unchanged(scene,step)))return RefuseFieldChange();
            string suggested=before.Suggested;
            if(before.FormatRequest!=null)
                step.Text=suggested=SpokenCommand.DisplayValue(before.FormatRequest,field,before.Heard);
            if(!CanReviewValue(field,step,step.Text) || !CanReviewValue(field,step,before.Heard) ||
                !CanReviewValue(field,step,suggested))return RefuseFieldChange();
            if(review)SelectMode("background");
            var binding=before.Pair;
            if(binding!=null && !review)binding=windowPair.Field=new PairedField(field.Name);
            return new ValueReply { Mode=mode,Field=step,Heard=before.Heard,Suggested=suggested,
                Sound=sound,Phrase=phrase,TypedOrdinal=before.TypedOrdinal,Anchor=anchor,
                Baseline=new Desktop.SpeechView(scene),Pair=binding };
        }
    }
}
