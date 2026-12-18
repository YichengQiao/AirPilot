// #1109. Real local recognition, synthetic 16 kHz PCM and the isolated Edge form.
// Keep the old progress object after the panel has retired the original job.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal async Task SpokenRevisionLab(Shot initial)
        {
            Require(Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) &&
                prefs.Provider=="local" && !prefs.PreferWindowsSpeech && prefs.SpeechKey=="" &&
                (OfflineActionLab?offlineCase==3109:prefs.Bilingual &&
                    prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl)) &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && mode=="background",
                "Expected the isolated Edge fixture and approved local speech route.");
            string title=L("标题","Title"),prompt=L("改成 Gold","Change to Gold");
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,prompt));
            Console.WriteLine("Revision fixture sensitive={0}, complete={1}, prompt [{2}]",
                initial.Sensitive,Desktop.CompleteControlTree(initial),prompt);

            var run=new SpokenRun();
            long revoked=-1;
            bool paired=false;
            Action onset=delegate {
                run.Starts++;
                run.Onset=labTimer.ElapsedMilliseconds;
                paired=spokenTurn!=null && spokenTurn.RevisingWrite && spokenTurn.Draft!=null &&
                    spokenTurn.DraftAnchor!=null && !takeover.Armed;
            };
            Action<string> final=text=>{
                run.Finals++;
                run.Final=labTimer.ElapsedMilliseconds;
                if(OfflineActionLab && Words(text)!=Words(prompt))run.Error="Unexpected offline revision transcript.";
                Console.WriteLine("Raw revision transcript [{0}] at {1} ms",text,run.Final);
            };
            Action<string> error=text=>run.Error=text;
            Action<int> missed=id=>run.Error="Rejected phrase "+id;
            voice.SpeechStarted+=onset;
            voice.Final+=final;
            voice.Error+=error;
            voice.PhraseMissed+=missed;
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration,version=voice.OnsetVersion;
                input.Text=L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save");
                Submit(true);
                await WaitLab();
                await CheckLabReview(title,"Old","","","");
                firstReview=-1; // Report the replacement card relative to the end of speech.
                var key=One(reviewing,"field",title).RuntimeKey;
                var save=new Step { Op="click",Id=One(reviewing,"button",L("保存","Save")).Id };
                var once=SteeringApproval();
                var all=GroupButton();
                Require(all!=null && all.IsEnabled && !string.IsNullOrEmpty(key) &&
                    LabNotices().Contains("1    "+Description(reviewing,proposal)+"\n2    "+Description(reviewing,save)),
                    "The original approval must include both Title and Save.");
                if(OfflineActionLab)CheckOfflineCommandWorker(true);
                var old=decision;
                var token=job.Token;
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                approvals++;
                var progress=sequenceProgress;
                for(int i=0;i<1000 && job!=null && !status.Text.StartsWith("2 / 2");i++)await Task.Delay(10);
                Require(old.Task.IsCompleted && await old.Task && decision==null && job!=null && job.Token==token &&
                    !token.IsCancellationRequested && takeover.Armed && status.Text.StartsWith("2 / 2") &&
                    progress!=null && progress==sequenceProgress && progress.Verified==1 && !progress.Uncertain &&
                    previous!=null && previous.Text=="Old" && previous.RuntimeKey==key && voice.OnsetVersion==version,
                    "Did not reach the gap after the verified title write.");

                // Start well after the old 650 ms window, with no UIA reads
                // in the gap. Silence comes from the real capture loop.
                await GuideWait(()=>overlay!=null && overlay.PaintedSeconds==2 && overlay.InPlace,
                    "The second countdown tick did not appear.");
                Require(takeover.Armed && job!=null && !token.IsCancellationRequested && voice.OnsetVersion==version,
                    "The task changed before the late spoken interruption.");
                using(token.Register(()=>Interlocked.Exchange(ref revoked,labTimer.ElapsedMilliseconds))) {
                    labTimer.Start();
                    labSpeech.Say(pcm);
                    for(int i=0;i<300 && run.Starts==0 && run.Error==null;i++)await Task.Delay(10);
                    Require(run.Starts==1 && run.Finals==0 && token.IsCancellationRequested &&
                        Interlocked.Read(ref revoked)>=0 && Interlocked.Read(ref revoked)<=run.Onset &&
                        voice.OnsetVersion==version+1 && !takeover.Armed,"The audio onset did not revoke the old run.");
                }
                await WaitLab();
                feed.UpdateLayout();
                Console.WriteLine("Revoked {0} ms, onset {1} ms, paired={2}, speech end {3} ms",
                    revoked,run.Onset,paired,labSpeech.SpeechEnd);
                // Sending is signaled immediately before Invoke. A dispatched
                // Save would be uncertain even if the page did not handle it.
                Require(job==null && decision==null && run.Finals==0 && sequenceProgress==null &&
                    progress.Verified==1 && !progress.Uncertain && LabNotices().Contains(progress.Summary(Ui.Chinese)),
                    "The old run did not retire with exactly one verified step before the final.");
                Require(paired,"The onset did not retain the verified field for this phrase.");
                await InspectLab("Old",""," subject");

                for(int i=0;i<1250 && run.Finals==0 && run.Error==null;i++)await Task.Delay(20);
                Require(run.Error==null && run.Finals==1 && run.Final>run.Onset,"Missing single final / "+run.Error);
                await WaitLab();
                firstReview=labTimer.ElapsedMilliseconds-labSpeech.SpeechEnd;
                await CheckLabReview(title,"Gold","Old",""," subject");
                feed.UpdateLayout();
                var revised=decision;
                Require(revised!=old && GroupButton()==null && !takeover.Armed &&
                    One(reviewing,"field",title).RuntimeKey==key && proposalAnchor!=null &&
                    LabNotices().Contains(L("已停止后续步骤。只核对刚写入的字段。",
                        "Remaining steps stopped. Reviewing only the last field written.")),
                    "The correction did not produce an independent, bound title approval.");
                once.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(decision==revised && !revised.Task.IsCompleted && !takeover.Armed && !job.IsCancellationRequested,
                    "A stale approval affected the replacement.");
                await InspectLab("Old",""," subject");
                await Review("set",title,"Gold");
                await InspectLab("Gold",""," subject subject");
                elapsed=labTimer.ElapsedMilliseconds-labSpeech.SpeechEnd;
                Console.WriteLine("From speech end to replacement review {0} ms, verified result {1} ms",firstReview,elapsed);
                await Task.Delay(5000);
                await InspectLab("Gold",""," subject subject");
                Require(approvals==2 && cancellations==0 && progress.Verified==1 && !progress.Uncertain &&
                    previous!=null && previous.RuntimeKey==key && previous.Text=="Gold" && job==null && decision==null &&
                    !takeover.Armed && run.Error==null && run.Starts==1 && run.Finals==1 && heardViews.Count==0 &&
                    live && recording && voiceGeneration==generation,"Unexpected late action or changed listening session.");
                if(OfflineActionLab)CheckOfflineCommandWorker(true);
            } finally {
                voice.SpeechStarted-=onset;
                voice.Final-=final;
                voice.Error-=error;
                voice.PhraseMissed-=missed;
                Stop();
            }
            if(OfflineActionLab) {
                await GuideWait(()=>voice.CaptureReleased,"Native capture survived the revision.");
                CheckOfflineCommandWorker(false);
            }
        }
    }
}
