using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // This navigation command must stand alone. It never names an app,
    // looks up a title, chooses a tab or supplies a follow-up action.
    internal static class WindowReturn
    {
        const string Chinese=@"(?:切回|换回|返回|回到)(?:上一个|上个|上一|刚才的|之前的|原来的|原)窗口";
        const string English=@"(?:(?:switch +back|go +back|return|switch) +to +(?:the +)?(?:previous|last|other) +window|switch +back)";
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(60);

        // true reserves the request locally. Only an unambiguous literal
        // phrase makes 'allow' true. Do not repair a misheard destination.
        internal static bool Parse(string text,out bool allow)
        {
            allow=false;
            if(string.IsNullOrWhiteSpace(text))return false;
            try {
                string s=text.Trim(' ');
                if(s.Length<=96 && !Regex.IsMatch(s,@"[^a-zA-Z\u3400-\u9fff .,!，。！]",RegexOptions.CultureInvariant,Limit)) {
                    allow=Regex.IsMatch(s,@"\A(?:(?:请|请帮我)?"+Chinese+@"|(?:please +)?"+English+
                        @"(?:,? +please)?) *[。！.!]?\z",Options,Limit);
                    if(allow)return true;
                }
                // Preserve genuine field values such as “Type 'Switch back'
                // in Notes”. Live dictation bypasses this parser altogether.
                if(Regex.IsMatch(s,@"\A(?:在.{1,40}(?:填入|写入|输入|追加)|(?:填写|输入|写入)|(?:type|write|fill|append|put|enter)\b)",
                    Options,Limit))return false;
                return Regex.IsMatch(s,@"(?:切回|换回|返回|回到).{0,14}窗口|(?<![a-z])(?:switch *back\b|"+
                    @"(?:switch|go +back|return) +to +(?:the +)?(?:previous|last|other) +window\b)",Options,Limit);
            } catch(RegexMatchTimeoutException) { return true; }
        }
    }
}
