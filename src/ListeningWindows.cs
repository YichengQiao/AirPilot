using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // A different window gets a new command session. Only the recognizer
        // configuration survives, never a phrase, an edit or an approval.
        VoiceRoute commandRoute;
        WindowSwitch windowSwitch;
        sealed class WindowSwitch
        {
            internal VoiceRoute Route;
            internal Target From;
            internal int Selection,Sequence,Generation;
            internal bool Pending;
            internal CheckBox ReturnOption;
            internal Target Origin;
        }

        static bool SwitchRequest(string text)
        {
            if(string.IsNullOrWhiteSpace(text) || text.Length>60)return false;
            switch(text.Trim().TrimEnd('。','.','!','！','?','？').TrimEnd().ToLowerInvariant()) {
                case "切换窗口":case "换个窗口":case "切换应用":case "换个应用":
                case "switch window":case "switch windows":case "switch apps":
                case "change windows":case "change window":return true;
                default:return false;
            }
        }

        void EndWindowSwitch()
        {
            if(windowSwitch==null)return;
            windowSwitch.Route=null;
            windowSwitch=null;
        }

        bool CurrentSwitch(WindowSwitch item)
        {
            return item!=null && item==windowSwitch && item.Route!=null && !quitting && !recording &&
                item.From==target && item.Selection==selectionGeneration && item.Sequence==dispatchSequence &&
                item.Generation==voiceGeneration && input.Text.Length==0 && !takeover.Armed;
        }

        async void ChooseListeningWindow(bool typed=false,int phrase=0)
        {
            if(!live || !recording || heldMic || LiveInputActive || quitting ||
                commandRoute==null || !voice.CommandSession(phrase))return;
            if(!typed && input.Text.Length!=0) {
                status.Text=L("请先处理输入框里的指令。","Finish your draft before switching.");return;
            }
            if(takeover.Armed || (job!=null && !job.IsCancellationRequested &&
                (decision==null || decision.Task.IsCompleted))) {
                status.Text=L("请先停止当前操作，再切换窗口。","Stop the current action before switching.");return;
            }
            if(typed)input.Clear();
            var item=new WindowSwitch { From=target, Route=commandRoute };
            Stop();
            lastTyped="";
            item.Selection=selectionGeneration;
            item.Sequence=dispatchSequence;
            item.Generation=voiceGeneration;
            windowSwitch=item;
            try {
                // The old task owns its own finalizer. It must finish before
                // a new task can acquire the same controls or recording slot.
                for(int wait=0;wait<160 && (job!=null || speechRead!=null || !voice.CaptureReleased);wait++) {
                    await Task.Delay(25);
                    if(!CurrentSwitch(item))return;
                }
                if(!CurrentSwitch(item))return;
                if(job!=null || speechRead!=null || !voice.CaptureReleased) {
                    EndWindowSwitch();
                    Notice(L("上一个窗口仍在结束操作。聆听已停止，请稍后重新选择。",
                        "The previous window is still busy. Listening stopped. Choose again shortly."),true);
                    return;
                }
                Popup(L("切换窗口 · 已暂停聆听","Switch windows · Listening paused"),item);
                item.Selection=selectionGeneration;
                pop.Children.Add(Ui.Wrap(L("选择窗口会重新开启麦克风。返回则保持停止，旧指令不会继续。",
                    "Choosing a window restarts the microphone. Back keeps it off. Earlier commands are canceled."),
                    13,Ui.Soft).Margin(3,4,3,10));
                var waiting=Ui.Txt(L("正在查找可见窗口…","Finding visible windows…"),13,Ui.Muted);
                pop.Children.Add(waiting);
                var windows=await Task.Run(availableWindows);
                if(!CurrentSwitch(item) || !picker)return;
                pop.Children.Remove(waiting);
                var eligible=windows.Select(WindowChoice).Where(w=>w!=null).ToList();
                var origin=eligible.FirstOrDefault(w=>SameWindowChoice(w,item.From));
                if(origin!=null && eligible.Any(w=>w.Handle!=origin.Handle)) {
                    item.Origin=origin;
                    string permission=L("配对两个窗口，聆听时可说「切回上一个窗口」。明确要求复制到配对窗口时，才在本机读取另一端字段。每次写入都要单独确认。",
                        "Pair for this session. Say “Switch back to the previous window”. Only an explicit copy to the paired window reads its fields locally. Review each write separately.");
                    item.ReturnOption=new CheckBox { Name="AllowWindowReturn", IsChecked=false,
                        Content=Ui.Wrap(permission,13,Ui.Ink),Foreground=Ui.B(Ui.Ink),
                        HorizontalContentAlignment=HorizontalAlignment.Stretch };
                    AutomationProperties.SetName(item.ReturnOption,permission);
                    pop.Children.Add(item.ReturnOption.Margin(3,0,3,5));
                    pop.Children.Add(Ui.Wrap(L("原窗口 · ","From · ")+WindowScope(origin),12,Ui.Muted).Margin(22,0,3,10));
                }
                foreach(var copy in eligible)AddWindowChoice(item,copy);
                if(eligible.Count==0)pop.Children.Add(Ui.Wrap(L("没有可核实的窗口，请返回后重试。",
                    "No eligible windows. Go back and try again."),13,Ui.Muted));
            } catch(Exception) {
                if(!CurrentSwitch(item))return;
                HidePicker();
                Notice(L("无法列出窗口，聆听已停止。","Could not list windows. Listening stopped."),true);
            }
        }

        // Pin both switch and one-time copy choices to the listed window.
        // A later click never looks up an entry by caption or ordinal.
        Target WindowChoice(Target candidate)
        {
            if(candidate==null || candidate.Handle==0 || candidate.Pid<=0 || candidate.Born<=0 ||
                !DictationLine.VisibleLine(WindowLabel(candidate.Title),510) || !DictationLine.VisibleLine(candidate.Name,128) ||
                (calc!=null && calc.Owns(candidate)))return null;
            return new Target { Handle=candidate.Handle,Pid=candidate.Pid,Born=candidate.Born,
                Title=candidate.Title,Name=candidate.Name };
        }

        // Edge inserts a zero-width space in its own caption. Show a real
        // word break, but leave the identity used by CheckCopySource intact.
        static string WindowLabel(string caption) { return (caption??"").Replace('\u200b',' '); }

        static string WindowId(Target window,string origin=null)
        {
            var app=DictationLine.VisibleLine(window.Name,128)?Short(window.Name,22):L("应用","App");
            return app+" · PID "+window.Pid+(origin==null?"":" · "+origin)+" · 0x"+window.Handle.ToString("X");
        }

        // A tab can change its caption after the picker closes. Never let
        // caption formatting change the identity line on an approval.
        static string WindowTitle(Target window)
        {
            return SafeTitle(window.Title);
        }

        static string SafeTitle(string title)
        {
            var caption=WindowLabel(title);
            return DictationLine.VisibleLine(caption,510)?caption:L("标题无法安全显示","Title unavailable");
        }

        static string WindowScope(Target window,string origin=null)
        {
            return WindowId(window,origin)+"\n"+Short(WindowTitle(window),70);
        }

        void ShowTargetName(Target window)
        {
            targetName.Text=window==null?L("选择要协助的窗口","Choose a window"):WindowTitle(window);
            AutomationProperties.SetHelpText(targetButton,window==null?"":WindowScope(window));
        }

        void AddWindowChoice(WindowSwitch item,Target choice)
        {
            bool same=item.From!=null && item.From.Handle==choice.Handle && item.From.Pid==choice.Pid &&
                item.From.Born==choice.Born;
            string action=same?L("原窗口 · 继续聆听","Resume here"):L("切换并聆听","Switch & listen");
            string id=WindowId(choice);
            string caption=WindowTitle(choice);
            var label=new StackPanel();
            label.Children.Add(Ui.Txt(caption,13,Ui.Ink,true));
            label.Children.Add(Ui.Txt(id,11,Ui.Muted).Margin(0,4,0,0));
            var row=Ui.LineUp(null,Ui.Txt(action,12,Ui.Mint,true).Margin(9,0,0,0),label);
            var button=Ui.Btn(row,()=>ResumeInWindow(item,choice),Ui.Panel,Ui.Ink,60,12,
                action+" · "+caption+" · "+id);
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Tag=choice.Handle;
            pop.Children.Add(button.Margin(0,0,0,6));
        }

        void ResumeInWindow(WindowSwitch item,Target choice)
        {
            if(!CurrentSwitch(item) || item.Pending || !picker || job!=null || decision!=null)return;
            item.Pending=true;
            try {
                // Native identity and caption only. Do not inspect either
                // window's controls or start audio while listing candidates.
                Desktop.CheckCopySource(choice);
                Target other=item.ReturnOption!=null && item.ReturnOption.IsChecked==true &&
                    item.Origin.Handle!=choice.Handle?item.Origin:null;
                if(other!=null) {
                    if(!SameWindowChoice(other,item.From))throw new InvalidOperationException();
                    Desktop.CheckCopySource(other);
                }
                if(!CurrentSwitch(item) || !picker)return;
                var route=item.Route;
                Select(choice);
                if(quitting || target!=choice || job!=null || input.Text.Length!=0 || recording)return;
                BeginVoice(true,null,route);
                if(other!=null && recording && live && target==choice && voice.CommandSession()) {
                    windowPair=new ListeningPair { Here=WindowChoice(choice),There=other,Generation=voiceGeneration };
                    ShowWindowPair();
                }
            } catch(Exception) {
                Stop();
                Notice(L("窗口已变化或无法恢复聆听，请重新选择。",
                    "The window changed or listening could not resume. Choose again."),true);
            }
        }
    }
}
