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
        static bool Apostrophe(string text,int i)
        {
            // In ‘原文’然后 the closing quote borders two Chinese letters.
            return text[i]=='’' && i>0 && i+1<text.Length && text[i-1]<128 && text[i+1]<128 &&
                char.IsLetterOrDigit(text[i-1]) && char.IsLetterOrDigit(text[i+1]);
        }
        static string Clean(string text)
        {
            string value = (text ?? "").Trim();
            if (value.Length < 2) return value;
            // Only unwrap a single literal delimited as in Commands. A final
            // sentence mark belongs to the command only outside that pair.
            int pair = "“「\"‘".IndexOf(value[0]);
            if (pair < 0) return value;
            char close = "”」\"’"[pair];
            int end = value.Length - 1;
            if (".。!！?？".IndexOf(value[end]) >= 0) end--;
            if (end < 1 || value[end] != close) return value;
            for (int i = 1; i < end; i++) {
                if (Apostrophe(value,i)) continue;
                if (value[i] == close || value[i] == value[0]) return value;
            }
            return value.Substring(1, end - 1);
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
            var found=Matches(shot,name,edit);
            return found.Count==1 ? found[0] : null;
        }
        static List<Node> Matches(Shot shot,string name,bool edit)
        {
            name = (name ?? "").Trim().Trim('“','”','「','」','"','‘','’').TrimEnd('。','!','！');
            var candidates = shot.Nodes.Where(n => n.Enabled && (!edit || n.Editable)).ToList();
            if (name.StartsWith("#"))
            {
                int number;
                return int.TryParse(name.Substring(1), out number) ?
                    candidates.Where(n => n.Id == number).ToList() : new List<Node>();
            }
            string key = Key(name);
            if (key.Length == 0) return candidates;
            foreach (bool exact in new[] { true, false })
            {
                var matched = candidates.Where(n => MatchName(n, key, exact)).ToList();
                var interactive = matched.Where(n => n.Editable ||
                    M(n.Role ?? "", "button|check|link|radio|tabitem|menuitem").Success).ToList();
                if (interactive.Count > 0) matched = interactive;
                if (matched.Count>0) return matched;
            }
            return new List<Node>();
        }
        public static bool StopWord(string input)
        {
            return M(input.Trim().TrimEnd('。','！','!','.'), @"^(stop|cancel|停|停下|停止|别动|取消|暂停|停止操作)$").Success;
        }
        static Step Named(Shot shot, string name, string op, string value, List<Step> alternatives)
        {
            var matches=Matches(shot,name,op=="set" || op=="append");
            if(matches.Count==1)return new Step { Op=op,Id=matches[0].Id,Text=value };
            if(alternatives!=null && matches.Count>1)
                alternatives.AddRange(matches.Select(n=>new Step {Op=op,Id=n.Id,Text=value}));
            return null;
        }
        internal static Node LastField(Shot shot, Step previous)
        {
            if (previous == null || previous.Op != "set" || previous.Surface != shot.Surface) return null;
            var last = string.IsNullOrEmpty(previous.Why) ? Find(shot, "", true) : Find(shot, previous.Why, true);
            return last != null && !last.ValueClipped && last.Name == previous.Why && last.Value == previous.Text &&
                last.RuntimeKey == previous.RuntimeKey &&
                (previous.Id == 0 || previous.Id == last.Id) ? last : null;
        }
        public static bool IsFollowUp(string input)
        {
            return M(input.Trim(), @"^(?:请帮我|请|帮我|please\s+)?\s*(?:改成|改为|换成|改到|change to\s+|(?:repeat|again|再来一次|再滚一次|再翻一次)[。！!.]?$)").Success;
        }

        // Only explicit connectors outside quotes split commands. Plain newlines,
        // commas and semicolons are common in the text users want to enter.
        internal static string[] Commands(string input)
        {
            var parts = new List<string>();
            int start = 0;
            char closing = '\0';
            for (int i=0; i<input.Length; i++)
            {
                char ch = input[i];
                if (closing != '\0') { if (ch == closing && !Apostrophe(input,i)) closing='\0'; continue; }
                if (ch == '"' || ch == '“' || ch == '「' || ch == '‘')
                {
                    closing = ch == '“' ? '”' : ch == '「' ? '」' : ch == '‘' ? '’' : '"';
                    continue;
                }
                int len = 0;
                if (ch == '然' && i+1<input.Length && input[i+1]=='后') len=2;
                if ((ch=='t' || ch=='T') && i>0 && char.IsWhiteSpace(input[i-1]) &&
                    i+4<input.Length && char.IsWhiteSpace(input[i+4]) &&
                    string.Compare(input,i,"then",0,4,StringComparison.OrdinalIgnoreCase)==0) len=4;
                if (len==0) continue;
                parts.Add(input.Substring(start,i-start).Trim().TrimEnd(',', '，'));
                start=i+len; i=start-1;
            }
            parts.Add(input.Substring(start).Trim());
            return parts.ToArray();
        }
        public static Step Parse(Shot shot, string input, Step previous, string pendingText=null)
        {
            return Parse(shot,input,previous,pendingText,null);
        }
        internal static Step Parse(Shot shot, string input, Step previous, string pendingText, List<Step> alternatives)
        {
            string s = Regex.Replace(input.Trim(), @"^(?:请帮我|请|帮我|please\s+)", "", RegexOptions.IgnoreCase).Trim();
            string bare = s.TrimEnd('。','！','!','.');
            Match m;
            // Location questions can only point. Keep the requested control
            // role, including when the page repeats a label on another widget.
            m=M(bare.TrimEnd('?','？').TrimEnd(),
                @"^(?:(?:where(?:\s+is|['’]s)|where\s+can\s+I\s+find)\s+(?:the\s+)?(?<name>[^?!,;]{1,80}?)(?:\s+(?<role>button|field|text box|checkbox))?|"+
                @"(?:问)?(?!.*(?:填入|填写|输入(?!框)|写入|改成|改为|设为|追加|替换为))"+
                @"(?<name>[^？！，；]{1,50}?)(?<role>按钮|输入框|文本框|复选框)?(?:在哪(?:里|儿)?|在什么位置))$");
            if(m.Success) {
                string name=m.Groups["name"].Value.Trim();
                if(Key(name).Length==0)return null;
                string role=m.Groups["role"].Value.ToLowerInvariant();
                if(role=="")return Named(shot,name,"highlight","",alternatives);
                role=role=="按钮" || role=="button"?"button":role=="复选框" || role=="checkbox"?"checkbox":"field";
                var matches=Matches(shot,name,false).Where(n=>n.Role==role).ToArray();
                if(matches.Length==1)return new Step { Op="highlight",Id=matches[0].Id };
                if(alternatives!=null && matches.Length>1)
                    alternatives.AddRange(matches.Select(n=>new Step { Op="highlight",Id=n.Id }));
                return null;
            }
            if (M(bare, @"^(repeat|again|再来一次|再滚一次|再翻一次)$").Success &&
                previous != null && previous.Op == "scroll" && previous.Surface == shot.Surface)
                return new Step { Op = "scroll", Amount = previous.Amount };
            m = M(bare, @"^(?:(?:向|往)?(下|上)(?:滚动|滚|翻页|翻)|(?:滚动|滚)(?:向)?(下|上)|scroll\s+(down|up))\s*(\d{1,2}|一|两|二|三|四|五|one|two|three|four|five|six|seven|eight|nine|ten)?\s*(?:格|次|下|notches?|steps?)?$");
            if (m.Success)
            {
                string dir = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value.ToLowerInvariant();
                string amount = m.Groups[4].Value.Replace("两","二");
                int n = 3;
                if (amount.Length > 0 && !int.TryParse(amount, out n))
                    n = amount.Length==1 ? "零一二三四五".IndexOf(amount, StringComparison.Ordinal) :
                        Array.IndexOf(new[]{"","one","two","three","four","five","six","seven","eight","nine","ten"},amount.ToLowerInvariant());
                if (n < 1 || n > 30) return null;
                return new Step { Op = "scroll", Amount = dir == "up" || dir == "上" ? -n : n };
            }
            m = M(s, @"^(?:在|往|向|把|将)?(.{1,48}?)(?:输入框|文本框|框|栏|里|中)?\s*(填入|填写|输入|写入|改成|设为|改为|追加|替换为)\s*[:：]?\s*([\s\S]+)$");
            if (m.Success && !M(s, "^(输入|写入|填写|追加|填入)").Success)
                return Named(shot, m.Groups[1].Value, m.Groups[2].Value == "追加" ? "append" : "set", Clean(m.Groups[3].Value),alternatives);
            m = M(s, @"^(fill|set|append)\s+(.{1,60}?)\s+(?:to|with|=)\s+([\s\S]+)$");
            if (m.Success) return Named(shot, m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant() == "append" ? "append" : "set", Clean(m.Groups[3].Value),alternatives);
            m = M(s, @"^(输入|填写|填入|写入|追加|type\s+|append\s+)\s*[:：]?\s*([\s\S]+)$");
            if (m.Success) return Named(shot, "", M(m.Groups[1].Value, @"追加|append").Success ? "append" : "set", Clean(m.Groups[2].Value),alternatives);
            m = M(s, @"^(?:改成|改为|换成|change to\s+)(.+)$");
            if (m.Success) {
                var last=LastField(shot,previous);
                return last==null ? null : new Step {Op="set",Id=last.Id,Text=Clean(m.Groups[1].Value)};
            }
            const string hour=@"(?:[01]?[0-9]|2[0-3]|[零一二两三四五六七八九]|十[一二三四五六七八九]?|二十[一二三]?)点(?:半)?";
            m = M(bare, @"^改到("+hour+")$");
            if (m.Success) {
                var last=LastField(shot,previous);
                // In 周二十点 the 二 belongs to the weekday, not the hour.
                const string clock=@"(?<!周)(?<!星期)(?<!礼拜)(?<![0-9])"+hour;
                if(last!=null && Regex.Matches(pendingText ?? last.Value,clock).Count==1)
                    return new Step {Op="set",Id=last.Id,Text=Regex.Replace(pendingText ?? last.Value,clock,m.Groups[1].Value)};
                return null;
            }
            m = M(bare, @"^(?:点击|单击|点一下|按下按钮|双击|聚焦|切换开关|标出|标记|高亮|指出|找到|圈出|指向|click\s+|double click\s+|focus\s+|toggle\s+|highlight\s+|point (?:at |to )?|show me\s+)(.+?)\s*(?:按钮)?$");
            if (m.Success)
            {
                string op = M(bare, "^(双击|double)").Success ? "double" :
                    M(bare, "^(聚焦|focus)").Success ? "focus" :
                    M(bare, "^(切换开关|toggle)").Success ? "toggle" :
                    M(bare, "^(高亮|标出|标记|圈出|highlight)").Success ? "highlight" :
                    M(bare, "^(指出|指向|找到|point|show me)").Success ? "point" : "click";
                return Named(shot, m.Groups[1].Value, op, "",alternatives);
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
            {"page up","pageup"}, {"page down","pagedown"}, {"回到顶部","ctrl+home"}, {"到底部","ctrl+end"}
        };
    }

    public static class Rules
    {
        static readonly string[] ReadOnly = { "point", "highlight", "arrow", "say", "done", "wait" };
        static readonly string[] Actions = { "set", "append", "focus", "type", "keys", "toggle", "click", "double", "scroll", "drag" };
        public static bool Writes(Step step) { return !ReadOnly.Contains(step.Op); }
        public static bool RequiresDrive(Step step)
        {
            return step.Op=="keys" || step.Op=="drag" || step.Op=="type" || step.Op=="double" ||
                step.Op=="focus" || (step.Op=="click" && step.Id==0);
        }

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
                first.Target.Title != next.Target.Title || first.Surface != next.Surface ||
                first.Target.Born != next.Target.Born || first.Width != next.Width || first.Height != next.Height ||
                first.Left != next.Left || first.Top != next.Top || first.Sensitive != next.Sensitive) return false;
            var n = Bound(first, step);
            var m = Bound(next, step);
            if (step.Id == 0)
                return first.Nodes.Select(Fingerprint).SequenceEqual(next.Nodes.Select(Fingerprint));
            return n != null && m != null && Fingerprint(n) == Fingerprint(m);
        }
        internal static bool SameControl(Node a, Node b)
        {
            return a!=null && b!=null && !string.IsNullOrEmpty(a.RuntimeKey) && a.RuntimeKey==b.RuntimeKey &&
                a.Id==b.Id && a.Name==b.Name && a.Role==b.Role && a.Editable==b.Editable && a.Enabled==b.Enabled &&
                a.X==b.X && a.Y==b.Y && a.W==b.W && a.H==b.H;
        }
        static string Fingerprint(Node n)
        {
            return string.Join("\u001f", n.Id, n.RuntimeKey, n.ValueHash, n.Name, n.Role, n.Value, n.Editable, n.Enabled, n.X,n.Y,n.W,n.H);
        }
    }
}
