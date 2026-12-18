using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // A late first transcript may only confirm the exact name of an already
    // visible field. No prefix, loose substring, model suggestion or ordinal.
    internal static class SpokenField
    {
        static readonly Regex Target=new Regex(
            @"\A(?:请帮我|请(?!问)|帮我|please +)? *(?:"+
            @"(?:高亮|标出|标记|指出|指向|圈出|找到|highlight +|point +(?:at|to) +|show +me +) *(?<field>.+?)"+
            @"|(?:where +(?:is|can +I +find)|where['’]s) +(?:the +)?(?<field>.+?)(?: +(?:field|text +box))?"+
            @"|(?:请问 *)?(?<field>.+?)(?:输入框|文本框)?(?:在哪里|在哪儿|在哪|在什么位置)) *[。.!！?？]?\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

        internal static string Stamp(string name)
        {
            if(string.IsNullOrWhiteSpace(name) || name.Length>180)return null;
            string exact=Regex.Replace(name.Trim(),@" +"," ").ToUpperInvariant();
            using(var hash=SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.Unicode.GetBytes(exact)));
        }

        // A partial fill can name a field before any content is spoken.
        // This is a pointer only. Never feed it into Names or GuideReply
        // as a previous action, even if the following utterance says "here".
        static readonly Regex Opening=new Regex(
            @"\A(?:(?:请帮我|请|帮我)? *(?:在|往|向|把|将) *(?<name>[\u3400-\u9fffA-Za-z0-9 _-]{1,48}?)(?: *(?:填入|填写|输入|写入|改成|改为|设为|追加))?"+
            @"|(?:please +)?(?:fill|set|append) +(?<name>[A-Za-z0-9\u3400-\u9fff][A-Za-z0-9\u3400-\u9fff _-]{0,59}?)(?: +(?:with|to))?) *[。.!！]?\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(60));

        // The small English preview decoder sometimes inserts an h or
        // repeats letters ("Fhil notes with", "Fillll notes with green").
        // Require the connector as well as an exact label in this case.
        // Never repair the transcript sent to the final command parser.
        static readonly Regex UnsteadyFill=new Regex(
            @"\A(?:please +)?(?<verb>f+h?i+l+) +(?<name>[a-z0-9][a-z0-9 _-]{0,59}?) +with(?: +[a-z0-9 -]+)? *[.!]?\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(60));

        internal static Node EditPrefix(Shot shot,string text)
        {
            if(shot==null || string.IsNullOrWhiteSpace(text) || text.Length>96)return null;
            try {
                string words=text.Trim(' ');
                var match=UnsteadyFill.Match(words);
                if(!match.Success || string.Equals(match.Groups["verb"].Value,"fill",StringComparison.OrdinalIgnoreCase))
                    match=Opening.Match(words);
                if(!match.Success || Local.Commands(text).Length!=1)return null;
                string label=match.Groups["name"].Value.Trim(' ');
                // A form can have both "Notes" and "Notes with Green".
                // Once the value starts, let the command grammar separate
                // it from the field, even if a longer field exists.
                if(Regex.IsMatch(label,@"填入|填写|输入|写入|改成|改为|设为|追加|\b(?:to|with)\b",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return null;
                if(label.Length==0 || Regex.IsMatch(label,@"\A(?:这里|那里|这个|那个|它|it|this|that|here|there)\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return null;
                // Local.Find also has a fuzzy fallback for final commands.
                // Reject it here. A partial must already match the whole name.
                var node=Local.Find(shot,label,true);
                if(node==null || !string.Equals(label,node.Name,StringComparison.OrdinalIgnoreCase) ||
                    !node.Editable || node.Role!="field" ||
                    GuideReply.Bind(new Step { Op="highlight" },node)==null)return null;
                return node;
            } catch(RegexMatchTimeoutException) { return null; }
        }

        internal static bool Names(string text,string stamp)
        {
            if(stamp==null || string.IsNullOrWhiteSpace(text) || text.Length>240 ||
                Local.Commands(text).Length!=1 || Regex.IsMatch(text,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))return false;
            try {
                Step reply;
                if(GuideReply.TryParse(text,out reply))return false;
                var match=Target.Match(text.Trim());
                if(!match.Success)return false;
                string field=match.Groups["field"].Value.Trim();
                return !field.StartsWith("#",StringComparison.Ordinal) && Stamp(field)==stamp;
            } catch(RegexMatchTimeoutException) { return false; }
        }
    }
}
