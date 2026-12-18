using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Only digests survive each read. No UIA object,
        // screenshot, window caption or field text is held in the speech queue.
        internal sealed partial class SpeechView
        {
            // Only BrowserLab implements these hooks. No extra state or
            // diagnostic arguments are collected in a normal build.
            partial void TraceSurfaceStart(Shot shot);
            partial void TraceSurfaceCheck(SpeechView sample,Shot current,bool same);
            readonly string surface;
            string choiceStamp;
            readonly Dictionary<string,string> fields=new Dictionary<string,string>();
            readonly HashSet<string> edited=new HashSet<string>();
            bool leftSurface;

            static string Hash(string text) { return Convert.ToBase64String(Digest(text)); }
            internal static string SurfaceStamp(Shot shot)
            {
                return Hash(string.Join("|",shot.Surface,shot.Left,shot.Top,shot.Width,shot.Height,shot.Sensitive));
            }
            static string Key(Node n)
            {
                return Hash(string.Join("|",n.Id,n.RuntimeKey,n.Role,n.Editable,n.Enabled,n.X,n.Y,n.W,n.H,n.Name));
            }
            static string Value(Node n) { return n.ValueHash ?? Hash(n.Value); }
            // The interrupted run needs only the one field it just wrote.
            internal SpeechView(Shot shot,Node field,string expectedHash)
            {
                surface=SurfaceStamp(shot);
                fields[Key(field)]=expectedHash;
                TraceSurfaceStart(shot);
            }
            internal SpeechView(Shot shot)
            {
                surface=SurfaceStamp(shot);
                choiceStamp=ChoiceStamp(shot);
                foreach(var n in shot.Nodes.Where(n=>n.Enabled && !string.IsNullOrEmpty(n.RuntimeKey) &&
                    (n.ValueHash!=null || n.Role=="checkbox")))
                    fields[Key(n)]=Value(n);
                TraceSurfaceStart(shot);
            }
            internal bool SameChoices(string stamp) { return !leftSurface && choiceStamp!=null && choiceStamp==stamp; }
            internal bool StayedOn(string stamp) { return !leftSurface && stamp==surface; }
            internal bool SameWindow(Shot now)
            {
                bool same=!string.IsNullOrEmpty(now.Surface) && StayedOn(SurfaceStamp(now));
                TraceSurfaceCheck(null,now,same);
                return same;
            }
            // A later return to the same tab or control does not undo an
            // observed identity change. Do not retain intermediate values.
            internal void Observe(SpeechView sample)
            {
                if(leftSurface)return;
                TraceSurfaceCheck(sample,null,sample.surface==surface);
                if(sample.choiceStamp!=choiceStamp)choiceStamp=null;
                if(sample.surface!=surface) { leftSurface=true;return; }
                foreach(var key in fields.Keys.ToArray()) {
                    string value;
                    if(!sample.fields.TryGetValue(key,out value))fields.Remove(key);
                    else if(fields[key]!=value)edited.Add(key);
                }
            }
            internal bool Known(Node n,out bool changed)
            {
                bool restored;
                return Known(n,out changed,out restored);
            }
            internal bool Known(Node n,out bool changed,out bool restored)
            {
                string prior;
                changed=restored=false;
                if(n==null || leftSurface)return false;
                string key=Key(n);
                if(!fields.TryGetValue(key,out prior))return false;
                changed=prior!=Value(n);
                restored=!changed && edited.Contains(key);
                changed|=restored;
                return true;
            }
            internal bool Unchanged(Shot now,Step step)
            {
                if(step.Op!="set" && step.Op!="append" && step.Op!="toggle")return true;
                bool changed;
                return SameWindow(now) && Known(Rules.Bound(now,step),out changed) && !changed;
            }
        }
    }

    internal sealed partial class Cockpit
    {
        // Keep one correction candidate, bound to a specific utterance.
        // A draft contains proposed text, never a retained window or UIA object.
        sealed class SpokenTurn
        {
            internal int Phrase,Sequence;
            internal string Transcript;
            internal bool Interrupted,RevisingWrite,RevisingPreview,CancelPrefix,Typed;
            internal Step Draft;
            internal ValueReply Value,Change;
            internal QuickFillOffer Opening,InterruptedFill;
            internal VoiceInput.Parts Parts;
            internal GuideAnchor DraftAnchor;
            internal PairedField DraftPair;
            internal Desktop.SpeechView Original;
            internal ControlChoices Choices;
            internal CopyOffer Copy;
            internal GuideSession Guide;
            internal FieldHint Early;
            internal TrailSession Trail;
            internal int TrailRevision;
            internal int PictureId;

            internal Step LastList;
            internal GuideAnchor ListAnchor
            {
                get {
                    var anchor=DraftAnchor ?? (Value==null?null:Value.Anchor) ??
                        (Change==null?null:Change.Anchor) ?? (Guide==null?null:Guide.Anchor);
                    return anchor!=null && anchor.ListStamp!=null?anchor:null;
                }
            }
        }
        SpokenTurn spokenTurn;
        long draftChangedAt;
        bool PendingSpeech { get { return spokenTurn!=null && spokenTurn.Sequence==dispatchSequence; } }
        bool DraftAvailable { get { return job!=null && !job.IsCancellationRequested && decision!=null &&
            !decision.Task.IsCompleted && reviewing!=null && proposal!=null && proposal.Op=="set"; } }
        // One in-flight decode, three queued finals and the current utterance.
        readonly Dictionary<int,Task<Desktop.SpeechView>> heardViews=new Dictionary<int,Task<Desktop.SpeechView>>();
        CancellationTokenSource listeningViews;
        CancellationTokenSource sampling;
        Task<Shot> speechRead;
        CancellationToken readStop;
        readonly System.Diagnostics.Stopwatch speechAge=new System.Diagnostics.Stopwatch();
        partial void TraceSpeechFinal(Task<Desktop.SpeechView> view);
        partial void TraceSpeechRead(bool fresh,bool canceled,bool timeout,bool interrupted,bool empty);

        void EndListeningViews()
        {
            RetireResolvingFill(job);
            ForgetTypedEdit();
            RetireTranscriptEdit();
            ClearCommandCaption();
            RetireSpokenPreview();
            ClearRevisions();
            latestHint=null;
            spokenTurn=null;
            StopSampling();
            ClearSpeechHint();
            if(listeningViews!=null) {
                listeningViews.Cancel();listeningViews.Dispose();listeningViews=null;
            }
            heardViews.Clear();
        }
        void SpeechBegan(int phrase,long detected=0)
        {
            if(!recording || !live || quitting)return;
            if(detected==0)detected=System.Diagnostics.Stopwatch.GetTimestamp();
            ForgetTypedEdit();
            var missed=recoverField==null?null:recoverField(phrase,detected);
            RetireTranscriptEdit();
            if(toggling!=null) { ToggleHearing(phrase);return; }
            if(scrolling!=null) { ScrollHearing(phrase);return; }
            if(dictation!=null) { DictationBegan(phrase);return; }
            if(PendingSpeech && spokenTurn.CancelPrefix) { Stop();return; }
            ClearCommandCaption();
            bool overlap=PendingSpeech;
            var quick=TakeInterruptedFill(phrase,detected);
            var preview=RetireSpokenPreview(phrase,detected);
            var early=AdjacentHint(phrase,detected);
            var revision=TakeRevision(phrase);
            var copy=overlap?null:PendingCopy(detected);
            var turn=new SpokenTurn { Phrase=phrase,Sequence=++dispatchSequence,Interrupted=job!=null || overlap,Copy=copy };
            turn.Early=early;
            turn.Choices=TakeChoices(detected);
            turn.Guide=overlap?null:CurrentGuide();
            if(turn.Guide!=null && (overlay.FollowingPaintedAt==0 || overlay.FollowingPaintedAt>detected))
                turn.Guide=null;
            turn.Trail=overlap?null:CurrentTrail();
            if(turn.Trail!=null)turn.TrailRevision=turn.Trail.Plan.Revision;
            turn.PictureId=overlap || watchingPicture==null?0:watchingPicture.Id;
            // Never infer an in-flight edit from previous. The audio thread may
            // have canceled the old run before this callback reached the UI.
            if(!overlap && revision!=null) {
                turn.Interrupted=turn.RevisingWrite=true;
                turn.Draft=new Step { Op="set",Id=revision.Id,Text=null };
                turn.DraftAnchor=revision.Anchor;
                turn.Original=revision.Original;
            } else if(!overlap && DraftAvailable) {
                turn.Draft=new Step { Op="set", Id=proposal.Id, Text=proposal.Text };
                turn.DraftAnchor=proposalAnchor;
                turn.DraftPair=proposalPair;
                turn.Original=new Desktop.SpeechView(reviewing);
            } else if(!overlap && job==null && preview!=null) {
                turn.Interrupted=turn.RevisingPreview=true;
                turn.Draft=preview.Field;
                turn.DraftAnchor=preview.Anchor;
                turn.DraftPair=preview.Pair;
                turn.Original=preview.Baseline;
            }
            if(!overlap && revision==null)turn.Value=PendingValue(true,turn.Original);
            if(!overlap && revision==null && copy==null) {
                if(job==null)turn.Change=preview??missed;
                else if(offeredValue!=null && offeredValue.LoadedAt>0 && offeredValue.LoadedAt<=detected &&
                    offeredValue.Sound+1==voice.OnsetVersion)turn.Change=turn.Value;
            }
            if(turn.Change==null && turn.Draft==null && turn.Copy==null && revision==null)
                turn.InterruptedFill=quick;
            takeover.Interrupt();
            if(job!=null)CancelTask();
            if(turn.Interrupted)previous=null;
            else if(previous!=null && previous.ListStamp!=null && turn.ListAnchor==null)
                turn.LastList=previous;
            spokenTurn=null;
            latestHint=null;
            hintGeneration++;
            ClearSpeechHint();
            // An onset can be queued behind a whole type-and-erase operation.
            // Compare with the first voiced frame, not callback delivery time.
            if(target==null || input.Text.Length>0 || detected<=draftChangedAt)return;
            if(listeningViews!=null && listeningViews.IsCancellationRequested)EndListeningViews();
            if(listeningViews==null)listeningViews=new CancellationTokenSource();
            spokenTurn=turn;
            BeginCommandCaption(turn);
            while(heardViews.Count>=5)DropSpeechView(heardViews.Keys.Min());
            heardViews[phrase]=ReadAtOnset(target,listeningViews.Token,early);
            if(!turn.Interrupted && turn.Choices==null && turn.Guide==null && turn.Trail==null &&
                turn.InterruptedFill==null && preview==null && turn.PictureId==0 && !picker &&
                (mode=="preview" || mode=="background") && voice.CommandSession(phrase))
                turn.Opening=new QuickFillOffer { Phrase=phrase,Sound=voice.OnsetVersion,Window=target,Pair=windowPair,
                    Voice=voiceGeneration,Sequence=dispatchSequence,Draft=draftChangedAt,Mode=mode,Route=commandRoute };
            ExpireView(phrase,listeningViews.Token);
            if(sampling==null && (calc==null || !calc.Owns(target))) {
                sampling=CancellationTokenSource.CreateLinkedTokenSource(listeningViews.Token);
                SampleSpeech(target,sampling);
            }
        }
        // 取消 may be the first word of 取消勾选. Revoke the prior action
        // immediately, then allow only a complete uncheck request from the
        // same utterance. A correction cannot turn it into a different task.
        void CommandPartial(int phrase,string text)
        {
            if(!recording || !live || LiveInputActive || quitting || string.IsNullOrWhiteSpace(text))return;
            bool current=PendingSpeech && spokenTurn.Phrase==phrase;
            if(current)CaptionWords(phrase,text);
            if(Local.StopWord(text)) {
                if(!current || text.Trim().TrimEnd('。','！','!','.')!="取消" || input.Text.Length!=0 ||
                    !voice.CommandSession(phrase)) { Stop();return; }
                if(spokenTurn.CancelPrefix)return;
                spokenTurn.CancelPrefix=true;
                takeover.Interrupt();
                CancelTask();
                previous=null;
                hintGeneration++;
                status.Text=L("已中断操作 · 正在听完整句话","Action stopped · Listening for the rest of the phrase");
                ExpireCancelPrefix(spokenTurn);
                return;
            }
            if(!current || spokenTurn.Typed)return;
            if(spokenTurn.CancelPrefix && !CheckboxRequest.UncheckAfterCancel(text)) {
                ClearSpeechHint();
                latestHint=null;
                return;
            }
            HearPartial(text);
        }
        async void ExpireCancelPrefix(SpokenTurn turn)
        {
            // A stalled decoder must not keep recording indefinitely after
            // hearing a possible cancel. A later turn owns its own lifetime.
            await Task.Delay(3000);
            if(PendingSpeech && turn==spokenTurn && turn.CancelPrefix)Stop();
        }
        void SpeechMissed(int phrase)
        {
            if(!live || !recording || quitting)return;
            if(toggling!=null) { ShowToggleWords(phrase,"",true);return; }
            if(scrolling!=null) { ScrollWords(phrase,"",true);return; }
            if(dictation!=null) { CancelTask();return; }
            var turn=spokenTurn;
            if(PendingSpeech && turn.Phrase==phrase && turn.CancelPrefix) { Stop();return; }
            if(!DropSpeechView(phrase) || turn==null || turn.Phrase!=phrase ||
                turn.Sequence!=dispatchSequence || input.Text.Length!=0 || job!=null)return;
            hintGeneration++;
            if(trail==null)Unmark();
            status.Text=L("未听清 · 请重说或键入","Unclear · repeat or type");
        }
        void SpeechReady(int phrase,string text)
        {
            if(!recording || quitting || string.IsNullOrWhiteSpace(text))return;
            if(toggling!=null) { ShowToggleWords(phrase,text,true);return; }
            if(scrolling!=null) { ScrollWords(phrase,text,true);return; }
            if(dictation!=null) { DictationFinal(phrase,text);return; }
            if(Local.StopWord(text)) { Stop();return; }
            bool changeWindow=live && SwitchRequest(text);
            string original=text;
            text=SpokenCommand.Review(text);
            if(!live) {
                input.Text=text;
                status.Text=L("核对转写后按 Enter","Review transcript · Enter to run"); input.Focus();
                return;
            }
            var turn=spokenTurn;
            if(PendingSpeech && turn.Phrase==phrase && turn.CancelPrefix) {
                if(!voice.CommandSession(phrase) || !CheckboxRequest.UncheckAfterCancel(original)) {
                    Stop();return;
                }
            }
            // A second reading is only available during this final callback.
            // A disputed older phrase cannot verify a hint or seed a change
            // in the next one, even if the new onset is already queued.
            string alternate=voice.AlternateDraft;
            if(alternate!=null && (!PendingSpeech || turn.Phrase!=phrase || !voice.CommandSession(phrase))) {
                TakeSpeechView(phrase);
                return;
            }
            // A delayed final can supply a literal to the adjacent turn or
            // attest to a hint. It can never dispatch its own request.
            Task<Desktop.SpeechView> earlier;
            if(!voice.UnconfirmedPause && PendingSpeech && !turn.Typed && turn.InterruptedFill!=null && turn.InterruptedFill.Phrase==phrase &&
                heardViews.TryGetValue(phrase,out earlier) && earlier.Status==TaskStatus.RanToCompletion &&
                earlier.Result==turn.InterruptedFill.First)
                turn.InterruptedFill.Finish(original);
            if(PendingSpeech && turn.Early!=null && turn.Early.Phrase==phrase) {
                var first=TakeSpeechView(phrase);
                if(first!=null && first.Status==TaskStatus.RanToCompletion && first.Result==turn.Early.First &&
                    input.Text.Length==0 && turn.Early.Generation==voiceGeneration)
                    turn.Early.Confirmed=SpokenField.Names(text,turn.Early.NameStamp);
                return;
            }
            var label=fieldHint;
            bool promote=alternate==null && PendingSpeech && !turn.Typed && turn.Phrase==phrase && input.Text.Length==0 && job==null &&
                VisibleHint(label,System.Diagnostics.Stopwatch.GetTimestamp()) && label.Phrase==phrase &&
                SpokenField.Names(text,label.NameStamp);
            var heard=TakeSpeechView(phrase,promote);
            // A newer onset, even if it was unclear, or a typed submission
            // supersedes a slow final. Never dispatch it or save it in history.
            if(heard==null || turn==null || turn.Phrase!=phrase || turn.Sequence!=dispatchSequence)return;
            // Clearing a draft must not re-enable a pending spoken request.
            if(turn.Typed || input.Text.Length!=0) {
                previous=null;
                status.Text=L("正在键入 · 已忽略语音","Typing · speech ignored");
                return;
            }
            if(HandleTaskStop(original,false,phrase))return;
            if(alternate!=null) {
                OfferAlternateDraft(turn,original,alternate);
                return;
            }
            if(HandleWindowReturn(original,false,phrase))return;
            turn.Transcript=original;
            if(!voice.UnconfirmedPause && turn.Opening!=null && heard.Status==TaskStatus.RanToCompletion && heard.Result!=null) {
                turn.Opening.First=heard.Result;
                var parts=voice.PausedWords??SpokenCommand.InlineField(original);
                if(parts!=null && !changeWindow) {
                    turn.Parts=parts;
                    turn.Opening.Finish(parts.First);
                    turn.InterruptedFill=turn.Opening;
                    turn.Opening=null;
                    if(turn.InterruptedFill.Field==null) { RefuseFieldChange();return; }
                    Dispatch(parts.Next,null,0,heard,turn);
                    return;
                }
            }
            if(!changeWindow && (voice.UnconfirmedPause || (text==original && SpokenCommand.UnverifiedRevision(original)))) {
                previous=null;
                ClearSpeechHint();
                status.Text=L("未能核实改口 · 请重说或编辑转写","Correction unclear · repeat or edit transcript");
                Notice(L("没能分清原文和改口。请重新说出字段和内容，或编辑转写。",
                    "I couldn't separate the correction from the text. Repeat the field and value or edit the transcript."),true);
                OfferTranscriptEdit(original,phrase);
                return;
            }
            if(turn.Opening!=null && turn.Opening.First!=null)turn.Opening.Finish(original);
            if(changeWindow) {
                if(voice.CommandSession(phrase))ChooseListeningWindow(false,phrase);
                return;
            }
            if(promote) {
                label.Confirmed=true;
                Dispatch(text,null,0,heard,turn,new GuidedRequest { Anchor=label.Anchor,Hint=label,
                    Intent=new Step { Op="highlight" } });
            } else Dispatch(text,null,0,heard,turn);
        }
        async void ExpireView(int phrase,CancellationToken stop)
        {
            try {
                await Task.Delay(35000,stop);
                if(!stop.IsCancellationRequested)DropSpeechView(phrase);
            } catch(OperationCanceledException) {}
        }
        async Task<Desktop.SpeechView> ReadAtOnset(Target window,CancellationToken stop,FieldHint early)
        {
            var shot=await ReadSpeechScene(window,stop,true,early);
            return shot==null?null:new Desktop.SpeechView(shot);
        }

        void InvalidateListReply(GuideAnchor anchor)
        {
            anchor.InvalidateReplies();
            if(tracking!=null && tracking.Anchor==anchor) {
                InvalidateGuide(tracking);
                RetireGuide(tracking,true);
            }
        }

        // A provider can reparent an edit without changing its name, value,
        // runtime ID or box. Retire only the dependent reply, not an unrelated
        // command the user might be speaking in the same window.
        async Task<bool> CheckListReply(GuideAnchor anchor,Shot scene,CancellationToken stop)
        {
            var field=anchor.Resolve(scene);
            if(field!=null && anchor.SamePlacement(scene,field) &&
                await Task.Run(()=>Desktop.ListFieldBound(scene,field,anchor.ListStamp,stop),stop)) {
                if(anchor.Unchanged(scene,field))return true;
                // An external text edit keeps the same verified control.
                // Retain the warning, never the old authority to replace it.
                if(tracking!=null && tracking.Anchor==anchor)InvalidateGuide(tracking);
                return false;
            }
            InvalidateListReply(anchor);
            return false;
        }

        // All access is on the dispatcher. Only the native read runs off-thread.
        // Hold the flight until the provider actually exits, even if the caller
        // has timed out. A slow provider cannot pile up background UIA walks.
        async Task<Shot> CaptureSpeech(Target window,CancellationToken stop,FieldHint hint,GuideAnchor list,Step last)
        {
            await Task.Yield(); // publish speechRead before even a synchronous failure
            try {
                if(stop.IsCancellationRequested || target!=window)return null;
                var numbered=PendingSpeech?spokenTurn.Choices:null;
                var link=calc;
                var shot=link!=null && link.Owns(window) ? await link.View(stop) :
                    await Task.Run(()=>Desktop.Capture(window,false,stop),stop);
                if(stop.IsCancellationRequested || target!=window)return null;
                if(list!=null) {
                    await CheckListReply(list,shot,stop);
                    if(stop.IsCancellationRequested || target!=window)return null;
                }
                // A post-write "change to" can arrive after its guide is
                // gone. A later sample must never resurrect a lost parent.
                if(last!=null && previous==last) {
                    var field=Local.LastField(shot,last);
                    bool bound=field!=null && await Task.Run(()=>Desktop.ListFieldBound(shot,field,last.ListStamp,stop),stop);
                    if(!bound && previous==last)previous=null;
                    if(stop.IsCancellationRequested || target!=window)return null;
                }
                // Remember an observed obstruction through a delayed final,
                // even if the covering window subsequently moves away.
                if(numbered!=null && !numbered.CopyQuestion && !numbered.Obscured &&
                    !await Task.Run(()=>Desktop.ChoicesVisible(shot,numbered,stop),stop))numbered.Obscured=true;
                if(stop.IsCancellationRequested || target!=window)return null;
                // Check the second onset even if its final has already arrived.
                // Later removal of a covering window cannot revive this hint.
                if(hint!=null && (!hint.Matches(shot,hint.Anchor.Resolve(shot)) ||
                    !await Task.Run(()=>Desktop.GuideVisible(shot,hint.Id,stop),stop)))hint.Invalid=true;
                if(stop.IsCancellationRequested || target!=window)return null;
                Desktop.SpeechView sample=null;
                foreach(var task in heardViews.Values) {
                    if(task.Status!=TaskStatus.RanToCompletion || task.Result==null)continue;
                    if(sample==null)sample=new Desktop.SpeechView(shot);
                    task.Result.Observe(sample);
                }
                var layer=overlay;
                if(layer!=null && layer.SpeechHint) {
                    if(fieldHint!=null) {
                        if(!fieldHint.Matches(shot,fieldHint.Anchor.Resolve(shot)))Unmark();
                    } else {
                        // A covering window can leave the entire UIA tree
                        // unchanged. Check visibility on the existing sample
                        // even when the recognizer sends no more words.
                        var node=layer.SpeechTarget(shot);
                        bool valid=CanHint(shot,node);
                        if(valid && latestHint==null)
                            valid=await Task.Run(()=>Desktop.GuideVisible(shot,node.Id,stop),stop);
                        if(stop.IsCancellationRequested || target!=window)return null;
                        if(!valid && overlay==layer && layer.SpeechHint)Unmark();
                    }
                }
                return shot;
            } catch(Exception) {
                if(list!=null && !stop.IsCancellationRequested)InvalidateListReply(list);
                if(last!=null && previous==last && !stop.IsCancellationRequested)previous=null;
                if(hint!=null && !stop.IsCancellationRequested)hint.Invalid=true;
                if(!stop.IsCancellationRequested && target==window)ClearSpeechHint();
                return null;
            }
            finally { speechRead=null; speechAge.Restart(); }
        }
        // A hint may join a sample, but the baseline of a new phrase must
        // come from a read that started no earlier than that phrase.
        async Task<Shot> ReadSpeechScene(Target window,CancellationToken stop,bool fresh,FieldHint early=null)
        {
            // A final can consume spokenTurn while the previous read drains.
            // Pin this phrase's compact identity before the first await.
            var list=PendingSpeech?spokenTurn.ListAnchor:null;
            var last=PendingSpeech?spokenTurn.LastList:null;
            using(var bounded=CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                bounded.CancelAfter(2500);
                var timeout=Task.Delay(Timeout.Infinite,bounded.Token);
                try {
                    if(speechRead!=null && (fresh || readStop.IsCancellationRequested))
                        if(await Task.WhenAny(speechRead,timeout)==timeout) {
                            TraceSpeechRead(fresh,stop.IsCancellationRequested,!stop.IsCancellationRequested,false,true);
                            return null;
                        }
                    if(bounded.IsCancellationRequested || !recording || !live || target!=window) {
                        TraceSpeechRead(fresh,stop.IsCancellationRequested,bounded.IsCancellationRequested &&
                            !stop.IsCancellationRequested,!recording || !live || target!=window,true);
                        return null;
                    }
                    if(speechRead==null) {
                        readStop=bounded.Token;
                        var hint=fresh?early:fieldHint??(PendingSpeech?spokenTurn.Early:null);
                        speechRead=CaptureSpeech(window,readStop,hint,list,last);
                    }
                    var work=speechRead;
                    if(await Task.WhenAny(work,timeout)==timeout || bounded.IsCancellationRequested) {
                        TraceSpeechRead(fresh,stop.IsCancellationRequested,!stop.IsCancellationRequested,false,true);
                        return null;
                    }
                    var result=await work;
                    TraceSpeechRead(fresh,stop.IsCancellationRequested,false,target!=window,result==null);
                    return result;
                } finally { bounded.Cancel(); }
            }
        }
        Task<Shot> ReadSpeechHint(Target window)
        {
            // A late hypothesis after the last final or rejection is stale.
            if(listeningViews==null || heardViews.Count==0)return Task.FromResult<Shot>(null);
            return ReadSpeechScene(window,listeningViews.Token,false);
        }
        void ClearSpeechHint()
        {
            if(overlay!=null && overlay.SpeechHint)Unmark();
        }
        bool CanHint(Shot shot,Node node)
        {
            if(heardViews.Count==0 || node==null)return false;
            // Preview events refer to the most recent phrase. An older
            // final may still be decoding on the other worker.
            var baseline=heardViews[heardViews.Keys.Max()];
            if(baseline.Status!=TaskStatus.RanToCompletion || baseline.Result==null ||
                !baseline.Result.SameWindow(shot))return false;
            if(node.ValueHash==null && node.Role!="checkbox")return true;
            bool changed;
            return baseline.Result.Known(node,out changed) && !changed;
        }
        async void SampleSpeech(Target window,CancellationTokenSource cycle)
        {
            var stop=cycle.Token;
            int delay=350;
            try {
                while(!stop.IsCancellationRequested) {
                    await Task.Delay(delay,stop);
                    delay=350;
                    if(stop.IsCancellationRequested || !recording || !live || target!=window || quitting)return;
                    if(speechRead!=null || input.Text.Length!=0 ||
                        !heardViews.Values.Any(t=>t.Status==TaskStatus.RanToCompletion && t.Result!=null))continue;
                    // A partial or overlapping phrase already sampled all
                    // active baselines. Avoid a second UIA walk right away.
                    long age=speechAge.ElapsedMilliseconds;
                    if(speechAge.IsRunning && age<delay) { delay-=(int)age;continue; }
                    await ReadSpeechScene(window,stop,false);
                }
            } catch(OperationCanceledException) {}
            finally {
                if(sampling==cycle)sampling=null;
                cycle.Dispose();
            }
        }
        void StopSampling()
        {
            var cycle=sampling;
            sampling=null;
            if(cycle!=null)cycle.Cancel();
        }
        bool DropSpeechView(int phrase,bool delivered=false,bool keepHint=false)
        {
            if(!heardViews.Remove(phrase))return false;
            if(spokenTurn!=null && spokenTurn.Phrase==phrase) {
                ClearCommandCaption();
                if(!delivered && PendingSpeech)previous=null;
                latestHint=null;
                spokenTurn=null;
            }
            if(heardViews.Count==0) {
                StopSampling();
                if(!keepHint)ClearSpeechHint();
                // An accepted final still needs its pending onset. A missed
                // or expired phrase must not start a queued read when idle.
                if(!delivered && listeningViews!=null)listeningViews.Cancel();
            }
            return true;
        }
        Task<Desktop.SpeechView> TakeSpeechView(int phrase,bool keepHint=false)
        {
            Task<Desktop.SpeechView> result;
            if(!heardViews.TryGetValue(phrase,out result))return null;
            DropSpeechView(phrase,true,keepHint);
            TraceSpeechFinal(result);
            return result;
        }
    }
}
