#if !AIRPILOT_DRIVE_LAB || !AIRPILOT_POINTER_LAB
#error This fixture requires a simulated pointer and an assembly without SendInput.
#endif
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    // One new process per private desktop. Replace only the foreground device
    // and hit testing. The real planner, review, lease and motion code still run.
    public static partial class Desktop
    {
        static Target fixtureTarget;
        static Action<uint> observe;
        internal static int MotionMoves,MotionPresses,MotionReleases,MotionChecks;
        internal static PointerSpeed? MotionSpeed;
        internal static long FirstPressMs=-1;
        static readonly Stopwatch motionTime=new Stopwatch();

        internal static void StartPointerFixture(Target t,Action<uint> observer)
        {
            using(var self=Process.GetCurrentProcess()) {
                if(fixtureTarget!=null || !Preferences.Isolated || !FixtureDesktop.PrivateWorker ||
                    typeof(Desktop).GetMethod("SendInput",BindingFlags.Static|BindingFlags.NonPublic)!=null ||
                    t.Name!=self.ProcessName || t.Pid==self.Id || t.Title!="AirPilot  /  "+Ui.L("练习便笺","Practice note"))
                    throw new Exception("Expected a private test window and no native input sender.");
            }
            FixtureDesktop.CheckWindow(new IntPtr(t.Handle),t.Pid);
            fixtureTarget=t;observe=observer;
        }
        internal static bool LabDriveReady(Target t)
        {
            return fixtureTarget!=null && t!=null && t.Handle==fixtureTarget.Handle && t.Pid==fixtureTarget.Pid &&
                t.Born==fixtureTarget.Born && t.Title==fixtureTarget.Title && Current(t);
        }
        static void LabSend(CancellationToken token,Input[] batch)
        {
            token.ThrowIfCancellationRequested();
            var mouse=batch.Single().Payload.Mouse;
            if(batch[0].Type!=0 || mouse.Tag.ToInt64()!=InputTag || observe==null)
                throw new Exception("Invalid simulated mouse event.");
            if(mouse.Flags==0xC001)MotionMoves++;
            else if(mouse.Flags==2) {
                if(MotionPresses==0)FirstPressMs=motionTime.ElapsedMilliseconds;
                MotionPresses++;
            } else if(mouse.Flags==4)MotionReleases++;
            else throw new Exception("Unexpected simulated button.");
            observe(mouse.Flags);
        }
        static Receipt LabPointer(Shot shot,Step step,Node node,CancellationToken stop,PointerSpeed speed,Action authorize)
        {
            if(!LabDriveReady(shot.Target) || node==null || step.Op!="double" || node.Role!="button" ||
                node.Name!=Ui.L("保存","Save") || MotionSpeed!=null)throw new Exception("Unexpected pointer target.");
            MotionSpeed=speed;
            var target=At(shot,node.X+node.W/2,node.Y+node.H/2);
            var cursor=At(shot,shot.Width-40,40);
            var box=new NativeRect { Left=shot.Left,Top=shot.Top,Right=shot.Left+shot.Width,Bottom=shot.Top+shot.Height };
            Action<PointPx> check=p=>{
                if(p.X<box.Left || p.Y<box.Top || p.X>=box.Right || p.Y>=box.Bottom)
                    throw new Exception("Simulated pointer left its window.");
            };
            motionTime.Start();
            RunPointer(step,cursor,target,target,box,speed,check,(previous,p,held)=>{
                if(held || !previous.Equals(cursor))throw new Exception("Unexpected simulated cursor.");
                check(p);
                authorize();
                Send(stop,Mouse(0xC001,Absolute(p.X,shot.Left,shot.Width),Absolute(p.Y,shot.Top,shot.Height)));
                cursor=p;
            },()=>{
                MotionChecks++;
                if(!cursor.Equals(target) || !DriveBinding(shot,ReadTree(shot.Target,stop),step))
                    throw new Exception("Fixture button changed.");
            },p=>{ throw new Exception("Unexpected drag."); },
            speed==PointerSpeed.Fast?new Action<int>(ms=>Pause(ms,stop)):PointerWait(stop),authorize,stop,500);
            return Result(false,"Simulated pointer finished.");
        }
    }

    internal sealed partial class Cockpit
    {
        async Task ProtectedPointerLab(Shot initial)
        {
            Require(SameFixture(initial) && initial.Sensitive && !takeover.Armed &&
                FixtureDesktop.PrivateWorker && shortcuts==null && demo && Preferences.Isolated,
                "Expected a protected private fixture.");
            SelectMode("drive");
            await SendLab(L("双击保存","Double click Save"));
            feed.UpdateLayout();
            Require(job==null && decision==null && !takeover.Armed && approvals==0 &&
                LabNotices().Contains(L("已阻止双击","Double-click blocked")) && Desktop.MotionMoves==0 &&
                Desktop.MotionPresses==0,"A protected target requested or issued a double click. "+LabNotices());
            elapsed=labTimer.ElapsedMilliseconds;
            await InspectLab("","","");
        }

        internal async Task PointerPracticeLab(int id)
        {
            using(var app=FixtureDesktop.StartPractice(Ui.Chinese)) {
                try {
                    var note=await WaitForPractice(app);
                    Select(note);
                    var initial=await InspectPractice(note,"","");
                    Require(!initial.Sensitive,"The private note was protected.");
                    await PointerDriveLab(initial,id);
                    await InspectPractice(note,"","");
                } finally { FinishPractice(app); }
            }
        }

        async Task PointerDriveLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && shortcuts==null &&
                target!=null && initial.Target.Pid==target.Pid && !recording && !live && voice.CaptureReleased && !takeover.Armed &&
                !prefs.Speak && !prefs.AllowBridge && job==null && decision==null &&
                voice.PointerLabSource(labSpeech),"Expected an idle synthetic pointer fixture.");
            var speed=id==1705?PointerSpeed.Fast:id==1706?PointerSpeed.Normal:PointerSpeed.Slow;
            bool spoken=id==1709;
            byte[] pcm=spoken?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,L("改成蓝色","Change to blue"))):null;
            int sound=voice.OnsetVersion;
            Desktop.StartPointerFixture(target,flags=>{
                if(flags==0xC001 && Desktop.MotionMoves==2) {
                    if(id==1708)takeover.Observe(false,512,0);
                    if(spoken)labSpeech.Say(pcm,true);
                }
                if(id==1710 && flags==4 && Desktop.MotionReleases==1)takeover.Observe(true,256,0);
            });
            SelectMode("drive");
            prefs.MouseSpeed=speed;
            string command=L("双击保存","Double click Save");
            try {
                if(spoken) {
                    await BeginHandsFree();
                    labTimer.Start();
                    TypeListeningCommand(command);
                    await WaitLab();
                } else await SendLab(command);
                firstReview=labTimer.ElapsedMilliseconds;
                feed.UpdateLayout();
                var approval=decision;
                string rate=speed==PointerSpeed.Fast?L("快","Fast"):speed==PointerSpeed.Normal?L("常规","Normal"):L("慢","Slow");
                Require(job!=null && approval!=null && proposal!=null && proposal.Op=="double" &&
                    proposal.Id==One(initial,"button",L("保存","Save")).Id && !takeover.Armed && Desktop.MotionMoves==0 &&
                    LabNotices().Contains(L("鼠标速度 · ","Mouse speed · ")+rate),"Missing speed review. "+LabNotices());
                var allow=Elements(feed).OfType<Button>().Single(b=>L("允许接管一次","Allow Drive once").Equals(b.Content));
                var token=job.Token;
                // An in-flight job must keep the selection shown at review.
                prefs.MouseSpeed=speed==PointerSpeed.Fast?PointerSpeed.Slow:PointerSpeed.Fast;
                SwitchClick(allow);
                approvals++;
                Require(approval.Task.IsCompleted && approval.Task.Result && takeover.Armed,"Missing Drive lease.");
                await WaitLab(approval);
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Pointer dispatch case={0} lang={1} speed={2} moves={3} checks={4} downs={5} ups={6} first_down_ms={7} canceled={8}",
                    id,L("zh","en"),Desktop.MotionSpeed,Desktop.MotionMoves,Desktop.MotionChecks,Desktop.MotionPresses,
                    Desktop.MotionReleases,Desktop.FirstPressMs,token.IsCancellationRequested);
                int presses=id<=1707?2:id==1710?1:0;
                Require(job==null && decision==null && !takeover.Armed && Desktop.MotionSpeed==speed &&
                    Desktop.MotionMoves>0 && (speed==PointerSpeed.Fast?Desktop.MotionMoves==1:Desktop.MotionMoves>1) &&
                    Desktop.MotionPresses==presses && Desktop.MotionReleases==presses && Desktop.MotionChecks==presses &&
                    token.IsCancellationRequested==(id>=1708),"Unexpected pointer result. "+LabNotices());
                if(spoken)Require(voice.OnsetVersion>sound && recording && voice.CommandSession(),
                    "A synthetic interruption did not leave the command session open.");
                if(id==1708)Require(Desktop.MotionMoves==2,"A move escaped takeover.");
                if(presses>0)Require(Desktop.FirstPressMs>=PointerPace.HoverMs(speed),"Insufficient time to steer.");
                SwitchClick(allow);
                Require(!takeover.Armed && Desktop.MotionPresses==presses,"Stale Drive approval was reused.");
            } finally { Stop(); }
            await GuideWait(()=>voice.CaptureReleased,"Pointer fixture retained capture.");
        }
    }
}
