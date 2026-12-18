using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Opening the microphone and describing the reviewed check state are
    // separate commands. Neither one produces an executable desktop step.
    internal static class ToggleSpeech
    {
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(80);
        const string Unsafe=@"[\p{Cc}\p{Cf}\p{Cs}\p{Co}\p{Zl}\p{Zp}\u034f\ufe00-\ufe0f]";
        const string Quoted=@"(?:""[^""]*""|“[^“”]*”|‘[^‘’]*’|「[^「」]*」|『[^『』]*』|(?<!\w)'[^']*')";
        const string Lead=@"\A(?:(?:请帮我|请|帮我|麻烦你) *[，,]? *|please(?: *[,，] *| +))";
        const string Marker=@"语音开关|(?<![a-z])voice[ -]*toggle(?![a-z])";
        const string Start=@"\A(?:(?:(?:开始|开启|启动|启用|进入) *)?语音开关(?:模式)?"+
            @"(?: *[:：,，]? *(?<label>.+))?|(?:(?:start|begin|enable) +(?:the +)?)?voice[ -]toggle(?: +mode)?"+
            @"(?:(?: +| *[:：,，] *)(?:for +)?(?:the +)?(?<label>.+))?)\z";
        const string Ordinary=@"\A(?:"+
            @"(?:click|press|toggle|check|uncheck|select|highlight|show|find|read|locate|explain|where|how|what|type|write|put|fill|append|set|change)\b"+
            @"|(?:点击|点|勾选|取消勾选|选择|选中|切换|按下|标注|高亮|查找|读取|读出|找到|解释|什么是|如何|怎么)"+
            @"|(?:在|把|将|向|往)[^，,；;。]{0,64}(?:填写|填入|写入|输入(?!框)|追加|改成|改为|设为|替换为)"+
            @"|语音开关(?:按钮|复选框|输入框)?(?:在哪|在什么位置|是什么))";
        const string Write=@"填写|填入|写入|输入(?!框)|追加|改成|改为|设为|替换为";
        const string Compound=@"(?:然后|同时|再|接着|之后|并且?|或者|[，,；;。]|\b(?:and|or|then|also)\b)";
        const string Ambiguous=@"(?:语音|开关|模式|复选框|选项|它|这个|那个|这里|那里|当前|全部|所有|不|没|勿|别|吗|呢|请|帮我|"+
            @"和|或|再|并|然后|接着|之后|同时|如果|还是|是否|能否|停止|暂停|取消|撤销|开始|启动|勾选|选中|打开|关闭|开启|点击|"+
            @"切换|输入|写入|填入|追加|发送|删除|保存|提交|按钮|密码|\b(?:voice|toggle|mode|box|checkbox|check|uncheck|checked|unchecked|"+
            @"this|that|it|here|there|current|all|both|any|every|and|or|then|also|but|instead|unless|if|maybe|not|never|no|don|stop|cancel|"+
            @"pause|undo|please|begin|start|turn|on|off|enable|disable|open|close|click|press|type|write|fill|change|set|append|"+
            @"send|save|submit|delete|button|password|is|are|should|can|could|would|will|for|to|the)\b|"+
            @"\A(?:\d+|第[一二三]个|这|那|first|second|one|all)\z)";

        static bool Has(string text,string pattern)
        {
            return Regex.IsMatch(text,pattern,Options,Limit);
        }
        static bool Exact(string text,string pattern)
        {
            return Has(text,@"\A(?:"+pattern+@")\z");
        }
        static string Clean(string text)
        {
            string s=Regex.Replace(text.Trim(),@"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])","",Options,Limit);
            s=Regex.Replace(s,Lead,"",Options,Limit);
            return Regex.Replace(s,@"(?: +for +me)?(?:(?: *[,，] *| +)please|(?<=选项|选框)吧)? *[.!。！]?\z","",Options,Limit);
        }
        // The menu and recognizer share the same literal alphabet. Avoid
        // Unicode case folding, look-alike scripts and invisible suffixes.
        const string Glyphs=@"A-Za-z0-9\u3400-\u4dbf\u4e00-\u9fff";
        internal static bool Label(string name)
        {
            if(string.IsNullOrEmpty(name) || name.Length>64)return false;
            try {
                return Regex.IsMatch(name,@"\A["+Glyphs+@"](?:["+Glyphs+@" _-]*["+Glyphs+@"])?\z",
                    RegexOptions.CultureInvariant,Limit) && !Has(name.Replace('_',' '),Ambiguous);
            } catch(RegexMatchTimeoutException) { return false; }
        }

        // null reserves a doubtful request locally. Only an explicit unnamed
        // request returns an empty string and invites manual selection.
        internal static bool Parse(string request,out string name)
        {
            name=null;
            if(string.IsNullOrWhiteSpace(request))return false;
            try {
                string s=Clean(request);
                string route=Regex.Replace(s,Quoted,"_",Options,Limit);
                bool unsafeText=Has(request,Unsafe);
                if(unsafeText)route=Regex.Replace(route,Unsafe,"",Options,Limit);
                var marker=Regex.Match(route,Marker,Options,Limit);
                if(!marker.Success)return false;
                string before=route.Substring(0,marker.Index);
                if(Has(before,Compound))return true;
                if(Has(route,Ordinary) || Has(before,Write))return false;
                if(unsafeText || request.Length>192)return true;
                var match=Regex.Match(s,Start,Options,Limit);
                if(!match.Success)return true;
                var capture=match.Groups["label"];
                if(!capture.Success) { name="";return true; }
                string label=Regex.Replace(capture.Value.Trim(),@"(?: *复选框| +check *box)\z","",Options,Limit);
                if(Exact(label,Quoted))label=label.Substring(1,label.Length-2);
                if(Label(label))name=label;
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        const string Stop=@"停|停下|停下来|暂停|别动|停止操作|(?:停止|结束|退出|取消)(?:语音开关(?:模式)?)"+
            @"|停止|stop(?: +now)?|cancel|pause|(?:stop|cancel|end|exit) +(?:the +)?voice +toggle(?: +mode)?";
        const string Veto=@"\A(?:(?:不要|别|请勿|勿)(?:再)?(?:取消勾选|勾选|打开|关闭)"+
            @"|(?:don['’]?t|do +not|never) +(?:un[ -]?check|check|turn +(?:on|off))\b)";

        internal static bool Approaching(string text,string expected)
        {
            if(string.IsNullOrEmpty(text) || text.Length>32)return false;
            try {
                string action=expected=="on"?"(?:勾选|打开)":"(?:取消勾选|关闭)";
                return Exact(Clean(text),action+"(?:这个|此)(?:复)?选");
            } catch(RegexMatchTimeoutException) { return false; }
        }

        internal static string Control(string text,string name,bool partial)
        {
            if(string.IsNullOrWhiteSpace(text) || text.Length>192)return null;
            try {
                if(Regex.IsMatch(text,@"[^"+Glyphs+@" _.,!，。！'’-]",RegexOptions.CultureInvariant,Limit))return null;
                // A local final may punctuate the polite ending as a
                // separate sentence. Accept that ending only, never a verb.
                string s=Clean(Regex.Replace(text.Trim(),@"\. +please[.!]?\z",", please",Options,Limit));
                s=Regex.Replace(s,@"(?<=选项|选框) *[,，]? *谢谢\z","",Options,Limit);
                // A provisional 取消 may be the beginning of 取消勾选.
                if(Exact(s,Stop) || (!partial && s=="取消") || Has(s,Veto))return "stop";
                if(!Label(name))return null;
                string label=Regex.Escape(name);
                string zh=@" *(?:(?:这个|此)(?:选项|复选框)|"+label+@"(?: *(?:这个选项|这个复选框|复选框|选项))?)";
                string en=@" +(?:this +(?:box|check *box)|(?:the +)?"+label+@"(?: +(?:check *box|box))?)";
                if(Exact(s,@"(?:取消勾选|关闭)"+zh+@"|(?:un[ -]?check|turn +off)"+en+@"|turn"+en+@" +off"))return "off";
                if(Exact(s,@"(?:勾选|打开)"+zh+@"|(?:check|turn +on)"+en+@"|turn"+en+@" +on"))return "on";
                return null;
            } catch(RegexMatchTimeoutException) { return null; }
        }
    }

    // Single approved change, single utterance. Keep only the expected state
    // and audio progress. The native worker must still revalidate the control.
    internal sealed class ToggleIntent
    {
        readonly object gate=new object();
        readonly string expected;
        int lastVoiced,firstVoiced,revision,inspected,withdrawnThrough;
        bool needsEnding,approaching,expedited;
        // "bot" can sound like "box" and 选集 like 选项 until the final
        // syllable settles. Count only new voiced audio, never wall time
        // or repeated decodes. A correction breaks the entire streak.
        internal const int EndingBytes=125*32;
        internal static bool NeedsEnding(string text)
        {
            return text!=null && (text.IndexOf("box",StringComparison.OrdinalIgnoreCase)>=0 ||
                text.Replace(" ","").Contains("选项"));
        }
        bool opened,candidate,ready,settled,ended,claimed,finalOnly;

        internal ToggleIntent(bool desiredOn) { expected=desiredOn?"on":"off"; }
        internal bool FinalOnly { get { lock(gate)return finalOnly; } }
        internal void RequireFinal()
        {
            lock(gate) {
                if(opened || ended)throw new InvalidOperationException();
                finalOnly=true;
            }
        }
        internal bool Ready { get { lock(gate)return ready; } }
        // A likely ending can start one read-only inspection. Neither
        // that cue nor a wall-clock delay can ever count as a vote.
        int Pending { get { return !ended && (approaching || candidate || ready)?revision:0; } }
        internal int Proposal { get { lock(gate)return Pending; } }

        // A previous inspection can span several new hypotheses. Once per
        // phrase, allow the next fresh read to start when the same streak
        // is within one 50 ms preview of the ending threshold. Starting
        // earlier can exhaust this read before the next vote even arrives.
        // No result, permission or vote carries over from the previous read.
        bool Expedite {
            get { return !expedited && inspected>withdrawnThrough && !ready &&
                candidate && needsEnding && lastVoiced-firstVoiced>=EndingBytes-50*32; }
        }
        internal int PreparationDelay {
            get { lock(gate)return Pending<=inspected?-1:ready || Expedite?0:approaching?30:needsEnding?75:0; }
        }
        internal bool BeginInspection()
        {
            lock(gate) {
                if(Pending<=inspected)return false;
                if(Expedite)expedited=true;
                inspected=revision;
                return true;
            }
        }
        internal bool Ended { get { lock(gate)return ended; } }
        internal bool Claimed { get { lock(gate)return claimed; } }
        void Retire() { ended=true;ready=false; }
        internal void End() { lock(gate)Retire(); }
        internal void Freeze(int phrase)
        {
            lock(gate) {
                if(phrase!=1)Retire();
                else if(!ended)opened=true;
            }
        }
        internal void Hear(int phrase,string text,string label,bool final,int voiced)
        {
            string word=ToggleSpeech.Control(text,label,!final);
            bool near=word==null && !final && ToggleSpeech.Approaching(text,expected);
            Listen(phrase,word,final,voiced,word==expected && !final && NeedsEnding(text),near);
        }
        internal void Listen(int phrase,string word,bool final,int voiced,bool ending=false,bool near=false)
        {
            lock(gate) {
                if(ended || !opened)return;
                if(phrase!=1 || word=="stop" || (word!=expected && (final || word=="on" || word=="off"))) {
                    Retire();return;
                }
                if(settled)return;
                if(final) { ready=settled=true;revision++;return; }
                // Continue honoring stops and reversals during the phrase.
                // The user opted out of every speculative provider check.
                if(finalOnly)return;
                bool fresh=voiced>lastVoiced;
                if(fresh)lastVoiced=voiced;
                if(word!=expected) {
                    if(near && !approaching && fresh && revision==0) { approaching=true;revision++; }
                    else if(!near)approaching=false;
                    if(!approaching)withdrawnThrough=revision;
                    candidate=ready=false;
                    return;
                }
                if(!fresh)return;
                approaching=false;
                if(!candidate) { firstVoiced=voiced;needsEnding=false; }
                needsEnding|=ending;
                ready=candidate && (!needsEnding || voiced-firstVoiced>=EndingBytes);
                candidate=true;
                revision++;
            }
        }
        internal bool Claim()
        {
            lock(gate) {
                if(!ready || ended)return false;
                claimed=true;
                Retire();
                return true;
            }
        }
    }
}
