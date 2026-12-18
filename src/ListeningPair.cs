using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Only a manual choice can create a pair. It stores two descriptions
        // of windows, never a tree, permission to edit, or a recording route.
        sealed class ListeningPair
        {
            internal Target Here,There;
            internal int Generation;
            internal FrameworkElement Card;
        }
        ListeningPair windowPair;

        static bool SameWindowChoice(Target a,Target b)
        {
            return a!=null && b!=null && a.Handle==b.Handle && a.Pid==b.Pid && a.Born==b.Born &&
                a.Name==b.Name && a.Title==b.Title;
        }

        void ForgetWindowPair()
        {
            var pair=windowPair;
            windowPair=null;
            if(pair!=null && pair.Card!=null && feed.Children.Contains(pair.Card)) {
                feed.Children.Remove(pair.Card);
                if(feed.Children.Count==0 && !quitting && job==null)Welcome();
            }
        }

        void ShowWindowPair()
        {
            var pair=windowPair;
            feed.Children.Clear();
            var group=new StackPanel();
            group.Children.Add(Ui.Txt(L("当前窗口","Listening here"),13,Ui.Mint,true));
            group.Children.Add(Ui.Wrap(WindowTitle(pair.Here),15,Ui.Ink).Margin(0,5,0,2));
            group.Children.Add(Ui.Wrap(WindowId(pair.Here),12,Ui.Muted));
            group.Children.Add(Ui.Wrap(L("说「切回上一个窗口」即可返回","Say “Switch back to the previous window” to return to"),
                13,Ui.Soft).Margin(0,15,0,4));
            group.Children.Add(Ui.Wrap(WindowTitle(pair.There),14,Ui.Ink));
            group.Children.Add(Ui.Wrap(WindowId(pair.There),12,Ui.Muted).Margin(0,2,0,12));
            group.Children.Add(Ui.Wrap(L("切回时会取消旧指令。停止聆听后配对失效。",
                "Switching cancels earlier commands. The pair expires when listening stops."),12,Ui.Soft));
            var end=Ui.Btn(L("解除配对","Unpair windows"),()=>{
                if(windowPair!=pair)return;
                ForgetWindowPair();
                Refresh();
                Notice(L("已解除配对，仍在当前窗口聆听。","Windows unpaired. Still listening here."));
            },Ui.Line,Ui.Ink,30,12);
            end.HorizontalAlignment=HorizontalAlignment.Left;
            group.Children.Add(end.Margin(0,10,0,0));
            var card=Ui.Box(group,Ui.Panel,12,"#385653");
            card.Padding=new Thickness(14,12,14,12);
            pair.Card=card;
            feed.Children.Add(card.Margin(0,5,0,4));
            Refresh();
            Bottom();
        }

        bool HandleWindowReturn(string text,bool typed,int phrase)
        {
            bool allow;
            if(!WindowReturn.Parse(text,out allow))return false;
            if(!typed && !voice.CommandSession(phrase))return true;
            if(typed) {
                input.Clear();
                // A rejected navigation request still supersedes a pending
                // edit. Do not leave an old confirmation button armed.
                if(job!=null)CancelTask();
            }
            if(!allow) {
                Notice(L("未切换。请单独说「切回上一个窗口」。",
                    "No switch. Say “Switch back to the previous window” on its own."),true);
                return true;
            }
            if(windowPair==null || !recording || !live || heldMic || commandRoute==null ||
                quitting || LiveInputActive || !voice.CommandSession(phrase)) {
                Notice(L("请先配对两个窗口。持续聆听时打开窗口列表，勾选配对后选择另一个窗口。",
                    "Pair two windows first. While listening, open the window list, check the pairing option and choose another window."),true);
                return true;
            }
            ReturnToWindow(windowPair,phrase);
            return true;
        }

        async void ReturnToWindow(ListeningPair pair,int phrase)
        {
            int sound=voice.OnsetVersion;
            int sequence=++dispatchSequence;
            var from=target;
            int selection=++selectionGeneration;
            var route=commandRoute;
            hintGeneration++;
            previous=null;
            lastTyped="";
            TakeChoices();
            EndListeningViews();
            CancelTask();
            // Block a stale approval immediately. Let its own cleanup finish
            // while audio continues. Any newer command supersedes this one.
            Func<bool> current=()=>windowPair==pair && target==from && selection==selectionGeneration &&
                sequence==dispatchSequence && voiceGeneration==pair.Generation && recording && live &&
                !quitting && !picker && commandRoute==route && input.Text.Length==0 &&
                voice.OnsetVersion==sound && voice.CommandSession(phrase);
            try {
                for(int wait=0;wait<160 && (job!=null || speechRead!=null);wait++) {
                    await Task.Delay(25);
                    if(!current())return;
                }
                if(!current())return;
                if(job!=null || decision!=null || speechRead!=null || takeover.Armed || LiveInputActive) {
                    Notice(L("上一个窗口仍在结束操作，请稍后再切回。",
                        "The previous task is still stopping. Try switching again shortly."),true);
                    return;
                }
                // Never choose a replacement by name or enumerate other apps.
                // Use a fresh Target instance even on a round trip, so a late
                // callback holding the original reference cannot become valid.
                var next=WindowChoice(pair.There);
                if(next==null || !SameWindowChoice(from,pair.Here) || from.Handle==next.Handle)
                    throw new InvalidOperationException();
                Desktop.CheckCopySource(pair.Here);
                Desktop.CheckCopySource(next);
                if(!current() || !voice.RetireCommands(sound,phrase))return;
                previous=null;
                target=next;
            } catch(Exception) {
                if(windowPair!=pair)return;
                ForgetWindowPair();
                Refresh();
                Notice(L("窗口已变化，配对已解除。请重新选择窗口。",
                    "A window changed. Pairing ended. Choose the windows again."),true);
                return;
            }
            windowPair=new ListeningPair { Here=pair.There,There=pair.Here,Generation=voiceGeneration };
            ShowWindowPair();
        }
    }
}
