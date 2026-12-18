// Ordinary spoken checkbox commands in the default Preview mode. Only
// 1529 reaches the recognizer. All audio stays on the private lab source.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task SeedPreviewPin(Node pin)
        {
            var before=await CheckPinEvents(pin,0);
            var current=One(before,"checkbox",pin.Name);
            Require(Rules.SameControl(pin,current) && current.Value=="Off","Wrong fixture checkbox.");
            var step=new Step { Op="toggle",Id=current.Id };
            var result=await Task.Run(()=>Desktop.Execute(before,step,false,CancellationToken.None));
            var after=await CheckPinEvents(pin,1);
            Require(result.Verified && Rules.SameControl(pin,One(after,"checkbox",pin.Name)),
                "The independent fixture change did not preserve checkbox identity.");
        }

        async Task ReviewPreviewPin(Button entry,Node pin,bool check,CheckboxEvidence trace)
        {
            long clicked=labTimer.ElapsedMilliseconds;
            SwitchClick(entry);
            SwitchClick(entry);
            await GuideWait(()=>decision!=null,"Missing separate checkbox approval.",8000);
            firstReview=labTimer.ElapsedMilliseconds;
            var pending=decision;
            var accept=SteeringApproval();
            Require(mode=="background" && !accept.IsEnabled && !entry.IsEnabled &&
                ValueControl<Button>("ReviewSpokenPreview")==null && !takeover.Armed && toggling==null,
                "The preview itself authorized a click or left the old entry active.");
            SwitchClick(accept); // bypass WPF hit testing while the button is disabled
            Require(!pending.Task.IsCompleted && decision==pending && !takeover.Armed,
                "A double click on the preview approved the checkbox.");
            await GuideWait(()=>accept.IsLoaded && accept.IsEnabled,"Checkbox approval stayed disabled.");
            Require(labTimer.ElapsedMilliseconds-clicked>=Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime),
                "The checkbox approval skipped the double-click delay.");
            SwitchClick(entry);
            Require(await CheckStateReview(pin,check)==accept && pending==decision &&
                trace.Steps.IsEmpty && trace.Results.IsEmpty && voice.CommandSession(1),
                "A stale preview affected the new approval or a click preceded consent.");
            CheckListeningButton(accept);
            if(!check)CheckListeningButton(Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("取消","Cancel")));
            long reviewed=labTimer.ElapsedMilliseconds;
            await LabConsent(L("确认执行","Run once"),!check);
            Require(pending.Task.IsCompleted && pending.Task.Result==check,"Wrong checkbox consent result.");
            SwitchClick(accept);
            SwitchClick(entry);
            Console.WriteLine("Preview checkbox review lang={0} entry_to_review_ms={1} approve_to_verified_ms={2}",
                L("zh","en"),firstReview-clicked,check?(trace.OutcomeAt-reviewed).ToString():"NA");
        }

        async Task PreviewCheckboxLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && id>=1529 && id<=1533 && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="preview" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                voice.CaptureReleased && !recording && !live && job==null && decision==null && !takeover.Armed &&
                !LiveInputActive && checkboxEvidence==null && Desktop.ToggleProbe==null,
                "Expected a private Preview session with synthetic command input.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            bool spoken=id==1529,cn=Ui.Chinese,check=id!=1530,seed=id==1530 || id==1533;
            if(!spoken) { prefs.Bilingual=true;prefs.SelectLocalVoice(cn); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(cn?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(cn?"sensevoice":"whisper-1"),"Unexpected speech profile.");
            var pin=One(initial,"checkbox",L("置顶","Pin"));
            Require(pin.Enabled && pin.Value=="Off" && !string.IsNullOrEmpty(pin.RuntimeKey),"Unexpected initial checkbox.");
            if(seed)await SeedPreviewPin(pin);
            string prompt=PinCommand(check),transcript=null;
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,prompt));
            var trace=new CheckboxEvidence();
            var run=new SpokenRun();
            int stops=0;
            Action<int> started=n=>{
                if(++run.Starts!=n || n>(id==1532?2:1))run.Error="Unexpected checkbox onset.";
                if(n==1)run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> heard=(n,text)=>{
                if(++run.Finals!=1 || n!=1 || run.Starts!=1)run.Error="Unexpected checkbox final.";
                transcript=text;run.Final=labTimer.ElapsedMilliseconds;
            };
            Action<string> failed=s=>run.Error=s;
            Action stopped=()=>stops++;
            voice.PhraseStarted+=started;voice.PhraseReady+=heard;voice.Error+=failed;voice.Stopped+=stopped;
            checkboxEvidence=trace;
            Desktop.ToggleProbe=stage=>{
                trace.Steps.Enqueue(stage);
                if(Dispatcher.CheckAccess())Interlocked.Increment(ref trace.Errors);
            };
            try {
                labTimer.Start();
                await BeginHandsFree();
                var route=commandRoute;
                int gen=voiceGeneration,version=voice.OnsetVersion;
                long start=labTimer.ElapsedMilliseconds,end=start;
                if(spoken) {
                    labSpeech.Say(pcm,true);
                    end=start+labSpeech.SpeechEnd;
                } else await Task.Run(()=>voice.ControlledValueAudio(1,pcm,prompt));
                await GuideWait(()=>run.Error!=null || (run.Finals>0 && (job==null || decision!=null)),
                    "No completed checkbox preview.",25000);
                Require(run.Error==null && run.Starts==1 && run.Finals==1 && run.Onset>=start &&
                    (spoken?run.Onset<end && run.Final>=end && Words(transcript)==Words(prompt):transcript==prompt) &&
                    voice.CommandSession(1) && voice.OnsetVersion==version+1 && voiceGeneration==gen && recording && live &&
                    mode=="preview" && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                    trace.Steps.IsEmpty && approvals==0,"Unexpected preview or early checkbox action / "+run.Error+" / "+LabNotices());
                var entry=ValueControl<Button>("ReviewSpokenPreview");
                if(id==1533) {
                    Require(entry==null && trace.Outcomes=="on-same" && LabNotices().Contains(L("已勾选","Already checked")),
                        "A matching checkbox offered a change or lacked a current-state result.");
                } else {
                    await GuideWait(()=>overlay!=null && !overlay.SpeechHint && overlay.InPlace && overlay.Painted,
                        "Missing final checkbox preview marker.");
                    await CheckHighlight(initial,pin);
                    CheckListeningButton(entry);
                    string change=check?L("未勾选 → 已勾选","Unchecked → Checked"):L("已勾选 → 未勾选","Checked → Unchecked");
                    Require(entry.Content as string==L("切换到后台并核对","Review in Background") &&
                        LabNotices().Contains(change) && LabNotices().Contains(pin.Name) && trace.Results.IsEmpty,
                        "Wrong checkbox preview or direction / "+LabNotices());
                    await CheckPinEvents(pin,seed?1:0);
                    Require(trace.Steps.IsEmpty && !takeover.Armed && decision==null && !LiveInputActive,
                        "Preview acquired a checkbox lease.");
                    if(id<=1530)await ReviewPreviewPin(entry,pin,check,trace);
                    else if(id==1531) {
                        await SeedPreviewPin(pin);
                        CheckListeningButton(entry);
                        SwitchClick(entry);
                        string warning=L("未找到可核实的复选框","Choose a fully visible checkbox with a unique name");
                        await GuideWait(()=>decision!=null || (job==null && LabNotices().Contains(warning)),
                            "Missing refusal for the changed checkbox.",9000);
                        Require(mode=="background" && job==null && decision==null && !entry.IsEnabled,
                            "A changed checkbox reached approval.");
                        SwitchClick(entry);
                    } else {
                        // The audio thread has advanced, but its dispatcher callback is still queued.
                        voice.HintLabResult(2);
                        SwitchClick(entry);
                        Require(voice.CommandSession(2) && mode=="preview" && decision==null && job==null,
                            "The queued onset failed to invalidate the old preview.");
                        await GuideWait(()=>PendingSpeech && spokenTurn.Phrase==2,"Second onset was not delivered.");
                        Require(!entry.IsEnabled && ValueControl<Button>("ReviewSpokenPreview")==null,
                            "The old preview survived a new utterance.");
                        voice.HintLabResult(2,"",true);
                        await GuideWait(()=>!PendingSpeech && heardViews.Count==0,"Unclear speech did not retire.");
                        SwitchClick(entry);
                    }
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(650);
                await CheckPinEvents(pin,id==1532?0:1);
                Console.WriteLine("Preview checkbox case={0} lang={1} source={2} audio_ms={3} onset_ms={4} final_vs_end_ms={5} "+
                    "approvals={6} canceled={7} stages=[{8}] outcomes=[{9}] events=[{10}] transcript=[{11}]",
                    id,L("zh","en"),spoken?"synthetic":"controlled",spoken?(end-start).ToString():"NA",run.Onset-start,
                    spoken?(run.Final-end).ToString():"NA",approvals,cancellations,trace.Native,trace.Outcomes,events,transcript);
                Require(trace.Errors==0 && trace.Native==(spoken?"bound sent verified":"") &&
                    trace.Outcomes==(spoken?"on-changed":id==1533?"on-same":"") && approvals==(spoken?1:0) &&
                    cancellations==(id==1530?1:0) && run.Error==null && run.Starts==(id==1532?2:1) && run.Finals==1 &&
                    voice.OnsetVersion==version+run.Starts && stops==0 && target==browser && commandRoute==route &&
                    voiceGeneration==gen && voice.CommandSession() && !voice.CaptureReleased && live && recording &&
                    mode==(id<=1531?"background":"preview") && ValueControl<Button>("ReviewSpokenPreview")==null &&
                    !PendingSpeech && heardViews.Count==0 && job==null && decision==null && !takeover.Armed &&
                    !LiveInputActive && liveInputFlight==null,"Unexpected click, consent, session restart or surviving control.");
            } finally {
                Desktop.ToggleProbe=null;checkboxEvidence=null;
                voice.PhraseStarted-=started;voice.PhraseReady-=heard;voice.Error-=failed;voice.Stopped-=stopped;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Command capture did not close.");
        }
    }
}
