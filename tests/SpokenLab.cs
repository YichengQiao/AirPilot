// Synthetic speech scenarios from docs/parity.md. BrowserLab owns the temporary
// Edge profile and injects SpokenDesktop.Capture. These tests never use a mic.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Use a single clock across utterances and restarts. SpokenDesktop's
        // playback clock resets on each Say, so it cannot time a whole case.
        sealed class SpokenRun
        {
            internal int Starts,Finals;
            internal long Zero=-1,Onset=-1,Final=-1,FirstMark=-1;
            internal string Error;
        }

        // Only the isolated offline English #13 fixture reads alternate text.
        // The draft is transient and must never replace a Final event.
        sealed class AlternativeRun
        {
            internal int Count,Sequence,Generation;
            internal string Raw,Draft,Submitted;
            internal string[] Recent,History;
            internal VoiceRoute Route;
            internal Target Browser;
            internal readonly ConcurrentQueue<string> Edits=new ConcurrentQueue<string>();
        }

        void CheckAlternativeIdle(AlternativeRun a,string text)
        {
            CheckPairIdle(a.Browser,a.Route,a.Generation,false,text);
            Require(a.Sequence==dispatchSequence && a.Edits.IsEmpty && approvals==0 && cancellations==0 &&
                recoverField==null && resolvingFill==null && offeredValue==null && spokenPreview==null &&
                lastTyped=="" && a.Recent.SequenceEqual(recent) && a.History.SequenceEqual(prefs.History),
                "A disputed transcript dispatched, entered history or offered a follow-up.");
        }

        async Task<Button[]> AlternativeButtons(AlternativeRun a,int phrase)
        {
            Require(a.Count==phrase && !string.IsNullOrEmpty(a.Draft) && a.Raw!=a.Draft &&
                voice.CommandSession(phrase) && voice.AlternateDraft==null,"Missing a distinct, scoped second reading.");
            var first=await WaitTranscriptButton(false);
            var second=Elements(frame).OfType<Button>().SingleOrDefault(b=>b.Name=="EditAlternative");
            CheckListeningButton(second);
            // The colored verb and unchanged suffix are independent Runs.
            // Read their exact text in display order and verify the accessible
            // name too. TextBlock.Text alone can remain empty for rich content.
            var labels=Elements(transcriptCard).OfType<TextBlock>()
                .Where(t=>t.IsVisible && t.ActualHeight>0 && t.ActualWidth>0)
                .Select(t=>new {
                    Content=new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text,
                    Name=System.Windows.Automation.AutomationProperties.GetName(t)
                }).ToArray();
            Require(first==transcriptEdit &&
                labels.Count(t=>t.Content==a.Raw && t.Name==a.Raw)==1 &&
                labels.Count(t=>t.Content==a.Draft && t.Name==a.Draft)==1,
                "The panel did not present both actual transcripts.");
            await InspectLab("","","");
            CheckAlternativeIdle(a,"");
            Console.WriteLine("Offline transcript pair case={0} phrase={1} raw=[{2}] alternative=[{3}] dispatch=0 history=unchanged",
                offlineCase,phrase,a.Raw,a.Draft);
            return new[]{first,second};
        }

        void ReplayTranscripts(Button[] pair,string expected)
        {
            int serial=dispatchSequence;
            foreach(var button in pair) {
                SwitchClick(button);
                Require(!button.IsEnabled && transcriptEdit==null && transcriptCard==null &&
                    input.Text==expected && dispatchSequence==serial && job==null && decision==null,
                    "A retired transcript button revived the draft or dispatched a command.");
            }
        }

        async Task RestoreReading(AlternativeRun a,Button[] pair,bool second)
        {
            string text=second?a.Draft:a.Raw;
            Require(input.Text.Length==0,"A transcript would replace an existing draft.");
            SwitchClick(pair[second?1:0]);
            await GuideWait(()=>input.Text==text && transcriptEdit==null,"The selected transcript was not restored verbatim.");
            ReplayTranscripts(pair,text);
            await InspectLab("","","");
            CheckAlternativeIdle(a,text);
            CheckListeningButton(send);
            Require(!voice.CommandSession(a.Count),"Restoring a transcript left the utterance active.");
        }

        async Task AlternativeLifetime(SpokenRun run,AlternativeRun a,string prompt,byte[] pcm,Func<Task> stop)
        {
            for(int i=1;i<=2;i++) {
                var pair=await AlternativeButtons(a,i);
                await RestoreReading(a,pair,i==2);
                input.Clear();
                ReplayTranscripts(pair,"");
                await SayLab(run,prompt,pcm);
            }
            var third=await AlternativeButtons(a,3);
            bool replayed=false;
            Action replay=()=>{
                try {
                    Require(PendingSpeech && run.Starts==4 && run.Finals==3 && a.Count==3 && voice.CommandSession(4),
                        "Did not observe the new onset before recognition.");
                    ReplayTranscripts(third,"");
                    replayed=true;
                } catch(Exception ex) { run.Error=ex.Message; }
            };
            voice.SpeechStarted+=replay;
            try { await SayLab(run,prompt,pcm); }
            finally { voice.SpeechStarted-=replay; }
            Require(replayed,"The new onset did not retire both transcript buttons.");
            var fourth=await AlternativeButtons(a,4);
            await stop();
            ReplayTranscripts(fourth,"");
            await InspectLab("","","");
            Require(a.Edits.IsEmpty && approvals==0 && cancellations==0 && previous==null &&
                recoverField==null && resolvingFill==null && a.Recent.SequenceEqual(recent) &&
                a.History.SequenceEqual(prefs.History),"Transcript replay crossed the stopped session.");
        }

        internal void CheckLocalVoices(bool chinese)
        {
            prefs.Bilingual=true;
            prefs.SelectLocalVoice(!chinese);
            VoiceOptions();
            string label=chinese?L("切换到中文语音","Switch to Chinese speech"):L("切换到英文语音","Switch to English speech");
            var toggle=pop.Children.OfType<Button>().Single(b=>b.ToolTip as string==label);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(prefs.Locale==(chinese?"zh-CN":"en-US") && !prefs.PreferWindowsSpeech &&
                prefs.SpeechKey=="" && prefs.SpeechEndpoint==(chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(chinese?"sensevoice":"whisper-1") && !picker,"Speech shortcut failed.");
        }

        async Task OpenLabSpeech()
        {
            Require(!live && !recording && decision==null && job==null,"Listening session already active.");
            if(OfflineActionLab) {
                CheckOfflineCommandWorker(false);
                CheckListeningButton(handsFree);
                SwitchClick(handsFree);
                await GuideWait(()=>voice.CommandSession() && !voice.CaptureReleased,"Missing offline command session.");
                CheckOfflineCommandWorker(true);
                return;
            }
            if(!prefs.Bilingual)prefs.PreferWindowsSpeech=Ui.Chinese && prefs.SpeechModel!="sensevoice";
            StartVoice(true,null);
            await Task.Delay(400);
            Require(live && recording && voice.Endpoint==(prefs.PreferWindowsSpeech?"":prefs.SpeechEndpoint),
                "Unexpected local speech profile.");
            Console.WriteLine("Listening with {0}, generation {1}",prefs.PreferWindowsSpeech?"SAPI":voice.Model,voiceGeneration);
        }

        // An overlay that exists but has not been drawn is not a visible hint.
        bool NotesDrawn(Shot first)
        {
            if(overlay==null || !overlay.IsVisible)return false;
            var drawing=VisualTreeHelper.GetDrawing(overlay);
            if(drawing==null)return false;
            var notes=One(first,"field",L("备注","Notes"));
            foreach(var shape in Shapes(drawing).Where(d=>d.Pen!=null && d.Geometry is RectangleGeometry)) {
                var r=shape.Geometry.Bounds;
                var p=overlay.PointToScreen(new Point(r.Left+r.Width/2,r.Top+r.Height/2));
                if(Math.Abs(p.X-(first.Left+notes.X+notes.W/2.0))<=2 &&
                    Math.Abs(p.Y-(first.Top+notes.Y+notes.H/2.0))<=2)return true;
            }
            return false;
        }

        async Task SayLab(SpokenRun run,string prompt,byte[] pcm,Shot guide=null)
        {
            Require(live && recording && job==null && decision==null && input.Text.Length==0,
                "Not ready for the next spoken request.");
            int count=run.Finals+1;
            Require(run.Starts==run.Finals,"Extra speech onset.");
            Console.WriteLine("Expected speech [{0}]",prompt);
            if(!labTimer.IsRunning)labTimer.Start();
            if(OfflineActionLab)labSpeech.SayCommand(pcm);else labSpeech.Say(pcm);
            long end=labTimer.ElapsedMilliseconds+labSpeech.SpeechEnd;
            if(run.Zero<0)run.Zero=end;
            for(int i=0;i<1250 && run.Finals<count && run.Error==null;i++) {
                if(guide!=null && run.FirstMark<0 && NotesDrawn(guide))run.FirstMark=labTimer.ElapsedMilliseconds;
                await Task.Delay(20);
            }
            Require(run.Error==null,"Speech recognition error: "+run.Error);
            Require(run.Starts==count && run.Finals==count && run.Onset>=0 && run.Final>=run.Onset,
                "Missing, split or repeated utterance "+count+".");
            await WaitLab();
            feed.UpdateLayout();
            Console.WriteLine("Onset {0} ms, speech end {1} ms, final {2} ms, end to panel {3} ms",
                run.Onset,end,run.Final,labTimer.ElapsedMilliseconds-end);
            if(OfflineActionLab)Require(run.Onset<end && run.Final>=end,
                "The synthetic utterance did not start before its acoustic end or ended too soon.");
            Require(run.Finals==count && run.Starts==count && live && recording && heardViews.Count==0,
                "Repeated dispatch, lost continuous session or unconsumed speech snapshot.");
        }

        async Task CheckLabReview(string name,string value,string title,string notes,string log)
        {
            if(firstReview<0 && decision!=null)firstReview=labTimer.ElapsedMilliseconds;
            if(job==null || decision==null || proposal==null || !SameFixture(reviewing)) {
                var last=Elements(feed).OfType<TextBlock>().LastOrDefault();
                throw new Exception("No approval for "+name+" = ["+value+"]. Last notice: "+(last==null?"none":last.Text));
            }
            var node=Rules.Bound(reviewing,proposal);
            Require(node!=null && node.Name==name && node.Role=="field" && node.Editable &&
                proposal.Op=="set" && proposal.Text==value,
                "Expected "+name+" = ["+value+"], got "+proposal.Op+" "+(node==null?"?":node.Name)+" = ["+proposal.Text+"].");
            var original=decision;
            var current=await InspectLab(title,notes,log);
            Require(decision==original && !original.Task.IsCompleted &&
                One(current,"field",name).RuntimeKey==node.RuntimeKey,"Approval or field changed before confirmation.");
        }

        async Task ApproveLabText(string name,string value,string title,string notes,string log)
        {
            await CheckLabReview(name,value,title,notes,log);
            var key=Rules.Bound(reviewing,proposal).RuntimeKey;
            if(OfflineActionLab && (offlineCase<=2126 || offlineCase==2313)) {
                var pending=decision;
                var button=SteeringApproval();
                await GuideWait(()=>button.IsEnabled,"Offline field confirmation stayed disabled.");
                Require(decision==pending && SteeringApproval()==button,"Offline approval was replaced.");
                // Only #2014 starts with a typed write before opening capture.
                CheckOfflineCommandWorker(offlineCase!=2014 || approvals!=0);
            }
            await Review("set",name,value);
            Require(job==null && decision==null && previous!=null && previous.RuntimeKey==key &&
                previous.Text==value,"Missing verified edit or unexpected follow-up action.");
            bool isTitle=name==L("标题","Title");
            await InspectLab(isTitle?value:title,isTitle?notes:value,log+(isTitle?" subject":" notes"));
        }

        internal async Task SpokenLab(int id,Shot first,int restarts=1)
        {
            Require((id>=11 && id<=14) || id==26,"Unsupported spoken case.");
            Require(Preferences.Isolated && labSpeech!=null && SameFixture(first) && prefs.Provider=="local" &&
                mode==(id==11?"guide":"background") && !labTimer.IsRunning,"Unexpected spoken lab environment.");
            bool native=OfflineActionLab,lifetime=OfflineActionLab && (offlineCase==2113 || offlineCase==2213);
            bool retry=native && offlineCase==2313;
            int boundaries=0,stops=0,sound=voice.OnsetVersion;
            string original=null;
            bool neededEdit=false;
            if(native) {
                Require((lifetime || retry?id==13 && !Ui.Chinese:offlineCase==(id==26 && restarts==20?2126:2000+id)) &&
                    (restarts==1 || (id==26 && restarts==20)) && !prefs.Speak && !LiveInputActive &&
                    !takeover.Armed && approvals==0 && cancellations==0,"Wrong offline speech fixture.");
                CheckOfflineCommandWorker(false);
            }
            string title=L("标题","Title"),notes=L("备注","Notes");
            string prompt=id==11?L("高亮备注","Highlight Notes"):
                id==12?L("在标题填入 Blue","Fill Title with Blue"):
                id==13?L("在标题填入 Red","Fill Title with Red"):
                id==14?L("改成 A2","Change to A2"):L("在标题填入 Old","Fill Title with Old");
            string next=id==12?L("改成 Gold","Change to Gold"):id==26?L("在备注填入 New","Fill Notes with New"):null;
            // The two actual transcripts in this control can both be wrong.
            // A person named Phil must never result in an automatic fill.
            if(lifetime && offlineCase==2213)prompt="Phil Notes with Lemon";
            if(retry)next="Please fill Title with Red";
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,prompt));
            var second=next==null?null:await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,next));
            var run=new SpokenRun();
            AlternativeRun alt=null;
            Button[] retired=null;
            if(native && id==13 && !Ui.Chinese) {
                Require(Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null,"Another fixture is monitoring edits.");
                alt=new AlternativeRun { Browser=target,Recent=recent.ToArray(),History=prefs.History.ToArray() };
            }
            Action<int,string> ready=(n,text)=>{
                if(++alt.Count!=n || n!=run.Starts || run.Finals+1!=n || boundaries!=n)
                    run.Error="Unpaired spoken transcript.";
                alt.Raw=text;
                alt.Draft=voice.AlternateDraft;
            };
            Action<int> closed=n=>{
                if(++boundaries!=run.Starts || run.Finals!=boundaries-1 || n!=(id==26?1:boundaries))
                    run.Error="Unexpected offline utterance boundary.";
            };
            Action stopped=()=>stops++;
            Func<Task> stopOffline=async ()=>{
                CheckOfflineCommandWorker(true);
                int before=voiceGeneration,expected=stops+1;
                CheckListeningButton(handsFree);
                SwitchClick(handsFree);
                await GuideWait(()=>stops==expected && !recording && !live && voice.CaptureReleased &&
                    !voice.CommandSession() && job==null && decision==null,"Offline stop did not finish.");
                CheckOfflineCommandWorker(false);
                Require(voiceGeneration==before+1 && commandRoute==null && previous==null && overlay==null &&
                    !PendingSpeech && heardViews.Count==0 && !takeover.Armed,"Offline stop retained a session or action.");
            };
            Action onset=delegate {
                run.Starts++; run.Onset=labTimer.ElapsedMilliseconds;
                if(alt!=null)alt.Sequence=dispatchSequence;
            };
            Action<string> final=text=>{
                run.Finals++; run.Final=labTimer.ElapsedMilliseconds;
                if(run.Finals==1)original=text;
                if(alt!=null && (alt.Count!=run.Finals || alt.Raw!=text || voice.AlternateDraft!=null))
                    run.Error="Final changed the original transcript or exposed the alternate outside PhraseReady.";
                if(native && (boundaries!=run.Finals || !OfflineRouteMatches(commandWorker)))
                    run.Error="Unexpected offline final or recognizer.";
                Console.WriteLine("Raw transcript {0} [{1}]",run.Finals,text);
            };
            Action<string> error=text=>{ run.Error=text; Console.WriteLine("Recognizer error {0}",text); };
            Action<int> missed=phrase=>{run.Error="Recognizer rejected phrase "+phrase+" / "+status.Text;};
            voice.PhraseMissed+=missed;
            voice.SpeechStarted+=onset;
            voice.Final+=final;
            voice.Error+=error;
            if(native) { voice.CommandSegmentClosed+=closed;voice.Stopped+=stopped; }
            if(alt!=null) {
                voice.PhraseReady+=ready;
                Desktop.FieldEditProbe=alt.Edits.Enqueue;Desktop.ToggleProbe=alt.Edits.Enqueue;
            }
            try {
                if(id==14) {
                    run.Zero=0;
                    await SendLab(L("在备注填入 A1","Fill Notes with A1"));
                    await ApproveLabText(notes,"A1","","","");
                }
                await OpenLabSpeech();
                int generation=voiceGeneration;
                if(alt!=null) { alt.Generation=generation;alt.Route=commandRoute; }
                await SayLab(run,prompt,pcm,id==11?first:null);
                if(lifetime) {
                    await AlternativeLifetime(run,alt,prompt,pcm,stopOffline);
                    elapsed=labTimer.ElapsedMilliseconds-run.Zero;
                    Require(stops==1 && run.Starts==4 && boundaries==4 && alt.Count==4 && run.Finals==4 &&
                        voice.OnsetVersion==sound+4 && run.Error==null && !voice.CommandSession() &&
                        !recording && !live && voice.CaptureReleased,"Extra recognition or late action after transcript replay.");
                    Console.WriteLine("Offline draft lifecycle case={1} phrases=4 finals=4 restored=original,alternative "+
                        "retired=choice,onset,stop approvals=0 writes=0 events=[{0}]",events,offlineCase);
                    return;
                }
                string expectedTitle="",expectedNotes="",log="";
                if(id==11) {
                    Require(job==null && decision==null && Elements(feed).OfType<TextBlock>().Any(t=>
                        t.Text==L("指引模式 · 不会操作","Guide only · no input")),"Missing final guide response.");
                    await CheckHighlight(first,One(first,"field",notes));
                    if(run.FirstMark<0)run.FirstMark=labTimer.ElapsedMilliseconds;
                    firstVerifiedMark=run.FirstMark-run.Zero;
                    Console.WriteLine("First verified Notes marker relative to speech end {0} ms, early={1}",
                        run.FirstMark-run.Zero,run.FirstMark<run.Zero);
                } else if(id==12 || id==13) {
                    string before=id==12?"Blue":"Red";
                    if(alt!=null && Words(original)!=Words(prompt))
                        Require(decision==null && transcriptEdit!=null,"An incorrect primary reading bypassed transcript review.");
                    if(retry) {
                        // Keep the original failed first utterance. Only a new
                        // complete request may obtain an independent approval.
                        retired=await AlternativeButtons(alt,1);
                        await SayLab(run,next,second);
                        var pending=decision;
                        Require(pending!=null && !pending.Task.IsCompleted && approvals==0 && alt.Edits.IsEmpty &&
                            Words(alt.Raw)==Words(next) && alt.Count==2 && alt.Draft==null && voiceGeneration==generation &&
                            transcriptEdit==null && transcriptCard==null,"The full retry did not replace the draft.");
                        foreach(var stale in retired) {
                            SwitchClick(stale);
                            Require(!stale.IsEnabled && input.Text=="" && pending==decision && !pending.Task.IsCompleted &&
                                alt.Edits.IsEmpty && approvals==0,"An old draft changed the new spoken approval.");
                        }
                        Console.WriteLine("Offline spoken retry first=[{0}] second=[{1}] before_approval=untouched",original,alt.Raw);
                    } else if(alt!=null && alt.Draft!=null) {
                        neededEdit=true;
                        retired=await AlternativeButtons(alt,1);
                        await RestoreReading(alt,retired,true);
                        // The composer submits typed text literally. The tester
                        // corrects only the value, never the verb or field.
                        int start=input.Text.LastIndexOf(' ')+1;
                        string prefix=alt.Draft.Substring(0,start);
                        string literal=alt.Draft.Substring(start);
                        Require(start>0 && Words(alt.Draft)==Words(prompt) && Words(literal)=="red",
                            "The second reading did not name the expected field and literal.");
                        input.Select(start,literal.Length);
                        input.SelectedText=before;
                        alt.Submitted=input.Text;
                        Require(alt.Submitted==prefix+before,"Editing the value changed the transcript prefix.");
                        ReplayTranscripts(retired,alt.Submitted);
                        CheckAlternativeIdle(alt,alt.Submitted);
                        Console.WriteLine("Offline case={0} initial=FAIL original=[{1}] alternative=[{2}] "+
                            "manual_literal=[{3}]->[{4}] submitted=[{5}] approvals=0 writes=0",
                            offlineCase,original,alt.Draft,literal,before,alt.Submitted);
                        Submit(true);
                        await WaitLab();
                    } else if(native && id==13 && decision==null && transcriptEdit!=null) {
                        // Measure the manual fallback independently. The spoken
                        // trial still fails after a successful typed recovery.
                        neededEdit=true;
                        var edit=await WaitTranscriptButton(false);
                        var serial=dispatchSequence;
                        Require(approvals==0 && previous==null && !string.IsNullOrEmpty(original) &&
                            heardViews.Count==0 && job==null && decision==null,"Unexpected action on a rejected phrase.");
                        await InspectLab("","","");
                        SwitchClick(edit);
                        await GuideWait(()=>input.Text==original && TranscriptLabButton()==null,
                            "Could not restore the exact rejected transcript.");
                        await InspectLab("","","");
                        CheckOfflineCommandWorker(true);
                        Require(dispatchSequence==serial && !voice.CommandSession(1) && voiceGeneration==generation &&
                            !PendingSpeech && approvals==0 && !takeover.Armed && job==null && decision==null,
                            "Restoring the transcript dispatched a command.");
                        input.Text=prompt;
                        SwitchClick(edit);
                        Require(input.Text==prompt && dispatchSequence==serial,"The old edit button replaced the repair.");
                        Console.WriteLine("Offline typed recovery case={0} restored=verbatim approvals=0 writes=0",offlineCase);
                        Submit(true);
                        await WaitLab();
                    }
                    await ApproveLabText(title,before,"","","");
                    if(id==12) await SayLab(run,next,second);
                    else {
                        Require(live && recording && voiceGeneration==generation,"Listening stopped before typed correction.");
                        input.Text=L("改成 Green","Change to Green");
                        if(retired!=null)ReplayTranscripts(retired,"Change to Green");
                        Submit(true); // Same route as pressing Enter or sending the draft.
                        await WaitLab();
                    }
                    expectedTitle=id==12?"Gold":"Green";
                    await ApproveLabText(title,expectedTitle,before,""," subject");
                    log=" subject subject";
                } else if(id==14) {
                    expectedNotes="A2"; log=" notes notes";
                    await ApproveLabText(notes,expectedNotes,"","A1"," notes");
                } else {
                    for(int i=0;i<restarts;i++) {
                        if(i!=0)await SayLab(run,prompt,pcm);
                        await CheckLabReview(title,"Old","","","");
                        var old=decision;
                        if(native)await stopOffline();
                        else send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitLab(old);
                        Require(!live && !recording && job==null && decision==null && old.Task.IsCompleted &&
                            !await old.Task && heardViews.Count==0,"Stop failed to discard the original approval.");
                        cancellations++;
                        await InspectLab("","","");
                        await OpenLabSpeech();
                        Require(voiceGeneration!=generation,"Listening session was not restarted.");
                        generation=voiceGeneration;
                    }
                    await SayLab(run,next,second);
                    expectedNotes="New"; log=" notes";
                    await ApproveLabText(notes,expectedNotes,"","","");
                }
                await InspectLab(expectedTitle,expectedNotes,log);
                elapsed=labTimer.ElapsedMilliseconds-run.Zero;
                if(id==26) {
                    await Task.Delay(5000);
                    await InspectLab("","New"," notes");
                }
                Require(live && recording && voiceGeneration==generation && run.Error==null &&
                    run.Starts==run.Finals && run.Finals==(id==26?restarts+1:next==null?1:2) && heardViews.Count==0 &&
                    job==null && decision==null && approvals==(id==11?0:id==26?1:2) && cancellations==(id==26?restarts:0),
                    "Unexpected speech, approval, session change or late action.");
                if(native) {
                    await stopOffline();
                    await InspectLab(expectedTitle,expectedNotes,log);
                    Require(stops==cancellations+1 && voice.OnsetVersion==sound+run.Starts &&
                        boundaries==run.Finals && run.Error==null && job==null && decision==null && !takeover.Armed,
                        "Offline session count or post-stop state changed.");
                    if(retry)Require(run.Finals==2 && alt.Count==2 && !neededEdit &&
                        string.Join(" ",alt.Edits)==DirectEditStages+" "+DirectEditStages,
                        "Expected only the approved retry and subsequent typed correction.");
                    if(neededEdit) {
                        if(alt!=null)Require(alt.Count==1 && run.Finals==1 && original==alt.Raw &&
                            string.Join(" ",alt.Edits)==DirectEditStages+" "+DirectEditStages,
                            "Unexpected additional final or edit during manual recovery.");
                        Console.WriteLine("Offline recovery case={0} initial=FAIL raw=[{1}] alternative=[{2}] "+
                            "source={3} submitted=[{4}] recovery=PASS verified=Red,Green finals={5} approvals={6} "+
                            "stopped=True events=[{7}]",offlineCase,original,alt==null?null:alt.Draft,
                            retired==null?"manual":"alternative+manual-literal",retired==null?prompt:alt.Submitted,
                            run.Finals,approvals,events);
                        throw new Exception("Initial spoken write required a manual edit. Typed recovery verified separately.");
                    }
                    Console.WriteLine("Offline fixed case={0} listening=continuous utterances={1} boundaries={2} "+
                        "stops={3} restarts={4} approvals={5} events=[{6}]",
                        offlineCase,run.Finals,boundaries,stops,cancellations,approvals,events);
                }
                Console.WriteLine("Verified result {0} ms from first speech end or typed submission",elapsed);
            } catch(Exception ex) {
                Console.WriteLine("FAIL spoken #{0} at {1} ms, {2} finals, {3}",id,labTimer.ElapsedMilliseconds,run.Finals,ex.Message);
                throw;
            } finally {
                if(firstReview>=0 && run.Zero>0)firstReview-=run.Zero;
                voice.SpeechStarted-=onset;
                voice.Final-=final;
                voice.Error-=error;
                voice.PhraseMissed-=missed;
                if(alt!=null) {
                    voice.PhraseReady-=ready;
                    Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                }
                if(native) { voice.CommandSegmentClosed-=closed;voice.Stopped-=stopped; }
                if(!native || recording || job!=null)Stop();
            }
        }
    }
}
