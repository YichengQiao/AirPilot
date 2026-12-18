// A private WPF window covers one of two identical buttons on the dedicated
// Edge page. Nothing moves, edits the page or sends physical input.
using System;
using System.Diagnostics;
using System.Linq;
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
        static Window CoverChoice(Shot scene,Node button)
        {
            var cover=new Window { Width=120,Height=60,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
                ShowActivated=false,Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray };
            try {
                cover.Show();
                var handle=new WindowInteropHelper(cover).Handle;
                using(var process=Process.GetCurrentProcess())FixtureDesktop.CheckWindow(handle,process.Id);
                Require(PlaceGuideLab(handle,new IntPtr(-1),scene.Left+button.X,scene.Top+button.Y,
                    button.W,button.H,0x10),"Could not cover only the second choice.");
                return cover;
            } catch { cover.Close();throw; }
        }

        async Task CheckChoiceCover(Shot scene,Node[] buttons,bool covered)
        {
            // These independent probes must not supply the application's
            // occlusion evidence. Run them outside the measured interval.
            bool valid=await Task.Run(()=>Desktop.GuideVisible(scene,buttons[0].Id,CancellationToken.None) &&
                Desktop.GuideVisible(scene,buttons[1].Id,CancellationToken.None)!=covered);
            Require(valid,"Unexpected visibility of the two fixture buttons.");
        }

        void CheckChoiceNumbers(Overlay layer,ChoiceEvidence proof)
        {
            Require(layer.Numbered && layer.Painted && layer.InPlace && !layer.ShowActivated && !layer.IsHitTestVisible,
                "Missing or interactive choice markers.");
            var drawing=VisualTreeHelper.GetDrawing(layer);
            var badges=Shapes(drawing).Select(s=>s.Geometry).OfType<EllipseGeometry>().OrderBy(b=>b.Center.X).ToArray();
            var glyphs=ChoiceGlyphs(drawing).OrderBy(g=>g.BaselineOrigin.X).ToArray();
            Require(badges.Length==2 && glyphs.Length==2,"The choice layer did not render both numbers.");
            for(int i=0;i<2;i++) {
                var g=glyphs[i];
                var p=layer.PointToScreen(badges[i].Center);
                var n=proof.Options[i];
                Require(g.GlyphIndices.Count==1 && g.GlyphIndices[0]==g.GlyphTypeface.CharacterToGlyphMap['1'+i] &&
                    Math.Abs(g.BaselineOrigin.X+g.AdvanceWidths[0]/2-badges[i].Center.X)<2 &&
                    p.X>=proof.Scene.Left+n.X && p.X<proof.Scene.Left+n.X+n.W &&
                    Math.Abs(p.Y-(proof.Scene.Top+n.Y))<10,"A number did not match its button.");
            }
        }

        async Task ChoiceVisibilityLab(Shot initial,int id)
        {
            Require((id>=518 && id<=524 || id==533 || id==534) && demo && Preferences.Isolated && FixtureDesktop.PrivateWorker &&
                shortcuts==null && !recording && !takeover.Armed && !LiveInputActive && prefs.Provider=="local" &&
                mode=="background" && job==null && decision==null && overlay==null && choicesPending==null &&
                approvals==0 && cancellations==0 && SameFixture(initial) && Desktop.CompleteControlTree(initial),
                "Expected an idle, isolated Edge choice fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(initial.Target.Handle),initial.Target.Pid);
            string question=L("点击检查","Click Check"),answer=L("选第二个","Choose the second one");
            var buttons=initial.Nodes.Where(n=>n.Role=="button" && n.Name==L("检查","Check")).OrderBy(n=>n.X).ToArray();
            Require(buttons.Length==2 && buttons[0].X+buttons[0].W<=buttons[1].X,"Missing distinct choice targets.");
            await CheckChoiceCover(initial,buttons,false);
            Window cover=null;
            Overlay layer=null;
            Button[] old=null;
            bool success=id==521 || id==533;
            bool painted=false,reviewed=false;
            EventHandler render=(s,e)=>{
                if(overlay!=null && overlay.Numbered && overlay.Painted && overlay.IsVisible)painted=true;
                if(decision!=null)reviewed=true;
            };
            CompositionTarget.Rendering+=render;
            try {
                int before=Volatile.Read(ref Desktop.PanelOcclusions);
                long started=0,answerAge=-1;
                if(id==518) {
                    cover=CoverChoice(initial,buttons[1]);
                    await CheckChoiceCover(initial,buttons,true);
                    before=Volatile.Read(ref Desktop.PanelOcclusions);
                }
                await SendLab(question);
                if(id==518) {
                    await Task.Delay(250);
                    Require(!painted && overlay==null && choicePanel==null && choicesPending==null &&
                        decision==null && !reviewed,"A covered choice was offered or drawn.");
                } else {
                    await GuideWait(()=>overlay!=null && overlay.Numbered && overlay.Painted && overlay.InPlace &&
                        choicePanel!=null && choicePanel.IsVisible,"Missing the initial numbered choice layer.",2000);
                    var proof=await CheckChoices(initial);
                    layer=overlay;
                    CheckChoiceNumbers(layer,proof);
                    var panel=choicePanel;
                    old=panel.Children.OfType<Button>().ToArray();
                    var pending=choicesPending;
                    if(id==533 || id==534) {
                        // The former 8.5 s overlay timer must not separate the
                        // numbers from the still-active question and its rows.
                        await Task.Delay(9050);
                        Require(pending.Age.ElapsedMilliseconds>=9000 && choicesPending==pending && overlay==layer &&
                            layer.IsVisible && choicePanel==panel && panel.Children.OfType<Button>().SequenceEqual(old) &&
                            panel.Children.OfType<TextBlock>().Any(t=>t.IsVisible && t.Text.Contains(L("选第二个","Choose the right one"))),
                            "The original question, hint or numbered controls did not last nine seconds.");
                        var same=await CheckChoices(proof.Scene);
                        Require(same.Stamp==proof.Stamp && same.Last==old[1],"The original choice binding changed.");
                        CheckChoiceNumbers(layer,proof);
                        foreach(var row in old)CheckListeningButton(row);
                        await InspectLab("","","");
                    }
                    if(success || id==522) {
                        if(id==533) {
                            answerAge=pending.Age.ElapsedMilliseconds;
                            SwitchClick(old[1]);
                            await WaitLab();
                        } else await SendLab(answer);
                        var consent=decision;
                        var allow=SteeringApproval();
                        firstReview=labTimer.ElapsedMilliseconds;
                        allow.BringIntoView();
                        if(success) {
                            // Check immediately, before the independent page read can
                            // outlast the double-click guard. RaiseEvent bypasses WPF's
                            // disabled-button hit test and exercises the handler itself.
                            var card=(StackPanel)((FrameworkElement)allow.Parent).Parent;
                            var details=card.Children.OfType<ScrollViewer>().Single().Content as TextBlock;
                            Require(details!=null && details.Text.StartsWith(L("第 2 项","Option 2")+" · ",StringComparison.Ordinal) &&
                                consent!=null && !consent.Task.IsCompleted && !allow.IsEnabled,
                                "The review omitted the chosen number or was immediately executable.");
                            SwitchClick(allow);
                            Require(decision==consent && !consent.Task.IsCompleted && approvals==0 && !takeover.Armed,
                                "A rapid second click penetrated the approval guard.");
                        }
                        await CheckSelected(proof,true);
                        await GuideWait(()=>allow.IsEnabled && allow.IsVisible && allow.IsLoaded,"Approval not ready.");
                        CheckListeningButton(allow);
                        Require(!layer.IsVisible && decision==consent && !consent.Task.IsCompleted &&
                            approvals==0 && GroupButton()==null,"Selection alone authorized an invocation.");
                        before=Volatile.Read(ref Desktop.PanelOcclusions);
                        started=labTimer.ElapsedMilliseconds;
                        if(id==522)cover=CoverChoice(proof.Scene,proof.Options[1]);
                        SwitchClick(allow);
                        await WaitLab(consent);
                        Require(consent.Task.IsCompleted && decision==null && job==null &&
                            (id==522 || consent.Task.Result),"The independent review did not settle.");
                        if(consent.Task.Result)approvals++;
                        SwitchClick(allow);
                    } else {
                        if(id==523)CheckListeningButton(old[0]);
                        before=Volatile.Read(ref Desktop.PanelOcclusions);
                        started=labTimer.ElapsedMilliseconds;
                        if(id==534) {
                            // Age is a real Stopwatch. Observe this same list until
                            // its original deadline, without replacing or renewing it.
                            started-=pending.Age.ElapsedMilliseconds;
                            await GuideWait(()=>!pending.Active || choicesPending!=pending || choicePanel!=panel ||
                                overlay!=layer || !layer.IsVisible || old.Any(b=>!b.IsEnabled) || decision!=null,
                                "The original choice lifetime did not end.",63000);
                            Require(!pending.Active && pending.Age.ElapsedMilliseconds>=60000,
                                "The choice was retired before the full sixty-second deadline.");
                        } else if(id==524)layer.Close();
                        else cover=CoverChoice(proof.Scene,proof.Options[1]);
                        if(id==520 || id==523) {
                            // One dispatcher turn: no timer or asynchronous
                            // visibility proof between covering #2 and picking #1.
                            answerAge=pending.Age.ElapsedMilliseconds;
                            Require(answerAge<700 && choicesPending==pending && old[0].IsEnabled && layer.IsVisible,
                                "The immediate selection missed the first polling interval.");
                            if(id==520) { input.Text=L("选第一个","Choose the first one");Submit(true); }
                            else SwitchClick(old[0]);
                            await WaitLab();
                        }
                        await GuideWait(()=>decision!=null || (job==null && choicesPending==null && choicePanel==null &&
                            !layer.IsVisible && overlay==null),"The invalidated choice group stayed on screen.");
                        Require(!reviewed && decision==null && choicesPending==null && choicePanel==null &&
                            !layer.IsVisible && overlay==null && old.All(b=>!b.IsEnabled),
                            "An obscured or undrawn group could still select a button.");
                    }
                }
                elapsed=labTimer.ElapsedMilliseconds-started;
                int seen=Volatile.Read(ref Desktop.PanelOcclusions)-before;
                if(cover!=null) {
                    // A real page click (even on a failed run) must be
                    // visible in the evidence before the cover is lifted.
                    var coveredScene=await InspectLab("","","");
                    Require(initial.Surface==coveredScene.Surface && Desktop.CompleteControlTree(coveredScene),
                        "The covered page changed independently of the occlusion.");
                    Require(seen>0,"The product never observed the covering window.");
                    await CheckChoiceCover(initial,buttons,true);
                    cover.Close();cover=null;
                    await CheckChoiceCover(initial,buttons,false);
                }
                if(old!=null)foreach(var retired in old)SwitchClick(retired);
                if(!success && id!=522) {
                    await SendLab(answer);
                    Require(LabNotices().Contains(L("没有可用的对应选项","No matching active choice")),
                        "An old number revived the choices.");
                }
                await Task.Delay(1000);
                Require(job==null && decision==null && choicesPending==null && choicePanel==null &&
                    (overlay==null || !overlay.Numbered) && !takeover.Armed && !recording &&
                    (success?approvals==1:id==522?approvals<=1:!reviewed && approvals==0),
                    "A late approval, action or choice survived retirement.");
                await InspectLab("","",success?" right":"");
                Console.WriteLine("Choice visibility case={0} lang={1} age_at_answer_ms={2} elapsed_ms={3} occlusions={4} events=[{5}]",
                    id,L("zh","en"),answerAge,elapsed,seen,events);
            } finally {
                CompositionTarget.Rendering-=render;
                if(cover!=null)cover.Close();
            }
        }
    }
}
