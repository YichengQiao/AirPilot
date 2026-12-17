// Synthetic speech boundaries drive the real panel. No recognizer or microphone.
// Exercise the race on both sides of a cancellation, not just after the card is gone.
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task SpokenSteeringLab(Shot initial)
        {
            var prompt=L("改成 Gold","Change to Gold");
            var audio=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,prompt));
            string title=L("标题","Title");
            try {
                await OpenLabSpeech();
                input.Text=L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save");
                Submit(true);
                await WaitLab();
                await CheckLabReview(title,"Old","","","");
                var old=decision;
                var lease=job.Token;
                var group=GroupButton();
                long begin=-1,final=-1;
                bool revoked=false;
                voice.SpeechStarted+=delegate {
                    begin=labTimer.ElapsedMilliseconds;
                    revoked=lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result;
                };
                voice.Final+=text=>{ final=labTimer.ElapsedMilliseconds; Console.WriteLine("Correction "+text); };
                labTimer.Start();
                labSpeech.Say(audio);
                for(int i=0;i<300 && begin<0;i++)await Task.Delay(10);
                Require(begin>=0 && revoked && final<0,"Old review not revoked before the final transcript.");
                group.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!takeover.Armed,"The old plan was re-armed.");
                for(int i=0;i<800 && final<0;i++)await Task.Delay(20);
                Require(final>begin,"No final correction.");
                await WaitLab();
                firstReview=labTimer.ElapsedMilliseconds-labSpeech.SpeechEnd;
                await CheckLabReview(title,"Gold","","","");
                await Review("set",title,"Gold");
                await InspectLab("Gold",""," subject");
                elapsed=labTimer.ElapsedMilliseconds-labSpeech.SpeechEnd;
                Console.WriteLine("Revoked at onset {0} ms, speech end {1} ms, final {2} ms",begin,labSpeech.SpeechEnd,final);
                await Task.Delay(5000);
                await InspectLab("Gold",""," subject");
                Require(approvals==1 && job==null && decision==null && recording && live &&
                    heardViews.Count==0 && !takeover.Armed,"Late change after spoken steering.");
            } finally { Stop(); }
        }

        async Task SteeringOnset(int phrase)
        {
            SpeechBegan(phrase);
            Task<Desktop.SpeechView> view;
            Require(heardViews.TryGetValue(phrase,out view) && view!=null && await view!=null,
                "No current baseline for the synthetic onset "+phrase);
        }

        Button SteeringApproval()
        {
            feed.UpdateLayout();
            return Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("确认执行","Run once"));
        }

        async Task CheckSteeringIdle()
        {
            await WaitLab();
            Require(job==null && decision==null && !takeover.Armed && recording && live,
                "An obsolete phrase reached approval or execution / "+LabNotices());
            await InspectLab("New",""," subject");
        }

        internal async Task SteeringLab(Shot initial)
        {
            Require(SameFixture(initial) && prefs.Provider=="local" && mode=="background" &&
                job==null && decision==null && !recording,"Expected an idle, private Edge fixture.");
            string title=L("标题","Title"),notes=L("备注","Notes");
            string stale=L("在备注填入 Late","Fill Notes with Late");
            recording=live=true;
            Refresh();
            labTimer.Start();
            try {
                await SteeringOnset(1);
                SpeechReady(1,L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save"));
                await WaitLab();
                await CheckLabReview(title,"Old","","","");
                var old=decision;
                var token=job.Token;
                var once=SteeringApproval();
                var all=GroupButton();
                var save=new Step { Op="click",Id=One(reviewing,"button",L("保存","Save")).Id };
                Require(all!=null && LabNotices().Contains(Description(reviewing,save)),"Missing Old + Save plan.");

                // The async helper runs SpeechBegan synchronously up to its first
                // await. Replay both captured buttons before the UI can remove them.
                var onset=SteeringOnset(2);
                Require(token.IsCancellationRequested,"The old approval remained live while speech was being decoded.");
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                once.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!takeover.Armed && (!old.Task.IsCompleted || !await old.Task),
                    "A late approval rearmed the old plan.");
                await onset;
                await WaitLab(old);
                Require(decision==null && job==null,"The old review did not retire at onset.");
                await InspectLab("","","");

                SpeechReady(2,L("改成 New","Change to New"));
                await WaitLab();
                await CheckLabReview(title,"New","","","");
                var revised=decision;
                Require(revised!=old && GroupButton()==null,"Correction retained the old sequence.");
                once.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(decision==revised && !revised.Task.IsCompleted && !takeover.Armed,
                    "An old button affected the replacement review.");
                await Review("set",title,"New");
                await CheckSteeringIdle();
                elapsed=labTimer.ElapsedMilliseconds;
                var verified=previous;
                Require(verified!=null && verified.Text=="New","No verified edit context.");

                // An older response can arrive before or after the newest phrase
                // is rejected. Neither order may revive the older command.
                await SteeringOnset(3);
                await SteeringOnset(4);
                SpeechReady(3,stale);
                await CheckSteeringIdle();
                SpeechMissed(4);
                await CheckSteeringIdle();
                await SteeringOnset(5);
                await SteeringOnset(6);
                SpeechMissed(6);
                SpeechReady(5,stale);
                await CheckSteeringIdle();

                // Enter empties the prompt. The late speech must not cancel or
                // replace the typed review even though the input is now empty.
                await SteeringOnset(7);
                input.Text=L("在备注填入 Typed","Fill Notes with Typed");
                Submit(true);
                await WaitLab();
                await CheckLabReview(notes,"Typed","New",""," subject");
                var typed=decision;
                var typedToken=job.Token;
                Require(input.Text.Length==0,"Typed request was not submitted.");
                SpeechReady(7,stale);
                await InspectLab("New",""," subject");
                Require(decision==typed && !typed.Task.IsCompleted && !typedToken.IsCancellationRequested,
                    "A late transcript displaced the newer typed request.");
                await Review("set",notes,"Typed",true);
                await CheckSteeringIdle();

                // A rejection is terminal. It must not re-enable the old button.
                await SteeringOnset(8);
                SpeechReady(8,L("在备注填入 Draft","Fill Notes with Draft"));
                await WaitLab();
                await CheckLabReview(notes,"Draft","New",""," subject");
                var draft=decision;
                var approveDraft=SteeringApproval();
                await SteeringOnset(9);
                SpeechMissed(9);
                await WaitLab(draft);
                approveDraft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await CheckSteeringIdle();

                // An unresolved or rejected utterance stands between the
                // pronoun and the last verified edit. Do not choose a field.
                previous=verified;
                await SteeringOnset(10);
                input.Text=L("改成 Gold","Change to Gold");
                Submit(true);
                SpeechReady(10,stale);
                await CheckSteeringIdle();
                Require(previous==null && LabNotices().Contains(L("请指定要修改的字段","Name the field to change")),
                    "A typed correction crossed an unresolved utterance.");
                input.Clear();
                previous=verified;
                await SteeringOnset(11);
                SpeechMissed(11);
                Require(previous==null,"A missed phrase left an unrelated follow-up active.");

                // Simulate an old UIA call draining on a background thread.
                // A new draft typed during that wait must remain in the box.
                string prior=lastTyped;
                using(var delayed=new System.Threading.CancellationTokenSource()) {
                    job=delayed;
                    await SteeringOnset(12);
                    SpeechReady(12,stale);
                    Require(delayed.IsCancellationRequested && job==delayed,"Expected a draining canceled job.");
                    input.Text="Keep this draft";
                    job=null;
                    for(int i=0;i<80 && !status.Text.Contains(L("已保留新输入","Draft kept"));i++)
                        await Task.Delay(20);
                    Require(input.Text=="Keep this draft" && lastTyped==prior &&
                        status.Text.Contains(L("已保留新输入","Draft kept")),"The waiting voice request erased a newer draft.");
                    input.Clear();
                }
                await Task.Delay(5000);
                await CheckSteeringIdle();
                Require(approvals==1 && cancellations==1 && heardViews.Count==0,
                    "Unexpected approval count or leftover speech baseline.");
            } finally { Stop(); }
        }
    }
}
