using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Reserve only complete commands for a task-only interruption. A partial
    // may still turn into a negation, a field value or a second instruction.
    internal static class TaskStop
    {
        const string Chinese=@"放弃(?:当前任务|这个任务|这一步)";
        const string English=@"drop +(?:(?:the +)?current|this) +task";
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(60);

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
                if(Regex.IsMatch(s,@"\A(?:在.{1,40}(?:填入|写入|输入|追加)|(?:填写|输入|写入)|(?:type|write|fill|append|put|enter)\b)",
                    Options,Limit))return false;
                return Regex.IsMatch(s,Chinese+@"|(?<![a-z])"+English+@"\b",Options,Limit);
            } catch(RegexMatchTimeoutException) { return true; }
        }
    }
}
