// Private Edge form and real background UIA actions. Live listening and the
// onset in #1111 are simulated. No recognizer, hardware input or global hooks.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal async Task CountdownLab(Shot initial,int id)
        {
            Require((id==1110 || id==1111 || id==1112 || id==1115) && demo && Preferences.Isolated &&
                shortcuts==null && SameFixture(initial) && mode=="background" && prefs.Provider=="local" &&
                job==null && decision==null && !recording && !live,"Unexpected countdown fixture.");
            string title=L("标题","Title");
            var measureBefore=measureDisplay;
            long saveAt=-1;
            boundaryProbe=(run,after)=>{
                if(!after && run.Verified==1)Interlocked.Exchange(ref saveAt,labTimer.ElapsedMilliseconds);
            };
            recording=live=true;
            Refresh();
            labTimer.Start();
            try {
                input.Text=L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save");
                Submit(true);
                await WaitLab();
                await CheckLabReview(title,"Old","","","");
                var page=reviewing;
                var field=One(page,"field",title);
                var button=One(page,"button",L("保存","Save"));
                var save=new Step { Op="click",Id=button.Id };
                var once=SteeringApproval();
                var all=GroupButton();
                Require(all!=null && all.IsEnabled && Rules.Bound(page,proposal)==field &&
                    LabNotices().Contains("1    "+Description(page,proposal)+"\n2    "+Description(page,save)),
                    "Expected a single review for the title edit followed by Save.");
                var accepted=decision;
                var token=job.Token;
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                approvals++;
                var progress=sequenceProgress;
                await GuideWait(()=>job==null || (overlay!=null && overlay.CountingDown &&
                    overlay.Painted && overlay.PaintedSeconds==3),"No initial countdown frame.",10000);
                var layer=overlay;
                Require(job!=null && job.Token==token && decision==null && accepted.Task.IsCompleted &&
                    accepted.Task.Result && progress!=null && layer!=null && layer.StillPointsTo(page) &&
                    !layer.ShowActivated && !layer.IsHitTestVisible && previous!=null &&
                    previous.RuntimeKey==field.RuntimeKey && previous.Text=="Old","Missing verified first edit.");
                var hwnd=new WindowInteropHelper(layer).Handle;
                firstVerifiedMark=labTimer.ElapsedMilliseconds;
                // CheckHighlight inspects the drawn geometry in physical pixels.
                // Also check the actual HWND bounds, display and WPF DPI each time.
                measureDisplay=true;
                int last=(id==1110 || id==1111)?1:3;
                for(int seconds=3;seconds>=last;seconds--) {
                    await GuideWait(()=>job==null || overlay!=layer || (layer.Painted && layer.PaintedSeconds==seconds),
                        "Missed countdown frame "+seconds);
                    Require(overlay==layer && layer.CountingDown && layer.InPlace && layer.Painted &&
                        layer.PaintedSeconds==seconds && hwnd!=IntPtr.Zero && new WindowInteropHelper(layer).Handle==hwnd &&
                        status.Text.StartsWith("2 / 2") && status.Text.Contains(L("开口可停","Speak to stop")),
                        "Countdown layer, timer or panel progress changed unexpectedly.");
                    await CheckHighlight(page,button);
                    Require(overlay==layer && layer.CountingDown && layer.PaintedSeconds==seconds &&
                        takeover.Armed && !token.IsCancellationRequested && sequenceProgress==progress &&
                        progress.Verified==1 && !progress.Uncertain,"Save dispatch started before the marker was verified.");
                    Console.WriteLine("Painted {0} at {1} ms on the original Save marker",seconds,labTimer.ElapsedMilliseconds);
                }
                measureDisplay=measureBefore;

                if(id==1111) {
                    var cancel=RevokeForSpeech(1);
                    Require(cancel!=null && !takeover.Armed,"Speech failed to detach the group at one second.");
                    cancel();
                    await SteeringOnset(1);
                    Require(token.IsCancellationRequested && spokenTurn!=null && spokenTurn.RevisingWrite,
                        "Speech did not retain the verified edit.");
                } else if(id==1112) {
                    // Do not call Stop, Unmark or CancelTask on behalf of the panel.
                    layer.Close();
                    Require(token.IsCancellationRequested && !takeover.Armed,"Closing the marker did not revoke the run.");
                } else if(id==1115) {
                    var current=await InspectLab("Old",""," subject");
                    Require(overlay==layer && layer.CountingDown && !progress.Uncertain,
                        "The edit missed the live countdown.");
                    await RevisionFixtureEdit(current,"External");
                    Require(!progress.Uncertain,"Save was dispatched despite the external edit.");
                }
                await WaitLab();
                feed.UpdateLayout();
                Require(job==null && decision==null && overlay==null && !takeover.Armed && sequenceProgress==null &&
                    progress.Verified==1 && progress.Uncertain==(id==1110) &&
                    LabNotices().Contains(progress.Summary(Ui.Chinese)),"Wrong dispatch state / "+LabNotices());
                string expected="Old",log=" subject";
                if(id==1110) {
                    long delay=Interlocked.Read(ref saveAt)-firstVerifiedMark.Value;
                    Console.WriteLine("First observed label to Save dispatch {0} ms",delay);
                    // The panel is polled every 25 ms. Allow scheduling jitter.
                    Require(delay>=2900,"The click ran before the three-second countdown.");
                    Require(!token.IsCancellationRequested &&
                        progress.Summary(Ui.Chinese).Contains(L("第 2 步已发出","Step 2 was sent.")),
                        "Invoke must remain sent and unverified.");
                    log+=" save";
                    await Task.Delay(300); // Allow the browser to deliver the asynchronous Invoke.
                } else if(id==1111) {
                    await InspectLab("Old",""," subject");
                    SpeechReady(1,L("改成 New","Change to New"));
                    await WaitLab();
                    await CheckLabReview(title,"New","Old",""," subject");
                    feed.UpdateLayout();
                    var fresh=decision;
                    Require(fresh!=accepted && proposalAnchor!=null && GroupButton()==null &&
                        One(reviewing,"field",title).RuntimeKey==field.RuntimeKey,"Expected a new title-only review.");
                    once.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(decision==fresh && !fresh.Task.IsCompleted && !takeover.Armed,"Old approval was reused.");
                    await Review("set",title,"New");
                    Require(previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text=="New",
                        "The replacement edit was not verified.");
                    expected="New";
                    log+=" subject";
                } else if(id==1115) {
                    Require(LabNotices().Contains(L("窗口或控件已变化","Target changed.")),
                        "No notice that the approved form had changed.");
                    expected="External";
                    log+=" subject";
                }
                await InspectLab(expected,"",log);
                Require((Interlocked.Read(ref saveAt)>=0)==(id==1110),"Unexpected Save dispatch boundary.");
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(5000);
                await InspectLab(expected,"",log);
                Require(approvals==(id==1111?2:1) && cancellations==0 && job==null && decision==null &&
                    !takeover.Armed && overlay==null && progress.Verified==1 && progress.Uncertain==(id==1110) &&
                    recording && live && heardViews.Count==0,"Unexpected late action, approval or session change.");
            } finally {
                boundaryProbe=null;
                measureDisplay=measureBefore;
                Stop();
            }
        }
    }
}
