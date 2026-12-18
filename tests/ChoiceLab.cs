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
        sealed class ChoiceEvidence
        {
            internal Button Last;
            internal Shot Scene;
            internal Node[] Options;
            internal string Stamp;
        }

        static bool SameChoiceMember(Shot first,Node a,Shot shown,Node b)
        {
            // Only the snapshot-local ordinal may change before the question.
            // Never use a matching caption or screen position alone as identity.
            return !string.IsNullOrEmpty(a.RuntimeKey) && a.RuntimeKey==b.RuntimeKey &&
                first.Nodes.Count(n=>n.RuntimeKey==a.RuntimeKey)==1 &&
                shown.Nodes.Count(n=>n.RuntimeKey==b.RuntimeKey)==1 &&
                a.Role==b.Role && a.Name==b.Name && a.Enabled && b.Enabled && a.Editable==b.Editable &&
                !a.ValueClipped && !b.ValueClipped && a.ValueHash==b.ValueHash && a.Value==b.Value &&
                a.X==b.X && a.Y==b.Y && a.W==b.W && a.H==b.H && a.W>0 && a.H>0;
        }

        async Task<ChoiceEvidence> CheckChoices(Shot initial)
        {
            feed.UpdateLayout();
            var list=choicesPending;
            Require(SameFixture(initial) && Desktop.CompleteControlTree(initial) && !string.IsNullOrEmpty(initial.Surface),
                "Missing initial choice fixture or incomplete control tree.");
            Require(list!=null && list.Active && !list.CopyQuestion && list.Horizontal && list.Ids!=null &&
                list.Ids.Length==2 && list.Ids[0]!=list.Ids[1],"Expected two horizontal choices.");
            // Browser chrome can add controls between startup and Clarify.
            // A fresh read is evidence only if it reproduces the pending stamp,
            // including all IDs and values. Never update or retry the question.
            var shown=initial;
            if(Desktop.ChoiceStamp(initial)!=list.Stamp)
                shown=await Snapshot(initial.Target,false,CancellationToken.None);
            Require(SameFixture(shown) && Desktop.CompleteControlTree(shown) && shown.Surface==initial.Surface &&
                shown.Target.Name==initial.Target.Name && shown.Target.Title==initial.Target.Title &&
                shown.Sensitive==initial.Sensitive && shown.Left==initial.Left && shown.Top==initial.Top &&
                shown.Width==initial.Width && shown.Height==initial.Height,"Choice page or window changed.");
            Require(Desktop.ChoiceStamp(shown)==list.Stamp,"Cannot reproduce the pending choice snapshot.");
            string label=L("检查","Check");
            var before=initial.Nodes.Where(n=>n.Role=="button" && n.Name==label).OrderBy(n=>n.X).ToArray();
            var buttons=shown.Nodes.Where(n=>n.Role=="button" && n.Name==label).OrderBy(n=>n.X).ToArray();
            Require(before.Length==2 && buttons.Length==2 && buttons[0].X+buttons[0].W<=buttons[1].X &&
                list.Ids.SequenceEqual(buttons.Select(n=>n.Id)),"Wrong choice count, order or snapshot IDs.");
            for(int i=0;i<2;i++)
                Require(SameChoiceMember(initial,before[i],shown,buttons[i]),"Choice identity or state changed.");
            if(before[0].Id!=buttons[0].Id || before[1].Id!=buttons[1].Id)
                Console.WriteLine("Choice ordinals changed before the question. Both runtime identities and positions verified.");
            Require(decision==null && job==null && choicesPending==list && list.Active &&
                choicePanel!=null && choicePanel.IsVisible && choicePanel.Children.OfType<Button>().Count()==2 &&
                LabNotices().Contains(L("选第二个","Choose the right one")),"Numbered choice panel unavailable.");
            return new ChoiceEvidence { Last=choicePanel.Children.OfType<Button>().Last(), Scene=shown,
                Options=buttons, Stamp=list.Stamp };
        }

        async Task CheckSelected(ChoiceEvidence choices,bool right,string title="",string log="")
        {
            Require(job!=null && decision!=null && !decision.Task.IsCompleted && proposal!=null &&
                SameFixture(reviewing) && Desktop.CompleteControlTree(reviewing) &&
                Desktop.ChoiceStamp(reviewing)==choices.Stamp && proposal.Op=="click" &&
                Rules.SameControl(choices.Options[right?1:0],Rules.Bound(reviewing,proposal)) &&
                choicesPending==null && choicePanel==null && !takeover.Armed,
                "Wrong button, missing review or stale choice.");
            await InspectLab(title,"",log);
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
            var proof=await CheckChoices(initial);
            var old=proof.Last;
            Require(overlay!=null && overlay.Numbered && !overlay.IsHitTestVisible && !overlay.ShowActivated,
                "Numbered hints missing or receive input.");
            var options=proof.Options;
            foreach(var item in options)await CheckHighlight(proof.Scene,item);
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
            await SwitchSafetyTab(proof.Scene,true,"");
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

        async Task ChoicePreviewLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && demo && Preferences.Isolated && shortcuts==null &&
                SameFixture(initial) && mode=="background" && !recording && !takeover.Armed &&
                (id>=535 && id<=537),"Expected a private preview fixture.");
            bool cover=id==536,changed=id==537;
            if(!labTimer.IsRunning)labTimer.Start();
            SelectMode("preview");
            await SendLab(L("点击检查","Click Check"));
            var proof=await CheckChoices(initial);
            await SendLab(L("选第二个","Choose the second one"));
            Require(mode=="preview" && decision==null && job==null &&
                LabNotices().Contains(L("仅预览","Preview only")),"Selection bypassed Preview.");
            await InspectLab("","","");
            var entry=Elements(feed).OfType<Button>().Single(b=>
                b.Content as string==L("切换到后台并重新预览","Review in Background"));
            Window blocker=null;
            try {
                if(changed) {
                    var edit=new Step { Op="set",Id=One(proof.Scene,"field",L("标题","Title")).Id,Text="Changed" };
                    await Task.Run(()=>Desktop.Execute(proof.Scene,edit,false,CancellationToken.None));
                    var now=await InspectLab("Changed",""," subject");
                    Require(Desktop.ChoiceStamp(now)!=proof.Stamp &&
                        Rules.StillBound(proof.Scene,now,new Step {Id=proof.Options[1].Id}),
                        "Expected only the page context to change.");
                }
                if(cover) {
                    // Only the unchosen control is covered. A check of the
                    // selected button alone would still permit the review.
                    blocker=CoverChoice(proof.Scene,proof.Options[0]);
                    Require(await Task.Run(()=>!Desktop.GuideVisible(proof.Scene,proof.Options[0].Id,CancellationToken.None)
                        && Desktop.GuideVisible(proof.Scene,proof.Options[1].Id,CancellationToken.None)),
                        "The first control alone should be obscured.");
                }
                int before=Volatile.Read(ref Desktop.PanelOcclusions);
                SwitchClick(entry);
                await WaitLab();
                Require(mode=="background" && approvals==0 && !takeover.Armed,"Unexpected review promotion.");
                if((decision==null)!=(cover || changed) || (cover && Volatile.Read(ref Desktop.PanelOcclusions)==before))
                    Console.WriteLine("Choice preview case={0} review={1} occlusions={2} notices={3}",
                        id,decision!=null,Volatile.Read(ref Desktop.PanelOcclusions)-before,LabNotices());
                if(changed) {
                    Require(job==null && decision==null && LabNotices().Contains(L("预览后窗口或内容已变化","The preview changed")),
                        "A page edit survived numbered preview promotion.");
                } else if(cover) {
                    Require(job==null && decision==null && Volatile.Read(ref Desktop.PanelOcclusions)>before &&
                        LabNotices().Contains(L("候选目标已变化","Choices changed")),
                        "A preview forgot its group when promoted to Background.");
                } else {
                    await CheckSelected(proof,true);
                    await Review("click",proof.Options[1].Name);
                }
            } finally { if(blocker!=null)blocker.Close(); }
            await Task.Delay(500);
            await InspectLab(changed?"Changed":"","",changed?" subject":cover?"":" right");
            elapsed=labTimer.ElapsedMilliseconds;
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
                Dispatch(preview);await WaitLab();await CheckChoices(initial);
                Dispatch(answer);await WaitLab();
                Require(decision==null && job==null && overlay!=null && !overlay.Numbered && lastTyped==preview &&
                    recent.First()==preview && !recent.Contains(question) && LabNotices().Contains(L("仅预览","Preview only")),
                    "Answer escalated preview or changed the saved request.");
                await InspectLab("","","");
                foreach(string invalid in new[]{L("选第三个","Option three"),L("选上面的","The top one"),
                        L("选第二个然后保存","Choose the second one then save")}) {
                    Dispatch(question);await WaitLab();
                    await CheckChoices(initial);
                    Dispatch(invalid);await WaitLab();
                    Require(job==null && decision==null && choicesPending==null &&
                        LabNotices().Contains(L("没有可用的对应选项","No matching active choice")),"Unclear answer escaped local handling.");
                }
                Dispatch(question);await WaitLab();
                var stale=(await CheckChoices(initial)).Last;
                Stop();
                stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatch(answer);await WaitLab();
                Require(job==null && decision==null && choicesPending==null,"Stopped choices were revived.");
                Dispatch(question);await WaitLab();
                await CheckChoices(initial);
                SelectMode("guide");
                Dispatch(answer);await WaitLab();
                Require(job==null && decision==null && overlay==null,"Mode change kept old choices.");
                SelectMode("background");
                Dispatch(question);await WaitLab();
                var left=await CheckChoices(initial);
                input.Text=L("选左边那个","Choose the left one");Submit(true);await WaitLab();
                await CheckSelected(left,false);
                await Review("click",L("检查","Check"),"",true);
                await InspectLab("","","");
                Dispatch(question);await WaitLab();
                var old=(await CheckChoices(initial)).Last;
                recording=live=true;
                try {
                    await SteeringOnset(1);
                    old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(job==null && decision==null && choicesPending==null,"Old selection remained clickable during speech.");
                    SpeechMissed(1);
                    Dispatch(answer);await WaitLab();
                    Require(job==null && decision==null,"A missed phrase revived an old choice.");
                    Dispatch(question);await WaitLab();
                    var current=(await CheckChoices(initial)).Scene;
                    await SteeringOnset(2);
                    var title=One(current,"field",L("标题","Title"));
                    Require(SameChoiceMember(initial,One(initial,"field",title.Name),current,title),
                        "Title field changed before the deliberate fixture edit.");
                    var change=new Step {Op="set",Id=title.Id,Text="Changed"};
                    await Task.Run(()=>Desktop.Execute(current,change,false,CancellationToken.None));
                    SpeechReady(2,answer);
                    await WaitLab();
                    Require(job==null && decision==null && LabNotices().Contains(L("候选目标已变化","Choices changed")),
                        "A stale spoken choice reached review.");
                } finally {Stop();}
                var changed=await InspectLab("Changed",""," subject");
                Dispatch(question);await WaitLab();
                var fresh=await CheckChoices(changed);
                input.Text=answer;Submit(true);await WaitLab();
                await CheckSelected(fresh,true,"Changed"," subject");
                await Review("click",fresh.Options[1].Name);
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
                var proof=await CheckChoices(initial);
                var old=proof.Last;
                Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"choice-"+L("zh","en")+".png"),1.5);
                await InspectLab("","","");
                // Drain the first PCM's trailing silence before resetting the
                // playback clock for the second utterance.
                if(bothSpoken)await Task.Delay(Math.Max(0,questionPcm.Length/32+100-(int)labSpeech.elapsed.ElapsedMilliseconds));
                long start=labTimer.ElapsedMilliseconds;
                await SayLab(run,answer,answerPcm);
                long end=start+labSpeech.SpeechEnd;
                firstReview=labTimer.ElapsedMilliseconds-end;
                await CheckSelected(proof,true);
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
