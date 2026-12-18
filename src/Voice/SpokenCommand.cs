using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Only finished transcripts. Preserve the original field and accept one
    // explicit correction between two short, unquoted values.
    internal static partial class SpokenCommand
    {
        const string Value = @"[\p{L}\p{Nd}][\p{L}\p{Nd} ]{0,79}";
        const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        internal static bool CanEdit(string text)
        {
            return !string.IsNullOrWhiteSpace(text) && text.Length<=512 &&
                !Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]",Options);
        }

        static readonly Regex Correction = new Regex(
            @"\A(?:" +
                @"(?<prefix>(?:请帮我|请|帮我)?(?:在|把|将|往|向)?(?:标题|备注|主题|姓名|名称|内容|描述)(?:填入|填写|输入|写入|设为) *)" +
                @"(?<old>" + Value + @")[,，。] *(?:改成|改为|换成) *|" +
                @"(?<prefix>(?:please +)?(?:fill|set) +(?:title|notes|subject|name|description|content) +(?:with|to) +)" +
                @"(?<old>" + Value + @")(?:, *|\. +)change +to +)" +
            @"(?<value>" + Value + @")[。.]?\z", Options, TimeSpan.FromMilliseconds(100));

        static readonly Regex Ambiguous = new Regex(
            @"不|没|别|勿|否|停|取消|算了|撤销|等等|等下|也许|可能|或者|还是|然后|接着|改成|改为|换成|改到|填写|输入|填入|写入|设为|追加|" +
            @"点击|按下|打开|关闭|提交|发送|删除|保存|" +
            @"\b(?:no|not|never|cannot|stop|cancel|pause|abort|undo|wait|then|and|or|but|instead|change|set|" +
            @"maybe|perhaps|unless|if|fill|append|type|click|press|open|close|submit|send|delete|save)\b", Options, TimeSpan.FromMilliseconds(100));

        // A repair cannot introduce another action, an alternative or a
        // reference that would require resolving earlier conversation.
        static readonly Regex ExtraAction = new Regex(
            @"或|并|吗|呢|改填|填到|改写到|核对|复制|粘贴|切回|切换|勾选|高亮|撤回|放弃|"+
            @"\b(?:also|either|both|use|switch|toggle|check|review|copy|paste|highlight|drop)\b",
            Options,TimeSpan.FromMilliseconds(60));

        static bool ExplicitField(string name)
        {
            return !Ambiguous.IsMatch(name) && !ExtraAction.IsMatch(name) &&
                !Regex.IsMatch(name,@"\A(?:在|把|将|到|请|请帮我|帮我)\z|窗口|它|这里|那里|这个|那个|任意|之前|字段|输入框|和|"+
                    @"\b(?:it|that|this|there|here|window|app|field|other|the|next|previous|with|to|in|into)\b",
                    Options,TimeSpan.FromMilliseconds(60));
        }

        // A missing field is repairable only when the verb and the literal
        // value are explicit. Never infer either from similar sounding text.
        internal static string UnmatchedValue(string text,out string label)
        {
            label=null;
            if(!CanEdit(text) || text.Length>180)return null;
            try {
                var match=Regex.Match(text,@"\A(?:(?:请|请帮我)?(?:在|把|将)?(?<name>[\u3400-\u9fff]{1,32}?)(?:填入|写入|设为) *|"+
                    @"(?:please +)?(?:fill|set) +(?<name>[a-z][a-z0-9 ]{0,47}?) +(?:with|to) +)"+
                    @"(?<value>"+Value+@"[.。]?)\z",Options,TimeSpan.FromMilliseconds(60));
                if(!match.Success || !ExplicitField(match.Groups["name"].Value.Trim()))return null;
                string value=match.Groups["value"].Value;
                if(Ambiguous.IsMatch(value) || ExtraAction.IsMatch(value))return null;
                label=match.Groups["name"].Value.Trim();
                return value;
            } catch(RegexMatchTimeoutException) { return null; }
        }

        // Two separate finals can arrive before the first field is painted.
        // Both must be self-contained. Return literal text, never a command
        // assembled from either value, a partial hypothesis or a prior edit.
        static bool QuickLiteral(string value)
        {
            string word=value.TrimEnd('.','。');
            return word.Length<=48 && ExplicitField(word) &&
                Regex.IsMatch(word,@"\A[A-Za-z0-9\u3400-\u9fff]+(?: +[A-Za-z0-9\u3400-\u9fff]+){0,5}\z",
                    Options,TimeSpan.FromMilliseconds(60)) &&
                !Regex.IsMatch(word,@"再|刚才|上一个|下一个|原文|建议格式|原来|前面|后面|那个|哪个|什么|怎么|"+
                    @"如何|如果|要么|吧|么|是否|确认|执行|退出|听写|滚动|返回|改造|改道|请|"+
                    @"\b(?:them|these|those|another|same|original|suggestion|again|please|what|which|why|how|"+
                    @"where|when|who|can|could|would|should|confirm|run|quit|exit|scroll|return|go back)\b",
                    Options,TimeSpan.FromMilliseconds(60));
        }

        internal static bool QuickFill(string text,out string field,out string value)
        {
            field=value=null;
            string name;
            string original=UnmatchedValue(text,out name);
            if(original==null)return false;
            try {
                // In particular, never infer 在 from 再 or supply a missing verb.
                string prefix=text.Substring(0,text.Length-original.Length);
                if(!Regex.IsMatch(prefix,@"\A(?:(?:请帮我|请)?(?:在|把|将)(?!再|在|把|将)|"+
                    @"(?:please +)?(?:fill +[a-z0-9 ]+ +with +|set +[a-z0-9 ]+ +to +)\z)",
                    Options,TimeSpan.FromMilliseconds(60)) || !QuickLiteral(original))return false;
                field=name;
                value=original;
                return true;
            } catch(RegexMatchTimeoutException) { return false; }
        }

        // Qualify only one simple English clause with an unrecognized
        // opening. Do not turn a partial, a stop or a correction into a draft.
        internal static bool CanRehear(string text)
        {
            if(!CanEdit(text) || text.Length>128)return false;
            try {
                var match=Regex.Match(text,@"\A(?<first>[a-z]{2,16}) (?<field>[a-z][a-z0-9 ]{0,47}?) "+
                    @"(?:with|to) (?<literal>[a-z0-9][a-z0-9 ]{0,47}[.]?)\z",Options,TimeSpan.FromMilliseconds(60));
                if(!match.Success || Ambiguous.IsMatch(text) || ExtraAction.IsMatch(text))return false;
                if(Regex.IsMatch(text,@"\b(?:dont|doesnt|wont|cant|do|avoid|skip|please|except|without|refuse|reject|"+
                    @"prevent|deny|end|dismiss|ignore|finish|only|leave|remove|clear|erase|replace|put|write|enter|"+
                    @"run|execute|select|turn|disable|enable|start|scroll|close|read|show|find|go|move|edit)\b",
                    Options,TimeSpan.FromMilliseconds(60)))return false;
                return QuickLiteral(match.Groups["first"].Value) && ExplicitField(match.Groups["field"].Value) &&
                    QuickLiteral(match.Groups["literal"].Value);
            } catch(RegexMatchTimeoutException) { return false; }
        }

        internal static bool AlternateMatches(string text,string second)
        {
            string name,value;
            if(!CanRehear(text) || !QuickFill(second,out name,out value))return false;
            int first=text.IndexOf(' '),next=second.IndexOf(' ');
            // Compare the actual strings, including capitalization, numbers
            // and punctuation. Never splice the two readings together.
            return first>0 && next>0 &&
                string.Equals(text.Substring(first),second.Substring(next),StringComparison.Ordinal);
        }

        internal static string QuickValue(string text)
        {
            if(!CanEdit(text) || text.Length>96)return null;
            try {
                var match=Regex.Match(text,@"\A(?:(?:请帮我|请)?(?:改成|改为|换成) *|(?:please +)?change +to +)"+
                    @"(?<value>"+Value+@"[.。]?)\z",Options,TimeSpan.FromMilliseconds(60));
                string value=match.Groups["value"].Value;
                return match.Success && QuickLiteral(value) ? value : null;
            } catch(RegexMatchTimeoutException) { return null; }
        }

        // true reserves a correction locally. A null destination and no
        // review denotes an incomplete, negated or compound request.
        internal static bool FieldReply(string text,out string destination,out bool review)
        {
            destination=null;
            review=false;
            bool? format;
            if(string.IsNullOrWhiteSpace(text) || ValueReply(text,out format))return false;
            var limit=TimeSpan.FromMilliseconds(60);
            try {
                string s=text.Trim(' ');
                const string check=@"(?:(?:切换到后台|转到后台)核对(?:这一步|这个预览)?|核对(?:这一步|这个预览)|"+
                    @"review +(?:this +step|(?:this +)?in +background)\b)";
                const string lead=@"(?:(?:不[,，] *|请 *)?(?:改填到?|填到|改写到)|(?:no, +|please +)?(?:use|put +it +(?:in|into)) +)";
                string route=Regex.Replace(s,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]","",Options,limit);
                // Reserve common mishearings locally without translating a
                // near-sounding verb into a field change or a time correction.
                if(Regex.IsMatch(route,@"\A(?:请 *)?(?:改造|改道|改到) *(?:标题|备注|主题|姓名|名称|内容|描述|颜色|编号|标签)",
                    Options,limit))return true;
                bool checkHint=Regex.IsMatch(route,@"\A(?:(?:不要|别|不|请|do +not +|don['’]t +|please +) *)?"+check,Options,limit);
                if(!checkHint && !Regex.IsMatch(route,@"\A(?:不要|别|不|do +not +|don['’]t +|never +)?"+lead,Options,limit))
                    return false;
                // Preserve unrelated 'use' instructions.
                if(!checkHint && Regex.IsMatch(route,@"\buse\b",Options,limit) &&
                    !Regex.IsMatch(route,@"\binstead\b",Options,limit))return false;
                if(!CanEdit(text) || text.Length>112)return true;
                if(checkHint) {
                    review=Regex.IsMatch(s,@"\A(?:请 *|please +)?"+check+@" *[。！.!]?\z",Options,limit);
                    return true;
                }
                var m=Regex.Match(s,@"\A(?:(?:不[,，] *|请 *)?(?:改填到?|填到|改写到) *(?<name>[\u3400-\u9fffA-Za-z][\u3400-\u9fffA-Za-z0-9 ]{0,47}?)"+
                    @"(?:输入框|字段)?|(?:no, +|please +)?(?:use|put +it +(?:in|into)) +(?:the +)?"+
                    @"(?<name>[a-z][a-z0-9 ]{0,47}?)(?: +field)?,? +instead) *[。！.!]?\z",Options,limit);
                if(!m.Success)return true;
                string name=m.Groups["name"].Value.Trim();
                if(!ExplicitField(name))return true;
                destination=name;
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        internal static string Review(string text)
        {
            if (String.IsNullOrEmpty(text) || text.Length > 240) return text;
            try
            {
                var match = Correction.Match(text);
                if (!match.Success) return text;
                string old = match.Groups["old"].Value.TrimEnd();
                string value = match.Groups["value"].Value.TrimEnd();
                if (old == value || Ambiguous.IsMatch(old) || Ambiguous.IsMatch(value)) return text;
                return match.Groups["prefix"].Value + value;
            }
            catch (RegexMatchTimeoutException) { return text; }
        }

        // A value switch is meaningful only on a pending single-field card.
        // Reserve compound or negated replies locally, but leave explicit
        // field values to the ordinary command parser.
        internal static bool ValueReply(string request,out bool? original)
        {
            original=null;
            if(string.IsNullOrWhiteSpace(request))return false;
            const string heard=@"(?:用原文|保留原文|使用原文|(?:use|keep) +(?:the +)?original)";
            const string suggested=@"(?:用建议格式|使用建议格式|use +(?:the +)?suggestion)";
            try {
                string text=request.Trim(' ');
                if(text.Length<=72 && !Regex.IsMatch(text,@"[^A-Za-z\u3400-\u9fff .!。！]",Options,TimeSpan.FromMilliseconds(60))) {
                    var m=Regex.Match(text,@"\A(?:请|please +)?(?:(?<original>"+heard+@")|"+suggested+
                        @") *[。！.!]?\z",Options,TimeSpan.FromMilliseconds(60));
                    if(m.Success) { original=m.Groups["original"].Success;return true; }
                }
                return Regex.IsMatch(text,@"\A(?:请|please +)?(?:不要|别|do +not +|don['’]t +)?(?:"+
                    heard+"|"+suggested+@")(?![a-z])",Options,TimeSpan.FromMilliseconds(60));
            } catch(RegexMatchTimeoutException) { return true; }
        }

        // Format short display labels in hands-free requests. Literal quotes,
        // mixed case, punctuation, prose and technical fields are left alone.
        // The caller shows the original transcript and reviews the exact edit.
        internal static string DisplayValue(string request,Node field,string original)
        {
            if(field==null || !field.Editable || string.IsNullOrEmpty(original) || original.Length>33 ||
                string.IsNullOrEmpty(request) || request.Length>150 || !request.EndsWith(original,StringComparison.Ordinal) ||
                !Regex.IsMatch(field.Name,@"\A(?:title|subject|name|notes|label|heading|标题|主题|名称|备注|标签)\z",Options) ||
                !Regex.IsMatch(request,@"\A(?:please +)?(?:(?:fill|set) +[\p{L} ]{1,40} +(?:with|to) +|change +to +|"+
                    @"(?:在|将|把)?[\p{IsCJKUnifiedIdeographs}]{1,18}(?:填入|设为|改为|改成) *|(?:改成|改为) *)[A-Za-z0-9]+[.。]?\z",Options))
                return original;
            string word=original.TrimEnd('.','。');
            if(Regex.IsMatch(word,@"\A[a-z]{2,32}\z"))return char.ToUpperInvariant(word[0])+word.Substring(1);
            if(Regex.IsMatch(word,@"\A(?:[A-Z][a-z]{1,31}|[A-Z]{1,6}[0-9]{1,8})\z"))return word;
            return original;
        }

        // A single-letter recognition slip may suggest one editable field in
        // Guide. Never use this for clicks, writes, model input or follow-ups.
        internal static Node GuideSuggestion(Shot scene,string request)
        {
            var m=Regex.Match(request??"",@"\A(?:please +)?(?:highlight|point (?:at|to)|show me) +([a-z]{5,32})[.!]?\z",Options);
            if(!m.Success)return null;
            string heard=m.Groups[1].Value.ToLowerInvariant();
            Node match=null;
            foreach(var candidate in scene.Nodes.Where(n=>n.Enabled && n.Editable && n.Role=="field")) {
                string label=candidate.Name.ToLowerInvariant();
                if(label.Length!=heard.Length || !Regex.IsMatch(label,@"\A[a-z]+\z"))continue;
                int differences=0;
                for(int i=0;i<label.Length;i++)if(label[i]!=heard[i])differences++;
                if(differences==0)return null;
                if(differences!=1)continue;
                if(match!=null)return null;
                match=candidate;
            }
            return match;
        }
    }
}
