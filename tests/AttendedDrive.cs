// Attended only. A human submits the exact request, approves the real Drive
// card, interrupts the sequence and clicks Stop. Never synthesize a response.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static bool AttendedFront(Target t) { return GetForegroundWindow().ToInt64()==t.Handle; }
        internal static bool AttendedShiftHeld() { return GetAsyncKeyState(0x10)<0; }
    }

    internal sealed partial class Cockpit
    {
        internal bool labAttendedDrive;

        internal async Task AttendedDrive(int number)
        {
#if AIRPILOT_DRIVE_LAB
            await Task.Yield();
            throw new InvalidOperationException("Attended Drive requires the production input backend.");
#else
            Uri pageUri;
            Guid run;
            string fixture=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"..\..\tests\fixtures\lab.html"));
            Require(labAttendedDrive && !labManualTakeover && (number==24 || number==25) &&
                Preferences.Isolated && demo && shortcuts==null && !takeover.Armed && job==null &&
                decision==null && !live && !recording && prefs.Provider=="local" && prefs.Review &&
                target!=null && target.Name=="msedge" && Desktop.Current(target) &&
                Guid.TryParseExact(labRun,"N",out run) && Uri.TryCreate(labUrl,UriKind.Absolute,out pageUri) &&
                pageUri.IsFile && !pageUri.IsUnc && pageUri.Fragment=="" &&
                string.Equals(pageUri.LocalPath,fixture,StringComparison.OrdinalIgnoreCase) &&
                pageUri.Query=="?lang="+L("zh","en")+"&id=A&run="+labRun,
                "Attended Drive requires a private, single-page BrowserLab session.");
            var first=await InspectLab("","","");
            Require(Desktop.CompleteControlTree(first),"Incomplete fixture. Drive test blocked.");
            var operatorPanel=new DriveOperator(this,number==25);
            try { await operatorPanel.Run(); }
            finally { operatorPanel.Dispose(); }
