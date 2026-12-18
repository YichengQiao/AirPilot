using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Only the task snapshot can be redacted. A later turn cannot regain
        // the saved text, even if a changed surface requires a second review.
        sealed class InstructionReview
        {
            readonly CheckBox include;
            readonly string text;
            internal string Approved { get; private set; }

            internal InstructionReview(string instructions)
            {
                text=instructions;
                Approved="";
                string label=Ui.L("本次附上自定义指令","Include my custom instructions");
                include=new CheckBox { IsChecked=true, Content=Ui.Wrap(label,13,Ui.Ink),
                    VerticalContentAlignment=VerticalAlignment.Center, VerticalAlignment=VerticalAlignment.Center };
                AutomationProperties.SetAutomationId(include,"IncludeInstructions");
                AutomationProperties.SetName(include,label);
            }

            internal void AddTo(StackPanel row)
            {
                string show=Ui.L("查看","View"),hide=Ui.L("收起","Hide");
                var content=Ui.Wrap(text,13,Ui.Ink);
                content.TextTrimming=TextTrimming.None;
                AutomationProperties.SetAutomationId(content,"InstructionPreview");
                var preview=new ScrollViewer { MaxHeight=82,Content=content,Visibility=Visibility.Collapsed,
                    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
                var toggle=Ui.Btn(show,null,Ui.Line,Ui.Ink,28,10);
                AutomationProperties.SetAutomationId(toggle,"ReviewInstructions");
                toggle.Click+=delegate {
                    bool expand=preview.Visibility!=Visibility.Visible;
                    preview.Visibility=expand?Visibility.Visible:Visibility.Collapsed;
                    toggle.Content=expand?hide:show;
                    if(expand)preview.ScrollToTop();
                };
                row.Children.Add(Ui.LineUp(null,toggle.Margin(8,0,0,0),include).Margin(0,0,0,7));
                row.Children.Add(preview.Margin(0,0,0,8));
            }

            internal void Freeze()
            {
                Approved=include.IsChecked==true?text:"";
                include.IsEnabled=false;
            }
        }
    }
}
