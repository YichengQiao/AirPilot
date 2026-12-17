// Each case owns its noninteractive desktop, Edge profile and WPF note.
// UI selections use WPF routed events. No hotkeys, physical input or mic.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static async Task<Target> WaitForPractice(Process app)
        {
            for(int i=0;i<70;i++) {
                await Task.Delay(100);
                app.Refresh();
                if(app.HasExited)break;
                var handle=app.MainWindowHandle;
                if(handle==IntPtr.Zero)continue;
                FixtureDesktop.CheckWindow(handle,app.Id);
                var t=new Target { Handle=handle.ToInt64(),Pid=app.Id,Born=app.StartTime.ToUniversalTime().Ticks,
                    Name=app.ProcessName,Title=app.MainWindowTitle };
                if(t.Title=="AirPilot  /  "+L("练习便笺","Practice note") && Desktop.Current(t))return t;
            }
            throw new Exception("Isolated note did not start.");
        }

        static void FinishPractice(Process app)
        {
            if(app.HasExited)return;
            app.CloseMainWindow();
            if(!app.WaitForExit(4000)) {
                if(!app.HasExited)app.Kill();
                if(!app.WaitForExit(3000))throw new Exception("The practice note is still running.");
            }
        }

        async Task<Shot> InspectPractice(Target note,string title,string notes)
        {
            FixtureDesktop.CheckWindow(new IntPtr(note.Handle),note.Pid);
            var s=await Snapshot(note,false,CancellationToken.None,true);
            Require(s.Target.Handle==note.Handle && s.Target.Pid==note.Pid && s.Target.Born==note.Born &&
                One(s,"field",L("标题","Title")).Value==title && One(s,"field",L("备注","Notes")).Value==notes &&
                s.Nodes.Any(n=>n.Role=="text" && n.Name==(title=="" && notes==""?L("草稿","Draft"):L("正在编辑","Editing"))),
                "Unexpected practice contents or save.");
            return s;
        }

        static void SwitchClick(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        Button WindowRow(Target t)
        {
            return pop.Children.OfType<Button>().SingleOrDefault(b=>object.Equals(b.Tag,t.Handle));
        }

        async Task<Button> WaitForWindowRow(Target t)
        {
            await GuideWait(()=>picker && WindowRow(t)!=null,"Window choice missing / "+LabNotices(),7500);
            Require(!recording && !live && voice.CaptureReleased && job==null && decision==null && previous==null &&
                overlay==null && !takeover.Armed && !PendingSpeech && heardViews.Count==0 && !readingHint &&
                windowSwitch!=null && commandRoute==null && input.Text.Length==0,
                "Commands, capture, actions or references survived the switch.");
            return WindowRow(t);
        }

        async Task PickListeningTarget(Target t)
        {
            var b=await WaitForWindowRow(t);
            var route=windowSwitch.Route;
            int gen=voiceGeneration;
            SwitchClick(b);
            await GuideWait(()=>recording && live && !voice.CaptureReleased,"No fresh command capture / "+LabNotices());
            Require(target!=null && target.Pid==t.Pid && target.Born==t.Born && target.Handle==t.Handle &&
                target.Title==t.Title && !picker && windowSwitch==null && voiceGeneration>gen &&
                commandRoute==route && !PendingSpeech && !takeover.Armed && previous==null && overlay==null,
                "Switched to a different target, changed recognizer or retained authority.");
            gen=voiceGeneration;
            SwitchClick(b);
            Require(gen==voiceGeneration && !picker && recording,"A retired row restarted the microphone.");
        }

        static List<Target> SwitchWindows(params Target[] targets)
        {
            // Check the enumerating thread, including thread-pool callbacks.
            FixtureDesktop.CheckSwitchDesktop();
            var list=Desktop.Windows().Where(w=>targets.Any(t=>t.Handle==w.Handle &&
                t.Pid==w.Pid && t.Born==w.Born)).ToList();
            foreach(var w in list)FixtureDesktop.CheckWindow(new IntPtr(w.Handle),w.Pid);
            Require(list.Count==targets.Length,"Native enumeration missed an isolated window.");
            return list;
        }

        async Task WindowSwitchLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background" &&
                prefs.Provider=="local" && job==null && !recording,"Unexpected switch fixture.");
            var browser=target;
            Require(WindowLabel("A\u200bB")=="A B","Invisible word break in picker label.");
            if(id>=1312) { await SpokenWindowCopyLab(initial,id);return; }
            using(var app=FixtureDesktop.StartPractice(Ui.Chinese)) {
                try {
                    var practice=await WaitForPractice(app);
                    await InspectPractice(practice,"","");
                    availableWindows=()=>SwitchWindows(browser,practice);
                    if(id==1301) { await SpokenWindowSwitchLab(practice);return; }
                    prefs.PreferWindowsSpeech=false;
                    prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                    prefs.SpeechModel="whisper-1";
                    StartVoice(true,null);
                    await GuideWait(()=>voice.CommandSession() && !voice.CaptureReleased,"Missing silent command session.");
                    labTimer.Start();
                    await WindowSwitchControls(app,browser,practice,id);
                    elapsed=labTimer.ElapsedMilliseconds;
                    Stop();
                    await GuideWait(()=>voice.CaptureReleased && job==null,"The test recording did not stop.");
                    Require(!picker && windowSwitch==null && previous==null && !recording && !live &&
                        !takeover.Armed && decision==null && overlay==null,"A switch survived Stop.");
                    Select(browser);
                    await InspectLab("","","");
                    if(!app.HasExited)await InspectPractice(practice,id==1302?"New":"",id==1310?L("切换窗口","Switch windows"):"");
                } finally { Stop();FinishPractice(app); }
            }
        }

        async Task WindowSwitchControls(Process app,Target browser,Target practice,int id)
        {
            string change=L("切换窗口","Switch windows");
            if(id==1302) {
                input.Text=change;
                Submit(true);
                await WaitForWindowRow(practice);
                frame.UpdateLayout();
                Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"switch-"+L("zh","en")+".png"),1.5);
                await PickListeningTarget(practice);
                Require(!recent.Contains(change),"Switch became a replayable command.");
                input.Text=L("在标题填入 New","Fill Title with New");
                Submit(true);
                await WaitLab();
                Require(decision!=null && reviewing.Target.Pid==practice.Pid && proposal.Op=="set" &&
                    proposal.Text=="New" && Rules.Bound(reviewing,proposal).Name==L("标题","Title"),"Wrong new review.");
                firstReview=labTimer.ElapsedMilliseconds;
                await InspectPractice(practice,"","");
                SwitchClick(SteeringApproval());approvals++;
                await GuideWait(()=>job==null,"Practice edit did not finish.");
                await InspectPractice(practice,"New","");
                Require(previous!=null && previous.Text=="New","Missing previous edit.");
                SwitchClick(targetButton);
                await PickListeningTarget(browser);
                input.Text=L("改成 Late","Change to Late");Submit(true);
                await WaitLab();
                Require(decision==null && job==null && previous==null,"Old field carried to a different app.");
            } else if(id==1303) {
                input.Text=L("在标题填入 Old","Fill Title with Old");Submit(true);
                await WaitLab();
                await CheckLabReview(L("标题","Title"),"Old","","","");
                var review=decision;
                var old=SteeringApproval();
                SwitchClick(targetButton);
                await PickListeningTarget(practice);
                Require(review.Task.IsCompleted && !review.Task.Result,"Switch kept the old approval.");
                cancellations++;
                SwitchClick(old);
                Require(decision==null && previous==null && job==null,"Old approval restarted work.");
            } else if(id==1304) {
                SwitchClick(targetButton);
                var stale=await WaitForWindowRow(practice);
                var back=Elements(pop).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==L("返回","Back"));
                SwitchClick(back);SwitchClick(stale);
                Require(!picker && windowSwitch==null && target==browser && !recording,"Back resumed a command session.");
                StartVoice(true,null);
                await GuideWait(()=>voice.CommandSession() && !voice.CaptureReleased,"Manual restart failed.");
                SwitchClick(targetButton);
                await PickListeningTarget(browser);
            } else if(id==1305) {
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int entered=0,finished=0;
                availableWindows=()=>{
                    Interlocked.Increment(ref entered);
                    if(!release.Task.Wait(5000))throw new TimeoutException();
                    Interlocked.Increment(ref finished);
                    return new List<Target>{practice};
                };
                try {
                    SwitchClick(targetButton);
                    await GuideWait(()=>picker && Volatile.Read(ref entered)==1,"Enumeration did not start.");
                    Stop();
                    Popup("Separate picker");
                    var root=pop.Children[0];
                    release.TrySetResult(true);
                    await GuideWait(()=>Volatile.Read(ref finished)==1,"Enumeration did not return.");
                    await Task.Delay(200);
                    Require(!recording && picker && target==browser && pop.Children.Count==1 && pop.Children[0]==root,
                        "Late enumeration replaced a newer popup.");
                    HidePicker();
                } finally { release.TrySetResult(true); }
            } else if(id==1306) {
                input.Text="Unsent";SwitchClick(targetButton);
                Require(!picker && windowSwitch==null && recording && input.Text=="Unsent","Lost draft before switching.");
                input.Clear();SwitchClick(targetButton);
                var stale=await WaitForWindowRow(practice);
                input.Text="Keep this";SwitchClick(stale);
                Require(!picker && !recording && target==browser && input.Text=="Keep this","Lost a new draft.");
            } else if(id==1307) {
                SwitchClick(targetButton);
                var stale=await WaitForWindowRow(practice);
                FinishPractice(app);
                using(var other=FixtureDesktop.StartPractice(Ui.Chinese)) {
                    try {
                        var replacement=await WaitForPractice(other);
                        Require(replacement.Title==practice.Title && replacement.Born!=practice.Born,"Expected a new note.");
                        SwitchClick(stale);
                        Require(!picker && !recording && target==browser && windowSwitch==null,
                            "A replacement inherited the choice.");
                        await InspectPractice(replacement,"","");
                    } finally { FinishPractice(other); }
                }
            } else if(id==1308) {
                var changed=new Target { Handle=practice.Handle,Pid=practice.Pid,Born=practice.Born,
                    Name=practice.Name,Title=practice.Title+" (old)" };
                availableWindows=()=>new List<Target>{browser,changed,
                    new Target { Handle=1,Pid=1,Born=1,Name="unsafe",Title="Title\u202eSpoof" },
                    new Target { Handle=2,Pid=2,Born=2,Name="unsafe",Title=new string('a',511) }};
                SwitchClick(targetButton);
                var stale=await WaitForWindowRow(practice);
                Require(pop.Children.OfType<Button>().Count()==2 && WindowRow(browser)!=null &&
                    pop.Children.OfType<Button>().All(b=>AutomationProperties.GetName(b).IndexOfAny(
                        new[]{'\u200b','\u202e'})<0) &&
                    !Elements(pop).OfType<TextBlock>().Any(x=>x.Text.Contains("\u202e")),"Unsafe title displayed.");
                SwitchClick(stale);
                Require(!recording && !picker && target==browser,"Accepted changed caption.");
                changed.Title="Fake\nPID "+practice.Pid+"\u202eSpoof";
                string safe=WindowScope(changed);
                Require(!safe.Contains("Fake") && !safe.Contains("\u202e") && safe.Split('\n').Length==2 &&
                    safe.Contains("0x"+practice.Handle.ToString("X")),"Changed caption could spoof the approval.");
            } else if(id==1309) {
                foreach(var text in new[]{"Do not switch windows","Switch windows then click Save",
                    "Fill Notes with Switch windows","不要切换窗口","切换窗口然后点击保存","在标题填入切换窗口"})
                    Require(!SwitchRequest(text),"Matched a compound, negative or literal command.");
                SpeechBegan(1);
                await heardViews[1];
                Require(PendingSpeech && !picker,"Missing first phrase.");
                SwitchClick(targetButton);
                await PickListeningTarget(practice);
                SpeechReady(1,change);
                SpeechReady(1,L("在标题填入 Old","Fill Title with Old"));
                await Task.Delay(300);
                Require(target.Pid==practice.Pid && recording && !picker && job==null &&
                    decision==null && !PendingSpeech,"Late result crossed the switch.");
            } else if(id==1310) {
                SwitchClick(targetButton);
                await PickListeningTarget(practice);
                input.Text=L("听写到备注","Dictate into Notes");Submit(true);
                await WaitLab();feed.UpdateLayout();
                var allow=Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("允许听写一句","Dictate one phrase"));
                await GuideWait(()=>allow.IsEnabled && overlay!=null && overlay.Painted,"No dictation approval.");
                SwitchClick(allow);approvals++;
                await GuideWait(()=>dictation!=null && recording && takeover.Armed,"No practice dictation.",8000);
                SwitchClick(targetButton);
                Require(!picker && windowSwitch==null && dictation!=null && recording,"Redirected a dictation.");
                SpeechBegan(1);SpeechReady(1,change);
                await GuideWait(()=>job==null,"Literal dictation did not finish.",9000);
                Require(!picker && !recording && verifiedPhrase==change,"Switch phrase was not literal text.");
            } else if(id==1311) {
                using(var other=FixtureDesktop.StartPractice(Ui.Chinese)) {
                    try {
                        var second=await WaitForPractice(other);
                        Require(second.Title==practice.Title && second.Handle!=practice.Handle &&
                            second.Pid!=practice.Pid,"Expected two independent notes with identical captions.");
                        availableWindows=()=>SwitchWindows(browser,practice,second);
                        SwitchClick(targetButton);
                        var first=await WaitForWindowRow(practice);
                        var next=await WaitForWindowRow(second);
                        Require(first!=next && AutomationProperties.GetName(first).Contains(WindowId(practice)) &&
                            AutomationProperties.GetName(next).Contains(WindowId(second)),"Identical window labels.");
                        await PickListeningTarget(second);
                        SwitchClick(first);
                        input.Text=L("在标题填入 Blue","Fill Title with Blue");Submit(true);
                        await WaitLab();
                        firstReview=labTimer.ElapsedMilliseconds;
                        Require(LabNotices().Contains("PID "+second.Pid+" · 0x"+second.Handle.ToString("X")) &&
                            !LabNotices().Contains(WindowId(practice)),"Wrong or missing window identity at review.");
                        await ApprovePracticeTitle(second,"Blue");
                        await InspectPractice(practice,"","");
                        SwitchClick(targetButton);
                        await PickListeningTarget(browser);
                    } finally { FinishPractice(other); }
                }
            } else throw new Exception("Unexpected switch case.");
        }
    }
}