#endif
        }

        sealed class DriveOperator : IDisposable
        {
            readonly Cockpit host;
            readonly Target fixture;
            readonly bool keys;
            readonly string command,value;
            readonly StackPanel bottom, panel=new StackPanel();
            readonly TextBlock cue;
            readonly TextBox editor;
            readonly Stopwatch deadline=Stopwatch.StartNew();
            Shortcuts hooks;
            CancellationToken token;
            RunProgress progress;
            bool submitted,approved,ready,invalid,canStop,stopped,pressed,editorOpen,collectMoves;
            long approvedAt=-1,first=-1,firstMove=-1,lastMove=-1;
            int downs,ups,typed,changes;
            long Now { get { return host.labTimer.ElapsedMilliseconds; } }

            public DriveOperator(Cockpit owner,bool keyboard)
            {
                host=owner; fixture=host.target; keys=keyboard;
                value=keys?"East":"North";
                command=keys?L("在标题填入 East，然后在备注填入 West","Fill Title with East, then fill Notes with West"):
                    L("在标题填入 North，然后点击保存","Fill Title with North, then click Save");
                // Use the existing topmost cockpit for cues. Drive must be free
                // to activate Edge. Never take focus back on an operator's behalf.
                host.Topmost=true;
                host.SelectMode("drive");
                host.header.IsEnabled=false;
                host.prompt.Visibility=Visibility.Collapsed;
                host.feed.Children.Clear();
                host.feed.Children.Add(Ui.Wrap(L("真人接管 · 请独占测试桌面。提交后短时监听键鼠事件类别，不记录键值或坐标。批准整组后 Edge 将获得焦点并逐字输入，请保持静止直到提示。",
                    "Use a dedicated desktop. Submission starts temporary input monitoring without logging keys or coordinates. Group approval brings Edge forward and types. Stay still until the cue.")));
                host.feed.Children.Add(Ui.Wrap(keys?
                    L("提示后按住 Shift 中断。收到下一条提示后松开，再单击独立测试框输入 abc。","At the cue hold Shift to interrupt. Wait for the next cue, release it, then click the separate editor and type abc."):
                    L("提示后持续移动鼠标至少 3 秒，看到停止提示再单击停止。","At the cue keep moving the mouse for at least 3 seconds, until asked to click Stop."),13,Ui.Mint).Margin(0,8,0,8));
                host.feed.Children.Add(Ui.Wrap(command,15,Ui.Ink));
                var request=Ui.Edit(L("手动输入上方原句","Type the request above"));
                request.MaxLength=command.Length+1;
                request.IsUndoEnabled=false; request.AllowDrop=false;
                DataObject.AddPastingHandler(request,(s,e)=>e.CancelCommand());
                host.feed.Children.Add(Ui.InputBox(request).Margin(0,8,0,8));
                var start=Ui.Btn(L("同意监听并提交原句","Monitor input and submit"),null,Ui.Violet,Ui.Ground);
                start.IsEnabled=false;
                request.TextChanged+=delegate { start.IsEnabled=request.Text==command; };
                bool clicked=false;
                start.PreviewMouseLeftButtonDown+=delegate { clicked=true; };
                start.Click+=delegate {
                    if(!clicked || !host.IsActive || submitted || stopped || request.Text!=command)return;
                    submitted=true;
                    start.IsEnabled=false;
                    host.labTimer.Start();
                };
                host.feed.Children.Add(start);
                bottom=(StackPanel)host.footer.Child;
                cue=Ui.Wrap(L("手动输入上方原句并提交。","Type the exact request above and submit."),15,Ui.Mint);
                editor=Ui.Edit(L("独立测试框","Separate test editor"));
                editor.IsUndoEnabled=false; editor.MaxLength=4; editor.IsReadOnly=true; editor.AllowDrop=false;
                InputMethod.SetIsInputMethodEnabled(editor,false);
                DataObject.AddPastingHandler(editor,(s,e)=>e.CancelCommand());
                editor.TextChanged+=delegate {
                    if(!editorOpen || !editor.IsKeyboardFocused || ++changes>3 || changes>typed ||
                        editor.Text!="abc".Substring(0,changes))invalid=true;
                };
                var stop=Ui.Btn(L("停止","Stop"),null,"#AB424E",Ui.Ink);
                bool stopClick=false;
                stop.PreviewMouseLeftButtonDown+=delegate { stopClick=pressed && canStop; };
                stop.Click+=delegate {
                    if(!canStop || !stopClick || !host.IsActive || pressed)invalid=true;
                    stopped=true;
                    stop.IsEnabled=false;
                    host.Stop();
                    if(hooks!=null)hooks.Watch(false);
                    cue.Text=L("已停止监听，正在复查表单…","Monitoring stopped. Rechecking the form…");
                };
                panel.Children.Add(Ui.LineUp(null,stop.Margin(8,0,0,0),cue));
                if(keys)panel.Children.Add(Ui.InputBox(editor).Margin(0,6,0,0));
                bottom.Children.Insert(0,panel);
            }

            // This callback runs inside the production low-level hooks, before
            // Takeover.Observe. Do no UIA work, logging or cancellation here.
            void Observe(bool keyboard,int message,bool injected,bool own)
            {
                bool down=keyboard && (message==256 || message==260);
                bool move=!keyboard && message==512;
                if(own) {
                    if(!approved || first>=0 || !injected || !keyboard || !host.takeover.Armed ||
                        !Desktop.AttendedFront(fixture))invalid=true;
                    if(message==256 && downs==ups && downs<value.Length)downs++;
                    else if(message==257 && downs==ups+1)ups++;
                    else invalid=true;
                    return;
                }
                if(injected) { invalid=true; return; }
                if(!keyboard && (message==513 || message==514))pressed=message==513;
                if(!approved || stopped || (!down && !move && (keyboard ||
                    (message!=513 && message!=516 && message!=519 && message!=522 && message!=523 && message!=526))))return;
                if(first<0) {
                    if(!ready || !host.takeover.Armed || token.IsCancellationRequested ||
                        !Desktop.AttendedFront(fixture) || (keys?!down:!move))invalid=true;
                    first=Now;
                    return;
                }
                if(down && (!keys || !editorOpen || !editor.IsKeyboardFocused || ++typed>3))invalid=true;
                if(!keys && collectMoves && !canStop) {
                    long now=Now;
                    if(!move || now-(lastMove<0?first:lastMove)>900)invalid=true;
                    if(firstMove<0)firstMove=now;
                    lastMove=now;
                }
            }

            async Task Wait(Func<bool> condition,string error)
            {
                while(!condition() && !invalid && !stopped && host.IsVisible && deadline.ElapsedMilliseconds<114000)
                    await Task.Delay(10);
                Require(!invalid && host.IsVisible && deadline.ElapsedMilliseconds<114000 && condition(),error);
            }

            async Task Approval()
            {
                await Wait(()=>submitted,"No manual request.");
                Require(host.target==fixture && host.mode=="drive" && host.job==null && !stopped &&
                    host.shortcuts==null && Desktop.Current(fixture),"Session changed before consent.");
                hooks=new Shortcuts(host,delegate{},delegate{},delegate{},host.QueueStop,host.takeover,false);
                hooks.DriveObserved=Observe;
                host.shortcuts=hooks;
                Require(hooks.Watch(true),"Both real takeover hooks are required.");
                host.feed.IsEnabled=false;
                cue.Text=L("正在核对前台计划…","Checking the Drive plan…");
                host.Dispatch(command);
                await host.WaitLab();
                host.firstReview=Now;
                host.feed.UpdateLayout();
                var consent=host.decision;
                var scene=host.reviewing;
                var step=host.proposal;
                Require(consent!=null && host.job!=null && host.target==fixture && host.SameFixture(scene) &&
                    Desktop.CompleteControlTree(scene) && step!=null && step.Op=="set" && step.Text==value &&
                    Rules.Bound(scene,step)==One(scene,"field",L("标题","Title")),"Wrong first Drive step.");
                token=host.job.Token;
                var second=keys?new Step {Op="set",Id=One(scene,"field",L("备注","Notes")).Id,Text="West"}:
                    new Step {Op="click",Id=One(scene,"button",L("保存","Save")).Id};
                var rows=Elements(host.feed).OfType<TextBlock>();
                Require(rows.Any(b=>b.Text=="1    "+host.Description(scene,step)+"\n2    "+host.Description(scene,second)),
                    "Unexpected group approval details.");
                var buttons=Elements(host.feed).OfType<Button>().ToArray();
                var all=buttons.SingleOrDefault(b=>b.Content as string==L("允许前台连续执行 2 步","Drive all 2 steps"));
                Require(all!=null,"Continuous Drive unavailable. A per-step approval cannot prove takeover.");
                buttons.Single(b=>b.Content as string==L("允许接管一次","Allow Drive once")).IsEnabled=false;
                var fresh=await host.InspectLab("","","");
                Require(!invalid && !stopped && host.decision==consent && !consent.Task.IsCompleted &&
                    Rules.StillBound(scene,fresh,step) && Rules.StillBound(scene,fresh,second),"Review became stale.");
                bool fromMouse=false;
                all.PreviewMouseLeftButtonDown+=delegate { fromMouse=pressed; };
                all.Click+=delegate {
                    progress=host.sequenceProgress;
                    if(invalid || approved || !fromMouse || pressed || !host.IsActive || !host.takeover.Armed ||
                        progress==null || host.sequenceLength!=2 || host.decision!=consent || token.IsCancellationRequested) {
                        invalid=true; host.Stop(); return;
                    }
                    approved=true; host.approvals++; approvedAt=Now;
                    cue.Text=L("保持静止，等待提示…","Stay still until the cue…");
                };
                cue.Text=L("核对两步后，单击「允许前台连续执行 2 步」。","Review both steps and click Drive all 2 steps.");
                host.feed.IsEnabled=true;
                await Wait(()=>approved || consent.Task.IsCompleted || host.decision!=consent,"No physical group approval.");
                Require(approved && await consent.Task && !stopped,"Review canceled or expired.");
            }

            async Task Interrupt()
            {
                await Wait(()=>host.job==null || host.status.Text.StartsWith("2 / 2"),"No verified handoff.");
                Require(host.job!=null && !token.IsCancellationRequested && host.takeover.Armed && host.decision==null &&
                    host.sequenceProgress==progress && progress.Verified==1 && !progress.Uncertain && host.previous!=null &&
                    host.previous.Text==value && downs==value.Length && ups==downs && Desktop.AttendedFront(fixture),
                    "Step one requires verified foreground input and an armed second step.");
                ready=true;
                cue.Text=keys?L("现在按住 Shift","Hold Shift now"):L("现在持续移动鼠标","Keep moving the mouse now");
                await Wait(()=>first>=0 || host.job==null || progress.Uncertain,"No physical interruption.");
                Require(first>=0 && token.IsCancellationRequested && !host.takeover.Armed && !progress.Uncertain,
                    "Input did not cancel the original job before step two.");
                if(keys)Require(Desktop.AttendedShiftHeld(),"Hold Shift for the keyboard interruption.");
                await host.WaitLab();
                host.feed.UpdateLayout();
                Require(host.job==null && host.decision==null && host.previous==null && progress.Verified==1 &&
                    !progress.Uncertain && host.LabNotices().Contains(L("已停止。","Stopped.")) &&
                    host.LabNotices().Contains(progress.Summary(Ui.Chinese)),"Missing stop or verified-prefix report.");
                // Refresh unhooks when the job ends. Count the whole follow-up
                // interval only after the same real observer has been rearmed.
                Require(hooks.Watch(true),"Cannot observe the operator's follow-up.");
                if(keys) {
                    cue.Text=L("松开 Shift，单击下方测试框，键入 abc。","Release Shift. Click the editor below and type abc.");
                    await Wait(()=>!Desktop.AttendedShiftHeld(),"Shift was not released.");
                    editorOpen=true; editor.IsReadOnly=false;
                    await Wait(()=>typed==3 && changes==3 && editor.Text=="abc","Expected exactly three manual characters.");
                    editor.IsReadOnly=true;
                } else {
                    collectMoves=true;
                    await Wait(()=>firstMove>=0 && lastMove-firstMove>=3000,"Expected three seconds of continuous movement.");
                }
                canStop=true;
                cue.Text=L("现在单击停止","Click Stop now");
                await Wait(()=>stopped,"Missing manual Stop click.");
            }

            public async Task Run()
            {
                await Approval();
                await Interrupt();
                string log=string.Concat(Enumerable.Repeat(" subject",value.Length));
                await host.InspectLab(value,"",log);
                host.elapsed=Now;
                await Task.Delay(5000);
                await host.InspectLab(value,"",log);
                Require(!invalid && deadline.ElapsedMilliseconds<=120000 && host.target==fixture &&
                    host.job==null && host.decision==null && !host.takeover.Armed && host.previous==null &&
                    host.approvals==1 && host.cancellations==0 && progress.Verified==1 && !progress.Uncertain &&
                    downs==value.Length && ups==downs && (!keys || (typed==3 && changes==3 && editor.Text=="abc")),
                    "Late action, altered editor, timeout or unexpected approval.");
            }

            public void Dispose()
            {
                if(host.job!=null)host.Stop();
                if(hooks!=null) {
                    hooks.DriveObserved=null;
                    if(host.shortcuts==hooks)host.shortcuts=null;
                    hooks.Dispose();
                }
                bottom.Children.Remove(panel);
                host.events=(keys?"attended-drive-shift-then-editor":"attended-drive-mouse")+
                    " / tagged_down_up="+downs+"/"+ups+" / approval_ms="+
                    (approvedAt<0?-1:approvedAt-host.firstReview)+" / interrupt_ms="+first+
                    (keys?" / editor_keys="+typed:" / movement_ms="+(firstMove<0?-1:lastMove-firstMove))+
                    " / "+host.events;
            }
        }
    }
}
