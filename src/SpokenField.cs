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
