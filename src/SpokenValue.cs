using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Button transcriptEdit;
        FrameworkElement transcriptCard;
        Func<int,long,ValueReply> recoverField;
        long recoveryUntil;

        async void ExpireRecovery(long deadline)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            if(recoveryUntil==deadline)recoverField=null;
        }

        void RetireTranscriptEdit()
        {
            recoverField=null;
            var old=transcriptEdit;
            if(old==null)return;
            transcriptEdit=null;
            old.IsEnabled=false;
            transcriptCard.IsEnabled=false;
            feed.Children.Remove(transcriptCard);
            transcriptCard=null;
        }

        // Neither reading is a command. In particular, do not carry a value
        // to the next utterance or let either version enter command history.
        void OfferAlternateDraft(SpokenTurn turn,string original,string other)
        {
            if(!ListeningForCommands || !voice.CommandSession(turn.Phrase) || picker)return;
            // Opening is only created for an independent preview/background
            // utterance, without a guide, choice, overlap or earlier fill.
            bool show=turn.Opening!=null && turn.Opening.Pair==null && turn.Opening.Window==target &&
                turn.Opening.Route==commandRoute && turn.Early==null && turn.Value==null && turn.Change==null &&
                turn.Copy==null && turn.Draft==null && previous==null && windowPair==null &&
                job==null && decision==null && prefs.Provider=="local" && offlineVoice!=null &&
                offlineVoice.Available && !offlineChinese && voice.Language=="en-US" &&
                voice.PortableTranscribe!=null && voice.PortableTranscribe.Target==offlineVoice &&
                SpokenCommand.AlternateMatches(original,other);
            previous=null;
            lastTyped="";
            EndListeningViews();
            if(compact)Compact(false);
            status.Text=L("请核对转写","Review the transcript");
            if(show)feed.Children.Clear();
            else Notice(L("没听清整句。请重说或编辑转写。","Please repeat the command or edit the transcript."),true);
            OfferTranscriptEdit(original,turn.Phrase,alternate:show?other:null);
        }

        static TextBlock DraftLine(string words)
        {
            var line=Ui.Wrap("",14,Ui.Ink);
            int end=words.IndexOf(' ');
            line.Inlines.Add(new System.Windows.Documents.Run(words.Substring(0,end)) {
                FontWeight=FontWeights.SemiBold,Foreground=Ui.B(Ui.Violet)
            });
            line.Inlines.Add(new System.Windows.Documents.Run(words.Substring(end)));
            System.Windows.Automation.AutomationProperties.SetName(line,words);
            return line.Margin(0,0,10,0);
        }

        FrameworkElement TranscriptChoices(string original,Button first,string other,Button second)
        {
            var rows=new StackPanel();
            rows.Children.Add(Ui.Wrap(L("两版都可能听错。请核对动作、字段和内容。可以用 Please 开头重说整句，或选一版编辑后按 Enter 发送。",
                "Both drafts may be wrong. Check the action, field and value. Repeat the full request starting with “Please”, or edit a draft and press Enter to send."),13,Ui.Soft));
            rows.Children.Add(Ui.LineUp(null,first,DraftLine(original)).Margin(0,8,0,0));
            rows.Children.Add(Ui.LineUp(null,second,DraftLine(other)).Margin(0,6,0,0));
            var card=Ui.Box(rows,"#191D2E",12,Ui.Line);
            card.Padding=new Thickness(11,9,11,10);
            return card;
        }

        // The composer gets text only. A single explicit set may also supply
        // its literal value to the next utterance, never a guessed target.
        void OfferTranscriptEdit(string text,int phrase,Shot scene=null,Desktop.SpeechView origin=null,string alternate=null)
        {
            if(phrase<=0 || !ListeningForCommands || !voice.CommandSession(phrase) ||
                input.Text.Length!=0 || draftChangedAt>=voice.DetectedAt || !SpokenCommand.CanEdit(text))return;
            RetireTranscriptEdit();
            int audio=voice.OnsetVersion,generation=voiceGeneration,serial=dispatchSequence;
            long draft=draftChangedAt;
            var chosen=target;
            var pair=windowPair;
            Button entry=null;
            Action<string> edit=valueToEdit=>{
                if(transcriptEdit!=entry || !entry.IsEnabled || !feed.Children.Contains(transcriptCard) ||
                    job!=null || decision!=null || PendingSpeech || quitting || picker || !ListeningForCommands ||
                    target!=chosen || windowPair!=pair || generation!=voiceGeneration || serial!=dispatchSequence ||
                    draftChangedAt!=draft || input.Text.Length!=0 || !voice.RetireCommands(audio,phrase))return;
                previous=null;
                EndListeningViews();
                input.Text=valueToEdit;
                input.CaretIndex=input.Text.Length;
                input.Focus();
                status.Text=L("请修改转写后按 Enter 发送","Edit the transcript, then press Enter to send");
            };
            entry=Ui.Btn(L("编辑转写","Edit transcript"),()=>edit(text),Ui.Panel,Ui.Violet,34,13);
            transcriptEdit=entry;
            entry.Name="EditTranscript";
            if(alternate!=null) {
                var second=Ui.Btn(L("编辑另一版","Edit alternative"),()=>edit(alternate),Ui.Panel,Ui.Violet,34,13);
                second.Name="EditAlternative";
                transcriptCard=TranscriptChoices(text,entry,alternate,second);
                feed.Children.Add(transcriptCard.Margin(0,8,0,4));
                Bottom();
                return;
            }
            transcriptCard=entry;
            string label=null;
            string value=scene!=null && origin!=null && Desktop.CompleteControlTree(scene) &&
                (mode=="preview" || mode=="background")?SpokenCommand.UnmatchedValue(text,out label):null;
            if(value!=null && !Desktop.ProtectedTransferLabel(label)) {
                var missed=new ValueReply { FormatRequest=text,Heard=value,Suggested=value,
                    Field=new Step { Op="set",Text=value },Mode=mode,
                    Initial=origin,Baseline=new Desktop.SpeechView(scene) };
                long loaded=0;
                missed.Expires=recoveryUntil=System.Diagnostics.Stopwatch.GetTimestamp()+60L*System.Diagnostics.Stopwatch.Frequency;
                ExpireRecovery(recoveryUntil);
                entry.Loaded+=delegate { loaded=System.Diagnostics.Stopwatch.GetTimestamp(); };
                recoverField=(next,detected)=>loaded>0 && loaded<=detected && detected<=recoveryUntil && next==phrase+1 &&
                    audio+1==voice.OnsetVersion && voice.CommandSession(next) && transcriptEdit==entry &&
                    entry.IsLoaded && entry.IsEnabled && feed.Children.Contains(entry) &&
                    generation==voiceGeneration && serial==dispatchSequence && draftChangedAt==draft &&
                    chosen==target && windowPair==pair && input.Text.Length==0?missed:null;
                Notice(L("一分钟内可说「改填」加字段全名，保留这段文字。",
                    "Within a minute, say “Use [full field name] instead” to keep this text."));
            }
            entry.HorizontalAlignment=HorizontalAlignment.Left;
            feed.Children.Add(entry.Margin(0,8,0,4));
            Bottom();
        }

        // The spoken command has already selected a field and operation.
        // Replacement text never passes back through Dispatch or a planner.
        sealed class SpokenValueChoice
        {
            internal readonly string Heard,Suggested;
            internal int Sound;
            internal long LoadedAt;
            internal bool Edit,Revised;
            internal string Next;

            internal SpokenValueChoice(string heard,string suggested)
            {
                Heard=heard;Suggested=suggested;
            }
        }

        // A follow-up carries only the alternatives on the superseded card,
        // the field's identity and a digest of its original state.
        internal sealed class ValueReply
        {
            internal string Heard,Suggested,Mode,FormatRequest,QuickSource;
            internal bool KeepField;
            internal Step Field;
            internal Desktop.SpeechView Baseline,Initial;
            internal GuideAnchor Anchor;
            internal int Sound,Phrase,TypedOrdinal;
            internal long Expires;
            internal PairedField Pair;
        }
        SpokenValueChoice offeredValue;

        sealed class SpokenPreview
        {
            internal int Id,Sound,Phrase,Generation,Sequence;
            internal GuideAnchor Anchor;
            internal ValueReply Edit;
            internal QuickFillOffer Opening;
            internal bool? Desired;
            internal Button Entry;
            // A navigation phrase has already been retired. Its sequence
            // number still identifies the immediately following correction.
            internal int ActivePhrase { get { return Edit==null?Phrase:Edit.Phrase; } }
        }
        SpokenPreview spokenPreview;
        CancellationTokenSource spokenReviewJob;
        // The first keystroke retires the clickable preview. One nonempty
        // draft may keep the proposed set and its digests, never a UIA tree,
        // permission to write, a hidden command, or an executable button.
        ValueReply typedEdit;
        FrameworkElement typedCue;
        Func<bool> typedCurrent;

        void ForgetTypedEdit()
        {
            typedEdit=null;
            typedCurrent=null;
            if(typedCue!=null)feed.Children.Remove(typedCue);
            typedCue=null;
        }

        async void ExpireTypedEdit(long until)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            if(typedEdit!=null && typedEdit.Expires==until)ForgetTypedEdit();
        }

        void TypeOverPreview()
        {
            var old=spokenPreview;
            if(old==null)return;
            bool eligible=old.Edit!=null && old.Edit.Field.Op=="set" && old.Entry.IsEnabled &&
                feed.Children.Contains(old.Entry) && ListeningForCommands && !PendingSpeech && !quitting &&
                !picker && job==null && mode=="preview" && old.Sequence==dispatchSequence &&
                old.Generation==voiceGeneration && old.Sound==voice.OnsetVersion &&
                voice.CommandSession(old.ActivePhrase) && (old.Edit.Pair==null || AtPairedField(old.Edit.Pair)) &&
                overlay!=null && overlay.Painted && overlay.InPlace && overlay.EditPaintedAt>0 &&
                overlay.EditPaintedAt<=draftChangedAt;
            RetireSpokenPreview();
            if(!eligible)return;
            var chosen=target;
            var route=commandRoute;
            var pair=windowPair;
            int selection=selectionGeneration,sequence=dispatchSequence,generation=voiceGeneration;
            typedEdit=old.Edit;
            typedEdit.TypedOrdinal=old.Phrase;
            typedEdit.Expires=System.Diagnostics.Stopwatch.GetTimestamp()+60L*System.Diagnostics.Stopwatch.Frequency;
            typedCurrent=()=>target==chosen && commandRoute==route && windowPair==pair &&
                selectionGeneration==selection && dispatchSequence==sequence && voiceGeneration==generation;
            typedCue=Ui.Wrap(L("可键入「改成…」「改填…」或「核对这一步」。清空输入框即可取消关联。",
                "Type “Change to…”, “Use … instead” or “Review this step”. Clear the draft to start fresh."),12,Ui.Mint);
            feed.Children.Add(typedCue.Margin(0,8,0,0));
            Bottom();
            ExpireTypedEdit(typedEdit.Expires);
        }

        ValueReply TakeTypedEdit()
        {
            var edit=typedEdit;
            if(edit==null)return null;
            bool current=!quitting && !picker && job==null && mode=="preview" && ListeningForCommands &&
                !PendingSpeech && typedCurrent() && feed.Children.Contains(typedCue) &&
                System.Diagnostics.Stopwatch.GetTimestamp()<edit.Expires && voice.OnsetVersion==edit.Sound &&
                voice.CommandSession(edit.Phrase) && (edit.Pair==null || AtPairedField(edit.Pair));
            ForgetTypedEdit();
            return current?edit:null;
        }

        ValueReply RetireSpokenPreview(int nextPhrase=0,long detected=0)
        {
            var old=spokenPreview;
            if(old==null)return null;
            spokenPreview=null;
            old.Entry.IsEnabled=false;
            feed.Children.Remove(old.Entry);
            // Only the very next utterance may revise a painted replacement.
            // "Change to" must never overwrite a field that was being appended to.
            if(old.Edit==null || old.Edit.Field.Op!="set" || nextPhrase!=old.Phrase+1 ||
                (old.Edit.Pair!=null && !AtPairedField(old.Edit.Pair)) ||
                old.Sequence!=dispatchSequence || old.Generation!=voiceGeneration || mode!="preview" ||
                old.Sound+1!=voice.OnsetVersion || !voice.CommandSession(nextPhrase) || input.Text.Length!=0 ||
                overlay==null || !overlay.Painted || !overlay.InPlace || overlay.EditPaintedAt==0 ||
                overlay.EditPaintedAt>detected)return null;
            return old.Edit;
        }

        // The preview grants no input lease. Carry only the parsed edit and
        // field digests, never an old UIA tree or a replayable prompt.
        void OfferSpokenPreview(Shot scene,Node field,int phrase,Step step=null,SpokenValueChoice values=null,
            bool? desired=null,PairedWork paired=null,int typedOrdinal=0,GuideAnchor priorAnchor=null)
        {
            int ordinal=typedOrdinal>0?typedOrdinal:paired!=null && paired.ArrivalPhrase>0?paired.ArrivalPhrase:phrase;
            if(!ListeningForCommands || ordinal<=0 || !voice.CommandSession(phrase) || input.Text.Length!=0 ||
                (paired!=null && (!paired.Current() || !AtPairedField(paired.Field))) ||
                overlay==null || !Desktop.TrailCandidate(scene,field.Id))return;
            bool inList=priorAnchor!=null && priorAnchor.ListStamp!=null;
            var anchor=inList?priorAnchor:GuideAnchor.Create(scene,field.Id);
            if(anchor==null || (inList && (!anchor.SamePlacement(scene,field) || !anchor.Unchanged(scene,field))))return;
            var preview=new SpokenPreview {
                Id=field.Id,Anchor=anchor,Sound=paired==null?voice.OnsetVersion:paired.Sound,Phrase=ordinal,Desired=desired,
                Sequence=dispatchSequence,Generation=voiceGeneration
            };
            if(!desired.HasValue) {
                if(step==null || values==null || !CanReviewValue(field,step,step.Text))return;
                preview.Edit=new ValueReply {
                    Heard=values.Heard,Suggested=values.Suggested,Mode="background",
                    Field=new Step { Op=step.Op,Id=field.Id,Text=step.Text },Anchor=anchor,
                    Baseline=new Desktop.SpeechView(scene),
                    Sound=preview.Sound,Phrase=phrase,Pair=paired==null?null:paired.Field
                };
                // QuickFill remembers a label only. It cannot stand in for
                // the parent and viewport binding of a located field.
                if(!inList && step.Op=="set" && resolvingFill!=null && resolvingFill.Owner==job &&
                    resolvingFill.Phrase==phrase && string.Equals(resolvingFill.Field,field.Name,StringComparison.OrdinalIgnoreCase))
                    preview.Opening=resolvingFill;
            }
            var chosen=target;
            var button=preview.Entry=Ui.Btn(L("切换到后台并核对","Review in Background"),()=>{
                if(spokenPreview!=preview || !preview.Entry.IsEnabled || job!=null || quitting || PendingSpeech ||
                    !ListeningForCommands || mode!="preview" || target!=chosen || dispatchSequence!=preview.Sequence ||
                    voiceGeneration!=preview.Generation || input.Text.Length!=0 || overlay==null ||
                    !overlay.InPlace || !overlay.Painted || preview.Sound!=voice.OnsetVersion ||
                    !voice.CommandSession(preview.ActivePhrase) ||
                    (preview.Edit!=null && preview.Edit.Pair!=null && !AtPairedField(preview.Edit.Pair)))return;
                RetireSpokenPreview();
                SelectMode("background");
                Dispatch(L("核对语音预览","Review voice preview"),review:preview);
            },"#48467C",Ui.Ink,35,13);
            button.Name="ReviewSpokenPreview";
            if(preview.Edit!=null && preview.Edit.Field.Op=="set")
                button.ToolTip=L("可以说或键入「核对这一步」「改成…」或「改填…」。",
                    "Say or type “Review this step”, “Change to…” or “Use [field] instead”.");
            button.HorizontalAlignment=HorizontalAlignment.Left;
            RetireSpokenPreview();
            spokenPreview=preview;
            overlay.Closed+=delegate { if(spokenPreview==preview)RetireSpokenPreview(); };
            feed.Children.Add(button.Margin(0,10,0,0));
            Bottom();
        }

        ValueReply PendingValue(bool atOnset,Desktop.SpeechView baseline=null)
        {
            var pair=offeredValue;
            if(pair==null || decision==null || decision.Task.IsCompleted || proposal==null || reviewing==null ||
                job==null || job.IsCancellationRequested || (!atOnset && pair.Sound!=voice.OnsetVersion))return null;
            return new ValueReply { Heard=pair.Heard,Suggested=pair.Suggested,Mode=mode,
                Field=new Step { Op=proposal.Op,Id=proposal.Id,Text=proposal.Text },Anchor=proposalAnchor,
                Pair=proposalPair,Baseline=baseline??new Desktop.SpeechView(reviewing) };
        }

        bool ValueReplyCurrent(ValueReply reply)
        {
            return ListeningForCommands && mode==reply.Mode && reply.Sound==voice.OnsetVersion &&
                voice.CommandSession(reply.Phrase) && (reply.Pair==null || AtPairedField(reply.Pair));
        }

        static bool CanReviewValue(Node field,Step step,string text)
        {
            return field!=null && field.Id==step.Id && (step.Op=="set" || step.Op=="append") &&
                GuideReply.Bind(new Step { Op=step.Op,Text=text },field)!=null;
        }

        void AddValueChoices(StackPanel row,StackPanel buttons,SpokenValueChoice values,string current,Action<string> choose)
        {
            Action<string,string,string> alternative=(name,label,text)=>{
                if(text==current)return;
                string caption=label+"  ·  "+text;
                string tip=ListeningForCommands?caption+L("  ·  也可以说「"+label+"」","  ·  Or say “"+label+"”"):caption;
                var button=Ui.Btn(caption,()=>choose(text),"#30334F",Ui.Ink,30,10,tip);
                button.Name=name;
                button.HorizontalContentAlignment=HorizontalAlignment.Left;
                if(caption.Length>32)button.Content=Ui.Txt(caption);
                row.Children.Add(button.Margin(0,0,0,8));
            };
            alternative("UseHeardValue",L("保留原文","Use original"),values.Heard);
            if(values.Heard!=values.Suggested)
                alternative("UseSuggestedValue",L("用建议格式","Use suggestion"),values.Suggested);
            var edit=Ui.Btn(L("编辑文字","Edit text"),()=>choose(null),Ui.Clear,Ui.Violet,33,10);
            edit.Name="EditSpokenValue";
            buttons.Children.Add(edit.Margin(5,0,0,0));
        }

        // There is no active approval while the editor is open. An interruption
        // cancels this wait and cannot pick up a partly composed field value.
        async Task<string> EditValueText(Shot scene,Step step,int sound,CancellationToken stop)
        {
            var field=Rules.Bound(scene,step);
            var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var row=new StackPanel();
            row.Children.Add(Ui.Wrap(WindowScope(scene.Target,null),12,Ui.Soft));
            string label=(step.Op=="append"?L("追加到","Append to"):L("填写","Fill"))+"  "+field.Name;
            row.Children.Add(Ui.Wrap(label,14,Ui.Ink).Margin(0,4,0,7));
            var edit=Ui.Edit(label,step.Text);
            edit.Name="SpokenValueEditor";
            // Keep pasted line breaks and overlong text intact for validation.
            edit.AcceptsReturn=true;
            edit.TextWrapping=TextWrapping.Wrap;
            edit.MaxHeight=78;
            edit.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            row.Children.Add(Ui.InputBox(edit));
            var hint=Ui.Wrap("",12);
            row.Children.Add(hint.Margin(0,5,0,10));
            Action<string> finish=text=>{
                if(job!=null && job.Token==stop && !stop.IsCancellationRequested && sound==voice.OnsetVersion &&
                    !result.Task.IsCompleted && CanReviewValue(field,step,text))result.TrySetResult(text);
            };
            var review=Ui.Btn(L("重新核对","Review text"),()=>finish(edit.Text),Ui.Mint,Ui.Ground,33,14);
            review.Name="ReviewSpokenValue";
            var discard=Ui.Btn(L("放弃修改","Discard changes"),()=>finish(step.Text),"#33384D",Ui.Ink,33,12);
            discard.Name="DiscardSpokenValue";
            row.Children.Add(Ui.Row(review,discard.Margin(7,0,0,0)));
            Action refresh=()=>{
                bool valid=CanReviewValue(field,step,edit.Text);
                review.IsEnabled=valid;
                hint.Foreground=Ui.B(valid?Ui.Soft:"#FFCA9A");
                int limit=512-(step.Op=="append"?field.Value.Length:0);
                hint.Text=valid?L("只修改文字，确认后才会写入。","Review the new text before it is written."):
                    L("请输入一行可见文字，最多 "+limit+" 个字符。",
                        "Enter one line of visible text, up to "+limit+" characters.");
            };
            edit.TextChanged+=delegate { refresh(); };
            edit.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Enter || Keyboard.Modifiers!=ModifierKeys.None)return;
                e.Handled=true;
                if(!e.IsRepeat && review.IsEnabled)finish(edit.Text);
            };
            refresh();
            var card=Ui.Box(row,Ui.Panel,12,"#535582");
            card.Padding=new Thickness(13,10,13,12);
            feed.Children.Add(card.Margin(0,4,0,3));
            Bottom();
            edit.Focus();edit.SelectAll();
            try {
                var winner=await Task.WhenAny(result.Task,Task.Delay(60000,stop));
                stop.ThrowIfCancellationRequested();
                return winner==result.Task?await result.Task:null;
            } finally {
                result.TrySetResult(null);
                feed.Children.Remove(card);
            }
        }

        async Task<Step> ReviseSpokenValue(Target chosen,Shot scene,Step step,SpokenValueChoice values,
            GuidedRequest guided,int sound,CancellationToken stop,PairedWork paired)
        {
            stop.ThrowIfCancellationRequested();
            if(sound!=voice.OnsetVersion)throw new OperationCanceledException(stop);
            string text=values.Edit?await EditValueText(scene,step,sound,stop):values.Next;
            if(text==null) {
                Notice(L("编辑已超时，未写入。","Editing timed out. Nothing was written."));return null;
            }
            if(sound!=voice.OnsetVersion)throw new OperationCanceledException(stop);
            var current=await Snapshot(chosen,false,stop,paired!=null);
            if(paired!=null)paired.Check(stop);
            var field=Rules.Bound(current,step);
            if(chosen!=target || !Rules.StillBound(scene,current,step) || (paired!=null && !paired.Matches(current,step)) ||
                !CanReviewValue(field,step,text) || Rules.Restricted(step,field) ||
                (guided!=null && !await Task.Run(()=>GuideStillValid(current,guided,step,stop),stop))) {
                Notice(L("编辑期间窗口或字段已变化，请重新指定。",
                    "The window or field changed while editing. Name the field again."),true);
                return null;
            }
            stop.ThrowIfCancellationRequested();
            if(sound!=voice.OnsetVersion)throw new OperationCanceledException(stop);
            var revised=new Step { Op=step.Op,Id=step.Id,Text=text };
            Rules.Validate(current,revised);
            if(guided!=null)guided.Intent=revised;
            return revised;
        }
    }
}
