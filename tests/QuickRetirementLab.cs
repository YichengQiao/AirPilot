// Controlled command callbacks on the private fixture. An unreviewed first
// phrase may help an adjacent correction, but a retired card never can.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task QuickRetirementLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && id>=1817 && id<=1820 && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" &&
                prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null &&
                labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased && !recording && !live &&
                job==null && decision==null && resolvingFill==null && !takeover.Armed && !LiveInputActive &&
                Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null && Desktop.CopyLabRead==null,
                "Expected idle private command fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese);prefs.KeepHistory=true;
            bool overlap=id>=1819,success=id==1819;
            var notes=One(initial,"field",L("备注","Notes"));
            var title=One(initial,"field",L("标题","Title"));
            string first=NotePrompt(overlap?"Green":"Red");
            string second=id==1818?L("核对这一步","Review this step"):L("改填标题","Use Title instead");
            var stale=new List<Button>();
            var stages=new ConcurrentQueue<string>();
            var order=new List<string>();
            var finals=new List<string>();
            bool wrong=false,allowCard=!overlap;
            Action<int> started=n=>order.Add("start"+n);
            Action<int> closed=n=>order.Add("closed"+n);
            Action<int,string> ready=(n,text)=>{ order.Add("final"+n);finals.Add(text); };
            Action<int> missed=n=>wrong=true;
            Action<string> failed=s=>wrong=true;
            EventHandler paint=delegate {
                if((decision!=null && !allowCard) || spokenPreview!=null || takeover.Armed || mode!="background")
                    wrong=true;
            };
            voice.PhraseStarted+=started;voice.CommandSegmentClosed+=closed;voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            CompositionTarget.Rendering+=paint;
            Desktop.ToggleProbe=stage=>stages.Enqueue("toggle");
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int gen=voiceGeneration,version=voice.OnsetVersion;
                var route=commandRoute;
                await HintLabOnset(1);
                voice.CaptionLabClosed(1);
                var opening=spokenTurn.Opening;
                var baseline=heardViews[1].Result;
                Require(order.SequenceEqual(new[]{"start1","closed1"}) && !wrong && baseline!=null &&
                    opening!=null && opening.Window==browser && opening.Phrase==1 && opening.Field==null &&
                    opening.Mode=="background" && opening.Route==route,"Missing first command context.");
                if(!overlap) {
                    QueuedCaption(1,first,true)();
                    await GuideWait(()=>decision!=null,"Missing original Notes approval.",8500);
                    // Observe the first card before waiting for layout, changing
                    // the editor or interrupting the original job.
                    if(id==1818)Require(resolvingFill==null,"The first approval retained its quick-fill context.");
                    var old=decision;
                    var lease=job.Token;
                    var once=await ListeningReview("Red");
                    CheckValueCard(notes,"set","Red",false);
                    int reviewedId=proposal.Id;
                    var edit=ValueControl<Button>("EditSpokenValue");
                    CheckListeningButton(edit);
                    stale.Add(once);stale.Add(edit);
                    await GuideWait(()=>offeredValue!=null && offeredValue.LoadedAt>0,
                        "The Notes card never became a visible speech target.");
                    if(id==1817) {
                        SwitchClick(edit);
                        await GuideWait(()=>ValueControl<TextBox>("SpokenValueEditor")!=null,"Missing value editor.");
                        var editor=ValueControl<TextBox>("SpokenValueEditor");
                        var review=ValueControl<Button>("ReviewSpokenValue");
                        var discard=ValueControl<Button>("DiscardSpokenValue");
                        Require(editor.Text=="Red" && review!=null && discard!=null && old.Task.IsCompleted &&
                            !old.Task.Result && decision==null && offeredValue==null && job!=null &&
                            !lease.IsCancellationRequested,"Opening the editor did not retire the Notes card.");
                        editor.Text="Blue";
                        Require(editor.Text=="Blue" && review.IsEnabled && decision==null && stages.IsEmpty,
                            "The manual draft was lost or submitted before speech.");
                        stale.Add(review);stale.Add(discard);
                    }
                    await HintLabOnset(2);
                    await GuideWait(()=>job==null && decision==null && ValueControl<TextBox>("SpokenValueEditor")==null,
                        "The second onset did not retire the first card and editor.");
                    allowCard=false;
                    Require(lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result &&
                        resolvingFill==null && spokenTurn.InterruptedFill==null && !spokenTurn.RevisingPreview,
                        "The second onset revived the first job or its quick-fill literal.");
                    if(id==1817)
                        Require(spokenTurn.Change==null && spokenTurn.Draft==null && spokenTurn.Value==null,
                            "The editor supplied an unconfirmed draft or restored Red.");
                    else
                        Require(spokenTurn.Draft!=null && spokenTurn.Draft.Id==reviewedId && spokenTurn.Draft.Text=="Red" &&
                            spokenTurn.Change!=null && spokenTurn.Change.Field.Text=="Red" &&
                            spokenTurn.Change.Field.Id==reviewedId && spokenTurn.Change==spokenTurn.Value,
                            "The second onset did not read the actual Notes card.");
                    cancellations++;
                }
                var history=recent.ToArray();
                var saved=prefs.History.ToArray();
                if(overlap) {
                    await HintLabOnset(2);
                    Require(finals.Count==0 && spokenTurn.InterruptedFill==opening && opening.First==baseline &&
                        opening.Field==null && spokenTurn.Draft==null && spokenTurn.Change==null &&
                        heardViews[1].Result==baseline && job==null && decision==null && overlay==null,
                        "The second onset did not capture the live, unfinished first context.");
                    // ExpireView uses this same removal. Leave the second
                    // baseline and the active VoiceInput session untouched.
                    if(id==1820)Require(DropSpeechView(1) && !heardViews.ContainsKey(1) && heardViews.ContainsKey(2) &&
                        PendingSpeech && spokenTurn.Phrase==2,"The first baseline did not expire in isolation.");
                    voice.HintLabLateFinal(1,first);
                    await GuideWait(()=>finals.Count!=0 || wrong,"The first final never arrived.");
                    Require(PendingSpeech && spokenTurn.Phrase==2 && !heardViews.ContainsKey(1) &&
                        (success?spokenTurn.InterruptedFill==opening && opening.Field==notes.Name &&
                            opening.Literal=="Green" && opening.Request==first:
                            opening.Field==null && opening.Literal==null && opening.Request==null &&
                            (spokenTurn.InterruptedFill==null || spokenTurn.InterruptedFill.Field==null)),
                        "A late final was attached to the wrong or expired onset.");
                }
                voice.CaptionLabClosed(2);
                var deliver=QueuedCaption(2,second,true);
                foreach(var button in stale)SwitchClick(button);
                await InspectLab("","","");
                Require(!wrong && finals.SequenceEqual(new[]{first}) && PendingSpeech && spokenTurn.Phrase==2 &&
                    voice.CommandSession(2) && voice.OnsetVersion==version+2 && decision==null && job==null &&
                    spokenPreview==null && overlay==null && input.Text.Length==0 && approvals==0 && stages.IsEmpty,
                    "A stale button or the first final acted before the correction.");
                long sent=labTimer.ElapsedMilliseconds;
                allowCard=success;
                deliver();
                string timeline=string.Join(" ",order);
                Require(timeline==(overlap?"start1 closed1 start2 final1 closed2 final2":
                    "start1 closed1 final1 start2 closed2 final2") && finals.SequenceEqual(new[]{first,second}),
                    "Wrong quick-fill delivery order / "+timeline);
                if(success) {
                    await GuideWait(()=>decision!=null,"Missing independent Title review.",8500);
                    firstReview=labTimer.ElapsedMilliseconds-sent;
                    var accept=await FreshPreviewApproval(title,"set","Green",sent);
                    await InspectLab("","","");
                    Require(!wrong && resolvingFill==null && stages.IsEmpty && previous==null &&
                        decision!=null && !decision.Task.IsCompleted && approvals==0 && !takeover.Armed,
                        "The delayed first final granted permission or was reused as a live job.");
                    long press=labTimer.ElapsedMilliseconds;
                    await Review("set",title.Name,"Green");
                    firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    elapsed=firstVerifiedMark.Value-press;
                    SwitchClick(accept);
                    Require(previous!=null && previous.RuntimeKey==title.RuntimeKey && previous.Text=="Green",
                        "The approved replacement was not verified on Title.");
                } else {
                    string refusal=L("请重新指定字段和文字","Name the field and value again");
                    await GuideWait(()=>wrong || decision!=null || spokenPreview!=null || (!PendingSpeech &&
                        heardViews.Count==0 && job==null && LabNotices().Contains(refusal)),
                        "Missing local refusal of a retired or inapplicable correction.",9000);
                    elapsed=labTimer.ElapsedMilliseconds-sent;
                    foreach(var button in stale)SwitchClick(button);
                    Require(!wrong && LabNotices().Contains(refusal) && decision==null && job==null &&
                        previous==null && overlay==null,"A retired literal was offered or written again.");
                }
                await Task.Delay(350);
                await InspectLab(success?"Green":"","",success?" subject":"");
                Console.WriteLine("Quick retirement case={0} lang={1} order=[{2}] stages=[{3}] events=[{4}] "+
                    "approvals={5} cancellations={6} review_ms={7} verify_or_refuse_ms={8}",
                    id,L("zh","en"),timeline,string.Join(" ",stages),events,approvals,cancellations,firstReview,elapsed);
                Require(!wrong && string.Join(" ",order)==timeline && voiceGeneration==gen && recording && live &&
                    voice.CommandSession() && !voice.CaptureReleased && voice.OnsetVersion==version+2 &&
                    target==browser && commandRoute==route && mode=="background" && !takeover.Armed && !LiveInputActive &&
                    job==null && decision==null && resolvingFill==null && !PendingSpeech && heardViews.Count==0 &&
                    offeredValue==null && spokenPreview==null && input.Text.Length==0 && TranscriptLabButton()==null &&
                    ValueControl<TextBox>("SpokenValueEditor")==null && ValueControl<Button>("ReviewSpokenPreview")==null &&
                    history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) && approvals==(success?1:0) &&
                    cancellations==(overlap?0:1) && (success?string.Join(" ",stages)==DirectEditStages:stages.IsEmpty),
                    "Unexpected request, history, authorization or field write after quick-fill retirement.");
            } finally {
                CompositionTarget.Rendering-=paint;
                voice.PhraseStarted-=started;voice.CommandSegmentClosed-=closed;voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;voice.Error-=failed;
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Quick retirement did not release capture.");
        }
    }
}
