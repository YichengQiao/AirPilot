// Real UIA marks over an isolated local page. Simulated edits are fixture
// actions only, never input dispatched by the walkthrough or to other apps.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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
        partial void OnTrailCheck(Shot scene,string stage)
        {
            Console.WriteLine("Trail observation: "+stage);
            if(scene==null || !SameFixture(scene))return;
            foreach(var n in scene.Nodes.Where(n=>n.Name==L("标题","Title") || n.Name==L("备注","Notes") ||
                n.Name==L("保存","Save")))Console.WriteLine("Trail {0} {1} {2} [{3},{4}] eligible={5}",
                n.Id,n.Name,n.Role,n.X,n.Y,Desktop.TrailCandidate(scene,n.Id));
        }
        async Task CheckTrail(Shot scene,int index,params string[] names)
        {
            await GuideWait(()=>CurrentTrail()!=null && trail.Plan.Index==index,"Missing active step "+(index+1),6000);
            var state=trail;
            var fields=state.Plan.Resolve(scene);
            Require(fields!=null && names.SequenceEqual(fields.Select(n=>n.Name)) && !overlay.ShowActivated &&
                !overlay.IsHitTestVisible && overlay.IsTrail && !takeover.Armed && decision==null && job==null,
                "Unexpected marks or input lease / "+LabNotices());
            foreach(var node in fields)await CheckHighlight(scene,node);
            Require(state==CurrentTrail() && state.Plan.Index==index,"Guide changed while verifying.");
            if(!firstVerifiedMark.HasValue)firstVerifiedMark=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Verified step {0} of {1} at {2} ms",index+1,names.Length,labTimer.ElapsedMilliseconds);
        }
        async Task ChangeTrailField(Shot s,string name,string value)
        {
            Require(SameFixture(s) && trail!=null && decision==null && job==null,"Unexpected fixture.");
            var edit=new Step { Op="set",Id=One(s,"field",name).Id,Text=value };
            var receipt=await Task.Run(()=>Desktop.Execute(s,edit,false,CancellationToken.None));
            Require(receipt.Verified,"Unverified test edit.");
        }
        async Task SpeakTrail(Shot scene,string[] labels)
        {
            Require(prefs.Bilingual,"Local bilingual services required.");
            var run=new SpokenRun();
            voice.SpeechStarted+=delegate {run.Starts++;run.Onset=labTimer.ElapsedMilliseconds;};
            voice.Final+=text=>{ run.Finals++;run.Final=labTimer.ElapsedMilliseconds;Console.WriteLine("Raw transcript "+text); };
            voice.PhraseMissed+=p=>{run.Error="Missed "+p;};
            voice.Error+=error=>run.Error=error;
            try {
                var words=new[]{L("带我填写表单","Walk me through this form"),L("下一步","Next step"),
                    L("上一步","Go back"),L("结束指引","End guide")};
                var clips=await Task.Run(()=>words.Select(w=>SpokenDesktop.Synthesize(Ui.Chinese,w)).ToArray());
                await OpenLabSpeech();
                int generation=voiceGeneration;
                for(int i=0;i<words.Length;i++) {
                    await SayLab(run,words[i],clips[i]);
                    if(i<3)await CheckTrail(scene,i==1?1:0,labels);
                    else {
                        await GuideWait(()=>trail==null && overlay==null,"Voice did not end guide.");
                        Require(LabNotices().Contains(L("分步指引已结束","Walkthrough ended")) && recent.Count==0,
                            "Unrecognized speech fell through instead of ending the guide.");
                    }
                    Require(decision==null && job==null && voiceGeneration==generation && live,
                        "Lost voice session or acted.");
                    await Task.Delay(Math.Max(0,clips[i].Length/32+100-(int)labSpeech.elapsed.ElapsedMilliseconds));
                }
                Require(run.Finals==words.Length,"Missing or extra final.");
            } finally { Stop(); }
        }
        async Task TrailLab(Shot s,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(s),"Isolated trail only.");
            var title=L("标题","Title");var notes=L("备注","Notes");var save=L("保存","Save");
            var labels=new[]{title,notes,save};
            string form=L("带我填写表单","Walk me through this form");
            string named=L("依次标注标题、备注和保存","Show me Title, Notes and Save in order");
            string arrow=L("从标题画箭头到备注","Draw an arrow from Title to Notes");
            string reply=L("在这里填入 Orchid","Type Orchid here");
            string next=L("下一步","Next step");
            var automatic=new[]{title,notes,L("置顶","Pin")};
            if(id==910) {
                await SpeakTrail(s,automatic);
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;return;
            }
            if(id==909) {
                labTimer.Start();
                using(var port=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                    port.Bind(new IPEndPoint(IPAddress.Loopback,0));port.Listen(1);
                    prefs.Provider="compatible";
                    prefs.Profiles[prefs.Provider]=new ModelConfig {Provider="compatible",Model="unused",Endpoint="http://"+port.LocalEndPoint+"/v1"};
                    foreach(var rejected in new[]{L("依次标注标题和检查","Circle Title and Check"),
                        L("依次标注标题和标题","Circle Title and Title"),
                        L("依次标注标题和密码","Circle Title and Password"),
                        L("依次标注标题和备注，然后点击保存","Circle Title and Notes, then click Save")}) {
                        Dispatch(rejected);await WaitLab();
                        Require(job==null && trail==null && overlay==null && decision==null && !recent.Contains(rejected) &&
                            !port.Poll(0,System.Net.Sockets.SelectMode.SelectRead),"Unsafe request reached a model or review.");
                    }
                }
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;return;
            }
            if(id==915) {
                // A layer can close between UIA reads and return at exactly
                // the original coordinates. Simulate its Closed event while
                // the final for an earlier utterance is still pending.
                await SendLab(named);
                await CheckTrail(s,0,labels);
                var session=trail;
                var layer=overlay;
                recording=live=true;
                try {
                    await SteeringOnset(1);
                    Require(spokenTurn.Trail==session,"Missing walkthrough at speech onset.");
                    var revision=spokenTurn.TrailRevision;
                    layer.Close();
                    Require(!layer.IsVisible && CurrentTrail()==null,"Closed guide remained actionable.");
                    await GuideWait(()=>CurrentTrail()==session && overlay!=layer,"Missing fresh layer.");
                    await CheckTrail(s,0,labels);
                    SpeechReady(1,next);
                    await Task.Delay(950);
                    Console.WriteLine("Gap observation step={0} newRevision={1} refused={2}",session.Plan.Index+1,
                        session.Plan.Revision!=revision,status.Text==L("指引已变化，请重新指定。","The guide changed. Ask again."));
                    Require(session.Plan.Index==0 && session.Plan.Revision!=revision && heardViews.Count==0 &&
                        status.Text==L("指引已变化，请重新指定。","The guide changed. Ask again.") &&
                        job==null && decision==null,"Old speech crossed a gap in the visible marks.");
                    await SteeringOnset(2);
                    SpeechReady(2,next);
                    await CheckTrail(s,1,labels);
                } finally { Stop(); }
            } else if(id==914) {
                await SendLab(form);
                await CheckTrail(s,0,automatic);
                var guide=trail;
                foreach(string dest in new[]{"notes","subject"}) {
                    var page=await InspectLab("","","");
                    Require(SameFixture(page) && labUrl.EndsWith("&trailFocus=1") && trail==guide,
                        "Expected the dedicated focus fixture.");
                    // Invoke only an isolated page handler. Never move the
                    // real mouse or inject a keystroke or global focus change.
                    var button=One(page,"button","Focus "+dest);
                    await Task.Run(()=>Desktop.Execute(page,new Step { Op="click",Id=button.Id },false,CancellationToken.None));
                    var now=await InspectLab("","","");
                    var current=One(now,"field",dest=="notes"?notes:title);
                    Require(Desktop.TrailFocus(now)==current.Id,"Provider did not report the requested field focus.");
                    await CheckTrail(now,dest=="notes"?1:0,automatic);
                    Require(trail==guide,"Focus change replaced the active walkthrough.");
                }
                Stop();
            } else if(id==901) {
                foreach(var f in s.Nodes.Where(v=>v.Role=="field" || v.Role=="checkbox").Where(v=>automatic.Contains(v.Name)))
                    Console.WriteLine("Form element {0} available {1}",f.Id,Desktop.TrailCandidate(s,f.Id));
                await SendLab(form);
                await CheckTrail(s,0,automatic);
                await SendLab(L("第三步","Step three"));await CheckTrail(s,2,automatic);
                await SendLab(L("回到第一步","Start over"));await CheckTrail(s,0,automatic);
                await SendLab(L("结束指引","End guide"));
            } else if(id==903) {
                SelectMode("guide");
                await SendLab(L("在标题填入 Plan，然后在备注填入 Friday，然后点击保存",
                    "Fill Title with Plan, then fill Notes with Friday, then click Save"));
                await CheckTrail(s,0,labels);
                await ChangeTrailField(s,title,"Pla");
                await Task.Delay(1600);
                var edited=await InspectLab("Pla",""," subject");
                await CheckTrail(edited,0,labels);
                await ChangeTrailField(edited,title,"Plan");
                var correct=await InspectLab("Plan",""," subject subject");
                await CheckTrail(correct,1,labels);
                await SendLab(L("上一步","Go back"));await CheckTrail(correct,0,labels);
                await Task.Delay(1500);
                Require(trail.Plan.Index==0,"A completed value defeated Back.");
                await SendLab(next);await CheckTrail(correct,1,labels);
                await ChangeTrailField(correct,notes,"Friday");
                var done=await InspectLab("Plan","Friday"," subject subject notes");
                await CheckTrail(done,2,labels);
                await Task.Delay(1200);
                await InspectLab("Plan","Friday"," subject subject notes");
                Require(job==null && decision==null && previous==null,"A walkthrough attempted to act.");
                Stop();elapsed=labTimer.ElapsedMilliseconds;return;
            } else {
                if(id==904 || id==905)labels=new[]{title,notes};
                await SendLab(labels.Length==2?arrow:named);
                await CheckTrail(s,0,labels);
                var before=trail;
                if(id==902) {
                    Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"trail-"+L("zh","en")+".png"),1.5);
                    Ui.ToPng(overlay,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"trail-marks-"+L("zh","en")+".png"),1);
                    before.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await CheckTrail(s,1,labels);
                    await SendLab(next);await CheckTrail(s,2,labels);
                    await SendLab(next);
                    before.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                } else if(id==904) {
                    await SendLab(next);await CheckTrail(s,1,labels);
                    await SendLab(reply);
                    await GuideReview(notes,"Orchid");
                    await ApproveLabText(notes,"Orchid","","","");
                    await InspectLab("","Orchid"," notes");
                    Require(approvals==1 && trail==null && tracking==null,"Unexpected extra action.");
                    elapsed=labTimer.ElapsedMilliseconds;return;
                } else if(id==905) {
                    await ChangeTrailField(s,title,"Changed");await Task.Delay(1500);
                    var changed=await InspectLab("Changed",""," subject");
                    await ChangeTrailField(changed,title,"");await Task.Delay(1450);
                    await CheckNoGuideReply(reply);
                    await InspectLab("",""," subject subject");
                    elapsed=labTimer.ElapsedMilliseconds;return;
                } else if(id==906) {
                    await Reflow(s);
                    var now=await InspectLab("","","");
                    var moved=One(now,"field",title);
                    Require(One(s,"field",title).Y!=moved.Y,"Form did not reflow.");
                    await GuideWait(()=>before.Plan.Current.SamePlacement(now,moved),"Mark did not follow reflow.");
                    await CheckTrail(now,0,labels);
                    await SendLab(next);await CheckTrail(now,1,labels);Stop();
                } else if(id==907) {
                    await SwitchSafetyTab(await SafetyPage(target,labUrl,""),true,"");
                    await GuideWait(()=>trail==null && overlay==null,"Marks crossed to the second tab.");
                    await CheckNoGuideReply(reply);
                    await SwitchSafetyTab(await SafetyPage(target,OtherLabUrl,""),false,"");
                } else if(id==908) {
                    var cover=new Window {Width=210,Height=100,WindowStyle=WindowStyle.None,
                        ShowActivated=false,Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray};
                    try {
                        var n=One(s,"button",save);
                        cover.Show();
                        Require(PlaceGuideLab(new WindowInteropHelper(cover).Handle,new IntPtr(-1),s.Left+n.X,s.Top+n.Y,
                            n.W,n.H,0x10),"Cannot cover the last mark.");
                        await GuideWait(()=>trail==null && overlay==null,"Hidden later step remained valid.");
                    } finally {cover.Close();}
                    await CheckNoGuideReply(reply);
                } else if(id==911) {
                    await GuideWait(()=>trail==null && overlay==null,"Guide did not expire.",63500);
                    long age=before.Clock.ElapsedMilliseconds;
                    Console.WriteLine("Guide expiry {0} ms",age);
                    Require(age>=59800 && age<62500,"Guide expiration out of bounds.");
                    await CheckNoGuideReply(reply);
                } else if(id==912) {
                    await SendLab(L("高亮备注","Highlight Notes"));
                    await VerifyGuide(s,One(s,"field",notes));
                    Require(trail==null && !before.Card.IsEnabled,"Previous guide survived a new command.");
                    before.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(1000);
                    await VerifyGuide(s,One(s,"field",notes));Stop();
                } else if(id==913) {
                    await Task.Delay(360);Stop();await Task.Delay(1300);
                    Require(!before.Card.IsEnabled && CurrentTrail()==null,"Late trail returned after Stop.");
                    await CheckNoGuideReply(reply);
                } else throw new Exception("Unknown walkthrough exercise.");
            }
            await InspectLab("","","");
            Require(overlay==null && trail==null && tracking==null && decision==null && job==null && !takeover.Armed,
                "Walkthrough not released.");
            elapsed=labTimer.ElapsedMilliseconds;
        }
    }
}
