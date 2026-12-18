// WindowSwitchLab owns the private desktop, note process and silent capture.
// Only local WPF commands and the final independently reviewed edit may act.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task GuardPairedCommand(Process app,Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            CheckPairIdle(practice,route,gen);
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string title=L("切回上一个窗口，然后在标题填入 K7","Switch back to the previous window and fill Title with K7");
            if(id==1567) {
                TypeListeningCommand(fill);
                var button=await PairedNoteReview(browser,"Red",null);
                var old=decision;
                var token=job.Token;
                var unpair=Elements(feed).OfType<Button>().Single(b=>L("解除配对","Unpair windows").Equals(b.Content));
                unpair.BringIntoView();
                await Task.Delay(150);
                CheckListeningButton(unpair);
                SwitchClick(unpair);
                SwitchClick(button);
                await WaitLab(old);
                Require(token.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result,
                    "Unpair did not revoke the active write.");
                cancellations++;
                CheckPairIdle(browser,route,gen,false);
                TypeListeningCommand(fill);
                CheckPairIdle(browser,route,gen,false);
                return;
            }
            if(id>=1569)await TypePairReturn(browser,route,gen);
            if(id==1571 || id==1572) {
                TypeListeningCommand(title);
                await WaitLab();
                Require(SameWindowChoice(target,practice) && decision!=null && proposal.Text=="K7",
                    "Missing practice approval for write-time guard.");
                await GuideWait(()=>SteeringApproval().IsEnabled,"Practice approval stayed disabled.");
                await GuardPairedWrite(app,practice,id);
                return;
            }
            if(id==1570) {
                TypeListeningCommand(title);
                await WaitLab();
                Require(SameWindowChoice(target,practice) && decision!=null,"Missing reverse review.");
                await GuideWait(()=>SteeringApproval().IsEnabled,"Reverse approval stayed disabled.");
                await ApprovePracticeTitle(practice,"K7");
                Require(voiceGeneration==gen && commandRoute==route && windowPair.There.Handle==browser.Handle &&
                    !recent.Contains(title) && !takeover.Armed,"Wrong session after reverse write.");
                return;
            }
            // Block only the first real UIA walk in the destination. If
            // callback delivery is delayed, the audio thread still wins.
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            var post=voice.Post;
            var dest=id==1569?practice:browser;
            int version=voice.OnsetVersion,reads=0;
            try {
                Desktop.CopyLabRead=t=>{
                    if(!SameWindowChoice(t,dest) || Dispatcher.CheckAccess() || Interlocked.Increment(ref reads)!=1 ||
                        !entered.TrySetResult(true) || !release.Task.Wait(5000))
                        throw new Exception("Unexpected destination read.");
                };
                TypeListeningCommand(id==1569?title:fill);
                await GuideWait(()=>entered.Task.IsCompleted,"Missing fresh destination read.");
                Require(SameWindowChoice(target,dest) && job!=null && decision==null && overlay==null,
                    "An approval or marker arrived before the destination read.");
                if(id==1566) {
                    input.Text="draft";
                    input.Clear();
                } else if(id==1568) {
                    voice.Post=action=>{ if(!queued.TrySetResult(action))post(action); };
                    labSpeech.KeepAlive=false;
                    labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                    await GuideWait(()=>queued.Task.IsCompleted,"Missing newer onset.",2500);
                    Require(voice.OnsetVersion==version+1 && voice.CommandSession(1) && !PendingSpeech,
                        "The dispatcher received the interruption too early.");
                } else if(id==1569)FixtureDesktop.ChangePracticeCaption(app,practice);
                else throw new Exception("Unknown paired interruption.");
                release.TrySetResult(true);
                await WaitLab();
                Require(Volatile.Read(ref reads)==1 && job==null && decision==null && overlay==null &&
                    proposal==null && !takeover.Armed && previous==null && voiceGeneration==gen &&
                    commandRoute==route && input.Text.Length==0,"A delayed destination read revived a stale edit.");
                if(id==1568) {
                    Desktop.CopyLabRead=null;
                    voice.Post=post;
                    post(queued.Task.Result);
                    await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"Newer onset was discarded.");
                    var view=await heardViews[1];
                    Require(view!=null && view.SameWindow(await InspectLab("","","")),"Newer onset went to the old window.");
                    SpeechMissed(1);
                    await GuideWait(()=>!PendingSpeech && speechRead==null,"The newer phrase did not retire.");
                }
                if(id!=1569)CheckPairIdle(browser,route,gen);
                else Require(windowPair==null,"The caption changed during the read but the pair was retained.");
            } finally {
                release.TrySetResult(true);
                Desktop.CopyLabRead=null;
                voice.Post=post;
            }
        }

        async Task GuardPairedWrite(Process app,Target practice,int id)
        {
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var card=decision;
            int reads=0;
            try {
                Desktop.CopyLabRead=t=>{
                    int count=Interlocked.Increment(ref reads);
                    if(id==1571 && count==2 && SameWindowChoice(t,practice) && !Dispatcher.CheckAccess()) {
                        entered.TrySetResult(true);
                        if(!release.Task.Wait(4000))throw new Exception("Stalled final worker read.");
                    }
                };
                if(id==1572)FixtureDesktop.ChangePracticeCaption(app,practice);
                SwitchClick(SteeringApproval());approvals++;
                if(id==1571) {
                    await GuideWait(()=>entered.Task.IsCompleted,"No native worker check after confirmation.");
                    input.Text="draft";
                    input.Clear();
                    release.TrySetResult(true);
                }
                await WaitLab(card);
                Require(card.Task.IsCompleted && card.Task.Result && previous==null && !takeover.Armed &&
                    job==null && decision==null && Volatile.Read(ref reads)==(id==1571?2:0) &&
                    (windowPair!=null)==(id==1571),"Stale edit accepted or renamed destination was read.");
            } finally {
                release.TrySetResult(true);
                Desktop.CopyLabRead=null;
            }
        }

        async Task<Button> PairedNoteReview(Target browser,string value,TaskCompletionSource<bool> old)
        {
            await GuideWait(()=>SameWindowChoice(target,browser) && decision!=null && decision!=old,
                "The paired Notes edit never reached a new approval.",8500);
            var fresh=decision;
            var button=SteeringApproval();
            await CheckLabReview(L("备注","Notes"),value,"","","");
            await GuideWait(()=>button.IsEnabled && overlay!=null && overlay.Painted,
                "The paired approval or target did not become ready.");
            CheckListeningButton(button);
            Require(decision==fresh && !fresh.Task.IsCompleted && SameWindowChoice(reviewing.Target,browser) &&
                LabNotices().Contains(WindowId(browser)) && LabNotices().Contains(Description(reviewing,proposal)) &&
                GroupButton()==null && previous==null && !takeover.Armed && approvals==0,
                "A paired edit inherited authority or omitted its destination and value.");
            return button;
        }

        async Task TypedPairedCommand(Process app,Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            Require(id>=1559 && id<=1565 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && labSpeech!=null && labSpeech.KeepAlive && !app.HasExited && app.Id==practice.Pid &&
                prefs.Provider=="local" && Desktop.CopyLabRead==null && approvals==0 && cancellations==0,
                "Expected a new isolated paired command fixture.");
            CheckPairIdle(practice,route,gen);
            Require(SameWindowChoice(windowPair.Here,practice) && SameWindowChoice(windowPair.There,browser),
                "The pair was not established from the expected windows.");
            int onset=voice.OnsetVersion;
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string command=id==1564?L("切回上一个窗口，然后高亮备注","Switch back to the previous window and highlight Notes"):
                id==1561?L("切回上一个窗口，然后在编号填入 Red","Switch back to the previous window and fill Serial with Red"):fill;
            string expected="";
            if(id==1562 || id==1563) {
                if(id==1562) {
                    await TypePairReturn(browser,route,gen);
                    FixtureDesktop.ChangePracticeCaption(app,practice);
                }
                int reads=0;
                Desktop.CopyLabRead=t=>Interlocked.Increment(ref reads);
                try {
                    if(id==1562) {
                        TypeListeningCommand(fill);
                        await GuideWait(()=>windowPair==null,"A renamed window kept the paired action alive.");
                        CheckPairIdle(browser,route,gen,false);
                    } else {
                        var pair=windowPair;
                        foreach(string invalid in new[]{
                            L("不要切回上一个窗口，然后在备注填入 Red","Do not switch back to the previous window and fill Notes with Red"),
                            L("切回上一个窗口，然后点击保存","Switch back to the previous window and click Save"),
                            L("切回上一个窗口，然后在备注填入 Red，再点击保存",
                                "Switch back to the previous window and fill Notes with Red, then click Save")}) {
                            TypeListeningCommand(invalid);
                            await Task.Delay(150);
                            CheckPairIdle(practice,route,gen);
                            Require(windowPair==pair && !recent.Contains(invalid),"An ambiguous command navigated or entered history.");
                        }
                    }
                    await Task.Delay(250);
                    Require(Volatile.Read(ref reads)==0,"A rejected return inspected a window.");
                } finally { Desktop.CopyLabRead=null; }
            } else if(id==1559 || id==1565) {
                Button stale;
                if(id==1559) {
                    TypeListeningCommand(L("在标题填入 Old","Fill Title with Old"));
                    await WaitLab();
                    Require(decision!=null && job!=null && SameWindowChoice(reviewing.Target,practice) &&
                        proposal.Op=="set" && proposal.Text=="Old" && Rules.Bound(reviewing,proposal).Name==L("标题","Title"),
                        "No prior practice edit to supersede.");
                    stale=SteeringApproval();
                    await GuideWait(()=>stale.IsEnabled,"The old approval never became actionable.");
                } else {
                    TypeListeningCommand(fill);
                    stale=await PairedNoteReview(browser,"Red",null);
                }
                await InspectPractice(practice,"","");
                var old=decision;
                var lease=job.Token;
                expected=id==1559?"Red":"Blue";
                TypeListeningCommand(id==1559?fill:L("改成 Blue","Change to Blue"));
                Require(lease.IsCancellationRequested && old.Task.IsCompleted && !old.Task.Result,
                    "The old edit remained actionable after the replacement request.");
                cancellations++;
                SwitchClick(stale);
                var allow=await PairedNoteReview(browser,expected,old);
                var fresh=decision;
                SwitchClick(stale);
                Require(stale!=allow && decision==fresh && !fresh.Task.IsCompleted && !takeover.Armed,
                    "A retired confirmation approved the new request.");
                await InspectPractice(practice,"","");
                await CheckLabReview(L("备注","Notes"),expected,"","","");
                await AcceptNote(allow,expected);
            } else {
                if(id==1560)SelectMode("preview");
                TypeListeningCommand(command);
                await GuideWait(()=>SameWindowChoice(target,browser) && job==null && decision==null &&
                    (id==1561?LabNotices().Contains(L("没有找到唯一","No unique")):overlay!=null && overlay.Painted),
                    "No paired preview, named guide or missing-field refusal.",8500);
                var scene=await InspectLab("","","");
                var notes=One(scene,"field",L("备注","Notes"));
                if(id==1560) {
                    Require(mode=="preview" && LabNotices().Contains(L("仅预览 · 未写入","Preview only · no input")) &&
                        LabNotices().Contains("Red") && overlay!=null && !overlay.IsHitTestVisible && !overlay.ShowActivated,
                        "Paired preview lost the expected action, value or passive marker.");
                    await CheckHighlight(scene,notes);
                    SelectMode("background");
                } else if(id==1564) {
                    await VerifyGuide(scene,notes);
                    Unmark();
                }
                CheckPairIdle(browser,route,gen);
            }
            var here=id==1563?practice:browser;
            Require(SameWindowChoice(target,here) && (id==1562?windowPair==null:
                windowPair!=null && SameWindowChoice(windowPair.Here,here) &&
                SameWindowChoice(windowPair.There,id==1563?browser:practice)) &&
                recording && live && voice.CommandSession() && !voice.CaptureReleased && commandRoute==route &&
                voiceGeneration==gen && voice.OnsetVersion==onset && !picker && !takeover.Armed && !PendingSpeech &&
                job==null && decision==null && !recent.Contains(command) && !app.HasExited,
                "A paired command changed the session, replay state or destination.");
            if(id!=1562)await InspectPractice(practice,"","");
            if(id!=1563)await InspectLab("",expected,expected==""?"":" notes");
        }
    }
}
