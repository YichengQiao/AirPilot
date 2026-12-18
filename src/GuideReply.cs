using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // A reply can describe a single operation. Only the caller can attest that
    // the original mark still denotes this control and obtain fresh approval.
    internal static class GuideReply
    {
        const string Zh = @"(?:它|这里|这儿|那里|那儿|此处|这个|那个|(?:刚才)?(?:高亮|标出|标注)(?:的)?(?:那个|这个|目标|控件))";
        const string En = @"(?:it|here|there|(?:this|that)(?: +one)?|the +highlighted +(?:one|control))";
        const string ZhField = @"(?:" + Zh + @"|(?:高亮|标注|标出)(?:的)?(?:输入框|文本框|框|字段))";
        const string EnField = @"(?:" + En + @"|(?:this|that|the +highlighted) +(?:field|box))";
        const string Quoted = @"(?:""[^""]*""|“[^“”]*”|‘(?:[^‘’]|(?<=\w)’(?=\w))*’|「[^「」]*」|『[^『』]*』|(?<!\w)'(?:[^']|(?<=\w)'(?=\w))*')";
        const string Controls = @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]";
        const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);
        static bool Is(string text, string pattern) { return Regex.IsMatch(text, pattern, Options, Limit); }

        // Mask literals for routing only. Named edits (including a quoted
        // command as their value) and ordinary corrections keep their parser.
        static bool Suspected(string text)
        {
            if (Is(text, @"\b(?:and|or|also) +(?:click|toggle|highlight|read) +" + En + @"\b|" +
                @"(?:并且?|再|接着|同时)(?:点击|点|切换|高亮|读取)" + Zh)) return true;
            if (Is(text, @"\A(?:改成|改为|改到|换成|change +to +)"))
                return Is(text, @"\A(?:改成|改为|换成) *(?:高亮|标注|标出)(?:的)?那个[。.!！]?\z");
            var named = Regex.Match(text,
                @"\A(?:(?:fill|set|append) +(?<name>[\p{L}\p{N}# _-]{1,60}?) +(?:with|to|=) +|" +
                @"(?:在|向|往|把|将)?(?<name>[\p{L}\p{N}# _-]{1,48}?)(?:填入|填写|输入(?!框)|写入|改成|改为|设为|追加))",
                Options, Limit);
            string target = named.Success ? named.Groups["name"].Value : text;
            return Is(target, @"这里|那里|这儿|那儿|此处|(?<!其)它|再(?:次)?(?:标|高亮)|(?:高亮|标注|标出)(?:的)?(?:那个|这个|目标|控件|输入框|文本框|框|字段|按钮|复选框)|" +
                @"(?:\A|点一下|点|击|把|将|在|切换|选中|读出|读取|读)(?:这个|那个)(?!窗口)|\b(?:it|its|here|there)\b|" +
                @"\b(?:this|that)(?= *(?:\z|[.!?,;]|(?:one|button|field|box|control|checkbox|with|to|again|and|or)\b))|" +
                @"\bhighlighted +(?:one|button|field|box|control|checkbox)\b");
        }

        // General help can mention a place or a pronoun without asking to
        // operate on a mark. Match the entire question, never just its prefix.
        // In particular, "How can I use it to click ..." must stay local.
        static bool GeneralQuestion(string s)
        {
            const string place = @"(?:here|there)";
            const string objectName = @"(?:it|this|that|this +one|that +one)";
            const string here = @"(?:这里|那里|这儿|那儿|此处)";
            const string item = @"(?:它|这个|那个|" + here + ")";
            return Is(s, @"\A(?:" +
                @"what(?: +is|['’]s) +(?:happening|going +on|shown|displayed|available|wrong|new) +" + place +
                @"|what +(?:can|should|do) +(?:I|we) +do +(?:" + place + @"|with +" + objectName + ")" +
                @"|how +(?:can|do|should|could) +(?:I|we|you) +(?:use|work +with) +" + objectName +
                @"|(?:what +does +" + objectName + @" +(?:do|mean)|how +does +" + objectName + @" +work)" +
                @"|(?:what(?: +is|['’]s) +" + objectName + @" +for|why +is +" + objectName + @" +(?:disabled|greyed +out|grayed +out))" +
                @"|(?:请问 *)?(?:" + here + @"(?:刚才|现在)?(?:发生|显示|展示|出现)(?:了|的是)?什么(?:情况)?" +
                @"|" + item + @"(?:怎么用|怎么使用|如何使用|是做什么的|是什么意思|有什么(?:用处?|作用|功能)|为什么是灰色的)" +
                @"|(?:我|我们)?(?:该|应该)?(?:如何|怎么)使用" + item + @"|(?:我|我们)?在?" + here + @"(?:能|可以|该)做什么)" +
                @") *[?？]?\z");
        }

        // true with no intent means an ambiguous or unsafe reply. Do not send
        // it to a planner or let the general parser pick a different target.
        internal static bool TryParse(string request, out Step intent)
        {
            string unused;
            return TryParse(request,out intent,out unused);
        }

        internal static bool TryParse(string request,out Step intent,out string originalValue)
        {
            intent = null;
            originalValue=null;
            if (String.IsNullOrWhiteSpace(request)) return false;
            try {
                string s = Regex.Replace(request.Trim(), @"\A(?:请帮我|请(?!问)|帮我|please +) *", "", Options, Limit);
                string route = Regex.Replace(s, Quoted, "_", Options, Limit);
                var parts = Local.Commands(route);
                if (Is(request, Controls))
                    return parts.Any(Suspected) || Suspected(Regex.Replace(route, Controls, "", Options, Limit));
                if (!parts.Any(Suspected)) return false;
                if (parts.Length != 1 || request.Length > 640) return true;
                string original=s;
                s = s.TrimEnd('。', '.', '!', '！').TrimEnd();
                if (Is(s, @"\A(?:(?:点击|点一下|点|单击) *(?:" + Zh + @"|(?:高亮的|这个|那个)按钮)|click +(?:" + En + @"|(?:this|that|the +highlighted) +button))\z"))
                    intent = new Step { Op = "click" };
                else if (Is(s, @"\A(?:切换 *(?:" + Zh + @"|高亮的复选框)|toggle +(?:" + En + @"|the +highlighted +checkbox))\z"))
                    intent = new Step { Op = "toggle" };
                else if (Is(s, @"\A(?:再(?:次)?(?:标|标注|高亮)(?:一下|一次)?(?:" + Zh + @")?|(?:标注|高亮) *" + Zh +
                    @"|highlight +" + En + @"(?: +again)?)\z"))
                    intent = new Step { Op = "highlight" };
                else if (Is(s, @"\A(?:" + ZhField + @"(?:的内容是什么|里面有什么|有什么)|(?:读出|读取) *" + ZhField +
                    @"|(?:what(?: +is|['’]s) +in|read) +" + EnField + @")[?？]?\z"))
                    intent = new Step { Op = "read" };
                else {
                    intent = Edit(s,original,out originalValue);
                    if (intent == null && GeneralQuestion(s)) return false;
                }
                return true;
            } catch (RegexMatchTimeoutException) { return true; }
        }

        static Step Edit(string s,string original,out string originalValue)
        {
            originalValue=null;
            var m = Regex.Match(s, @"\A(?:" +
                @"(?:在|往|向)? *" + ZhField + @" *(?:(?<add>追加)|输入|填入|填写|写入) *[:：]? *" +
                @"|(?:把|将) *" + ZhField + @" *(?:改成|改为|设为) *" +
                @"|(?:fill +" + EnField + @" +with|(?:set|change) +" + EnField + @" +to) +" +
                @")(?<value>.+)\z|\A(?:type|put|write|(?<add>append)) +(?<value>.+?) +" +
                @"(?:here|there|(?:in|into|to) +" + EnField + @")\z", Options, Limit);
            if (!m.Success) return null;
            var capture=m.Groups["value"];
            string value = capture.Value.Trim();
            bool quoted=Is(value, @"\A" + Quoted + @"\z");
            if (quoted) value = value.Substring(1, value.Length - 2);
            else if (!Is(value, @"\A[\p{L}\p{N}][\p{L}\p{N}\p{M} _@.-]*\z") ||
                Is(value, Zh + @"|不|别|勿|没|取消|停止|暂停|撤销|等等|然后|接着|并|再|或者|还是|点击|按下|保存|提交|发送|删除|输入|填入|追加|改成|改为|" +
                    @"\b(?:no|not|never|stop|cancel|undo|wait|then|and|or|but|instead|unless|if|maybe|click|press|save|submit|send|delete|type|fill|append|change|toggle|here|there|it|this|that)\b"))
                return null;
            if (String.IsNullOrWhiteSpace(value) || value.Length > 512) return null;
            // Only “fill it with api.” ends in the value. In “type api here.”
            // and “fill it with ‘api’.” the period belongs to the instruction.
            originalValue=!quoted && capture.Index+capture.Length==s.Length
                ? original.Substring(capture.Index).Trim():value;
            return new Step { Op = m.Groups["add"].Success ? "append" : "set", Text = value };
        }

        static bool Protected(Node node)
        {
            string name = node.Name.Replace('_', ' ');
            if(node.Role=="checkbox" && (string.Equals(name,"Pin",StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name,"Pin note",StringComparison.OrdinalIgnoreCase)))return false;
            return Rules.Restricted(new Step { Op = "set" }, new Node { Name = name }) ||
                Is(name, @"密钥|口令|安全码|助记词|令牌|地址栏|地址和搜索栏|网址栏|银行卡|信用卡|发布|移除|注销|" +
                    @"\b(?:passphrase|secret|recovery phrase|security code|one[ -]?time (?:code|password)|api[ _-]?key|token|" +
                    @"pin|cvv|otp|verification code|private key|credit card|address(?: and search)? bar|location bar|publish|remove|buy|sign[ -]?out|log[ -]?out)\b");
        }

        internal static Step Bind(Step intent, Node n)
        {
            if (intent == null || n == null || n.Id <= 0 || !n.Enabled || n.ValueClipped ||
                String.IsNullOrWhiteSpace(n.RuntimeKey) || String.IsNullOrWhiteSpace(n.Name) ||
                n.Name.Length > 180 || Is(n.Name, Controls) || Protected(n)) return null;
            bool field = n.Role == "field";
            bool button = n.Role == "button" && !n.Editable;
            bool check = n.Role == "checkbox" && !n.Editable && (n.Value == "On" || n.Value == "Off");
            if (field) {
                if (n.Value == null || n.Value.Length > 512 || String.IsNullOrEmpty(n.ValueHash) ||
                    n.Value.IndexOf('\0') >= 0) return null;
                using (var sha = SHA256.Create())
                    if (Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(n.Value))) != n.ValueHash) return null;
            }
            switch (intent.Op) {
                case "set": case "append":
                    if (!field || !n.Editable || !DictationLine.VisibleLine(intent.Text,512) ||
                        (intent.Op == "append" && n.Value.Length + intent.Text.Length > 512)) return null;
                    return new Step { Op = intent.Op, Id = n.Id, Text = intent.Text };
                case "read": if (!field) return null; break;
                case "click": if (!button) return null; break;
                case "toggle": if (!check) return null; break;
                case "highlight": if (!field && !button && !check) return null; break;
                default: return null;
            }
            return new Step { Op = intent.Op, Id = n.Id };
        }
    }
}
