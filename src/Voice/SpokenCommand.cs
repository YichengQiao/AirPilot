using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Only finished transcripts. Preserve the original field and accept one
    // explicit correction between two short, unquoted values.
    internal static class SpokenCommand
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
