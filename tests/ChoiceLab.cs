using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Button CheckChoices(Shot initial)
        {
            feed.UpdateLayout();
            var buttons=initial.Nodes.Where(n=>n.Role=="button" && n.Name==L("检查","Check")).OrderBy(n=>n.X).ToList();
            Require(decision==null && job==null && choicesPending!=null && choicesPending.Horizontal &&
                choicesPending.Ids.SequenceEqual(buttons.Select(n=>n.Id)) && choicePanel.IsVisible &&
                LabNotices().Contains(L("选第二个","Choose the right one")),"No visible numbered choices / "+LabNotices());
            return choicePanel.Children.OfType<Button>().Last();
        }

        async Task CheckSelected(Shot first,bool right)
        {
            var options=first.Nodes.Where(n=>n.Role=="button" && n.Name==L("检查","Check")).OrderBy(n=>n.X).ToArray();
            Require(job!=null && decision!=null && !decision.Task.IsCompleted && proposal!=null &&
                proposal.Op=="click" && Rules.SameControl(options[right?1:0],Rules.Bound(reviewing,proposal)) &&
                choicesPending==null && choicePanel==null && !takeover.Armed,
                "Wrong button, missing review or stale choice / "+LabNotices());
            await InspectLab("","","");
        }

        static System.Collections.Generic.IEnumerable<GlyphRun> ChoiceGlyphs(DrawingGroup group)
        {
            foreach(var child in group.Children) {
                var run=child as GlyphRunDrawing;
                if(run!=null)yield return run.GlyphRun;
                var nested=child as DrawingGroup;
                if(nested!=null)foreach(var item in ChoiceGlyphs(nested))yield return item;
            }
        }
        async Task ChoiceTabLab(Shot initial)
        {
            await SendLab(L("点击检查","Click Check"));
            var old=CheckChoices(initial);
            Require(overlay!=null && overlay.Numbered && !overlay.IsHitTestVisible && !overlay.ShowActivated,
                "Numbered hints missing or receive input.");
            var options=initial.Nodes.Where(n=>n.Role=="button" && n.Name==L("检查","Check")).OrderBy(n=>n.X).ToArray();
            foreach(var item in options)await CheckHighlight(initial,item);
            var layer=overlay;
            var drawing=VisualTreeHelper.GetDrawing(layer);
            Ui.ToPng(layer,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"choice-numbers-"+L("zh","en")+".png"),1.0);
            var badges=Shapes(drawing).Select(s=>s.Geometry).OfType<EllipseGeometry>().OrderBy(e=>e.Center.X).ToArray();
            var labels=ChoiceGlyphs(drawing).OrderBy(g=>g.BaselineOrigin.X).ToArray();
            Require(badges.Length==2 && labels.Length==2,
                "Expected two badges and two numbered labels. Found "+badges.Length+" badges and "+labels.Length+" labels.");
            for(int i=0;i<2;i++) {
                Require(labels[i].GlyphIndices.Count==1 &&
                    labels[i].GlyphIndices[0]==labels[i].GlyphTypeface.CharacterToGlyphMap['1'+i] &&
                    Math.Abs(labels[i].BaselineOrigin.X+labels[i].AdvanceWidths[0]/2-badges[i].Center.X)<2,
                    "Badge glyph or order changed.");
                var point=layer.PointToScreen(badges[i].Center);
                var n=options[i];
                Require(point.X>=initial.Left+n.X && point.X<initial.Left+n.X+n.W &&
                    Math.Abs(point.Y-(initial.Top+n.Y))<10,"Number badge was not attached to its button.");
            }
            var at=labTimer.ElapsedMilliseconds;
            await SwitchSafetyTab(initial,true,"");
            for(int i=0;i<100 && choicesPending!=null;i++)await Task.Delay(25);
            feed.UpdateLayout();
            Require(choicesPending==null && !layer.IsVisible && overlay==null && !old.IsEnabled &&
                LabNotices().Contains(L("候选目标已变化","Choices changed")),"Stale tab numbers survived / "+LabNotices());
            elapsed=labTimer.ElapsedMilliseconds-at;
            old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await SendLab(L("选第二个","Choose the second one"));
            Require(job==null && decision==null && approvals==0 && choicesPending==null &&
                LabNotices().Contains(L("没有可用的对应选项","No matching active choice")),"Orphan reply crossed tabs.");
            await Task.Delay(5000);
            var current=await SafetyPage(target,OtherLabUrl,"");
            await SwitchSafetyTab(current,false,"");
            await InspectLab("","","");
            events="A=Events B=Events";
            Console.WriteLine("Two numbered boxes, two badges. Tab switch to retirement {0} ms.",elapsed);
        }

        async Task ChoiceReplyLab(Shot initial)
        {
            string question=L("点击检查","Click Check"),answer=L("选第二个","Choose the second one");
            using(var port=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                port.Bind(new IPEndPoint(IPAddress.Loopback,0));port.Listen(1);
                prefs.Provider="compatible";
                prefs.Profiles[prefs.Provider]=new ModelConfig{Provider="compatible",Model="unused",Endpoint="http://"+port.LocalEndPoint+"/v1"};
                labTimer.Start();
                foreach(string orphan in new[]{"From Body to Notes","从正文到备注"}) {
                    Dispatch(orphan);await WaitLab();
                    Require(job==null && decision==null && !recent.Contains(orphan) &&
                        LabNotices().Contains(L("没有可用的对应选项","No matching active choice")),"An orphaned direction reached history or planner.");
                }
                string preview=question+"，先让我看一下";
                Dispatch(preview);await WaitLab();CheckChoices(initial);
                Dispatch(answer);await WaitLab();
                Require(decision==null && job==null && overlay!=null && !overlay.Numbered && lastTyped==preview &&
                    recent.First()==preview && !recent.Contains(question) && LabNotices().Contains(L("仅预览","Preview only")),
                    "Answer escalated preview or changed the saved request.");
                await InspectLab("","","");
                foreach(string invalid in new[]{L("选第三个","Option three"),L("选上面的","The top one"),
                        L("选第二个然后保存","Choose the second one then save")}) {
                    Dispatch(question);await WaitLab();
                    CheckChoices(initial);
                    Dispatch(invalid);await WaitLab();
                    Require(job==null && decision==null && choicesPending==null &&
                        LabNotices().Contains(L("没有可用的对应选项","No matching active choice")),"Unclear answer escaped local handling.");
                }
                Dispatch(question);await WaitLab();
                var stale=CheckChoices(initial);
                Stop();
                stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatch(answer);await WaitLab();
                Require(job==null && decision==null && choicesPending==null,"Stopped choices were revived.");
                Dispatch(question);await WaitLab();
                CheckChoices(initial);
                SelectMode("guide");
                Dispatch(answer);await WaitLab();
                Require(job==null && decision==null && overlay==null,"Mode change kept old choices.");
                SelectMode("background");
                Dispatch(question);await WaitLab();
                CheckChoices(initial);
                input.Text=L("选左边那个","Choose the left one");Submit(true);await WaitLab();
                await CheckSelected(initial,false);
                await Review("click",L("检查","Check"),"",true);
                await InspectLab("","","");
                Dispatch(question);await WaitLab();
                var old=CheckChoices(initial);
                recording=live=true;
                try {
                    await SteeringOnset(1);
                    old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(job==null && decision==null && choicesPending==null,"Old selection remained clickable during speech.");
                    SpeechMissed(1);
                    Dispatch(answer);await WaitLab();
                    Require(job==null && decision==null,"A missed phrase revived an old choice.");
                    Dispatch(question);await WaitLab();
                    CheckChoices(initial);
                    await SteeringOnset(2);
                    var change=new Step {Op="set",Id=One(initial,"field",L("标题","Title")).Id,Text="Changed"};
                    await Task.Run(()=>Desktop.Execute(initial,change,false,CancellationToken.None));
                    SpeechReady(2,answer);
                    await WaitLab();
                    Require(job==null && decision==null && LabNotices().Contains(L("候选目标已变化","Choices changed")),
                        "A stale spoken choice reached review.");
                } finally {Stop();}
                var changed=await InspectLab("Changed",""," subject");
                Dispatch(question);await WaitLab();CheckChoices(changed);
                input.Text=answer;Submit(true);await WaitLab();
                var right=changed.Nodes.Where(n=>n.Name==L("检查","Check") && n.Role=="button").OrderBy(n=>n.X).Last();
                Require(decision!=null && proposal!=null && Rules.SameControl(right,Rules.Bound(reviewing,proposal)),
                    "Wrong choice after a fresh question.");
                await InspectLab("Changed",""," subject");
                await Review("click",right.Name);
                await Task.Delay(300);
                await InspectLab("Changed",""," subject right");
                elapsed=labTimer.ElapsedMilliseconds;
                Require(approvals==1 && cancellations==1 && !port.Poll(0,System.Net.Sockets.SelectMode.SelectRead),
                    "Unexpected action or planner connection.");
            }
        }

        async Task SpokenChoiceLab(Shot initial,bool bothSpoken)
        {
            string question=L("点击检查","Click Check");
            string answer=bothSpoken?L("选右侧那个","Choose the right one"):L("选第二个","Choose the second one");
            var questionPcm=bothSpoken?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,question)):null;
            var answerPcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,answer));
            var run=new SpokenRun();
            voice.SpeechStarted+=delegate {run.Starts++;run.Onset=labTimer.ElapsedMilliseconds;};
            voice.Final+=text=>{run.Finals++;run.Final=labTimer.ElapsedMilliseconds;Console.WriteLine("Raw transcript "+text);};
            voice.PhraseMissed+=phrase=>{run.Error="Missed phrase "+phrase;};
            voice.Error+=text=>{run.Error=text;};
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration;
                labTimer.Start();
                if(bothSpoken)await SayLab(run,question,questionPcm);
                else { input.Text=question;Submit(true);await WaitLab(); }
                var old=CheckChoices(initial);
                Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"choice-"+L("zh","en")+".png"),1.5);
                await InspectLab("","","");
                // Drain the first PCM's trailing silence before resetting the
                // playback clock for the second utterance.
                if(bothSpoken)await Task.Delay(Math.Max(0,questionPcm.Length/32+100-(int)labSpeech.elapsed.ElapsedMilliseconds));
                long start=labTimer.ElapsedMilliseconds;
                await SayLab(run,answer,answerPcm);
                long end=start+labSpeech.SpeechEnd;
                firstReview=labTimer.ElapsedMilliseconds-end;
                await CheckSelected(initial,true);
                var current=decision;
                old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(current==decision && !current.Task.IsCompleted,"An old choice displaced the new review.");
                await Review("click",L("检查","Check"));
                await Task.Delay(300);
                await InspectLab("",""," right");
                elapsed=labTimer.ElapsedMilliseconds-end;
                await Task.Delay(5000);
                await InspectLab("",""," right");
                Require(generation==voiceGeneration && run.Finals==(bothSpoken?2:1) && approvals==1 &&
                    live && job==null && decision==null && heardViews.Count==0,"Extra action or changed listening session.");
            } finally {Stop();}
        }
    }
}
