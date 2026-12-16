using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AirPilot
{
    public static class Local
    {
        static Match M(string value, string expr)
        {
            return Regex.Match(value, expr, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(150));
        }
        static string Clean(string text)
        {
            return (text ?? "").Trim().Trim('“','”','「','」','"','‘','’');
        }
        static string Key(string value)
        {
            return Regex.Replace((value ?? "").ToLowerInvariant(), @"[\s_&：:…\.]", "");
        }
        static bool MatchName(Node n, string name, bool exact)
        {
            string label = Key(n.Name);
            return exact ? label == name : label.Contains(name);
        }
        public static Node Find(Shot shot, string name, bool edit)
        {
            name = Clean(name).TrimEnd('。','!','！');
            var candidates = shot.Nodes.Where(n => n.Enabled && (!edit || n.Editable)).ToList();
            if (name.StartsWith("#"))
            {
                int number;
                return int.TryParse(name.Substring(1), out number) ?
                    candidates.SingleOrDefault(n => n.Id == number) : null;
            }
            string key = Key(name);
            if (key.Length == 0) return candidates.Count == 1 ? candidates[0] : null;
            foreach (bool exact in new[] { true, false })
            {
                var matched = candidates.Where(n => MatchName(n, key, exact)).ToList();
                var interactive = matched.Where(n => n.Editable ||
                    M(n.Role ?? "", "button|check|link|radio|tabitem|menuitem").Success).ToList();
                if (interactive.Count > 0) matched = interactive;
                if (matched.Count == 1) return matched[0];
                if (matched.Count > 1) return null;
            }
            return null;
        }
        public static bool StopWord(string input)
        {
            return M(input.Trim().TrimEnd('。','！','!','.'), @"^(stop|cancel|停|停下|停止|别动|取消|暂停|停止操作)$").Success;
        }
        static Step Named(Shot shot, string name, string op, string value)
        {
            Node node = Find(shot, name, op == "set" || op == "append");
            if (node == null) return null;
            return new Step { Op = op, Id = node.Id, Text = value };
        }
        static Node LastField(Shot shot, Step previous)
        {
            if (previous == null || previous.Op != "set" || string.IsNullOrEmpty(previous.Why)) return null;
            var last = Find(shot, previous.Why, true);
            return last != null && last.Name == previous.Why && last.Value == previous.Text &&
                (previous.Id == 0 || previous.Id == last.Id) ? last : null;
        }
        public static Step Parse(Shot shot, string input, Step previous)
        {
            string s = Regex.Replace(input.Trim(), @"^(?:请帮我|请|帮我|please\s+)", "", RegexOptions.IgnoreCase).Trim();
            string bare = s.TrimEnd('。','！','!','.');
            Match m;
            if (M(bare, @"^(repeat|again|再来一次|再滚一次|再翻一次)$").Success &&
                previous != null && previous.Op == "scroll")
                return new Step { Op = "scroll", Amount = previous.Amount };
            m = M(bare, @"^(?:(?:向|往)?(下|上)(?:滚动|滚|翻页|翻)|(?:滚动|滚)(?:向)?(下|上)|scroll\s+(down|up))\s*(\d{1,2}|一|两|二|三|四|五)?\s*(?:格|次|下|notches?|steps?)?$");
            if (m.Success)
            {
                string dir = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value.ToLowerInvariant();
                string amount = m.Groups[4].Value.Replace("两","二");
                int n = 3;
                if (amount.Length > 0 && !int.TryParse(amount, out n)) n = "零一二三四五".IndexOf(amount, StringComparison.Ordinal);
                if (n < 1 || n > 30) return null;
                return new Step { Op = "scroll", Amount = dir == "up" || dir == "上" ? -n : n };
            }
            m = M(s, @"^(?:在|往|向|把|将)?(.{1,48}?)(?:输入框|文本框|框|栏|里|中)?\s*(填入|填写|输入|写入|改成|设为|改为|追加|替换为)\s*[:：]?\s*([\s\S]+)$");
            if (m.Success && !M(s, "^(输入|写入|填写|追加|填入)").Success)
            {
                string name=m.Groups[1].Value;
                // Speech can render 在 as 再. Only accept the alternate prefix
                // for an exact, unique field. Never alter the dictated value.
                if (name.StartsWith("再",StringComparison.Ordinal) && name.Length>1 &&
                    !shot.Nodes.Any(n=>n.Editable && Key(n.Name).Contains(Key(name))))
                {
                    string rest=Key(name.Substring(1));
                    if (rest.Length>0 && shot.Nodes.Count(n=>n.Editable && n.Enabled && Key(n.Name)==rest)==1)
                        name=name.Substring(1);
                }
                return Named(shot,name,m.Groups[2].Value=="追加"?"append":"set",Clean(m.Groups[3].Value));
            }
            m = M(s, @"^(fill|set|append)\s+(.{1,60}?)\s+(?:to|with|=)\s+([\s\S]+)$");
            if (m.Success) return Named(shot, m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant() == "append" ? "append" : "set", Clean(m.Groups[3].Value));
            m = M(s, @"^(输入|填写|填入|写入|追加|type\s+|append\s+)\s*[:：]?\s*([\s\S]+)$");
            if (m.Success) return Named(shot, "", M(m.Groups[1].Value, @"追加|append").Success ? "append" : "set", Clean(m.Groups[2].Value));
            m = M(s, @"^(?:改成|改为|换成|change to\s+)(.+)$");
            if (m.Success) {
                var last=LastField(shot,previous);
                return last==null ? null : new Step {Op="set",Id=last.Id,Text=Clean(m.Groups[1].Value)};
            }
            m = M(bare, @"^改到([零一二两三四五六七八九十0-9]{1,3}点(?:半)?)$");
            if (m.Success) {
                var last=LastField(shot,previous);
                const string clock=@"[零一二两三四五六七八九十0-9]{1,3}点(?:半)?";
                if(last!=null && Regex.Matches(last.Value,clock).Count==1)
                    return new Step {Op="set",Id=last.Id,Text=Regex.Replace(last.Value,clock,m.Groups[1].Value)};
                return null;
            }
            m = M(bare, @"^(?:点击|单击|点一下|按下按钮|双击|聚焦|选中|切换开关|标出|标记|高亮|指出|找到|圈出|指向|click\s+|double click\s+|focus\s+|toggle\s+|highlight\s+|point (?:at |to )?|show me\s+)(.+?)\s*(?:按钮)?$");
            if (m.Success)
            {
                string op = M(bare, "^(双击|double)").Success ? "double" :
                    M(bare, "^(聚焦|focus)").Success ? "focus" :
                    M(bare, "^(选中|切换开关|toggle)").Success ? "toggle" :
                    M(bare, "^(高亮|标出|标记|圈出|highlight)").Success ? "highlight" :
                    M(bare, "^(指出|指向|找到|point|show me)").Success ? "point" : "click";
                return Named(shot, m.Groups[1].Value, op, "");
            }
            m = M(bare, @"^(?:press\s+|按下|快捷键)\s*([a-z0-9+=\- ]{1,40})$");
            if (m.Success) return new Step { Op = "keys", Text = m.Groups[1].Value.Replace(" ","").ToLowerInvariant() };
            string chord;
            if (Shortcuts.TryGetValue(bare.Trim(), out chord)) return new Step { Op = "keys", Text = chord };
            return null;
        }

        static readonly Dictionary<string, string> Shortcuts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"撤销","ctrl+z"}, {"undo","ctrl+z"}, {"重做","ctrl+y"}, {"redo","ctrl+y"},
            {"放大","ctrl+="}, {"缩小","ctrl+-"}, {"zoom in","ctrl+="}, {"zoom out","ctrl+-"},
            {"刷新","f5"}, {"refresh","f5"}, {"上一个标签页","ctrl+shift+tab"},
            {"下一个标签页","ctrl+tab"}, {"next tab","ctrl+tab"}, {"previous tab","ctrl+shift+tab"},
            {"全选","ctrl+a"}, {"select all","ctrl+a"}, {"上一页","pageup"}, {"下一页","pagedown"},
            {"pageup","pageup"}, {"pagedown","pagedown"},
            {"page up","pageup"}, {"page down","pagedown"}, {"回到顶部","ctrl+home"}, {"到底部","ctrl+end"}
        };
    }

    public static class Rules
    {
        static readonly string[] ReadOnly = { "point", "highlight", "arrow", "say", "done", "wait" };
        static readonly string[] Actions = { "set", "append", "focus", "type", "keys", "toggle", "click", "double", "scroll", "drag" };
        public static bool Writes(Step step) { return !ReadOnly.Contains(step.Op); }

        public static Node Bound(Shot shot, Step step)
        {
            return step.Id == 0 ? null : shot.Nodes.SingleOrDefault(n => n.Id == step.Id);
        }
        public static void Validate(Shot shot, Step step)
        {
            if (step == null || (!ReadOnly.Contains(step.Op) && !Actions.Contains(step.Op)))
                throw new InvalidOperationException("Unknown action");
            if ((step.Text ?? "").Length > 4000 || step.Amount < -3000 || step.Amount > 3000)
                throw new InvalidOperationException("Action too large");
            var node = Bound(shot, step);
            if (step.Id != 0 && (node == null || (!node.Enabled && Writes(step))))
                throw new InvalidOperationException("Control unavailable");
            if ((step.Op == "set" || step.Op == "append") && (node == null || !node.Editable))
                throw new InvalidOperationException("Choose one editable control");
            if (step.Op == "scroll" && (step.Amount == 0 || Math.Abs(step.Amount) > 30))
                throw new InvalidOperationException("Scroll out of range");
            if (step.Id != 0 && (step.Op=="keys" || step.Op=="type" || step.Op=="drag"))
                throw new InvalidOperationException("Raw input cannot target a control ID.");
            if (Writes(step) && shot.Sensitive && node == null)
                throw new InvalidOperationException("Protected window · use a named control");
            if (Writes(step) && (step.Op == "keys" || step.Op == "type" || step.Op == "drag" ||
                (node == null && step.Op != "scroll")) && shot.Target != null &&
                Regex.IsMatch(shot.Target.Name ?? "", @"^(?:cmd|powershell|pwsh|windowsterminal|terminal|conhost|regedit|mmc)(?:\.exe)?$", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("System console · read only");
        }
        public static bool Restricted(Step step, Node node)
        {
            if (!Writes(step)) return false;
            if (node != null && Regex.IsMatch(node.Name ?? "",
                @"(?:密码|验证码|支付|付款|删除|发送|转账|汇款|购买|下单|清空|永久移除|关闭|退出|提交|\b(?:password|passcode|pay|delete|purchase|checkout|send|transfer|erase|confirm order|close|quit|exit|submit)\b)", RegexOptions.IgnoreCase))
                return true;
            return step.Op == "keys" && Regex.IsMatch(step.Text ?? "",
                @"(?:win|meta|delete|del\b|alt\+f4|ctrl\+w|ctrl\+enter|alt\+tab)", RegexOptions.IgnoreCase);
        }
        public static bool StillBound(Shot first, Shot next, Step step)
        {
            if (first.Target.Pid != next.Target.Pid || first.Target.Handle != next.Target.Handle ||
                first.Target.Title != next.Target.Title ||
                first.Target.Born != next.Target.Born || first.Width != next.Width || first.Height != next.Height ||
                first.Left != next.Left || first.Top != next.Top || first.Sensitive != next.Sensitive) return false;
            var n = Bound(first, step);
            var m = Bound(next, step);
            if (step.Id == 0)
                return first.Nodes.Select(Fingerprint).SequenceEqual(next.Nodes.Select(Fingerprint));
            return n != null && m != null && Fingerprint(n) == Fingerprint(m);
        }
        static string Fingerprint(Node n)
        {
            return string.Join("\u001f", n.Id, n.Name, n.Role, n.Value, n.Editable, n.Enabled, n.X,n.Y,n.W,n.H);
        }
    }
}
