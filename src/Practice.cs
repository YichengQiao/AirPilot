using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using System.Windows.Interop;

namespace AirPilot
{
    // A separate process, so the same window-scoped capture, validation and
    // UI Automation paths are exercised during first run and integration tests.
    internal sealed class Practice : Window
    {
        string L(string zh, string en) { return Ui.L(zh,en); }
        internal Practice()
        {
            Title = "AirPilot  /  " + L("练习便笺","Practice note");
            Width = 475; Height = 530;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = SystemParameters.WorkArea.Left + Math.Max(8,(SystemParameters.WorkArea.Width - 975)/2);
            Top = SystemParameters.WorkArea.Top + Math.Max(5,(SystemParameters.WorkArea.Height - Height)*.47);
            ResizeMode = ResizeMode.CanMinimize; FontFamily = Ui.Font;
            Background = Ui.B("#F5F6FB"); Foreground = Ui.B("#212537"); Icon = Ui.Logo(48).Source;
            var p = new StackPanel().Margin(28,22,28,22);
            var header = Ui.Row(Ui.Icon("\uE70B",18,"#6459B0"), Ui.Txt(L("练习便笺","Practice note"),20,"#26233B",true).Margin(10,0,0,0));
            p.Children.Add(header);
            p.Children.Add(Ui.Wrap(L("这张便笺只在窗口打开时保留。","Your note lasts until you close this window."),13,"#626D85").Margin(0,8,0,15));
            var title = Field(p,L("标题","Title"),45);
            var body = Field(p,L("备注","Notes"),105);
            var starred = new CheckBox { Content = L("置顶便笺","Pin note"), FontSize = 14, Foreground = Ui.B("#464867") };
            p.Children.Add(starred.Margin(0,1,0,16));
            var status = Ui.Txt(L("草稿","Draft"),13,"#5C6381");
            title.TextChanged += delegate { status.Text = L("正在编辑","Editing"); };
            body.TextChanged += delegate { status.Text = L("正在编辑","Editing"); };
            int count = 0;
            var save = Ui.Btn(L("保存","Save"), delegate {
                status.Text = L("已保存到本窗口","Saved in this window") + "  ·  " + ++count;
                status.Foreground = Ui.B("#127766");
            },"#5650C4",Ui.Ink,38,24);
            p.Children.Add(Ui.LineUp(null,save,status));
            p.Children.Add(Ui.Wrap(L("试试在 AirPilot 里输入「高亮标题」或「在备注填入明天上午十点」。",
                "Try “Highlight Title” or “Fill Notes with Meet at ten” in AirPilot."),12,"#676E85").Margin(0,19,0,0));
            Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        TextBox Field(StackPanel parent, string name, int height)
        {
            parent.Children.Add(Ui.Txt(name,13,"#3D4659",true).Margin(0,0,0,6));
            var t = Ui.Edit(name);
            t.Foreground = Ui.B("#192534"); t.CaretBrush = Ui.B("#6757CA");
            t.FontSize = height > 50 ? 15 : 17;
            t.AcceptsReturn = height > 50; t.TextWrapping = TextWrapping.Wrap;
            if (t.AcceptsReturn) { t.VerticalContentAlignment = VerticalAlignment.Top; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
            var b = Ui.Box(t,"#FFFFFF",9,"#DBDFEE").Margin(0,0,0,14);
            b.Height = height; b.Padding = new Thickness(10,7,10,7);
            parent.Children.Add(b); return t;
        }
    }
}
