using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    // A sequence is planned on one snapshot. A later clause can never be
    // rebound to a control that appeared as a side effect of an earlier one.
    internal static class LocalSequence
    {
        public const int Limit = 6;
        static readonly Regex Boundary = new Regex(
            @"\G(?:[，,。；;]?[ \t]*(?:然后|接着)|[，,。；;]?[ \t]*再(?=在|把|将|点击|高亮|标出|指出|填写|填入|切换)|" +
            @"[,;][ \t]*(?:and\s+)?then\b|[ \t]+(?:and\s+)?then[ \t]+(?=please\b|fill\b|set\b|append\b|click\b|toggle\b|highlight\b|point\b|show\b|press\b|type\b|scroll\b)|" +
            @"(?:\r\n|\n)[ \t]*(?:(?:and[ \t]+)?then\b|然后|接着))[ \t]*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(80));

        public static string[] Split(string text)
        {
            var parts = new List<string>();
            int start = 0;
            char closing = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (closing != 0) { if (c == closing) closing = '\0'; continue; }
                if (c == '“' || c == '「' || c == '"' || c == '‘' ||
                    (c == '\'' && (i == 0 || Char.IsWhiteSpace(text[i - 1]))))
                {
                    closing = c == '“' ? '”' : c == '「' ? '」' : c == '‘' ? '’' : c;
                    continue;
                }
                if (" ,;\t\r\n，。；然接再".IndexOf(c) < 0) continue;
                if ((c == ' ' || c == '\t') && i>0 && (text[i-1]==' ' || text[i-1]=='\t')) continue;
                Match separator = Boundary.Match(text, i);
                if (!separator.Success) continue;
                parts.Add(text.Substring(start, i - start).Trim());
                start = i + separator.Length;
                i = start - 1;
            }
            parts.Add(text.Substring(start).Trim());
            return parts.ToArray();
        }

        // Accept only individually addressable controls. In particular, no
        // raw keyboard input, blind coordinates, navigation or repeated edits.
        public static Step[] Bind(Shot scene, string[] clauses, Step last, out int failed)
        {
            failed = 0;
            if (clauses.Length < 2 || clauses.Length > Limit) return null;
            var steps = new List<Step>();
            var used = new HashSet<int>();
            for (int i = 0; i < clauses.Length; i++)
            {
                failed = i + 1;
                if (clauses[i].Length == 0 || Local.StopWord(clauses[i])) return null;
                Step step = Local.Parse(scene, clauses[i], i == 0 ? last : null);
                if (step == null || step.Id == 0) return null;
                Rules.Validate(scene, step);
                Node node = Rules.Bound(scene, step);
                if (node == null || !node.Enabled || Rules.Restricted(step, node)) return null;
                if (step.Op != "set" && step.Op != "append" && step.Op != "highlight" &&
                    step.Op != "point" && !(step.Op == "toggle" && node.Role == "checkbox") &&
                    !(step.Op == "click" && i == clauses.Length - 1)) return null;
                if (step.Op == "append" && node.Value.Length >= 512) return null;
                if (step.Op == "toggle" && node.Value != "On" && node.Value != "Off") return null;
                if (!used.Add(step.Id)) return null;
                steps.Add(step);
            }
            failed = 0;
            return steps.ToArray();
        }
    }

    internal sealed partial class Cockpit
    {
        sealed class Checklist
        {
            internal readonly StackPanel Root = new StackPanel();
            readonly List<TextBlock> indices = new List<TextBlock>();
            readonly List<Border> rows = new List<Border>();
            internal Checklist(string[] lines)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    var number = Ui.Txt((i+1).ToString("00"),12,Ui.Violet,true);
                    indices.Add(number);
                    var label = Ui.Wrap(lines[i],13,Ui.Ink);
                    var row = Ui.Box(Ui.LineUp(number.Margin(0,0,13,0),null,label),Ui.Panel,9);
                    row.Padding = new Thickness(12,7,10,7);
                    rows.Add(row);
                    Root.Children.Add(row.Margin(0,2,0,2));
                }
            }
            internal void Active(int i)
            {
                rows[i].Background = Ui.B("#323352");
                indices[i].Foreground = Ui.B(Ui.Ink);
            }
            internal void Checked(int i)
            {
                rows[i].Background = Ui.B("#1D3336");
                indices[i].Foreground = Ui.B(Ui.Mint);
                indices[i].Text = "✓";
            }
        }

        async Task SequenceAsync(Shot scene, string request, string[] clauses, string modeId, CancellationToken stop)
        {
            int failure;
            Step[] steps = LocalSequence.Bind(scene, clauses, previous, out failure);
            if (steps == null)
            {
                Notice(failure == 0 ? L("一次最多安排六步。请分两次提交。","Use up to six steps at a time.") :
                    L("第 "+failure+" 步无法安全定位。没有执行任何步骤。","Could not safely bind step "+failure+". Nothing ran."),true);
                Notice(L("请使用不同的具名控件，只在最后一步点击。文字中包含“然后”时请加引号。",
                    "Use different named controls and keep clicks last. Quote literal text containing “then”."));
                return;
            }
            bool preview = modeId == "preview", guide = modeId == "guide";
            bool passive = preview || guide || !steps.Any(Rules.Writes);
            var descriptions = steps.Select(step=>Description(scene,step)).ToArray();
            var list = new Checklist(descriptions);
            var heading = Ui.Txt("",12,Ui.Soft,true);
            feed.Children.Add(heading.Margin(0,3,0,4));
            feed.Children.Add(list.Root);
            if (passive)
            {
                heading.Text = guide ? L("按编号操作 · 仅指引","Follow the numbers · guide only") :
                    L("操作顺序 · 尚未执行","Planned steps · no input");
                MarkList(scene, steps, 15000);
                if (preview && !live && steps.Any(Rules.Writes)) ReviewAgain(target, request);
                if (guide && prefs.Speak && !recording && !demo)
                    voice.Speak(string.Join(". ",descriptions));
                Bottom();
                return;
            }

            previous = null;
            for (int i=0; i<steps.Length; i++)
            {
                stop.ThrowIfCancellationRequested();
                Step step = steps[i];
                bool drive = modeId == "drive";
                string position=(i+1)+" / "+steps.Length;
                heading.Text=L("正在处理第 "+position+" 步","Step "+position);
                list.Active(i);
                int index=i;
                Func<Shot,bool> check=current=>Desktop.SequenceMatches(scene,current,steps,index);
                if(i>0 && !check(await Snapshot(scene.Target,false,stop)))
                {
                    Notice(L("目标已变化，后续步骤已取消。","Target changed. Remaining steps canceled."),true);
                    return;
                }
                stop.ThrowIfCancellationRequested();
                if (!Rules.Writes(step))
                {
                    Mark(scene,step,descriptions[i],i+1==steps.Length?8500:1400);
                    if(i+1<steps.Length) await Task.Delay(1100,stop);
                    list.Checked(i);
                    continue;
                }
                Mark(scene,step,descriptions[i],60000);
                bool yes;
                try {
                    string title=(drive?L("接管","Drive"):L("后台","Background"))+"  ·  "+position+"  ·  "+Short(scene.Target.Title,40);
                    yes=await Ask(title,descriptions[i],
                        drive ? L("允许接管一次","Allow Drive once") : L("确认执行","Run once"),stop);
                } finally { Unmark(); }
                if(!yes)
                {
                    Notice(L("已取消剩余步骤。已完成的修改会保留。","Remaining steps canceled. Completed changes are kept."));
                    return;
                }
                Receipt receipt = await ApplyApproved(scene,step,drive,stop,check);
                if(receipt==null)return;
                if(!receipt.Verified)
                {
                    heading.Text=L("请检查第 "+position+" 步的结果","Check the result of step "+position);
                    Notice(L("指令已发出，请在目标窗口检查结果。","Action sent. Check the target window."),true);
                    return;
                }
                list.Checked(i);
                previous = Remember(step,Rules.Bound(scene,step));
            }
            heading.Text=L("已完成 "+steps.Length+" 步",steps.Length+" steps complete");
            Reply(L("已核对所有写入。","All edits verified."));
        }
    }
}
