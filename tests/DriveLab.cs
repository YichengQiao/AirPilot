#if AIRPILOT_DRIVE_LAB
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    // This assembly has no system input sender. Verify the exact key records
    // at the last boundary and emulate delivery only in the disposable form.
    public static partial class Desktop
    {
        static Shot page;
        static Node title,notes;
        static string run;
        static Action<int> sent;
        internal static int LabBatches;

        internal static void PrepareDriveLab(Shot s,string nonce,Node a,Node b,Action<int> after)
        {
            if(typeof(Desktop).GetMethod("SendInput",BindingFlags.Static|BindingFlags.NonPublic)!=null ||
                !Preferences.Isolated || s.Target.Name!="msedge" || !s.Target.Title.Contains(nonce) ||
                nonce.Length!=32 || LabBatches!=0)throw new Exception("Unsafe lab assembly or target.");
            page=s; title=a; notes=b; run=nonce; sent=after;
            var frame=Frames.GetOrCreateValue(s);
            Console.WriteLine("Drive fixture: sensitive={0} incomplete={1} protected={2} panes={3} foreground={4}",
                s.Sensitive,frame.Incomplete,frame.NoArtwork,frame.Panes.Count,
                GetForegroundWindow().ToInt64()==s.Target.Handle);
        }
        internal static bool LabDriveReady(Target t)
        {
            return page!=null && t!=null && t.Pid==page.Target.Pid && t.Born==page.Target.Born &&
                t.Handle==page.Target.Handle && t.Title.Contains(run) && Current(t);
        }
        static void LabSend(CancellationToken token,Input[] records)
        {
            token.ThrowIfCancellationRequested();
            if(!LabDriveReady(page.Target) || (records.Length!=2 && records.Length!=4))
                throw new Exception("Unexpected input batch.");
            string value="";
            for(int i=0;i<records.Length;i++) {
                var k=records[i].Payload.Keyboard;
                if(records[i].Type!=1 || k.Key!=0 || k.Flags!=(i%2==0?4u:6u) || k.Tag.ToInt64()!=InputTag ||
                    (i%2==1 && k.Scan!=records[i-1].Payload.Keyboard.Scan))throw new Exception("Invalid tagged key pair.");
                if(i%2==0)value+=(char)k.Scan;
            }
            if(value.Length==2?!char.IsSurrogatePair(value,0):char.IsSurrogate(value[0]))
                throw new Exception("Split surrogate.");
            var focus=AutomationElement.FocusedElement;
            string id=string.Join(",",focus.GetRuntimeId());
            if(id!=title.RuntimeKey && id!=notes.RuntimeKey)throw new Exception("Unexpected field.");
            GuardElement(page,focus,token);
            var pattern=Pattern<ValuePattern>(focus,ValuePattern.Pattern);
            string next=pattern.Current.Value+value;
            EnsureForeground(page,token);
            token.ThrowIfCancellationRequested();
            pattern.SetValue(next);
            sent(Interlocked.Increment(ref LabBatches));
        }
        internal static void LabChangeFocus()
        {
            var other=Reference(page,notes.Id).Element;
            GuardElement(page,other,CancellationToken.None);
            EnsureForeground(page,CancellationToken.None);
            other.SetFocus();
        }
    }

    internal sealed partial class Cockpit
    {
        async Task DriveSignal(Shot first,int id)
        {
            Require(SameFixture(first) && demo && shortcuts==null && Preferences.Isolated,"Private run required.");
            bool save=id==324 || id==330 || id==336;
            string value=save?"North":id==335?"中😀文":"East";
            var a=One(first,"field",L("标题","Title"));
            var b=One(first,"field",L("备注","Notes"));
            Desktop.PrepareDriveLab(first,labRun,a,b,batchIndex=>{
                if(batchIndex==2 && id==327)takeover.Interrupt();
                if(batchIndex==2 && id==329)Desktop.LabChangeFocus();
            });
            Activate();
            SelectMode("drive");
            await SendLab(id==335?L("在标题填入 中😀文，然后在备注填入 West","Fill Title with 中😀文, then fill Notes with West"):
                save?L("在标题填入 North，然后点击保存","Fill Title with North, then click Save"):
                L("在标题填入 East，然后在备注填入 West","Fill Title with East, then fill Notes with West"));
            firstReview=labTimer.ElapsedMilliseconds;
            feed.UpdateLayout();
            Require(LabNotices().Contains("msedge · PID "+target.Pid+" · "+L("本地文件","Local file")),
                "Missing destination identity.");
            if(id==326)Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                Ui.Chinese?"drive-zh.png":"drive-en.png"),1.5);
            var old=decision;
            var label=id==331 || id==334?L("允许接管一次","Allow Drive once"):
                L("允许前台连续执行 2 步","Drive all 2 steps");
            var button=Elements(feed).OfType<Button>().SingleOrDefault(x=>label.Equals(x.Content));
            Require(old!=null && job!=null && button!=null && SameFixture(reviewing) && proposal.Id==a.Id &&
                proposal.Text==value && !takeover.Armed,"Drive review missing / "+LabNotices());
            var token=job.Token;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            approvals++;
            Require(takeover.Armed && old.Task.IsCompleted && old.Task.Result,"Did not arm in approval callback.");
            if(id==328 || id==331) {
                takeover.Observe(true,256,0);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!takeover.Armed && token.IsCancellationRequested,"Stale approval was reused.");
            }
            if(id==324 || id==325 || id==337) {
                for(int i=0;i<1000 && job!=null && !status.Text.StartsWith("2 / 2");i++)await Task.Delay(10);
                Require(job!=null && decision==null && takeover.Armed && previous!=null && previous.Text==value &&
                    status.Text.StartsWith("2 / 2") && sequenceProgress.Verified==1,
                    "No verified first step / "+LabNotices());
                if(id==337)await Task.Run(()=>Desktop.LabChangeFocus());
                else takeover.Observe(id==325,id==325?256:512,0);
                if(id!=337)Require(token.IsCancellationRequested && !takeover.Armed,"Late simulated stop.");
            }
            await WaitLab(old);
            if(id==334) {
                Require(job!=null && decision!=null && proposal.Id==b.Id && proposal.Text=="West" &&
                    !takeover.Armed && sequenceProgress==null && Desktop.LabBatches==0,"Single approval widened.");
                await InspectLab(value,""," subject");
                var next=decision;
                feed.UpdateLayout();
                var cancel=Elements(feed).OfType<Button>().Single(x=>L("取消","Cancel").Equals(x.Content));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                cancellations++;
                await WaitLab(next);
                Require(job==null && !takeover.Armed && previous==null && Desktop.LabBatches==0,"Late second step.");
                await InspectLab(value,""," subject");
                elapsed=labTimer.ElapsedMilliseconds;
                events="single-approval / "+events;
                return;
            }
            string message=LabNotices();
            Require(job==null && decision==null && !takeover.Armed && sequenceProgress==null,"Task still active / "+message);
            if(id==324 || id==325 || id==327 || id==328 || id==331)
                Require(token.IsCancellationRequested && previous==null && message.Contains(L("已停止。","Stopped.")),
                    "Missing cancellation / "+message);
            if(id==328 || id==331)value="";
            bool partial=id==327 || id==329 || id==332 || id==333;
            if(partial)value="Ea";
            string second=id==326 || id==335?"West":id==333?"Changed":"";
            int count=value.Count(c=>!char.IsLowSurrogate(c));
            // The page emits a nested notes event before the subject listener
            // returns. It is not a third emulated keyboard batch.
            string log=id==333?" subject notes subject":string.Concat(Enumerable.Repeat(" subject",count))+
                string.Concat(Enumerable.Repeat(" notes",second.Length))+(id==330?" save":"");
            Require(Desktop.LabBatches==count+(id==333?0:second.Length),"Wrong input count / "+message);
            if(partial)Require(message.Contains(L("可能已发出","may have been sent")) &&
                previous==null,"Uncertain write not reported / "+message);
            if(id==324 || id==325 || id==330 || id==336 || id==337)Require(message.Contains(L("已核验 1 步","Verified 1 of 2")) &&
                previous==null,"Wrong verified count / "+message);
            if(id==326 || id==335)Require(previous!=null && previous.Text==second,"Missing verified second step / "+message);
            if(id==336 || id==337)Require(!token.IsCancellationRequested && message.Contains(
                id==336?"Button covered or changed":"Keyboard focus changed"),"Wrong stop reason / "+message);
            if(id==330)Require(message.Contains(L("第 2 步已发出","Step 2 was sent.")),"Missing button warning.");
            elapsed=labTimer.ElapsedMilliseconds;
            await InspectLab(value,second,log);
            if(id==324 || id==325 || id==336 || id==337 || partial) {
                await Task.Delay(5000);
                await InspectLab(value,second,log);
            }
            events="emulated-input / "+events;
        }
    }
}
#endif
