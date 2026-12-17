// The automatic path exercises cancellation only. It never installs a hook
// and cannot supply a passing manual result for parity 24 or 25.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal bool labManualTakeover;

        // This window is also the independent editor for case 25. It never
        // activates another application or sends input to the desktop.
        sealed class TakeoverOperator : IDisposable
        {
            readonly Cockpit host;
            readonly bool keyboard;
            readonly Window window;
            readonly TextBox editor;
            readonly TextBlock cue;
            readonly Button begin;
            Shortcuts hooks;
            bool started,ready,invalid,closed,canStop,stopped;
            long first=-1,lastMove=-1;
            int downs,changes;

            public TakeoverOperator(Cockpit owner,bool keys,string command)
            {
                host=owner; keyboard=keys;
                window=new Window { Width=500,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
                    WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=true,ShowActivated=false,
                    Background=Ui.B(Ui.Ground),Title=L("AirPilot · 人工接管测试","AirPilot · Manual takeover test") };
                var stack=new StackPanel { Margin=new Thickness(20) };
                window.Content=stack;
                stack.Children.Add(Ui.Wrap(command,16,Ui.Ink));
                stack.Children.Add(Ui.Wrap(L("仅操作本测试窗口。批准后短时监听键鼠事件类型。不会记录按键内容或指针坐标。请先保持静止，看到提示再立即操作。",
                    "Use only this test window. After approval, input types are monitored briefly. No key contents or pointer coordinates are logged. Stay still until the cue, then act immediately.")).Margin(0,10,0,6));
                stack.Children.Add(Ui.Wrap(keys?L("提示后直接在下方键入 abc，再点击停止。","At the cue, type abc below, then click Stop."):
                    L("提示后持续移动鼠标至少 3 秒，再点击停止。","At the cue, keep moving the mouse for at least 3 seconds, then click Stop.")));
                cue=Ui.Wrap(L("等待批准","Awaiting approval"),18,Ui.Mint);
                stack.Children.Add(cue.Margin(0,14,0,10));
                editor=new TextBox { FontSize=19,IsReadOnly=true,IsUndoEnabled=false,MaxLength=4,
                    Visibility=keys?Visibility.Visible:Visibility.Collapsed };
                InputMethod.SetIsInputMethodEnabled(editor,false);
                DataObject.AddPastingHandler(editor,(s,e)=>e.CancelCommand());
                editor.TextChanged+=delegate {
                    if(!ready || ++changes>3 || editor.Text!="abc".Substring(0,changes))invalid=true;
                };
                stack.Children.Add(editor.Margin(0,0,0,12));
                begin=Ui.Btn(L("批准两步并开始","Approve both steps and start"),Begin,Ui.Mint,Ui.Ground);
                stack.Children.Add(Ui.Row(begin,Ui.Btn(L("停止","Stop"),End,Ui.Line).Margin(10,0,0,0)));
                window.Closed+=delegate { closed=true; if(!stopped) End(); };
                window.Deactivated+=delegate { if(started && !stopped) End(); };
            }

            void Begin()
            {
                if(started || stopped || !window.IsActive)return;
                started=true;
                begin.IsEnabled=false;
                if(keyboard && !editor.Focus())invalid=true;
                cue.Text=L("请保持静止…","Stay still…");
            }

            void End()
            {
                if(stopped)return;
                if(!canStop || !window.IsActive)invalid=true;
                stopped=true;
                if(hooks!=null)hooks.Watch(false);
                host.Stop();
            }

            public async Task Prepare()
            {
                window.Show();
                for(int i=0;i<900 && !started && !stopped && host.decision!=null;i++)await Task.Delay(50);
                Require(started && !stopped && !invalid && window.IsActive,"Manual test not started or lost focus.");
                // Do not register global hotkeys. The real production hook forwards
                // categories to Observe before it signals the active job's token.
                hooks=new Shortcuts(host,delegate{},delegate{},delegate{},host.QueueStop,host.takeover,false);
                hooks.InputObserved=Observe;
                Require(hooks.Watch(true),"Both takeover hooks are required.");
            }

            void Observe(bool key,int message,bool injected)
            {
                if(stopped || invalid || canStop)return;
                bool down=key && (message==256 || message==260);
                bool move=!key && message==512;
                if(!down && !move && (key || (message!=513 && message!=516 && message!=519 &&
                    message!=522 && message!=523 && message!=526)))return;
                long now=host.labTimer.ElapsedMilliseconds;
                if(injected || !ready) { invalid=true; return; }
                if(first<0) {
                    if(!host.takeover.Armed || (keyboard?!down:!move)) { invalid=true; return; }
                    first=now;
                }
                if(down)downs++;
                if(move) {
                    if(lastMove>=0 && now-lastMove>900)invalid=true;
                    lastMove=now;
                }
            }

            public void Signal()
            {
                Require(!invalid && !stopped && window.IsActive && (!keyboard || editor.IsKeyboardFocused),
                    "Input before step one was verified, or the editor lost focus.");
                ready=true;
                editor.IsReadOnly=false;
                cue.Text=keyboard?L("现在键入 abc","Type abc now"):L("现在持续移动鼠标","Keep moving the mouse now");
            }

            public async Task Confirm(CancellationToken token)
            {
                for(int i=0;i<750 && !stopped && !invalid;i++) {
                    if(first<0 && host.job==null)break;
                    if(first>=0 && !token.IsCancellationRequested) { invalid=true; break; }
                    if(!canStop && first>=0 && host.job==null && (keyboard?
                        downs==3 && changes==3 && editor.Text=="abc":lastMove-first>=3000 && downs==0)) {
                        canStop=true;
                        cue.Text=L("现在点击停止","Click Stop now");
                    }
                    await Task.Delay(20);
                }
                Require(!invalid && stopped && canStop && token.IsCancellationRequested &&
                    (!keyboard || (downs==3 && changes==3 && editor.Text=="abc")),
                    "Manual takeover was early, late, injected, incomplete, or did not cancel the running sequence.");
                Console.WriteLine("Manual {0}, first observed event {1} ms",keyboard?"keyboard":"mouse",first);
            }

            public void Dispose()
            {
                if(hooks!=null)hooks.Dispose();
                stopped=true;
                if(!closed)window.Close();
            }
        }

        async Task RunTakeover(Button all,TakeoverOperator participant,bool keys,string value)
        {
            if(participant!=null)await participant.Prepare();
            var consent=decision;
            Require(consent!=null && job!=null && all==GroupButton() && all.IsEnabled &&
                !consent.Task.IsCompleted && !job.IsCancellationRequested,"The original two-step approval expired.");
            var token=job.Token;
            if(participant!=null)Console.WriteLine("Manual approval wait {0} ms",labTimer.ElapsedMilliseconds-firstReview);
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            approvals++;
            for(int i=0;i<800 && job!=null && !(takeover.Armed && status.Text.StartsWith("2 / 2"));i++)
                await Task.Delay(10);
            Require(consent.Task.IsCompleted && await consent.Task && decision==null && job!=null &&
                !token.IsCancellationRequested && takeover.Armed && previous!=null && previous.Text==value &&
                status.Text.StartsWith("2 / 2"),"No uninterrupted handoff after the verified first edit.");
            if(participant!=null) {
                participant.Signal();
                await participant.Confirm(token);
            } else {
                // Simulate exactly one cancellation signal, not hardware, a typed
                // string, or a second approval. The first write and checks are real.
                takeover.Observe(keys,keys?256:512,0);
                Require(token.IsCancellationRequested && !takeover.Armed,"The simulated signal did not cancel synchronously.");
                await WaitLab();
                if(!keys)await Task.Delay(3000);
                Stop();
            }
            await WaitLab();
            Require(token.IsCancellationRequested && !takeover.Armed && job==null && decision==null &&
                approvals==1 && cancellations==0 && LabNotices().Contains(L("已停止。","Stopped.")),
                "No explicit stop after takeover / "+LabNotices());
        }

        internal async Task TakeoverLab(Shot first,int id)
        {
            Require((id==24 || id==25) && SameFixture(first) && mode=="background" && demo && shortcuts==null,
                "Expected a private local BrowserLab session.");
            bool keys=id==25;
            string kind=labManualTakeover?"manual":"simulated-signal";
            string command=keys?L("在标题填入 East，然后在备注填入 West","Fill Title with East, then fill Notes with West"):
                L("在标题填入 North，然后点击保存","Fill Title with North, then click Save");
            string value=keys?"East":"North";
            Console.WriteLine("Takeover {0} / {1}",id,kind);
            try {
                await SendLab(command);
                firstReview=labTimer.ElapsedMilliseconds;
                feed.UpdateLayout();
                var all=GroupButton();
                Require(decision!=null && all!=null && SameFixture(reviewing) && proposal!=null &&
                    proposal.Op=="set" && proposal.Text==value &&
                    Rules.Bound(reviewing,proposal)==One(reviewing,"field",L("标题","Title")),
                    "Expected one approval for the complete plan / "+LabNotices());
                var second=keys?new Step {Op="set",Id=One(reviewing,"field",L("备注","Notes")).Id,Text="West"}:
                    new Step {Op="click",Id=One(reviewing,"button",L("保存","Save")).Id};
                Require(LabNotices().Contains("1    "+Description(reviewing,proposal)+"\n2    "+Description(reviewing,second)),
                    "The two approved steps do not match the fixture.");
                await InspectLab("","","");
                using(var participant=labManualTakeover?new TakeoverOperator(this,keys,command):null)
                    await RunTakeover(all,participant,keys,value);
                await InspectLab(value,""," subject");
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(5000);
                await InspectLab(value,""," subject");
                Require(job==null && decision==null && !takeover.Armed && approvals==1,"Unexpected late approval.");
            } finally {
                if(job!=null)Stop();
                events=kind+" / "+events;
            }
        }
    }
}
