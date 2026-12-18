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
using DrawingRect=System.Drawing.Rectangle;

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

        // The second utterance revises a marked Edge field. Arrange only
        // this lab's own note before pairing, never during a spoken request.
        async Task PlaceOfflinePairNote(Shot initial,Process app,Target note)
        {
            FixtureDesktop.CheckSwitchDesktop();
            Require(offlineCase==3573 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                !recording && job==null && !labTimer.IsRunning && SameFixture(initial) && Desktop.Current(initial.Target),
                "Expected the untouched offline pair fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(initial.Target.Handle),initial.Target.Pid);
            var hwnd=new IntPtr(note.Handle);
            Func<DrawingRect> bounds=()=>{
                app.Refresh();
                Require(!app.HasExited && app.Id==note.Pid && app.StartTime.ToUniversalTime().Ticks==note.Born &&
                    app.MainWindowHandle==hwnd && app.MainWindowTitle==note.Title &&
                    app.MainModule.FileName==typeof(BrowserLab).Assembly.Location,"Unverified private practice process.");
                FixtureDesktop.CheckWindow(hwnd,app.Id);
                int x,y,w,h;
                Require(Desktop.Bounds(note,out x,out y,out w,out h),"Missing private note bounds.");
                return new DrawingRect(x,y,w,h);
            };
            var field=One(initial,"field",L("备注","Notes"));
            var box=new DrawingRect(initial.Left+field.X,initial.Top+field.Y,field.W,field.H);
            var work=System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            var before=bounds();
            var next=Beside(work,before,box,(int)Math.Ceiling(12*LabWindowDpi(hwnd)/96.0));
            Require(!next.IntersectsWith(box),"No room beside the paired Notes field.");
            if(next!=before) {
                // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
                Require(bounds()==before && PlaceGuideLab(hwnd,IntPtr.Zero,next.X,next.Y,0,0,0x15),
                    "Could not position the isolated practice note.");
            }
            var page=InspectSnapshot(await WaitForFixture(target),"","","");
            var current=One(page,"field",field.Name);
            var actual=bounds();
            Require(!actual.IntersectsWith(box) && (next==before || work.Contains(actual)) &&
                page.Left==initial.Left && page.Top==initial.Top &&
                page.Surface==initial.Surface && SameLabNode(field,current) && Desktop.CompleteControlTree(page) &&
                await Task.Run(()=>Desktop.GuideVisible(page,current.Id,CancellationToken.None)),
                "The paired Notes field is not visible or has changed before listening.");
            Console.WriteLine("Offline paired layout moved={0} notes_visible=True",next!=before);
        }

        async Task WindowSwitchLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background" &&
                prefs.Provider=="local" && job==null && !recording,"Unexpected switch fixture.");
            var browser=target;
            Require(WindowLabel("A\u200bB")=="A B","Invisible word break in picker label.");
            if((id>=1312 && id<=1332) || id==1912) { await SpokenWindowCopyLab(initial,id);return; }
            using(var app=FixtureDesktop.StartPractice(Ui.Chinese,id>=1334)) {
                try {
                    var practice=await WaitForPractice(app);
                    await InspectPractice(practice,"","");
                    if(id==1573 && offlineCase==3573)await PlaceOfflinePairNote(initial,app,practice);
                    if(id==1345) {
                        using(var other=FixtureDesktop.StartPractice(Ui.Chinese,true)) {
                            try {
                                var origin=await WaitForPractice(other);
                                Require(origin.Title==practice.Title && origin.Pid!=practice.Pid &&
                                    origin.Handle!=practice.Handle && origin.Born!=practice.Born,
                                    "Expected independent identical-caption windows.");
                                Select(origin);
                                await WindowPairLab(app,origin,practice,id);
                                CheckCopyExit(other,CopyPractice.Draft);
                            } finally { FinishPractice(other); }
                        }
                        Select(browser);
                        await InspectLab("","","");
                        return;
                    }
                    if(id>=1333) { await WindowPairLab(app,browser,practice,id);return; }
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

        static string ReturnCommand { get { return L("切回上一个窗口","Switch back to the previous window"); } }

        void CheckPairIdle(Target expected,VoiceRoute route,int generation,bool paired=true,string draft="")
        {
            if(OfflineActionLab)CheckOfflineCommandWorker(true);
            Require(target!=null && target.Handle==expected.Handle && target.Pid==expected.Pid && target.Born==expected.Born &&
                target.Title==expected.Title && target.Name==expected.Name && targetName.Text==WindowTitle(expected) &&
                AutomationProperties.GetHelpText(targetButton)==WindowScope(expected) && !picker && windowSwitch==null &&
                (windowPair!=null)==paired && recording && live && voice.CommandSession() && !voice.CaptureReleased &&
                voiceGeneration==generation && commandRoute==route && mode=="background",
                "Unexpected pair, window, caption or recording restart / "+LabNotices());
            Require(input.Text==draft && previous==null && !PendingSpeech && heardViews.Count==0 && spokenTurn==null &&
                job==null && decision==null && reviewing==null && proposal==null && proposalAnchor==null && !takeover.Armed &&
                choicesPending==null && tracking==null && overlay==null && fieldHint==null && trail==null &&
                watchingPicture==null && !recent.Contains(ReturnCommand),
                "A draft, approval, old reference, marker or return command crossed windows.");
        }

        async Task AwaitPairReturn(Target destination,VoiceRoute route,int generation)
        {
            await GuideWait(()=>target.Handle==destination.Handle && job==null && decision==null && !PendingSpeech,
                "No direct return to the paired window.",6500);
            CheckPairIdle(destination,route,generation);
        }

        async Task TypePairReturn(Target destination,VoiceRoute route,int generation)
        {
            Require(target.Handle!=destination.Handle && windowPair!=null,"Missing the other window.");
            input.Text=ReturnCommand;
            Submit(true);
            await AwaitPairReturn(destination,route,generation);
        }

        async Task WindowPairLab(Process app,Target browser,Target practice,int id)
        {
            FixtureDesktop.CheckSwitchDesktop();
            Require(FixtureDesktop.PrivateWorker && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                windowPair==null && Desktop.CopyLabRead==null && prefs.SpeechKey=="" && !prefs.Speak &&
                voice.CaptureReleased && !live && !picker && commandRoute==null,"Unexpected paired-window fixture.");
            bool spokenChange=id==1807 || id==1808;
            bool pairedCopy=FixtureDesktop.IsPairedCopyCase(id);
            bool spokenPair=id==1333 || id==1573 || spokenChange || id==1901 || id==1908 ||
                (id==1909 && OfflineActionLab);
            var worker=offlineVoice;
            if(OfflineActionLab) {
                Require(spokenPair && FixtureDesktop.ActionFixture(offlineCase)==id && !prefs.Bilingual,
                    "Expected an isolated offline pair command.");
                CheckOfflineCommandWorker(false);
            } else {
                if(!spokenPair) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
                Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(Ui.Chinese?"zh-CN":"en-US") &&
                    prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                    prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1"),"Unexpected paired-window audio route.");
            }
            var available=availableWindows;
            int enumerations=0,stops=0;
            Action stopped=()=>stops++;
            voice.Stopped+=stopped;
            availableWindows=()=>{
                if(Interlocked.Increment(ref enumerations)!=1)throw new InvalidOperationException("Re-enumerated the pair.");
                return SwitchWindows(browser,practice);
            };
            try {
                await OpenLabSpeech();
                if(OfflineActionLab)CheckOfflineCommandWorker(true);
                var route=commandRoute;
                int gen=voiceGeneration;
                labTimer.Start();
                SwitchClick(targetButton);
                var row=await WaitForWindowRow(practice);
                await GuideWait(()=>stops==1,"The picker did not stop the original capture.");
                if(OfflineActionLab) {
                    CheckOfflineCommandWorker(false);
                    Require(windowSwitch.Route==route && offlineVoice==worker,"Picker replaced the offline route.");
                }
                pop.UpdateLayout();
                var option=Elements(pop).OfType<CheckBox>().Single(b=>b.Name=="AllowWindowReturn");
                Require(option.IsVisible && option.IsEnabled && option.IsChecked==false && windowPair==null &&
                    AutomationProperties.GetName(option).Contains(ReturnCommand) &&
                    Elements(pop).OfType<TextBlock>().Any(t=>t.Text.Contains(WindowScope(browser))) &&
                    WindowRow(browser)!=null && row.IsEnabled && AutomationProperties.GetName(row).Contains(WindowId(practice)),
                    "Missing opt-in or incorrect window choice.");
                if(id!=1335) {
                    option.IsChecked=true;
                    option.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    Require(option.IsChecked==true && picker && windowPair==null && windowSwitch!=null &&
                        target==browser && voice.CaptureReleased && !recording && !live && decision==null,
                        "Pairing alone chose a target or reopened audio.");
                }
                await PickListeningTarget(practice);
                Require(voiceGeneration==gen+2 && route!=null && stops==1,"Unexpected capture count at selection.");
                if(OfflineActionLab)Require(offlineVoice==worker,"Pairing replaced the offline worker.");
                gen=voiceGeneration;
                CheckPairIdle(practice,route,gen,id!=1335);
                if(id==1333)await SpokenPairReturn(browser,practice,route,gen);
                else if(id==1557 || id==1558)await SpokenPairedCommand(browser,practice,route,gen,id);
                else if(id>=1573 && id<=1575)await PairedPreviewCommand(browser,practice,route,gen,id);
                else if(id==1576 || id==1577)await PairedBackgroundRevision(browser,practice,route,gen,id);
                else if(id==1580)await PairedTranscriptEdit(browser,practice,route,gen);
                else if(id>=1586 && id<=1589)await PairedFieldChangeLab(browser,practice,route,gen,id);
                else if(spokenChange)await PairedSpokenChangeLab(browser,practice,route,gen,id);
                else if(id>=1821 && id<=1825)await PairedPageLab(browser,practice,route,gen,id);
                else if(pairedCopy)await PairedCopyLab(app,browser,practice,route,gen,id);
                else if(id>=1566)await GuardPairedCommand(app,browser,practice,route,gen,id);
                else if(id>=1559)await TypedPairedCommand(app,browser,practice,route,gen,id);
                else await PairReturnControls(app,browser,practice,route,gen,id,()=>stops);
                await Task.Delay(350);
                elapsed=labTimer.ElapsedMilliseconds;
                if(OfflineActionLab) {
                    CheckOfflineCommandWorker(true);
                    Require(offlineVoice==worker && voiceGeneration==gen && commandRoute==route,
                        "Paired speech changed the worker or reopened capture.");
                }
                Require(Volatile.Read(ref enumerations)==1 && stops==(id==1336?2:1) && recording && live &&
                    voice.CommandSession() && !voice.CaptureReleased && !picker && windowSwitch==null && job==null &&
                    decision==null && !takeover.Armed && approvals==(id==1333?2:
                        id==1341 || id==1557 || id==1558 || id==1559 || id==1565 || (id>=1570 && id<=1574) ||
                        id==1576 || id==1586 || id==1587 || spokenChange || id==1825 ||
                        id==1901 || id==1904 || id==1906 || id==1907 || id==1908 || id==1909 || id==1910?1:0) &&
                    cancellations==(id==1341 || id==1343 || id==1558 || id==1559 || id==1565 || id==1567 ||
                        id==1573 || id==1576 || id==1577 || (id>=1587 && id<=1589) || id==1808 ||
                        id==1901 || id==1902 || id==1906 || id==1908 || id==1909 || id==1911?1:0),
                    "Unexpected restart, approval, enumeration or late action.");
                Console.WriteLine("Window pair case={0} lang={1} enumerations={2} stops={3} approvals={4} canceled={5}",
                    id,L("zh","en"),enumerations,stops,approvals,cancellations);
                if(id==1580)CheckPairIdle(practice,route,gen,false);
                Stop();
                await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession() && job==null,"Capture not released.");
                if(OfflineActionLab) {
                    CheckOfflineCommandWorker(false);
                    Require(offlineVoice==worker,"Stop changed the enabled offline worker.");
                }
                Require(windowPair==null && !recording && !live && previous==null && !PendingSpeech &&
                    heardViews.Count==0 && commandRoute==null,"Stop retained the paired windows or prior speech.");
                if(id==1580 || (id>=1586 && id<=1589) || spokenChange || (id>=1821 && !pairedCopy))
                    await InspectPractice(practice,"","");
                Select(browser);
                string notes=id==1333 || id==1558 || id==1559 || id==1574?"Red":
                    id==1341?"New":id==1557?"Orchid":id==1565 || id==1825?"Blue":id==1573 || id==1576?"Gold":"";
                if(id==1345)await InspectPractice(browser,"","");
                else if(id==1907)await InspectLab("",""," timer");
                else if(id==1586 || id==1587 || spokenChange)await InspectLab("Red",""," subject");
                else await InspectLab("",notes,notes==""?"":" notes");
                if(id==1333)await InspectPractice(practice,"Blue","");
                else if(id!=1337 && id!=1903)CheckCopyExit(app,id==1910?CopyPractice.Copied:id==1570 || id==1901 || id==1906 ||
                    id==1908 || id==1909?CopyPractice.TitleCopy:CopyPractice.Draft);
            } finally {
                voice.Stopped-=stopped;
                availableWindows=available;
                Desktop.CopyLabRead=null;
                Stop();
                labSpeech.KeepAlive=true;
            }
        }

        async Task PairReturnControls(Process app,Target browser,Target practice,VoiceRoute route,int gen,int id,Func<int> stops)
        {
            if(id==1334) {
                await TypePairReturn(browser,route,gen);
                await TypePairReturn(practice,route,gen);
            } else if(id==1335 || id==1336) {
                if(id==1336) {
                    Stop();
                    await GuideWait(()=>stops()==2 && voice.CaptureReleased && !voice.CommandSession(),"Stop did not release the pair.");
                    Require(windowPair==null && !recording && !live,"Stop retained the previous pair.");
                    await OpenLabSpeech();
                    Require(voiceGeneration==gen+2 && commandRoute!=null && windowPair==null,
                        "A new command session inherited the previous pair.");
                    route=commandRoute;gen=voiceGeneration;
                }
                input.Text=ReturnCommand;Submit(true);
                string hint=L("请先配对两个窗口","Pair two windows first");
                await GuideWait(()=>status.Text.Contains(hint) || LabNotices().Contains(hint),"No unpaired return hint.");
                CheckPairIdle(practice,route,gen,false);
            } else if(id==1337 || id==1342) {
                await TypePairReturn(browser,route,gen);
                Process replacement=null;
                try {
                    if(id==1337) {
                        CheckCopyExit(app,CopyPractice.Draft);
                        replacement=FixtureDesktop.StartPractice(Ui.Chinese,true);
                        var other=await WaitForPractice(replacement);
                        Require(other.Title==practice.Title && other.Pid!=practice.Pid && other.Born!=practice.Born,
                            "Expected a new process with the same caption.");
                    } else FixtureDesktop.ChangePracticeCaption(app,practice);
                    int reads=0;
                    Desktop.CopyLabRead=t=>Interlocked.Increment(ref reads);
                    input.Text=ReturnCommand;Submit(true);
                    await GuideWait(()=>windowPair==null,"Stale pair not forgotten.");
                    await Task.Delay(350);
                    CheckPairIdle(browser,route,gen,false);
                    Require(Volatile.Read(ref reads)==0,"A changed or replacement window was inspected.");
                    if(replacement!=null)CheckCopyExit(replacement,CopyPractice.Draft);
                } finally {
                    Desktop.CopyLabRead=null;
                    if(replacement!=null)using(replacement)FinishPractice(replacement);
                }
            } else if(id==1338 || id==1339) {
                // Two voiced frames create an actual onset and an eligible
                // phrase ID. No quiet tail is sent to start a decoder.
                int version=voice.OnsetVersion;
                labSpeech.KeepAlive=false;
                labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"No controlled onset.");
                Require(await heardViews[1]!=null && voice.CommandSession(1) && voice.OnsetVersion==version+1,
                    "Late callback did not belong to an eligible command phrase.");
                if(id==1338) {
                    await TypePairReturn(browser,route,gen);
                    Require(!voice.CommandSession(1),"The original onset remained eligible after a typed return.");
                    SpeechReady(1,ReturnCommand);
                    SpeechReady(1,L("在标题填入 Late","Fill Title with Late"));
                    await Task.Delay(350);
                    CheckPairIdle(browser,route,gen);
                } else {
                    input.Text="Unsent draft";
                    SpeechReady(1,ReturnCommand);
                    await Task.Delay(350);
                    CheckPairIdle(practice,route,gen,true,"Unsent draft");
                    input.Clear();
                }
            } else if(id==1340) {
                foreach(string text in new[]{L("不要切回上一个窗口","Do not switch back to the previous window"),
                    L("切回上一个窗口并在标题填入 Red 然后点击保存",
                        "Switch back to the previous window and fill Title with Red then click Save")}) {
                    input.Text=text;Submit(true);
                    await WaitLab();
                    CheckPairIdle(practice,route,gen);
                }
            } else if(id==1341) {
                input.Text=L("在标题填入 Old","Fill Title with Old");Submit(true);
                await WaitLab();
                Require(decision!=null && reviewing.Target.Handle==practice.Handle && proposal.Op=="set" &&
                    Rules.Bound(reviewing,proposal).Name==L("标题","Title") && proposal.Text=="Old" && !takeover.Armed,
                    "No pending practice approval.");
                firstReview=labTimer.ElapsedMilliseconds;
                var old=decision;
                var stale=SteeringApproval();
                var lease=job.Token;
                input.Text=ReturnCommand;Submit(true);
                SwitchClick(stale);
                await AwaitPairReturn(browser,route,gen);
                Require(old.Task.IsCompleted && !old.Task.Result && lease.IsCancellationRequested,
                    "The pending approval was not revoked before switching.");
                cancellations++;
                input.Text=L("在备注填入 New","Fill Notes with New");Submit(true);
                await WaitLab();
                await CheckLabReview(L("备注","Notes"),"New","","","");
                var fresh=decision;
                SwitchClick(stale);
                Require(fresh!=old && fresh==decision && !fresh.Task.IsCompleted && !takeover.Armed,
                    "The old button authorized the new window.");
                await ApproveLabText(L("备注","Notes"),"New","","","");
            } else if(id==1343) {
                var name=L("解除配对","Unpair windows");
                Func<Button> unpair=()=>{
                    feed.UpdateLayout();
                    return Elements(feed).OfType<Button>().Single(b=>name.Equals(b.Content));
                };
                var stale=unpair();
                await TypePairReturn(browser,route,gen);
                var current=unpair();
                Require(stale!=current && current.IsVisible && current.IsEnabled,"Missing fresh unpair control.");
                SwitchClick(stale);
                CheckPairIdle(browser,route,gen);
                SwitchClick(current);
                SwitchClick(current);
                SwitchClick(stale);
                CheckPairIdle(browser,route,gen,false);
                input.Text=ReturnCommand;Submit(true);
                CheckPairIdle(browser,route,gen,false);
                // Ordinary speech is still accepted, with its own review.
                labSpeech.KeepAlive=false;
                labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"No speech after unpairing.");
                Require(await heardViews[1]!=null && voice.CommandSession(1),"Unpairing lost the recording.");
                SpeechReady(1,L("在标题填入 Old","Fill Title with Old"));
                await WaitLab();
                await CheckLabReview(L("标题","Title"),"Old","","","");
                SwitchClick(current);
                Require(decision!=null && !decision.Task.IsCompleted && !takeover.Armed,
                    "A retired unpair button affected a subsequent approval.");
                await Review("set",L("标题","Title"),"Old",true);
                CheckPairIdle(browser,route,gen,false);
            } else if(id==1344) {
                await InterruptPairReturn(practice,route,gen);
                await TypePairReturn(browser,route,gen);
            } else if(id==1345) {
                // Both process names and both captions match. Verify the
                // visible identities together before exercising each return.
                int reads=0;
                Desktop.CopyLabRead=t=>Interlocked.Increment(ref reads);
                try {
                    foreach(var next in new[]{browser,practice}) {
                        feed.UpdateLayout();
                        var shown=LabNotices();
                        Require(shown.Contains(WindowId(browser)) && shown.Contains(WindowId(practice)),
                            "Identical captions lacked both native identities.");
                        var before=target;
                        await TypePairReturn(next,route,gen);
                        Require(target!=next && target!=before && target.Pid!=before.Pid &&
                            Volatile.Read(ref reads)==0,"A return used the caption or inspected a note.");
                    }
                } finally { Desktop.CopyLabRead=null; }
            } else throw new Exception("Unexpected paired-window case.");
        }

        async Task InterruptPairReturn(Target practice,VoiceRoute route,int gen)
        {
            // Hold a real read from the previous speech turn. Its cancellation
            // cannot finish this in-flight provider call until we release it.
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var queued=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            var post=voice.Post;
            int version=voice.OnsetVersion,released=0,posted=0;
            long detected=voice.DetectedAt;
            try {
                Desktop.CopyLabRead=t=>{
                    if(t.Pid!=practice.Pid || t.Handle!=practice.Handle || Dispatcher.CheckAccess() ||
                        !entered.TrySetResult(true) || !release.Task.Wait(3000))
                        throw new InvalidOperationException("Unexpected or timed-out onset read.");
                    Interlocked.Increment(ref released);
                };
                SpeechBegan(41);
                await GuideWait(()=>entered.Task.IsCompleted,"No in-flight speech read.");
                var held=speechRead;
                var old=listeningViews.Token;
                int sequence=dispatchSequence;
                Require(PendingSpeech && held!=null && !held.IsCompleted && !old.IsCancellationRequested,
                    "The initial speech observation was not parked.");
                input.Text=ReturnCommand;Submit(true);
                Require(old.IsCancellationRequested && dispatchSequence>sequence && !PendingSpeech &&
                    target.Pid==practice.Pid && speechRead==held && !held.IsCompleted,
                    "The return did not begin while the prior read was held.");
                // Deliver only two PCM frames. Hold the UI notification so
                // only the native onset version can supersede this return.
                voice.Post=action=>{
                    if(Interlocked.Increment(ref posted)==1)queued.TrySetResult(action);
                    else post(action);
                };
                labSpeech.KeepAlive=false;
                labSpeech.Say(Enumerable.Repeat((byte)60,3200).ToArray());
                await GuideWait(()=>queued.Task.IsCompleted,"No queued interrupting onset.",2000);
                Require(voice.OnsetVersion==version+1 && voice.CommandSession(1) && voice.DetectedAt==detected &&
                    !PendingSpeech && speechRead==held && !held.IsCompleted && Volatile.Read(ref released)==0,
                    "Interruption was not observed on the audio thread first.");
                release.TrySetResult(true);
                await GuideWait(()=>speechRead==null && Volatile.Read(ref released)==1,"Previous observation did not finish.");
                await Task.Delay(150);
                Require(held.Status==TaskStatus.RanToCompletion && held.Result==null && voice.DetectedAt==detected &&
                    voice.CommandSession(1) && Volatile.Read(ref posted)==1,"The held callback was retired or delivered early.");
                CheckPairIdle(practice,route,gen);
                Desktop.CopyLabRead=null;
                voice.Post=post;
                post(queued.Task.Result);
                await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1),"The newer phrase was lost.");
                var view=await heardViews[1];
                Require(view!=null && voice.DetectedAt>detected && view.SameWindow(await InspectPractice(practice,"","")),
                    "The queued onset acquired the wrong window.");
                SpeechMissed(1);
                await GuideWait(()=>!PendingSpeech && speechRead==null,"The interrupting phrase did not retire.");
                CheckPairIdle(practice,route,gen);
            } finally {
                release.TrySetResult(true);
                Desktop.CopyLabRead=null;
                voice.Post=post;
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
