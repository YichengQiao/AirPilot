// Real loopback recognition, synthetic PCM and two isolated test windows.
using System;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task ApprovePracticeTitle(Target practice,string value)
        {
            feed.UpdateLayout();
            var consent=decision;
            var field=proposal==null || reviewing==null?null:Rules.Bound(reviewing,proposal);
            Require(job!=null && consent!=null && field!=null && reviewing.Target.Handle==practice.Handle &&
                reviewing.Target.Pid==practice.Pid && reviewing.Target.Born==practice.Born &&
                reviewing.Target.Title==practice.Title && field.Name==L("标题","Title") && field.Role=="field" &&
                field.Editable && field.Value=="" && proposal.Op=="set" && proposal.Text==value &&
                GroupButton()==null && LabNotices().Contains(practice.Title) && LabNotices().Contains(WindowId(practice)) &&
                LabNotices().Contains(Description(reviewing,proposal)),"Wrong practice review / "+LabNotices());
            var before=await InspectPractice(practice,"","");
            Require(consent==decision && !consent.Task.IsCompleted && approvals==0 && !takeover.Armed &&
                One(before,"field",field.Name).RuntimeKey==field.RuntimeKey,
                "Practice approval changed or was already accepted.");
            SwitchClick(SteeringApproval());
            approvals++;
            await WaitLab(consent);
            Require(consent.Task.IsCompleted && await consent.Task && decision==null && job==null &&
                previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==value,
                "Practice edit was not verified exactly once / "+LabNotices());
            await InspectPractice(practice,value,"");
        }

        void CheckSpokenSwitch(Target expected,VoiceRoute route,int generation)
        {
            Require(target!=null && target!=expected && target.Handle==expected.Handle && target.Pid==expected.Pid &&
                target.Born==expected.Born && target.Title==expected.Title && !picker && windowSwitch==null &&
                mode=="background" && recording && live && voice.CommandSession() && !voice.CaptureReleased &&
                voiceGeneration==generation && commandRoute==route && voice.Endpoint==prefs.SpeechEndpoint &&
                voice.Model==prefs.SpeechModel && voice.Language==prefs.Locale && string.IsNullOrEmpty(voice.Key),
                "Unexpected target, listening route or restart count.");
            Require(input.Text.Length==0 && previous==null && job==null && decision==null && proposal==null &&
                reviewing==null && proposalAnchor==null && !takeover.Armed && !PendingSpeech && heardViews.Count==0 &&
                choicesPending==null && tracking==null && overlay==null && fieldHint==null && trail==null &&
                watchingPicture==null,"Approval, reference, speech or marker crossed a window switch.");
        }

        // The normal picker just started one new recording. Four independent
        // utterances must stay in that recording, including both returns.
        async Task SpokenPairReturn(Target browser,Target practice,VoiceRoute route,int generation)
        {
            bool cn=Ui.Chinese;
            string note=L("在标题填入 Blue","Fill Title with Blue");
            string edge=L("在备注填入 Red","Fill Notes with Red");
            var clips=await Task.Run(()=>new[]{SpokenDesktop.Synthesize(cn,note),
                SpokenDesktop.Synthesize(cn,ReturnCommand),SpokenDesktop.Synthesize(cn,edge)});
            var run=new SpokenRun();
            int version=voice.OnsetVersion;
            string raw=null;
            Action<int> began=n=>{
                if(++run.Starts!=n || run.Finals+1!=n)run.Error="Unexpected phrase onset "+n;
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(++run.Finals!=n || run.Starts!=n)run.Error="Unexpected phrase final "+n;
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
            };
            Action<int> missed=n=>run.Error="Missing phrase "+n;
            Action<string> error=message=>run.Error=message;
            voice.PhraseStarted+=began;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=error;
            try {
                for(int i=1;i<=4;i++) {
                    bool returning=i%2==0;
                    Require(target.Handle==(i<=2?practice.Handle:browser.Handle) && commandRoute==route &&
                        voiceGeneration==generation && windowPair!=null && recording && live && !voice.CaptureReleased &&
                        voice.CommandSession() && !picker && job==null && decision==null && input.Text.Length==0 &&
                        run.Starts==i-1 && run.Finals==i-1 && run.Error==null &&
                        (returning?previous!=null && previous.Text==(i==2?"Blue":"Red"):previous==null),
                        "Unexpected speech session or edit context before paired phrase "+i);
                    long start=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(clips[returning?1:i-1],true);
                    long end=start+labSpeech.SpeechEnd;
                    await GuideWait(()=>run.Error!=null || run.Finals>=i,"Missing paired-window speech.",25000);
                    Require(run.Error==null && run.Starts==i && run.Finals==i && voice.CommandSession() &&
                        version+i==voice.OnsetVersion && run.Onset>=start && run.Onset<end && run.Final>=end,
                        "Missed, split or repeated pair command / "+run.Error);
                    if(returning) {
                        Require(Words(raw)==Words(ReturnCommand),"Unexpected spoken return / "+raw);
                        await AwaitPairReturn(i==2?browser:practice,route,generation);
                        Require(!voice.CommandSession(i),"An old phrase was still eligible after its window changed.");
                    } else {
                        await GuideWait(()=>decision!=null || picker,"No independent edit approval / "+raw,9000);
                        Require(!picker && !takeover.Armed && approvals==(i==1?0:1),"Missing separate edit review.");
                    }
                    Console.WriteLine("Pair speech lang={0} phrase={1} generation={2} audio_ms={3} onset_ms={4} "+
                        "final_vs_end_ms={5} {6}_vs_end_ms={7} [{8}]",L("zh","en"),i,voiceGeneration,end-start,
                        run.Onset-start,run.Final-end,returning?"return":"review",labTimer.ElapsedMilliseconds-end,raw);
                    if(i==1) {
                        firstReview=labTimer.ElapsedMilliseconds-end;
                        await ApprovePracticeTitle(practice,"Blue");
                    } else if(i==2)await InspectLab("","","");
                    else if(i==3)await ApproveLabText(L("备注","Notes"),"Red","","","");
                    else await InspectPractice(practice,"Blue","");
                }
                Require(run.Error==null && run.Starts==4 && run.Finals==4 && voice.OnsetVersion==version+4 &&
                    approvals==2 && cancellations==0,"Unexpected phrase or review after the second return.");
                CheckPairIdle(practice,route,generation);
            } finally {
                voice.PhraseStarted-=began;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=error;
            }
        }

        internal async Task SpokenWindowSwitchLab(Target practice)
        {
            var fixture=target;
            bool cn=Ui.Chinese;
            Require(demo && Preferences.Isolated && labSpeech!=null && labSpeech.KeepAlive && fixture!=null &&
                practice!=null && fixture.Handle!=practice.Handle && !labTimer.IsRunning && mode=="background" &&
                prefs.Provider=="local" && prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.SpeechKey=="" &&
                prefs.Locale==(cn?"zh-CN":"en-US") && prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(cn?"sensevoice":"whisper-1"),"Expected isolated bilingual speech fixtures.");
            await InspectLab("","","");
            string change=L("切换窗口","Switch windows"),edit=L("在标题填入 Blue","Fill Title with Blue");
            var switchPcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,change));
            var titlePcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,edit));
            var run=new SpokenRun();
            int stops=0,version=voice.OnsetVersion,initial=voiceGeneration;
            string raw=null;
            // Edge receives phrase 1. Practice receives phrases 1 and 2 in one session.
            Action<int> onset=id=>{
                run.Onset=labTimer.ElapsedMilliseconds;
                if(++run.Starts!=run.Finals+1 || id!=(run.Starts==3?2:1))run.Error="Unexpected onset ID "+id;
            };
            Action<int,string> final=(id,text)=>{
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
                if(++run.Finals!=run.Starts || id!=(run.Finals==3?2:1))run.Error="Unexpected final ID "+id;
                Console.WriteLine("Switch lab final {0} [{1}] at {2} ms",run.Finals,text,run.Final);
            };
            Action stopped=()=>stops++;
            Action<int> missed=id=>run.Error="Missed phrase "+id;
            Action<string> error=text=>run.Error=text;
            voice.PhraseStarted+=onset;
            voice.PhraseReady+=final;
            voice.PhraseMissed+=missed;
            voice.Error+=error;
            voice.Stopped+=stopped;
            try {
                await OpenLabSpeech();
                var route=commandRoute;
                labTimer.Start();
                for(int i=1;i<=3;i++) {
                    bool writing=i==2;
                    int generation=initial+(i==1?1:3);
                    Require(route!=null && recording && live && voice.CommandSession() && commandRoute==route &&
                        voiceGeneration==generation && decision==null && job==null && input.Text.Length==0 &&
                        run.Starts==i-1 && run.Finals==i-1,"Not ready for spoken switch step "+i);
                    Console.WriteLine("Switch lab {0} generation {1} expected [{2}]",i,generation,writing?edit:change);
                    long begin=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(writing?titlePcm:switchPcm,true);
                    long end=begin+labSpeech.SpeechEnd;
                    if(i==1)run.Zero=end;
                    await GuideWait(()=>run.Error!=null || run.Finals>=i,"Missing spoken final "+i,25000);
                    Require(run.Error==null && run.Starts==i && run.Finals==i && voice.OnsetVersion==version+i &&
                        run.Onset>=begin && run.Final>=run.Onset && (writing || SwitchRequest(raw)),
                        "Unexpected speech at step "+i+" / "+raw+" / "+run.Error);
                    await GuideWait(()=>picker || decision!=null || run.Error!=null,"No picker or review for "+raw,10000);
                    long panel=labTimer.ElapsedMilliseconds;
                    Console.WriteLine("Step {0} onset {1} ms, end {2} ms, final {3} ms, end to panel {4} ms",
                        i,run.Onset,end,run.Final,panel-end);
                    if(writing) {
                        firstReview=panel-run.Zero;
                        Require(!picker && recording && live && stops==1 && voiceGeneration==generation,
                            "Practice command unexpectedly changed listening.");
                        await ApprovePracticeTitle(practice,"Blue");
                    } else {
                        Require(windowSwitch!=null && picker && !recording && !live && voice.CaptureReleased &&
                            decision==null && job==null && target==windowSwitch.From && voiceGeneration==generation+1,
                            "Switch did not pause the current recording before choice.");
                        await GuideWait(()=>stops==(i==1?1:2),"Incorrect stop count before window selection.");
                        var destination=i==1?practice:fixture;
                        await PickListeningTarget(destination);
                        CheckSpokenSwitch(destination,route,generation+2);
                    }
                    Console.WriteLine("Step {0} end to {1} {2} ms",i,writing?"verified title":"restarted capture",
                        labTimer.ElapsedMilliseconds-end);
                }
                await InspectLab("","","");
                await InspectPractice(practice,"Blue","");
                CheckSpokenSwitch(fixture,route,initial+5);
                Require(run.Error==null && run.Starts==3 && run.Finals==3 && voice.OnsetVersion==version+3 &&
                    stops==2 && approvals==1 && cancellations==0,"Unexpected speech, stop or approval count.");
                elapsed=labTimer.ElapsedMilliseconds-run.Zero;
                Console.WriteLine("Verified two restarts, three utterances, one practice edit and zero Edge events.");
            } finally {
                voice.PhraseStarted-=onset;
                voice.PhraseReady-=final;
                voice.PhraseMissed-=missed;
                voice.Error-=error;
                voice.Stopped-=stopped;
                Stop();
            }
        }
    }
}
