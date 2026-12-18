// Private fixture only. One real local recognition and a separate, silent
// lifecycle check. Replaying a detached button must not edit a newer draft.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Button TranscriptLabButton()
        {
            return Elements(frame).OfType<Button>().SingleOrDefault(b=>
                b.Name=="EditTranscript" && b.IsVisible && b.IsEnabled);
        }

        async Task<Button> WaitTranscriptButton()
        {
            await GuideWait(()=>decision!=null || (job==null && !PendingSpeech && TranscriptLabButton()!=null),
                "Missing unrecognized-transcript editor.",9000);
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var edit=TranscriptLabButton();
            Require(edit!=null && edit.Content as string==L("编辑转写","Edit transcript") &&
                decision==null && job==null && input.Text.Length==0 && !takeover.Armed &&
                LabNotices().Contains(L("没有找到唯一","No unique")),"Expected a local unmatched command / "+LabNotices());
            CheckListeningButton(edit);
            return edit;
        }

        async Task TranscriptEditLab(Shot initial,int id)
        {
            bool spoken=id==1578,cn=Ui.Chinese;
            Require(FixtureDesktop.PrivateWorker && (spoken || id==1579) && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                voice.CaptureReleased && !recording && !live && job==null && decision==null && !takeover.Armed &&
                !LiveInputActive && Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null,"Expected idle private form.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            if(!spoken) { prefs.Bilingual=true;prefs.SelectLocalVoice(cn); }
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(cn?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(cn?"sensevoice":"whisper-1"),"Expected the built-in local recognition routes.");
            var prompt=L("在颜色填入 Red","Fill Color with Red");
            var pcm=spoken?await Task.Run(()=>SpokenDesktop.Synthesize(cn,prompt)):null;
            var writes=new ConcurrentQueue<string>();
            var run=new SpokenRun();
            string raw=null;
            long closed=-1;
            Action<int> started=n=>{
                if(++run.Starts!=n || run.Finals+1!=n)run.Error="Unexpected onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(!spoken || n!=1 || closed>=0 || run.Finals!=0)run.Error="Unexpected acoustic boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || run.Starts!=n)run.Error="Split or repeated final.";
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
            };
            Action<int> missed=n=>run.Error="Unrecognized audio.";
            Action<string> failed=s=>run.Error=s;
            voice.PhraseStarted+=started;voice.CommandSegmentClosed+=boundary;voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            Desktop.FieldEditProbe=writes.Enqueue;Desktop.ToggleProbe=writes.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                var route=commandRoute;
                int gen=voiceGeneration,version=voice.OnsetVersion;
                long start=labTimer.ElapsedMilliseconds,end=-1;
                if(spoken) {
                    labSpeech.Say(pcm,true);
                    end=start+labSpeech.SpeechEnd;
                } else {
                    await HintLabOnset(1);
                    voice.HintLabResult(1,prompt,true);
                }
                await GuideWait(()=>run.Error!=null || run.Finals!=0,"Missing transcript.",25000);
                Require(run.Error==null && run.Starts==1 && run.Finals==1 && !string.IsNullOrWhiteSpace(raw) &&
                    voice.OnsetVersion==version+1 && (!spoken || (run.Onset>=start && run.Onset<end &&
                    closed>=end && run.Final>=closed)),"Unexpected transcript timing / "+run.Error);
                var first=await WaitTranscriptButton();
                long offered=labTimer.ElapsedMilliseconds;
                CheckPairIdle(browser,route,gen,false);
                await InspectLab("","","");
                Require(writes.IsEmpty && approvals==0 && cancellations==0,"The unmatched command acted.");
                if(spoken) {
                    Console.WriteLine("Transcript edit lang={0} audio_ms={1} onset_ms={2} closed_vs_end_ms={3} "+
                        "final_vs_end_ms={4} offer_vs_end_ms={5} transcript=[{6}]",
                        L("zh","en"),end-start,run.Onset-start,closed-end,run.Final-end,offered-end,raw);
                    SwitchClick(first);
                    await GuideWait(()=>input.Text==raw && TranscriptLabButton()==null,"The original final was not restored.");
                    await Task.Delay(250);
                    CheckPairIdle(browser,route,gen,false,raw);
                    CheckListeningButton(send);
                    await InspectLab("","","");
                    Require(writes.IsEmpty && approvals==0,"Editing the transcript submitted a command.");
                    input.Text=NotePrompt("Green");
                    SwitchClick(first);
                    Require(input.Text==NotePrompt("Green") && job==null,"An old transcript replaced the correction.");
                    long sent=labTimer.ElapsedMilliseconds;
                    Submit(true);
                    await WaitLab();
                    long review=labTimer.ElapsedMilliseconds;
                    firstReview=review-sent;
                    var confirm=await ListeningReview("Green");
                    Require(writes.IsEmpty && TranscriptLabButton()==null,"The correction bypassed review.");
                    long pressed=labTimer.ElapsedMilliseconds;
                    await AcceptNote(confirm,"Green");
                    elapsed=firstVerifiedMark.Value-pressed;
                    await Task.Delay(350);
                    await InspectLab("","Green"," notes");
                    Require(run.Starts==1 && run.Finals==1 && voice.OnsetVersion==version+1 && approvals==1 &&
                        string.Join(" ",writes)==DirectEditStages && recording && live && voiceGeneration==gen &&
                        commandRoute==route && voice.CommandSession() && target==browser && previous!=null &&
                        previous.Text=="Green","The corrected edit was not the sole verified write.");
                    Console.WriteLine("Transcript correction submit_to_review_ms={0} approval_to_verified_ms={1}",review-sent,elapsed);
                } else {
                    input.Text="Draft 42";
                    SwitchClick(first);
                    Require(input.Text=="Draft 42" && TranscriptLabButton()==null,"A stale transcript displaced typing.");
                    input.Clear();
                    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    SwitchClick(first);
                    CheckPairIdle(browser,route,gen,false);
                    Require(TranscriptLabButton()==null,"Clearing a draft revived a transcript.");
                    await HintLabOnset(2);
                    voice.HintLabResult(2,L("在城市填入 Blue。","Fill City with Blue."),true);
                    var second=await WaitTranscriptButton();
                    await HintLabOnset(3);
                    SwitchClick(second);
                    Require(PendingSpeech && input.Text.Length==0 && TranscriptLabButton()==null &&
                        voice.CommandSession(3),"The previous transcript crossed a new onset.");
                    voice.HintLabResult(3,L("在日期填入 Gold。","Fill Date with Gold."),true);
                    var third=await WaitTranscriptButton();
                    CheckPairIdle(browser,route,gen,false);
                    Require(run.Starts==3 && run.Finals==3 && voice.OnsetVersion==version+3,
                        "The controlled fixture missed a speech turn.");
                    SwitchClick(handsFree);
                    await GuideWait(()=>!recording && !live && voice.CaptureReleased,"Listening did not stop.");
                    SwitchClick(third);
                    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Require(input.Text.Length==0 && TranscriptLabButton()==null && !voice.CommandSession() &&
                        !PendingSpeech && approvals==0 && previous==null && writes.IsEmpty,"A stopped transcript was replayed.");
                    await InspectLab("","","");
                    Console.WriteLine("Transcript lifecycle typing=retired onset=retired stop=retired writes=0");
                }
                Require(run.Error==null && job==null && decision==null && !takeover.Armed &&
                    !LiveInputActive && cancellations==0,"Unexpected edit authority or voice error / "+run.Error);
            } finally {
                voice.PhraseStarted-=started;voice.CommandSegmentClosed-=boundary;voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;voice.Error-=failed;
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                if(recording || live)Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Transcript capture did not close.");
        }
    }
}
