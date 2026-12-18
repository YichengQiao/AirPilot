// Only a new private BrowserLab process and its synthetic controls are used.
// No physical input, global hook, real microphone or system display change.
using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Shot guideFixture;
        bool hideGuideReceipt;
        // A missing render receipt can only remove eligibility. This test
        // never fakes a successful paint or bypasses a native visibility check.
        partial void SuppressGuidePaint(ref bool suppressed)
        {
            if(hideGuideReceipt)suppressed=true;
        }

        async Task MissingGuidePaint(Shot scene,string reply)
        {
            string request=L("高亮标题","Highlight Title");
            try {
                hideGuideReceipt=true;
                await SendLab(request);
                var first=tracking;
                Require(first!=null && first.PaintCheck.IsEnabled && overlay==first.Layer &&
                    CurrentGuide()==null && first.Title.Text==L("正在对齐标注…","Aligning the marker…"),
                    "An unconfirmed marker advertised a follow-up.");
                await CheckNoGuideReply(reply);
                Require(!first.PaintCheck.IsEnabled && !first.Card.IsEnabled,
                    "The orphan reply left a paint timer or card active.");

                await SendLab(request);
                var lost=tracking;
                Require(lost!=null && lost!=first && CurrentGuide()==null,"Missing marker session not exercised.");
                await GuideWait(()=>tracking==null && overlay==null,"Paint timeout did not retire the guide.",
                    GuidePaintBudget+2000);
                Require(!lost.PaintCheck.IsEnabled && !lost.Card.IsEnabled && !feed.Children.Contains(lost.Card) &&
                    LabNotices().Contains(L("标注未能与窗口对齐","The marker could not align")) &&
                    job==null && decision==null && approvals==0,"Wrong recovery after a missing render receipt.");
                await InspectLab("","","");

                await SendLab(request);
                var stopped=tracking;
                Require(stopped!=null && stopped.PaintCheck.IsEnabled,"No pending guide to stop.");
                Stop();
                Require(tracking==null && overlay==null && !stopped.PaintCheck.IsEnabled,"Stop left a paint timer active.");
                await SendLab(request);
                var fresh=tracking;
                await GuideWait(()=>fresh!=null && overlay!=null && overlay==fresh.Layer &&
                    overlay.Painted && overlay.FollowingPaintedAt>0,"No real drawing to acknowledge.",GuidePaintBudget);
                Require(fresh.PaintCheck.IsEnabled && CurrentGuide()==null,"Pending draw was accepted early.");
                hideGuideReceipt=false;
                await VerifyGuide(scene,One(scene,"field",L("标题","Title")));
                await Task.Delay(GuidePaintBudget+200);
                Require(fresh!=null && CurrentGuide()==fresh && !fresh.PaintCheck.IsEnabled &&
                    fresh.Title.Text==fresh.Caption && approvals==0 && job==null && decision==null,
                    "An old alignment callback interfered with the replacement guide.");
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;
            } finally { hideGuideReceipt=false;Stop(); }
        }

        partial void GuideObservation(Shot sample,string reason)
        {
            if(guideFixture==null || sample==null) { Console.WriteLine("Guide retired "+reason);return; }
            var before=One(guideFixture,"field",L("标题","Title"));
            var found=sample.Nodes.SingleOrDefault(item=>item.RuntimeKey==before.RuntimeKey);
            Console.WriteLine("Guide retired {0} same document={1} same title={2} same protection={3} field={4} complete={5}",
                reason,sample.Surface==guideFixture.Surface,sample.Target.Title==guideFixture.Target.Title,
                guideFixture.Sensitive==sample.Sensitive,found!=null,Desktop.CompleteControlTree(sample));
            Desktop.GuideFixture(sample);
        }

        [DllImport("user32.dll",EntryPoint="SetWindowPos")]
        static extern bool PlaceGuideLab(IntPtr hwnd,IntPtr order,int x,int y,int w,int h,uint flags);

        async Task GuideWait(Func<bool> condition,string failure,int timeout=4500)
        {
            var clock=Stopwatch.StartNew();
            while(!condition() && clock.ElapsedMilliseconds<timeout)await Task.Delay(25);
            Require(condition(),dictationMetricsOnly?failure:failure+" / "+LabNotices());
        }

        async Task VerifyGuide(Shot s,Node n)
        {
            await GuideWait(()=>CurrentGuide()!=null,"Mark was not rendered.");
            Require(CurrentGuide()!=null && !overlay.ShowActivated && !overlay.IsHitTestVisible &&
                job==null && decision==null && tracking.Anchor.Resolve(s)==n,
                "No active named mark / "+LabNotices());
            await CheckHighlight(s,n);
            if(!firstVerifiedMark.HasValue)firstVerifiedMark=labTimer.ElapsedMilliseconds;
        }

        async Task Reflow(Shot s)
        {
            Require(SameFixture(s) && labUrl.EndsWith("&guide=1"),"Private reflow form required.");
            var move=One(s,"button","Reflow form");
            await Task.Run(()=>Desktop.Execute(s,new Step { Op="click",Id=move.Id },false,CancellationToken.None));
            await Task.Delay(220);
        }

        async Task GuideReview(string name,string expected)
        {
            await GuideWait(()=>CurrentGuide()!=null,"No rendered review target.");
            feed.UpdateLayout();
            var next=Elements(feed).OfType<Button>().SingleOrDefault(b=>
                L("切换到后台并核对","Review in Background").Equals(b.Content));
            Require(job==null && decision==null && CurrentGuide()!=null && next!=null,
                "Guide must offer a separate review / "+LabNotices());
            await InspectLab("","","");
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitLab();
            var old=decision;
            Require(mode=="background" && tracking==null && old!=null && proposal!=null && proposal.Text==expected &&
                Rules.Bound(reviewing,proposal).Name==name,"Wrong named proposal / "+LabNotices());
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(decision==old && !old.Task.IsCompleted,"Reused the old review button.");
            firstReview=labTimer.ElapsedMilliseconds;
        }

        async Task<Button> OfferGuideLabEdit(Shot scene)
        {
            await SendLab(L("高亮标题","Highlight Title"));
            await VerifyGuide(scene,One(scene,"field",L("标题","Title")));
            await SendLab(L("在这里填入 Orchid","Type Orchid here"));
            await GuideWait(()=>CurrentGuide()!=null && tracking.Review!=null && tracking.Review.IsEnabled &&
                tracking.Review.IsVisible,"No active guided review.");
            Require(mode=="guide" && job==null && decision==null && input.Text=="" && approvals==0 &&
                tracking.Anchor.Resolve(scene)==One(scene,"field",L("标题","Title")) && LabNotices().Contains("Orchid"),
                "Expected an unapproved Title preview.");
            return tracking.Review;
        }

        void RejectOldGuideButton(Button old,string draft)
        {
            // Raise the routed event even on a disabled or detached control.
            // A stale callback must not clear the new draft or change modes.
            SwitchClick(old);
            Require(!old.IsEnabled && mode=="guide" && job==null && decision==null && approvals==0 &&
                input.Text==draft && previous==null && !takeover.Armed,"Reused an interrupted guided review.");
        }

        async Task RetiredGuideLab(Shot scene,int id)
        {
            Require(FixtureDesktop.PrivateWorker && SameFixture(scene) && !recording && !live &&
                labSpeech!=null && labSpeech.KeepAlive && prefs.Provider=="local" && !prefs.Speak &&
                prefs.SpeechKey=="" && voice.CaptureReleased && !takeover.Armed,"Expected a private idle fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            SelectMode("guide");
            if(id==516) {
                var old=await OfferGuideLabEdit(scene);
                string draft=L("改成 Gold","Change to Gold");
                input.Text=draft;
                Require(!old.IsEnabled,"Editing did not immediately retire the old review.");
                RejectOldGuideButton(old,draft);
                input.Clear();
                RejectOldGuideButton(old,"");
                await InspectLab("","","");

                // A fresh, explicit request must still work. Its own approval
                // is the only one that may modify the disposable form.
                string notes=L("备注","Notes");
                await SendLab(L("高亮备注","Highlight Notes"));
                await VerifyGuide(scene,One(scene,"field",notes));
                await SendLab(L("在这里填入 Blue","Type Blue here"));
                await GuideReview(notes,"Blue");
                var fresh=decision;
                SwitchClick(old);
                Require(fresh==decision && !fresh.Task.IsCompleted && approvals==0,"Old button consumed a fresh approval.");
                await ApproveLabText(notes,"Blue","","","");
                Require(approvals==1 && tracking==null,"Unexpected guided approval count.");
                await InspectLab("","Blue"," notes");
            } else {
                // An empty synthetic input stream. Inject recognizer events
                // only, so no waveform reaches either speech endpoint.
                prefs.Bilingual=true;
                prefs.SelectLocalVoice(Ui.Chinese);
                var post=voice.Post;
                try {
                    await BeginHandsFree();
                    int version=voice.OnsetVersion,generation=voiceGeneration;
                    var old=await OfferGuideLabEdit(scene);
                    Action queued=null;
                    voice.Post=action=>{
                        if(Dispatcher.CheckAccess() && voice.OnsetVersion==version+1 && queued==null)queued=action;
                        else post(action);
                    };
                    try { voice.HintLabResult(1); }
                    finally { voice.Post=post; }
                    Require(queued!=null && voice.OnsetVersion==version+1 && voice.CommandSession(1) &&
                        !PendingSpeech && heardViews.Count==0 && old.IsEnabled,"Expected onset before UI delivery.");
                    RejectOldGuideButton(old,"");
                    post(queued);
                    await GuideWait(()=>PendingSpeech && heardViews.ContainsKey(1) && heardViews[1].IsCompleted,
                        "Missing deferred onset.");
                    Require(await heardViews[1]!=null,"No fixture at the first onset.");
                    voice.HintLabResult(1,"",true);
                    await GuideWait(()=>!PendingSpeech && tracking==null && heardViews.Count==0,"Missed onset survived.");
                    RejectOldGuideButton(old,"");
                    var second=await OfferGuideLabEdit(scene);
                    await HintLabOnset(2);
                    Require(!second.IsEnabled && PendingSpeech,"Delivered onset left the old button enabled.");
                    RejectOldGuideButton(second,"");
                    voice.HintLabResult(2,"",true);
                    await GuideWait(()=>!PendingSpeech && tracking==null && heardViews.Count==0,"Second onset survived.");
                    RejectOldGuideButton(second,"");
                    Require(voiceGeneration==generation && voice.OnsetVersion==version+2 && ListeningForCommands &&
                        voice.CommandSession(2),"A rejected review restarted or interrupted listening.");
                    await InspectLab("","","");
                } finally { voice.Post=post;Stop(); }
                await GuideWait(()=>voice.CaptureReleased,"Silent command stream was not released.");
            }
            elapsed=labTimer.ElapsedMilliseconds;
        }

        async Task CheckNoGuideReply(string request)
        {
            using(var port=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                port.Bind(new IPEndPoint(IPAddress.Loopback,0));port.Listen(1);
                prefs.Provider="compatible";
                prefs.Profiles[prefs.Provider]=new ModelConfig { Provider="compatible",Model="unused",
                    Endpoint="http://"+port.LocalEndPoint+"/v1" };
                try {
                    Dispatch(request);
                    await WaitLab();
                    Require(job==null && decision==null && overlay==null && tracking==null && previous==null &&
                        !recent.Contains(request) && !port.Poll(0,System.Net.Sockets.SelectMode.SelectRead) &&
                        (LabNotices().Contains(L("请先高亮","Highlight one control")) ||
                        LabNotices().Contains(L("标注目标不再匹配","The highlighted target changed"))),
                        "Orphan reply escaped local handling / "+LabNotices());
                } finally { prefs.Provider="local"; }
            }
        }

        async Task SpokenGuide(Shot s,int displayCase=0,bool destinationPrimary=false)
        {
            string first=L("高亮备注","Highlight Notes");
            string next=L("在这里填入周五","Type blue here");
            var a=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,first));
            var b=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,next));
            var run=new SpokenRun();
            string finalText=null;
            voice.SpeechStarted+=delegate {run.Starts++;run.Onset=labTimer.ElapsedMilliseconds;};
            voice.Final+=text=>{finalText=text;run.Finals++;run.Final=labTimer.ElapsedMilliseconds;Console.WriteLine("Raw transcript "+text);};
            voice.PhraseMissed+=p=>{run.Error="Missed "+p;};
            voice.Error+=error=>run.Error=error;
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration;
                labTimer.Start();
                await SayLab(run,first,a,s);
                string name=L("备注","Notes");
                await VerifyGuide(s,One(s,"field",name));
                await Task.Delay(Math.Max(0,a.Length/32+100-(int)labSpeech.elapsed.ElapsedMilliseconds));
                if(displayCase==1005) {
                    // A new phrase can safely refer to a mark that has already
                    // been revalidated and rendered on the other screen.
                    var firstGuide=tracking;
                    var oldLayer=overlay;
                    long moveStart=labTimer.ElapsedMilliseconds;
                    var after=await MoveFixture(s,destinationPrimary);
                    var node=One(after,"field",name);
                    await GuideWait(()=>CurrentGuide()==firstGuide && overlay!=oldLayer &&
                        firstGuide.Anchor.SamePlacement(after,node),"The spoken mark was lost during the move.");
                    Require(!oldLayer.IsVisible && node.RuntimeKey==One(s,"field",name).RuntimeKey,
                        "Changed spoken target or stale layer.");
                    await VerifyGuide(after,node);
                    Console.WriteLine("Crossing 1 verified at {0} ms",labTimer.ElapsedMilliseconds-moveStart);
                }
                long start=labTimer.ElapsedMilliseconds;
                var second=SayLab(run,next,b);
                if(displayCase==1006) {
                    // A request already in progress must not travel with its
                    // mark. Prove we moved after the onset read, before silence.
                    await GuideWait(()=>run.Starts==2 && heardViews.Count==1 &&
                        heardViews.Values.Single().Status==TaskStatus.RanToCompletion,
                        "Missing onset for the second phrase.");
                    var heard=await heardViews.Values.Single();
                    Require(heard!=null && heard.SameWindow(s) && run.Finals==1,"Onset did not match the first display.");
                    var moved=await MoveFixture(s,destinationPrimary);
                    await second;
                    long speechEnd=start+labSpeech.SpeechEnd;
                    Console.WriteLine("Mid-phrase move onset={0} moved={1} speechEnd={2} final={3}",
                        run.Onset,firstMoveAt,speechEnd,run.Final);
                    Step intent;
                    Require(run.Onset<=firstMoveAt && firstMoveAt<speechEnd && firstMoveAt<run.Final &&
                        !heard.SameWindow(moved) && GuideReply.TryParse(finalText,out intent) && intent!=null &&
                        intent.Op=="set" && string.Equals(intent.Text,L("周五","blue"),StringComparison.OrdinalIgnoreCase),
                        "Did not exercise a recognized in-flight correction.");
                    var notices=LabNotices();
                    Require(run.Finals==2 && approvals==0 && live && voiceGeneration==generation &&
                        decision==null && job==null && previous==null && heardViews.Count==0 &&
                        (notices.Contains(L("说话期间窗口或标签页已改变","The window or tab changed during speech")) ||
                            notices.Contains(L("请先高亮一个明确的控件","Highlight one control first"))),
                        "Moved utterance did not receive a local refusal / "+notices);
                    await Task.Delay(1000);
                    await InspectLab("","","");
                    elapsed=labTimer.ElapsedMilliseconds-speechEnd;
                    return;
                }
                await second;
                long end=start+labSpeech.SpeechEnd;
                Require(decision!=null && proposal!=null && proposal.Op=="set" &&
                    string.Equals(proposal.Text,L("周五","blue"),StringComparison.OrdinalIgnoreCase),
                    "Missing exact spoken reply / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds-end;
                await ApproveLabText(name,proposal.Text,"","","");
                elapsed=labTimer.ElapsedMilliseconds-end;
                Require(run.Finals==2 && approvals==1 && live && voiceGeneration==generation &&
                    job==null && heardViews.Count==0,"The speech session did not stay continuous.");
            } finally { Stop(); }
        }

        internal async Task GuideLab(Shot s,int id)
        {
            Require(Preferences.Isolated && demo && SameFixture(s) && shortcuts==null,"Isolated fixture required.");
            guideFixture=s;
            if(id==516 || id==517) { await RetiredGuideLab(s,id);return; }
            if(id==507) { await SpokenGuide(s);return; }
            string title=L("标题","Title");
            string reply=L("在这里填入 Orchid","Type Orchid here");
            var n=One(s,"field",title);
            if(id==515) { await MissingGuidePaint(s,reply);return; }
            if(id==501 || id==509 || id==514)SelectMode("guide");
            if(id==513) {
                labTimer.Start();
                var pin=One(s,"checkbox",L("置顶","Pin"));
                var change=new Step { Op="toggle",Id=pin.Id };
                int writes=0;
                // On the final native verification, simulate an independent
                // change after the snapshot but before the proposed operation.
                bool refused=await Task.Run(()=>{
                    try {
                        Desktop.Execute(s,change,false,CancellationToken.None,current=>{
                            Require(SameFixture(current),"Unexpected window during checkbox race.");
                            Desktop.Execute(current,change,false,CancellationToken.None);
                            return true;
                        },null,()=>writes++);
                    } catch(InvalidOperationException e) { return e.Message=="Checkbox state changed. Preview again."; }
                    return false;
                });
                Require(refused && writes==0,"The obsolete toggle reached mutation.");
                await InspectLab("",""," pin");
                elapsed=labTimer.ElapsedMilliseconds;
                return;
            }
            if(id==511) {
                await SendLab(L("置顶复选框在哪里？","Where is the Pin checkbox?"));
                await VerifyGuide(s,One(s,"checkbox",L("置顶","Pin")));
                await SendLab(L("切换它","Toggle it"));
                firstReview=labTimer.ElapsedMilliseconds;
                await InspectLab("","","");
                await Review("toggle",L("置顶","Pin"));
                await InspectLab("",""," pin");
                Require(approvals==1 && tracking==null,"Wrong checkbox approval count.");
                elapsed=labTimer.ElapsedMilliseconds;
                return;
            }
            if(id==505) {
                await SendLab(L("高亮保存","Highlight Save"));
                await VerifyGuide(s,One(s,"button",L("保存","Save")));
                await SendLab(L("点击它","Click it"));
                firstReview=labTimer.ElapsedMilliseconds;
                await InspectLab("","","");
                await Review("click",L("保存","Save"));
                await Task.Delay(220);
                await InspectLab("",""," save");
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(5000);
                await InspectLab("",""," save");
                return;
            }
            if(id==506) {
                await SendLab(L("高亮代号","Highlight Code"));
                await VerifyGuide(s,One(s,"field",L("代号","Code")));
                await SendLab(L("这里的内容是什么","What is in it?"));
                Require(job==null && decision==null && LabNotices().Contains("K7"),"Missing read-back / "+LabNotices());
                await SendLab(L("再标一下","Highlight it again"));
                await VerifyGuide(s,One(s,"field",L("代号","Code")));
                await GuideWait(()=>tracking==null && overlay==null,"Mark outlived its deadline",22500);
                await CheckNoGuideReply(reply);
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;
                return;
            }
            await SendLab(L("高亮标题","Highlight Title"));
            await VerifyGuide(s,n);
            var tracked=tracking;
            var old=overlay;
            Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "guide-"+L("zh","en")+".png"),1.5);
            if(id==501 || id==509 || id==510) {
                if(id==510) {
                    await SendLab(reply);
                    Require(decision!=null && tracking==null,"No approval before reflow / "+LabNotices());
                    await Reflow(s);
                    await Review("set",title,"Orchid");
                    Require(previous==null && !LabNotices().Contains(L("已读回","Text verified")),
                        "A review followed a moved field.");
                    await Task.Delay(5000);
                    await InspectLab("","","");
                    elapsed=labTimer.ElapsedMilliseconds;
                    return;
                }
                long started=labTimer.ElapsedMilliseconds;
                if(id==501)await Reflow(s);
                else {
                    // Only change the disposable browser window. Keep z order,
                    // activation, screen configuration and every other window.
                    Require(Desktop.Current(s.Target) && SameFixture(s) && PlaceGuideLab(new IntPtr(s.Target.Handle),
                        IntPtr.Zero,s.Left+86,s.Top+39,s.Width-88,s.Height-49,0x14),"Could not move the fixture.");
                    await Task.Delay(250);
                }
                var now=await InspectLab("","","");
                var after=One(now,"field",title);
                Require(n.RuntimeKey==after.RuntimeKey && (id==501?n.Y!=after.Y && n.Id!=after.Id:
                    s.Left!=now.Left && s.Width!=now.Width),"No layout change or identity changed.");
                await GuideWait(()=>tracking==tracked && CurrentGuide()!=null && overlay!=old &&
                    tracked.Anchor.SamePlacement(now,after),"Did not follow a layout change.");
                Require(!old.IsVisible,"Stale layer still visible.");
                await VerifyGuide(now,after);
                Console.WriteLine("Layout change to verified drawing {0} ms",labTimer.ElapsedMilliseconds-started);
                await SendLab(reply);
                await GuideReview(title,"Orchid");
                await ApproveLabText(title,"Orchid","","","");
                Require(!recent.Contains(reply) && approvals==1 && previous.RuntimeKey==n.RuntimeKey,"Lost reply identity.");
            } else if(id==502) {
                await SwitchSafetyTab(await SafetyPage(target,labUrl,""),true,"");
                await GuideWait(()=>tracking==null && overlay==null,"Mark crossed tabs.");
                await CheckNoGuideReply(reply);
                await SwitchSafetyTab(await SafetyPage(target,OtherLabUrl,""),false,"");
                // Edge can still be rebuilding its UIA tree immediately after
                // switching back. Use the same bounded, read-only page check
                // for this independent sample. Never repeat the selection.
                InspectSnapshot(await SafetyPage(target,labUrl,""),"","","");
            } else if(id==503 || id==514) {
                if(id==514) {
                    await SendLab(reply);
                    await GuideWait(()=>CurrentGuide()!=null,"No active follow-up.");
                    tracked=tracking;
                    Require(tracked.Review!=null && tracked.Review.IsEnabled,"Missing review action.");
                }
                var edit=new Step { Op="set",Id=n.Id,Text="Changed" };
                await Task.Run(()=>Desktop.Execute(s,edit,false,CancellationToken.None));
                await GuideWait(()=>tracked.Title.Text.Contains(L("内容需重新核对","Check the value")),"Did not observe the edit.");
                if(id==514) {
                    Require(!tracked.Review.IsEnabled && tracked.Hint.Text.Contains(L("重新高亮","Highlight the control again")),
                        "A changed field still suggests filling.");
                    tracked.Review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(mode=="guide" && decision==null && job==null,"Review accepted after external edit.");
                }
                var changed=await InspectLab("Changed",""," subject");
                var clear=new Step { Op="set",Id=One(changed,"field",title).Id,Text="" };
                await Task.Run(()=>Desktop.Execute(changed,clear,false,CancellationToken.None));
                await InspectLab("",""," subject subject");
                await CheckNoGuideReply(reply);
                await InspectLab("",""," subject subject");
            } else if(id==504 || id==512) {
                if(id==512) {
                    await SendLab(reply);
                    Require(decision!=null && proposalAnchor==tracked.Anchor,"Missing original guide approval.");
                    var draft=decision;
                    Dispatch(L("改成 Gold","Change to Gold"));
                    // Cancellation can finish before Dispatch has created the
                    // replacement job. Wait for the new decision itself.
                    await GuideWait(()=>decision!=null && decision!=draft,"No revised approval.");
                    Require(decision!=null && decision!=draft && !draft.Task.Result && proposal.Text=="Gold" &&
                        proposalAnchor==tracked.Anchor,"Typed revision dropped guide protection / "+LabNotices());
                    await InspectLab("","","");
                }
                var cover=new Window { Width=200,Height=100,WindowStyle=WindowStyle.None,ShowActivated=false,
                    Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray };
                try {
                    cover.Show();
                    Require(PlaceGuideLab(new WindowInteropHelper(cover).Handle,new IntPtr(-1),
                        s.Left+n.X,s.Top+n.Y,n.W,n.H,0x10),"Could not cover fixture.");
                    if(id==512) {
                        var revised=decision;
                        recording=live=true;
                        try {
                            await SteeringOnset(1);
                            int occlusions=Volatile.Read(ref Desktop.PanelOcclusions);
                            SpeechReady(1,L("改成 Blue","Change to Blue"));
                            await WaitLab(revised);
                            Require(revised.Task.IsCompleted && !revised.Task.Result && job==null && decision==null &&
                                proposalAnchor==null && Volatile.Read(ref Desktop.PanelOcclusions)>occlusions &&
                                LabNotices().Contains(L("无法核实这次修改","Cannot verify this change")),
                                "Spoken revision lost guard / "+LabNotices());
                        } finally { Stop(); }
                    } else await GuideWait(()=>tracking==null && overlay==null,"Covered control is still marked.");
                } finally { cover.Close(); }
                await CheckNoGuideReply(reply);
                await InspectLab("","","");
            } else if(id==508) {
                await Task.Delay(360);
                Stop();
                await Task.Delay(1400);
                Require(tracking==null && overlay==null && !old.IsVisible,"Stop allowed a late mark.");
                await CheckNoGuideReply(reply);
                await InspectLab("","","");
            } else throw new Exception("Unknown guide case.");
            elapsed=labTimer.ElapsedMilliseconds;
        }
    }
}
