using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        partial void OnTaskStopped(bool spoken);

        bool ListeningForCommands
        {
            get { return recording && live && !heldMic && !LiveInputActive && commandRoute!=null; }
        }
        bool CanSendDraft
        {
            get { return liveSubmit==null && (LiveInputActive || !recording || ListeningForCommands) && !string.IsNullOrWhiteSpace(input.Text); }
        }

        void RefreshSend()
        {
            bool stop=liveSubmit!=null || ((job!=null || recording) && !CanSendDraft);
            send.Visibility=ListeningForCommands && stop ? Visibility.Collapsed : Visibility.Visible;
            string tip=liveSubmit!=null?L("取消发送并保留草稿","Cancel sending and keep the draft"):
                stop?L("停止并结束语音","Stop and end voice input"):L("发送指令","Send command");
            if(tip==send.ToolTip as string)return;
            send.ToolTip=tip;
            AutomationProperties.SetName(send,tip);
            send.Content=Ui.Icon(stop?"\uE71A":"\uE74A",16,Ui.Ground);
            send.Background=Ui.B(stop?"#FF9C9C":Ui.Violet);
        }

        void RefreshListeningControls()
        {
            bool on=ListeningForCommands;
            handsFree.Visibility=on || (!recording && job==null && !LiveInputActive)?Visibility.Visible:Visibility.Collapsed;
            stopTask.Visibility=on?Visibility.Visible:Visibility.Collapsed;
            pin.Visibility=audio.Visibility=mic.Visibility=on?Visibility.Collapsed:Visibility.Visible;
            RefreshSend();
            string tip=on?L("结束聆听并停止任务","End listening and stop the task"):L("开始持续聆听","Start hands-free listening");
            if(tip==handsFree.ToolTip as string)return;
            handsFree.ToolTip=tip;
            AutomationProperties.SetName(handsFree,tip);
            string color=on?Ui.Ground:Ui.Mint;
            var wave=Ui.Row();
            foreach(int height in new[]{6,12,17,10,6}) {
                var bar=Ui.Box(null,color,1);
                bar.Width=2;bar.Height=height;
                wave.Children.Add(bar.Margin(0,0,2,0));
            }
            handsFree.Background=Ui.B(on?Ui.Mint:"#203C40");
            handsFree.Content=Ui.Row(wave.Margin(0,0,4,0),
                Ui.Txt(on?L("结束聆听","End voice"):L("持续聆听","Listen"),12,color,true));
        }

        void ToggleListening()
        {
            if(ListeningForCommands) { Stop();return; }
            if(quitting || recording || job!=null || LiveInputActive || picker || OwnedWindows.Count!=0)return;
            if(input.Text.Length!=0) {
                status.Text=L("请先发送或清空草稿","Send or clear the draft first");
                input.Focus();
                return;
            }
            if(target==null) { Choose();return; }
            StartVoice(true,null);
        }

        bool HandleTaskStop(string text,bool typed,int phrase)
        {
            bool allow;
            if(!TaskStop.Parse(text,out allow))return false;
            if(!allow) {
                // Keep the draft for editing. A rejected replacement must
                // still remove the previous approval and any queued speech.
                if(typed) {
                    if(ListeningForCommands && voice.RetireCommands())RetireCurrentTask();
                    else Stop();
                }
                Notice(L("请单独说「放弃当前任务」。","Say “Drop this task” on its own."),true);
                return true;
            }
            if(typed)input.Clear();
            if(!recording) { Stop();return true; }
            StopCurrentTask(phrase);
            return true;
        }

        void StopCurrentTask(int phrase)
        {
            if(quitting || !ListeningForCommands)return;
            // A spoken command can retire only its own turn. An explicit
            // click also covers audio already queued for the dispatcher.
            if(!voice.RetireCommands(phrase:phrase)) {
                if(phrase==0)Stop();
                return;
            }
            RetireCurrentTask();
            OnTaskStopped(phrase>0);
            ReportInterruption(true);
        }

        // The canceled job can finish on either side of the final transcript.
        // Show one result for the task, preserving any partial-work summary.
        FrameworkElement interruption;
        void ReportInterruption(bool continuing)
        {
            if(interruption!=null && interruption.Parent==feed) {
                if(!continuing)return;
                feed.Children.Remove(interruption);
            }
            interruption=continuing?Notice(L("已停止任务，继续聆听。已执行的操作会保留。",
                "Task stopped. Still listening. Completed actions remain in place.")):
                Notice(L("已停止。","Stopped."),true);
        }

        void RetireCurrentTask()
        {
            takeover.Interrupt();
            dispatchSequence++;selectionGeneration++;hintGeneration++;
            previous=null;
            lastTyped="";
            TakeChoices();
            EndListeningViews();
            CancelTask();
            voice.Silence();
            Refresh();
        }
    }
}
