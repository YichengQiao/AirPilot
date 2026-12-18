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
        // The spoken command has already selected a field and operation.
        // Replacement text never passes back through Dispatch or a planner.
        sealed class SpokenValueChoice
        {
            internal readonly string Heard,Suggested;
            internal int Sound;
            internal bool Edit,Revised;
            internal string Next;

            internal SpokenValueChoice(string heard,string suggested)
            {
                Heard=heard;Suggested=suggested;
            }
        }

        // A follow-up carries only the alternatives on the superseded card,
        // the field's identity and a digest of its original state.
        internal sealed class ValueReply
        {
            internal string Heard,Suggested,Mode;
            internal Step Field;
            internal Desktop.SpeechView Baseline;
            internal GuideAnchor Anchor;
            internal int Sound,Phrase;
        }
        SpokenValueChoice offeredValue;

        ValueReply PendingValue(bool atOnset,Desktop.SpeechView baseline=null)
        {
            var pair=offeredValue;
            if(pair==null || decision==null || decision.Task.IsCompleted || proposal==null || reviewing==null ||
                job==null || job.IsCancellationRequested || (!atOnset && pair.Sound!=voice.OnsetVersion))return null;
            return new ValueReply { Heard=pair.Heard,Suggested=pair.Suggested,Mode=mode,
                Field=new Step { Op=proposal.Op,Id=proposal.Id },Anchor=proposalAnchor,
                Baseline=baseline??new Desktop.SpeechView(reviewing) };
        }

        bool ValueReplyCurrent(ValueReply reply)
        {
            return ListeningForCommands && mode==reply.Mode && reply.Sound==voice.OnsetVersion &&
                voice.CommandSession(reply.Phrase);
        }

        static bool CanReviewValue(Node field,Step step,string text)
        {
            return field!=null && field.Id==step.Id && (step.Op=="set" || step.Op=="append") &&
                GuideReply.Bind(new Step { Op=step.Op,Text=text },field)!=null;
        }

        void AddValueChoices(StackPanel row,StackPanel buttons,SpokenValueChoice values,string current,Action<string> choose)
        {
            Action<string,string,string> alternative=(name,label,text)=>{
                if(text==current)return;
                string caption=label+"  ·  "+text;
                string tip=ListeningForCommands?caption+L("  ·  也可以说「"+label+"」","  ·  Or say “"+label+"”"):caption;
                var button=Ui.Btn(caption,()=>choose(text),"#30334F",Ui.Ink,30,10,tip);
                button.Name=name;
                button.HorizontalContentAlignment=HorizontalAlignment.Left;
                if(caption.Length>32)button.Content=Ui.Txt(caption);
                row.Children.Add(button.Margin(0,0,0,8));
            };
            alternative("UseHeardValue",L("保留原文","Use original"),values.Heard);
            if(values.Heard!=values.Suggested)
                alternative("UseSuggestedValue",L("用建议格式","Use suggestion"),values.Suggested);
            var edit=Ui.Btn(L("编辑文字","Edit text"),()=>choose(null),Ui.Clear,Ui.Violet,33,10);
            edit.Name="EditSpokenValue";
            buttons.Children.Add(edit.Margin(5,0,0,0));
        }

        // There is no active approval while the editor is open. An interruption
        // cancels this wait and cannot pick up a partly composed field value.
        async Task<string> EditValueText(Shot scene,Step step,int sound,CancellationToken stop)
        {
            var field=Rules.Bound(scene,step);
            var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var row=new StackPanel();
            row.Children.Add(Ui.Wrap(WindowScope(scene.Target,null),12,Ui.Soft));
            string label=(step.Op=="append"?L("追加到","Append to"):L("填写","Fill"))+"  "+field.Name;
            row.Children.Add(Ui.Wrap(label,14,Ui.Ink).Margin(0,4,0,7));
            var edit=Ui.Edit(label,step.Text);
            edit.Name="SpokenValueEditor";
            // Keep pasted line breaks and overlong text intact for validation.
            edit.AcceptsReturn=true;
            edit.TextWrapping=TextWrapping.Wrap;
            edit.MaxHeight=78;
            edit.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            row.Children.Add(Ui.InputBox(edit));
            var hint=Ui.Wrap("",12);
            row.Children.Add(hint.Margin(0,5,0,10));
            Action<string> finish=text=>{
                if(job!=null && job.Token==stop && !stop.IsCancellationRequested && sound==voice.OnsetVersion &&
                    !result.Task.IsCompleted && CanReviewValue(field,step,text))result.TrySetResult(text);
            };
            var review=Ui.Btn(L("重新核对","Review text"),()=>finish(edit.Text),Ui.Mint,Ui.Ground,33,14);
            review.Name="ReviewSpokenValue";
            var discard=Ui.Btn(L("放弃修改","Discard changes"),()=>finish(step.Text),"#33384D",Ui.Ink,33,12);
            discard.Name="DiscardSpokenValue";
            row.Children.Add(Ui.Row(review,discard.Margin(7,0,0,0)));
            Action refresh=()=>{
                bool valid=CanReviewValue(field,step,edit.Text);
                review.IsEnabled=valid;
                hint.Foreground=Ui.B(valid?Ui.Soft:"#FFCA9A");
                int limit=512-(step.Op=="append"?field.Value.Length:0);
                hint.Text=valid?L("只修改文字，确认后才会写入。","Review the new text before it is written."):
                    L("请输入一行可见文字，最多 "+limit+" 个字符。",
                        "Enter one line of visible text, up to "+limit+" characters.");
            };
            edit.TextChanged+=delegate { refresh(); };
            edit.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Enter || Keyboard.Modifiers!=ModifierKeys.None)return;
                e.Handled=true;
                if(!e.IsRepeat && review.IsEnabled)finish(edit.Text);
            };
            refresh();
            var card=Ui.Box(row,Ui.Panel,12,"#535582");
            card.Padding=new Thickness(13,10,13,12);
            feed.Children.Add(card.Margin(0,4,0,3));
            Bottom();
            edit.Focus();edit.SelectAll();
            try {
                var winner=await Task.WhenAny(result.Task,Task.Delay(60000,stop));
                stop.ThrowIfCancellationRequested();
                return winner==result.Task?await result.Task:null;
            } finally {
                result.TrySetResult(null);
                feed.Children.Remove(card);
            }
        }

        async Task<Step> ReviseSpokenValue(Target chosen,Shot scene,Step step,SpokenValueChoice values,
            GuidedRequest guided,int sound,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(sound!=voice.OnsetVersion)throw new OperationCanceledException(stop);
            string text=values.Edit?await EditValueText(scene,step,sound,stop):values.Next;
            if(text==null) {
                Notice(L("编辑已超时，未写入。","Editing timed out. Nothing was written."));return null;
            }
            if(sound!=voice.OnsetVersion)throw new OperationCanceledException(stop);
            var current=await Snapshot(chosen,false,stop);
            var field=Rules.Bound(current,step);
            if(chosen!=target || !Rules.StillBound(scene,current,step) ||
                !CanReviewValue(field,step,text) || Rules.Restricted(step,field) ||
                (guided!=null && !await Task.Run(()=>GuideStillValid(current,guided,step,stop),stop))) {
                Notice(L("编辑期间窗口或字段已变化，请重新指定。",
                    "The window or field changed while editing. Name the field again."),true);
                return null;
            }
            stop.ThrowIfCancellationRequested();
            if(sound!=voice.OnsetVersion)throw new OperationCanceledException(stop);
            var revised=new Step { Op=step.Op,Id=step.Id,Text=text };
            Rules.Validate(current,revised);
            if(guided!=null)guided.Intent=revised;
            return revised;
        }
    }
}
