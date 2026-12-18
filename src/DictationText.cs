using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // One instance per utterance. This class never dispatches a command or
    // decides which field is safe. The caller must validate the named field.
    internal sealed class DictationText
    {
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(100);
        const string Marker=@"(?:听写|(?<![a-z])dictat(?:e|ing|ion)(?![a-z]))";
        const string Quoted=@"(?:""[^""]*""|“[^“”]*”|‘[^‘’]*’|「[^「」]*」|『[^『』]*』|(?<!\w)'[^']*')";
        const string Label=@"(?<field>[\p{L}\p{N}][\p{L}\p{M}\p{N} _-]{0,63}?)";
        const string ChineseField=Label+@" *(?:(?:的)?(?:输入框|文本框|字段))? *(?:里面|里|中|内)?";
        // A count belongs to the verb. Never infer a longer recording from
        // words in the field name or from a trailing, misplaced quantity.
        const string ChineseCount=@"(?: *(?:[一1](?: *句话?)?|(?<two>[两二2] *句话?)))?";
        const string EnglishCount=@"(?: +(?:(?:one|1) +(?:sentence|phrase)|(?<two>(?:two|2) +(?:sentences|phrases))))?";
        const string Command=@"\A(?:"+
            @"(?:开始 *)?(?:在|往|向) *"+ChineseField+@" *(?:开始 *)?(?:语音|实时)?听写"+ChineseCount+
            @"|(?:开始 *)?(?:语音|实时)?听写"+ChineseCount+@" *(?:到|至|在|进) *"+ChineseField+
            @"|(?:dictate|(?:start|begin) +(?:dictating|dictation))"+EnglishCount+@" +(?:into|in|to) +(?:the +)?"+
                Label+@"(?: +(?:field|box|text +box|input +field))?"+
            @") *[.!。！]?\z";
        const string Compound=@"(?:然后|接着|并且?|再|同时|之后|以后|[，,；;。]) *(?:请|帮我|不要|别)? *"+
            @"(?:开始 *)?(?:(?:在|往|向)[^，,；;。]{1,64}?)? *(?:开始 *)?(?:语音|实时)?听写"+
            @"|(?:\b(?:and|then|also|or)\b|[,;.]) *(?:please +)?(?:do +not +|don['’]t +|never +)?"+
            @"(?:(?:start|begin) +(?:dictating|dictation)|dictate)\b";
        const string Other=@"\A(?:"+
            @"(?:click|press|toggle|select|highlight|mark|read|show|open|find|where +is|where['’]s) +"+
            @"|(?:点击|点一下|单击|点|切换|选择|高亮|标注|打开|读取|查找|查看) *"+
            @"|(?:type|write|put|fill|append|set|change) +"+
            @"|(?:在|向|往|将|把)?[^，,。；;]{0,60}?(?<write>填写|填入|输入(?!框)|写入|追加|改为|改成|设为|替换为)"+
            @"|[^，,。；;]{1,60}?(?:按钮|文本框|输入框|字段|开关) *(?:在哪(?:里|儿)?|在什么位置))";
        const string NumberWord=@"(?:zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|"+
            @"thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|"+
            @"seventy|eighty|ninety|hundred|thousand|million|billion|\d+)";
        const string Quantity=@"(?:[零〇一二两三四五六七八九十百千万几多半\d] *(?:个 *)?(?:句|条|段|行|次|遍|词|字|分钟|秒|元|块|美元)|"+
            @"\b(?:sentences?|phrases?|paragraphs?|lines|twice|times|once|dollars?|euros?|pounds?|yuan)\b|"+
            @"\A(?:人民币|美元|欧元)? *[零〇一二两三四五六七八九十百千万亿点\d ]+(?:个|元|块|美元|欧元)?\z|"+
            @"(?:\A(?:USD *|CNY *|RMB *|EUR *)?|\bfor +)"+NumberWord+@"(?:[ -]+"+NumberWord+@")*(?: *(?:USD|CNY|RMB|EUR))?\z)";
        const string Ambiguous=@"(?:听写|不要|别|不|勿|没|停止|暂停|取消|结束|撤销|算了|这里|那里|这个|那个|当前|"+
            @"以及|或者|还是|然后|接着|同时|之后|并|再|和|或|点击|打开|输入|填写|填入|发送|提交|保存|删除|"+
            @"\b(?:dictat(?:e|ing|ion)|not|no|never|don|stop|cancel|pause|undo|this|that|here|there|it|current|"+
            @"and|or|then|also|but|instead|unless|if|maybe|now|please|click|press|type|send|submit|save|delete|into|to)\b|"+
            @"\A(?:它|这|那|这儿|那儿|此处|框|输入框|文本框|字段|第一[个栏]?|第二[个栏]?|the|field|box|text box|input|first|second|one|\d+)\z)";
        const string Halt=@"(?:\A|[.。!?！？,，;；] *)"+
            @"(?:(?:请帮我|请|帮我|先|please +) *)?(?:"+
            @"(?:停止|停下|取消|暂停|结束|撤销|中止|终止)(?:一下|本次|这次|当前)?(?:操作|听写|输入|录音|录制|识别|转写|聆听)?"+
            @"|停|停一下|停下来|别动|算了|不用了|不要了|(?:别|不要)(?:再)?(?:写|输入|听写|录音|继续)了?"+
            @"|(?:stop|cancel|pause|abort|undo|end|quit)(?: +(?:the|this|my))?(?: +current)?"+
                @"(?: +(?:dictation|dictating|listening|recording|typing|writing|input|that|it))?(?: +now)?"+
            @"|(?:don['’]t|do +not) +(?:dictate|type|write|continue)|never *mind)(?:,? +please|吧|了)?[\p{P} ]*\z";

        static bool Is(string text,string regex)
        {
            return Regex.IsMatch(text,regex,Options,Limit);
        }

        // true with a null name consumes a doubtful microphone request locally.
        // A literal inside a named edit still belongs to the ordinary edit parser.
        internal static bool Parse(string request,out string name)
        {
            int sentences;
            bool local=Parse(request,out name,out sentences);
            // A one-utterance caller cannot approve a two-utterance session.
            if(sentences!=1)name=null;
            return local;
        }

        internal static bool Parse(string request,out string name,out int sentences)
        {
            name=null;
            sentences=0;
            if(string.IsNullOrWhiteSpace(request))return false;
            try {
                string s=Regex.Replace(request.Trim(),@"\A(?:请帮我|请|帮我|麻烦你|please +) *","",Options,Limit);
                string route=Regex.Replace(s,Quoted,"_",Options,Limit);
                var marker=Regex.Match(route,Marker,Options,Limit);
                if(!marker.Success) {
                    if(DictationLine.VisibleLine(request,request.Length))return false;
                    route=Regex.Replace(route,@"[\p{Cc}\p{Cf}\p{Cs}\p{Zl}\p{Zp}]","",Options,Limit);
                    return Is(route,Marker);
                }
                if(Is(route,Compound))return true;
                var other=Regex.Match(route,Other,Options,Limit);
                if(other.Success && (!other.Groups["write"].Success || other.Groups["write"].Index<marker.Index ||
                    Is(route,@"\A(?:在|往|向|将|把)?听写(?:输入框|文本框|字段|栏|框|记录)")))return false;
                if(!DictationLine.VisibleLine(request,256))return true;
                var match=Regex.Match(s,Command,Options,Limit);
                if(!match.Success)return true;
                string label=match.Groups["field"].Value.Trim();
                if(label.Length>0 && !Is(label,Ambiguous) && !Is(label,Quantity)) {
                    name=label;
                    sentences=match.Groups["two"].Success?2:1;
                }
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        // A stop can withdraw permission while an earlier field write is
        // pending. Invalid or incomplete text alone is not a stop request.
        internal static bool IsHalt(string text)
        {
            if(string.IsNullOrWhiteSpace(text))return false;
            try { return Is(text.Trim(),Halt); }
            catch(RegexMatchTimeoutException) { return true; }
        }

        internal static string Final(string transcript)
        {
            if(string.IsNullOrWhiteSpace(transcript))return null;
            // Trim space separators only. A leading tab or trailing line break
            // must reach the validator instead of disappearing in Trim().
            int start=0,end=transcript.Length;
            while(start<end && char.GetUnicodeCategory(transcript[start])==UnicodeCategory.SpaceSeparator)start++;
            while(end>start && char.GetUnicodeCategory(transcript[end-1])==UnicodeCategory.SpaceSeparator)end--;
            if(end-start>512)return null;
            string line=transcript.Substring(start,end-start);
            return DictationLine.VisibleLine(line,512) && !IsHalt(line)?line:null;
        }

        internal static string Join(string first,string second)
        {
            second=Final(second);
            if(first==null || second==null)return second;
            first=Final(first);
            if(first==null)return null;
            int last=first.Length-1;
            if(char.IsLowSurrogate(first[last]))last--;
            bool adjacent=(Han(char.ConvertToUtf32(first,last)) || char.IsPunctuation(first,last)) &&
                Han(char.ConvertToUtf32(second,0));
            return Final(first+(adjacent?"":" ")+second);
        }

        // Framework StringInfo groups surrogate pairs and combining marks but
        // predates emoji modifiers, variation sequences and paired flag letters.
        internal static bool[] Boundaries(string s)
        {
            var cuts=new bool[s.Length+1];
            int regional=0;
            foreach(int i in StringInfo.ParseCombiningCharacters(s)) {
                int c=char.ConvertToUtf32(s,i);
                bool flag=c>=0x1f1e6 && c<=0x1f1ff;
                cuts[i]=!(flag && regional%2==1) && !(c>=0x1f3fb && c<=0x1f3ff) &&
                    c!=0xfe0e && c!=0xfe0f && c!=0x200d && (i==0 || s[i-1]!=0x200d);
                regional=flag?regional+1:0;
            }
            cuts[s.Length]=true;
            return cuts;
        }

        static bool Han(int scalar)
        {
            return (scalar>=0x3400 && scalar<=0x4dbf) || (scalar>=0x4e00 && scalar<=0x9fff) ||
                (scalar>=0xf900 && scalar<=0xfaff) || (scalar>=0x20000 && scalar<=0x323af);
        }
        static bool WordBoundary(string s,int i)
        {
            if(i==s.Length || char.IsWhiteSpace(s[i]) || char.IsWhiteSpace(s[i-1]))return true;
            int previous=char.IsLowSurrogate(s[i-1])?i-2:i-1;
            if(Han(char.ConvertToUtf32(s,i)) || Han(char.ConvertToUtf32(s,previous)))return true;
            // An apostrophe, hyphen or the decimal point in 3.14 can be
            // internal to a token. A punctuation mark alone is insufficient.
            return "。,，!！?？;；.:：".IndexOf(s[i])>=0 && (i+1==s.Length || char.IsWhiteSpace(s[i+1]));
        }

        // A recognizer can briefly insert or drop a comma as more words
        // arrive. Only a comma between letters qualifies, never a decimal
        // separator, a mark at the end of a word fragment or a word change.
        static bool InterwordComma(string s,int i)
        {
            if(i<=0 || i>=s.Length || (s[i]!=',' && s[i]!='，') || !char.IsLetter(s[i-1]))return false;
            int after=i+1;
            if(after<s.Length && s[after]==' ')after++;
            return after<s.Length && char.IsLetter(s[after]);
        }

        static bool CommaOnlyChange(string sent,string now)
        {
            int i=0,j=0;
            bool changed=false;
            while(i<sent.Length && j<now.Length) {
                if(sent[i]==now[j]) { i++;j++;continue; }
                if(InterwordComma(sent,i))i++;
                else if(InterwordComma(now,j))j++;
                else return false;
                changed=true;
            }
            return changed && i==sent.Length && WordBoundary(now,j);
        }

        string previous,older,published;
        bool unstablePunctuation;
        volatile bool frozen,paused;
        internal bool Frozen { get { return frozen || paused; } }

        // Return the whole stable prefix, never an operation on an old draft.
        // A word revision freezes drafts until the independent final. A
        // comma change pauses them. Require three matching hypotheses for
        // subsequent extensions to avoid racing the recognizer's punctuation.
        // The entire published text must match exactly. Never normalize it.
        internal string Preview(string hypothesis)
        {
            if(frozen)return null;
            string now=Final(hypothesis);
            string prior=previous,third=older;
            older=previous;
            previous=now;
            if(now==null)return null;
            var cuts=Boundaries(now);
            int sent=published==null?0:published.Length;
            if(sent>0 && (!now.StartsWith(published,StringComparison.Ordinal) ||
                !cuts[sent] || !WordBoundary(now,sent))) {
                if(CommaOnlyChange(published,now)) {
                    paused=unstablePunctuation=true; previous=older=null;
                    return null;
                }
                frozen=true; published=previous=null;
                return null;
            }
            if(prior==null || (unstablePunctuation && third==null))return null;
            int common=0;
            while(common<Math.Min(prior.Length,now.Length) && prior[common]==now[common])common++;
            var earlier=Boundaries(prior);
            bool[] oldest=null;
            if(unstablePunctuation) {
                int n=0;
                while(n<common && n<third.Length && third[n]==now[n])n++;
                common=n;
                oldest=Boundaries(third);
            }
            // Two identical partials provide no evidence that the final word
            // is complete. Leave the open tail to a later partial or Final.
            if(now==prior && common==now.Length)common--;
            for(int i=common;i>sent;i--) {
                if(!cuts[i] || !earlier[i] || !WordBoundary(now,i) || !WordBoundary(prior,i))continue;
                if(oldest!=null && (!oldest[i] || !WordBoundary(third,i)))continue;
                string draft=now.Substring(0,i).TrimEnd();
                if(draft.Length<=sent || Final(draft)==null)return null;
                paused=false;
                return published=draft;
            }
            return null;
        }
    }
}
