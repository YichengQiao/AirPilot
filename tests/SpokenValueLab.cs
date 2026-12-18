// Local commands, independent WPF approvals and one real Edge input event.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Overlay
    {
        internal bool IsValueHint(Shot page,Node field)
        {
            var box=Rules.Bound(shot,step);
            return SpeechHint && !Following && !ShowActivated && !IsHitTestVisible && HintSerial==0 &&
                step.Op=="point" && step.Id==field.Id && SpeechTarget(page)==field && StillPointsTo(page) &&
                shot.Nodes.Count==1 && box!=null && box.X==field.X && box.Y==field.Y &&
                box.W==field.W && box.H==field.H && string.IsNullOrEmpty(shot.Target.Title) &&
                string.IsNullOrEmpty(box.Name) && string.IsNullOrEmpty(box.Value) && box.ValueHash==null &&
                string.IsNullOrEmpty(box.RuntimeKey) && shot.Jpeg==null;
        }
    }

    public sealed partial class VoiceInput
    {
        // Case 1399 exercises the real onset/retirement and delivery guards
        // without contacting a recognizer. The live test source supplies only
        // silence. Feed the same 50 ms capture blocks to an isolated detector.
        internal void ControlledValueAudio(int phrase,byte[] pcm,string final)
        {
            Session source;
            lock(gate) {
                if(!CommandCurrent(0) || active.LatestPhrase!=phrase-1)
                    throw new InvalidOperationException("Unexpected controlled phrase.");
                source=active;
            }
            bool closed=false;
            var clip=new SpokenDesktop();
            using(var detector=new SpeechSegments(true,data=>closed=true)) {
                detector.Started+=at=>Onset(source,phrase,at);
                clip.Say(pcm);
                clip.Capture(detector.Add,()=>closed || !CommandSession() || clip.elapsed.ElapsedMilliseconds>pcm.Length/32+1000,true);
            }
            if(!closed || !CommandSession(phrase))throw new InvalidOperationException("Missing controlled onset.");
            Transcript(source,phrase,final);
        }
    }

    internal sealed partial class Cockpit
    {
        async Task SpokenValueLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && (id==1386 || id==1387 || id==1398 || id==1399) && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                voice.CaptureReleased && Desktop.FieldEditProbe==null,"Expected a private synthetic voice fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            bool spoken=id==1386 || id==1398,cn=Ui.Chinese,commands=id>=1398;
            if(commands)prefs.KeepHistory=true; // Isolated preferences never write to disk.
            if(!spoken) { prefs.Bilingual=true; prefs.SelectLocalVoice(cn); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(cn?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(cn?"sensevoice":"whisper-1"),"Unexpected speech profile.");

            string prompt=NotePrompt(spoken?"Green":"api.");
            string follow=id==1398?L("保留原文","Use the original"):L("用建议格式","Use the suggestion");
            var pcm=spoken || commands?await Task.Run(()=>SpokenDesktop.Synthesize(cn,prompt)):null;
            var reply=commands?await Task.Run(()=>SpokenDesktop.Synthesize(cn,follow)):null;
            var run=new SpokenRun();
            var stages=new ConcurrentQueue<string>();
            string transcript=null,response=null;
            int phrases=commands?2:spoken?1:0;
            TaskCompletionSource<bool> interrupted=null;
            Action<int> started=n=>{
                run.Onset=labTimer.ElapsedMilliseconds;
                if(++run.Starts!=n || n>phrases || run.Finals+1!=n)run.Error="Extra onset.";
                if(n==2 && (interrupted==null || !interrupted.Task.IsCompleted || interrupted.Task.Result ||
                    !stages.IsEmpty || takeover.Armed || !voice.CommandSession(n)))
                    run.Error="Second onset left the first approval active.";
            };
            Action<int,string> ready=(n,text)=>{
                run.Final=labTimer.ElapsedMilliseconds;
                if(n==1)transcript=text;else response=text;
                if(++run.Finals!=n || run.Starts!=n || n>phrases)run.Error="Extra final.";
            };
            Action<int> missed=n=>run.Error="Missed phrase.";
            Action<string> failed=s=>run.Error=s;
            long audioStart=-1,firstOutline=-1;
            var notes=One(initial,"field",L("备注","Notes"));
            Action<int,string> partial=(n,text)=>{
                if(n==1)Console.WriteLine("Fill preview at_ms={0} [{1}]",labTimer.ElapsedMilliseconds-audioStart,text);
            };
            EventHandler paint=delegate {
                if(run.Starts!=1 || run.Finals!=0 || overlay==null || !overlay.SpeechHint ||
                    !overlay.Painted || !overlay.InPlace)return;
                if(!overlay.IsValueHint(initial,notes) || fieldHint!=null || decision!=null || job!=null ||
                    !stages.IsEmpty || takeover.Armed)run.Error="Wrong or actionable provisional fill.";
                if(firstOutline<0)firstOutline=labTimer.ElapsedMilliseconds;
            };
            if(spoken) { voice.PhrasePartial+=partial;CompositionTarget.Rendering+=paint; }
            voice.PhraseStarted+=started;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=failed;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                var route=commandRoute;
                int generation=voiceGeneration,version=voice.OnsetVersion;
                long start=labTimer.ElapsedMilliseconds,end=start;
                string heard="api.",suggested=spoken?"Green":"Api";
                if(spoken) {
                    audioStart=start;
                    labSpeech.Say(pcm,true);
                    end=start+labSpeech.SpeechEnd;
                    await GuideWait(()=>run.Error!=null || run.Finals>0,"No spoken value final.",25000);
                    Console.WriteLine("Fill outline lang={0} case={1} seen_vs_end_ms={2}",
                        L("zh","en"),id,firstOutline<0?"NA":(firstOutline-end).ToString());
                    Console.WriteLine("Spoken value lang={0} audio_ms={1} onset_ms={2} final_vs_end_ms={3} transcript=[{4}]",
                        L("zh","en"),end-start,run.Onset-start,run.Final-end,transcript);
                    // Extract the exact suffix independently from the review, preserving case and punctuation.
                    var match=Regex.Match(transcript??"",@"[Gg]reen[。.]?\z",RegexOptions.CultureInvariant);
                    Require(run.Error==null && run.Starts==1 && run.Finals==1 && voice.OnsetVersion==version+1 &&
                        run.Onset>=start && run.Onset<end && run.Final>=end && Words(transcript)==Words(NotePrompt("Green")) &&
                        match.Success && match.Value!=suggested,"Unexpected voice transcript or no formatting choice / "+run.Error);
                    heard=match.Value;
                } else if(commands) {
                    await Task.Run(()=>voice.ControlledValueAudio(1,pcm,prompt));
                    await GuideWait(()=>run.Finals==1 || run.Error!=null,"Missing controlled field request.");
                    Require(run.Error==null && transcript==prompt && voice.CommandSession(1),"Unexpected first command.");
                    end=run.Final;
                } else {
                    await SteeringOnset(1);
                    transcript=NotePrompt(heard);
                    SpeechReady(1,transcript);
                }
                await GuideWait(()=>decision!=null,"Missing initial formatting review.");
                firstReview=labTimer.ElapsedMilliseconds-end;
                var history=recent.ToArray();
                var saved=prefs.History.ToArray();
                string originalCommand=lastTyped;
                var stale=new List<Button>();
                int changes=spoken?1:2;
                long changed=-1;
                string selected=suggested;
                for(int i=0;i<=changes;i++) {
                    var current=decision;
                    var accept=SteeringApproval();
                    if(i>0) {
                        Require(!accept.IsEnabled,"Replacement approval was immediately enabled.");
                        SwitchClick(accept); // bypass WPF's disabled hit test, exercise the approval guard
                        Require(!current.Task.IsCompleted,"A double-click authorized the replacement.");
                    }
                    await GuideWait(()=>accept.IsLoaded && accept.IsEnabled,"Approval did not become available.",8000);
                    long delay=labTimer.ElapsedMilliseconds-changed;
                    if(i>0)Require(delay>=Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime),
                        "The replacement approval became active too early / "+delay);
                    var button=await ListeningReview(selected);
                    string name=i%2==0?"UseHeardValue":"UseSuggestedValue";
                    string alternative=i%2==0?heard:suggested;
                    var change=Elements(feed).OfType<Button>().Single(b=>b.Name==name);
                    CheckListeningButton(change);
                    CheckListeningButton(accept);
                    Require(accept==button && !stale.Contains(accept) && !stale.Contains(change) && change.Content is string &&
                        ((string)change.Content).EndsWith(alternative,StringComparison.Ordinal) &&
                        Rules.SameControl(One(initial,"field",L("备注","Notes")),Rules.Bound(reviewing,proposal)),
                        "Wrong alternate value, reused button or wrong target.");
                    foreach(var retired in stale)SwitchClick(retired);
                    Require(current==decision && !current.Task.IsCompleted && proposal.Text==selected && stages.IsEmpty &&
                        approvals==0 && !takeover.Armed && !PendingSpeech && heardViews.Count==0 && target==browser &&
                        recording && live && voiceGeneration==generation && commandRoute==route,"Stale review reused authority.");
                    Console.WriteLine("Value review lang={0} case={1} change={2} selected=[{3}] alternative=[{4}] ready_ms={5}",
                        L("zh","en"),id,i,selected,alternative,i==0?firstReview:delay);
                    if(id==1386)ListeningSnapshot(i==0?"value-suggested":"value-original");
                    if(commands)Require(history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) &&
                        (string.IsNullOrEmpty(lastTyped) || lastTyped==originalCommand) && input.Text.Length==0,
                        "A temporary value selection entered history or the prompt.");
                    if(i==changes) {
                        await AcceptNote(accept,selected);
                        break;
                    }
                    stale.Add(accept);stale.Add(change);
                    if(commands)stale.Add(Elements(feed).OfType<Button>().Single(b=>b.Name=="EditSpokenValue"));
                    changed=labTimer.ElapsedMilliseconds;
                    if(!commands)SwitchClick(change);
                    else if(id==1399 && i==0)TypeListeningCommand(L("用原文","Use original"));
                    else {
                        interrupted=current;
                        if(spoken)labSpeech.Say(reply,true);
                        else await Task.Run(()=>voice.ControlledValueAudio(2,reply,follow));
                        await GuideWait(()=>run.Finals==2 || run.Error!=null,"Missing spoken value selection.",25000);
                        long finish=spoken?changed+labSpeech.SpeechEnd:run.Final;
                        Console.WriteLine("Value selection lang={0} case={1} onset_ms={2} final_vs_end_ms={3} transcript=[{4}]",
                            L("zh","en"),id,run.Onset-changed,spoken?(run.Final-finish).ToString():"NA",response);
                        Require(run.Error==null && run.Starts==2 && run.Finals==2 && voice.OnsetVersion==version+2 &&
                            run.Onset>=changed && run.Onset<finish && run.Final>=finish && Words(response)==Words(follow),
                            "Wrong voice selection or stale review / "+run.Error);
                        changed=run.Final;
                    }
                    Require(current.Task.IsCompleted && !current.Task.Result && stages.IsEmpty,
                        "The previous approval did not retire on switching.");
                    cancellations++;
                    selected=alternative;
                    await GuideWait(()=>decision!=null && decision!=current && proposal!=null && proposal.Text==selected,
                        "No independent review for the selected value.");
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(500);
                await InspectLab("",selected," notes");
                Require(approvals==1 && cancellations==changes && run.Error==null && target==browser &&
                    run.Finals==phrases && run.Starts==phrases && recording && live && voiceGeneration==generation &&
                    (!commands || (history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History))) &&
                    commandRoute==route && voice.CommandSession() && !takeover.Armed && job==null && decision==null &&
                    string.Join(" ",stages)==DirectEditStages,"Unexpected voice lifetime, authorization or duplicate write.");
                Console.WriteLine("Value edit lang={0} case={1} transcript=[{2}] written=[{3}] events=[{4}]",
                    L("zh","en"),id,transcript,selected,events);
            } finally {
                Desktop.FieldEditProbe=null;
                if(spoken) { voice.PhrasePartial-=partial;CompositionTarget.Rendering-=paint; }
                voice.PhraseStarted-=started;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Voice capture did not close.");
        }
    }
}
