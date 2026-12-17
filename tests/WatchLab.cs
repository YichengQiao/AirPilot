// Watch the disposable Edge fixture. Read the real page event log after
// each edit, including simulated user changes during review.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task WatchDecision(bool approve,string expected)
        {
            feed.UpdateLayout();
            if(!approve)Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "watch-review-"+L("zh","en")+".png"),1.5);
            var old=decision;
            Require(job!=null && old!=null && !old.Task.IsCompleted && !takeover.Armed &&
                LabNotices().Contains(L("写入后的完整内容","Full result")+Environment.NewLine+expected),
                "Missing explicit review of the new value / "+LabNotices());
            if(firstReview<0)firstReview=labTimer.ElapsedMilliseconds;
            string label=approve?L("确认执行","Run once"):L("取消","Cancel");
            var button=Elements(feed).OfType<Button>().Single(b=>b.Content as string==label);
            if(approve)approvals++;else cancellations++;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitLab(old);
            Require(job==null && decision==null && old.Task.IsCompleted && await old.Task==approve,
                "Watch requested an additional action or changed the decision.");
        }

        async Task WatchCopyLab(Shot first,bool spoken)
        {
            string words=L("等代号变化后，把新代号填入备注","After the code changes, copy the new code to Notes");
            long onset=-1,final=-1;
            byte[] audio=null;
            try {
                if(spoken) {
                    audio=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,words));
                    voice.SpeechStarted+=delegate { onset=labTimer.ElapsedMilliseconds; };
                    voice.Final+=s=> { final=labTimer.ElapsedMilliseconds;Console.WriteLine("Transcript "+s); };
                    await OpenLabSpeech();
                }
                var timer=One(first,"button",L("四秒后换代号","Change code in 4s"));
                var click=new Step { Op="click",Id=timer.Id };
                await Task.Run(()=>Desktop.Execute(first,click,false,CancellationToken.None));
                labTimer.Start();
                if(spoken)labSpeech.Say(audio);else Dispatch(words);
                for(int i=0;i<700 && decision==null;i++) {
                    if((!spoken || final>=0) && job==null)break;
                    await Task.Delay(20);
                }
                if(spoken) {
                    Console.WriteLine("Onset {0} ms, speech end {1} ms, final {2} ms",onset,labSpeech.SpeechEnd,final);
                    Require(onset>=0 && onset<4000 && final>onset && heardViews.Count==0 && live,
                        "No valid voice onset before the timed change.");
                }
                Require(decision!=null && !LabNotices().Contains("K7"),"Expected a review of M4 / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                var changed=await InspectLab("",""," timer");
                await CheckHighlight(changed,One(changed,"field",L("备注","Notes")));
                await WatchDecision(true,"M4");
                await InspectLab("","M4"," timer notes");
                Require(previous!=null && previous.Text=="M4" && approvals==1 && cancellations==0 &&
                    LabNotices().Contains(L("已写入并读回核对。","Copied and verified.")),
                    "Unverified watch result / "+LabNotices());
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Reads {0}, subscribed={1}, event wakes={2}",watchReads,watchRegistered,watchEvents);
                await Task.Delay(1000);
                await InspectLab("","M4"," timer notes");
            } finally { Stop(); }
        }

        async Task StartFieldWatch()
        {
            Require(job==null && decision==null,"Unexpected pending watch.");
            Dispatch(L("等标题变化后，把新值填入备注","When Title changes, put the new value in Notes"));
            await WaitForWatch();
        }
        async Task WaitForWatch()
        {
            for(int i=0;i<250 && job!=null && !status.Text.Contains(L("正在等待变化","Watching for a change"));i++)
                await Task.Delay(20);
            Require(job!=null && decision==null && status.Text.Contains(L("正在等待变化","Watching for a change")),
                "Missing local watch / "+LabNotices());
        }

        async Task ChangeFixture(Shot scene,bool title,string value)
        {
            string name=title?L("标题","Title"):L("备注","Notes");
            var edit=new Step { Op="set",Id=One(scene,"field",name).Id,Text=value };
            Require(SameFixture(scene) && (await Task.Run(()=>Desktop.Execute(scene,edit,false,CancellationToken.None))).Verified,
                "Fixture edit failed.");
        }

        async Task WatchTypingLab(Shot first)
        {
            labTimer.Start();
            await StartFieldWatch();
            var sample=One(first,"button","Enter sample city");
            await Task.Run(()=>Desktop.Execute(first,new Step { Op="click",Id=sample.Id },false,CancellationToken.None));
            await WaitLab();
            feed.UpdateLayout();
            firstReview=labTimer.ElapsedMilliseconds;
            Require(decision!=null && LabNotices().Contains(L("写入后的完整内容","Full result")+Environment.NewLine+"Paris"),
                "Offered an incomplete or missing field while input was still arriving / "+LabNotices());
            string log=" subject subject subject subject subject";
            await InspectLab("Paris","",log);
            await WatchDecision(true,"Paris");
            await InspectLab("Paris","Paris",log+" notes");
            Require(approvals==1 && job==null && previous!=null && previous.Text=="Paris","Repeated or unverified copy.");
            elapsed=labTimer.ElapsedMilliseconds;
        }

        async Task WatchSpeechEditLab(Shot first)
        {
            // Inject speech boundaries only. The first edit happens before
            // the transcript, the second while the source is settling.
            string command=L("等标题变化后，把新值填入备注","When Title changes, put the new value in Notes");
            recording=live=true;
            labTimer.Start();
            try {
                await SteeringOnset(1);
                await ChangeFixture(first,true,"P");
                var partial=await InspectLab("P",""," subject");
                SpeechReady(1,command);
                await WaitForWatch();
                await ChangeFixture(partial,true,"Paris");
                await WaitLab();
                await InspectLab("Paris",""," subject subject");
                await WatchDecision(true,"Paris");
                var done=await InspectLab("Paris","Paris"," subject subject notes");
                elapsed=labTimer.ElapsedMilliseconds;

                await SteeringOnset(2);
                await ChangeFixture(done,true,"Porto");
                var temporary=await InspectLab("Porto","Paris"," subject subject notes subject");
                SpeechReady(2,command);
                await WaitForWatch();
                await ChangeFixture(temporary,true,"Paris");
                await WaitLab();
                Require(decision==null && job==null && approvals==1 && LabNotices().Contains(L("来源已恢复","Source reverted")) &&
                    live && heardViews.Count==0,"Reversion incorrectly reached review / "+LabNotices());
                await InspectLab("Paris","Paris"," subject subject notes subject subject");
            } finally { Stop(); }
        }

        async Task WatchSafetyLab(Shot first)
        {
            labTimer.Start();
            await SendLab(L("等标题变化后，把新值填入标题","When Title changes, put the new value in Title"));
            Require(job==null && decision==null && LabNotices().Contains(L("同一窗口指定","in this window")),
                "A self-copy escaped local refusal.");
            await StartFieldWatch();
            feed.UpdateLayout();
            var stopWatch=Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("停止等待","Stop waiting"));
            Require(stopWatch.IsVisible && stopWatch.IsEnabled && LabNotices().Contains(L("变化后先请你确认","Review before writing")),
                "The local watch did not explain or expose cancellation.");
            Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "watch-wait-"+L("zh","en")+".png"),1.5);
            stopWatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitLab();
            await ChangeFixture(first,true,"A");
            await Task.Delay(500);
            var current=await InspectLab("A",""," subject");
            Require(job==null && decision==null && overlay==null,"Stopped watch resumed.");

            SelectMode("preview");
            await StartFieldWatch();
            await ChangeFixture(current,true,"B");
            await WaitLab();
            current=await InspectLab("B",""," subject subject");
            Require(job==null && decision==null && overlay!=null && LabNotices().Contains("B"),
                "Missing preview without approval.");
            await CheckHighlight(current,One(current,"field",L("备注","Notes")));
            SelectMode("background");

            await StartFieldWatch();
            await ChangeFixture(current,true,"C");
            await WaitLab();
            await WatchDecision(false,"C");
            current=await InspectLab("C",""," subject subject subject");
            await StartFieldWatch();
            await ChangeFixture(current,true,"D");
            await WaitLab();
            current=await InspectLab("D",""," subject subject subject subject");
            await ChangeFixture(current,true,"E");
            await WatchDecision(true,"D");
            Require(LabNotices().Contains(L("来源已变化","Source changed")),"Approved an obsolete source.");
            string log=" subject subject subject subject subject";
            current=await InspectLab("E","",log);

            await StartFieldWatch();
            await ChangeFixture(current,false,"Manual");
            await WaitLab();
            Require(decision==null && job==null && LabNotices().Contains(L("观察目标已变化","Watched target changed")),
                "Destination edit did not end the watch.");
            current=await InspectLab("E","Manual",log+" notes");
            await StartFieldWatch();
            await ChangeFixture(current,true,"F");
            await WaitLab();
            current=await InspectLab("F","Manual",log+" notes subject");
            await ChangeFixture(current,false,"Preserve");
            await WatchDecision(true,"F");
            Require(LabNotices().Contains(L("字段已变化","A field changed")) && previous==null,
                "Destination drift during approval was not refused.");
            await InspectLab("F","Preserve",log+" notes subject notes");
            elapsed=labTimer.ElapsedMilliseconds;
            await Task.Delay(1000);
            await InspectLab("F","Preserve",log+" notes subject notes");
            Require(job==null && decision==null && overlay==null && approvals==2 && cancellations==1,
                "Unexpected late watch action.");
        }
    }
}
