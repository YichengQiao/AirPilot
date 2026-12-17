using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Starting a microphone session and controlling one are separate grammars.
    // Neither grammar can produce clicks, coordinates, step counts or input.
    internal sealed class ScrollSpeech
    {
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Timeout=TimeSpan.FromMilliseconds(80);
        const string Unsafe=@"[\p{Cc}\p{Cf}\p{Cs}\p{Co}\p{Zl}\p{Zp}\u034f\ufe00-\ufe0f]";
        const string Quoted=@"(?:""[^""]*""|“[^“”]*”|‘[^‘’]*’|「[^「」]*」|『[^『』]*』|(?<!\w)'[^']*')";
        const string Chinese=@"语 *音 *(?:控制 *|连续 *)?(?:滚 *动|滚 *屏)";
        const string English=@"voice[ -]+(?:controlled[ -]+)?scroll(?:ing)?";
        const string Marker=@"(?:"+Chinese+@"|(?<![a-z])voice[ -]*(?:controlled[ -]*)?scroll(?:ing)?(?![a-z]))";
        const string Lead=@"\A(?:(?:请帮我|请|帮我|麻烦你) *[，,]? *|please(?: *[,，] *| +))";
        const string BeginZh=@"(?:(?:开始|开启|启动|启用|打开|进入) *)?";
        const string BeginEn=@"(?:(?:start|begin|enable|turn +on) +)?";
        const string Label=@"(?<label>[\p{L}\p{N}](?:[\p{L}\p{N}\p{M} _-]{0,62}?[\p{L}\p{N}\p{M}])??)";
        const string Name=@"(?:"+Label+@"|“"+Label+@"”|「"+Label+@"」|"""+Label+@""")";
        const string Start=@"\A(?:"+
            BeginZh+@"(?:用 *)?"+Chinese+@"(?: *模式)?(?: *(?:[:：] *)?"+Name+@")?"+
            @"|(?:在|对) *"+Name+@" *(?:里面|里|中|内)? *"+BeginZh+Chinese+@"(?: *模式)?"+
            @"|"+BeginEn+English+@"(?: +mode)?(?:(?: +| *[:：] *)(?:(?:in|on|for) +)?(?:the +)?"+Name+@")?"+
            @") *[!！.。]?\z";
        const string Compound=@"(?:然后|接着|再|同时|并且?|之后|[，,；;。]) *(?:请|不要|别)? *"+BeginZh+Chinese+
            @"|(?:\b(?:and|then|or|also)\b|[,;.]) *(?:please +)?(?:do +not +|don['’]t +|never +)?"+BeginEn+English;
        const string Ordinary=@"\A(?:"+
            @"(?:click|press|toggle|select|highlight|read|show|find|locate|where +is|where['’]s|type|write|put|fill|append|set|change) +"+
            @"|(?:点击|单击|点一下|点|切换|选择|高亮|标注|读取|查找|查看|找到|搜索)"+
            @"|(?:滚动|向[上下]滚|往[上下]滚|scroll +).{0,80}?(?:找到|查找|点击|find|click)"+
            @"|(?:在|向|往|将|把)?[^，,。；;]{0,60}?(?<write>填写|填入|输入(?!框)|写入|追加|改为|改成|设为|替换为)"+
            @"|[^，,。；;]{1,64}?(?:按钮|文本框|输入框|字段|开关) *(?:在哪(?:里|儿)?|在什么位置))";
        const string Ambiguous=@"(?:语音|滚动|滚屏|不要|别|不|勿|没|吗|请|这里|那里|这个|那个|当前|它|"+
            @"或者|还是|然后|接着|同时|以后|之后|并|再|和|或|打开|点击|选择|找到|查找|输入|填入|提交|删除|发送|保存|"+
            @"暂停|停止|取消|继续|加速|减速|开始|开启|向上|向下|往上|往下|快点|慢点|快一|慢一|"+
            @"\b(?:voice|scroll|scrolling|start|not|no|never|don|stop|pause|cancel|undo|resume|continue|slower|faster|"+
            @"up|down|this|that|these|those|it|here|there|current|and|or|then|also|but|if|maybe|please|now|"+
            @"is|are|was|were|has|will|should|might|can|could|would|must|enabled|disabled|works|"+
            @"click|type|press|save|send|submit|delete|find|select|open|close|into|to(?!-)|in|on|for|with)\b|"+
            @"\A(?:\d+|the|mode|first|second|one|模式|中|里|上|下|快|慢|这|那|第[一二]个)\z|\A(?:到|至))";

        static bool Has(string text,string pattern)
        {
            return Regex.IsMatch(text,pattern,Options,Timeout);
        }
        static bool Exact(string text,string pattern)
        {
            return Has(text,@"\A(?:"+pattern+@")\z");
        }

        // false belongs to the ordinary command router. true with no name
        // must stop locally. Only an explicit unnamed request returns "".
        internal static bool Parse(string request,out string name)
        {
            name=null;
            if(string.IsNullOrWhiteSpace(request))return false;
            try {
                string s=Regex.Replace(request.Trim(),Lead,"",Options,Timeout);
                string route=Regex.Replace(s,Quoted,"_",Options,Timeout);
                bool unsafeText=Has(request,Unsafe);
                if(unsafeText)route=Regex.Replace(route,Unsafe,"",Options,Timeout);
                var marker=Regex.Match(route,Marker,Options,Timeout);
                if(!marker.Success)return false;
                if(Has(route,Compound))return true;
                var other=Regex.Match(route,Ordinary,Options,Timeout);
                if(other.Success && (!other.Groups["write"].Success || other.Groups["write"].Index<marker.Index ||
                    Has(route,@"\A(?:在|往|向|将|把)?语音滚动(?:输入框|文本框|字段|栏|框)")))return false;
                if(unsafeText || request.Length>220)return true;
                var match=Regex.Match(s,Start,Options,Timeout);
                if(!match.Success)return true;
                string label=match.Groups["label"].Value;
                if(!Has(label,Ambiguous))name=label;
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        // These names identify the browser's actual document. A descendant
        // labelled "Page" is still a list and cannot answer this request.
        internal static bool WholePage(string name)
        {
            switch((name??"").Trim().ToLowerInvariant()) {
                case "页面":case "网页":case "整页":case "整个页面":case "整个网页":
                case "page":case "whole page":case "web page":case "webpage":case "entire page":return true;
                default:return false;
            }
        }

        const string LittleZh=@"(?<once>一点(?:点|儿)?|一些|一小段|一下|点儿?)";
        const string LittleEn=@"(?<once>a +(?:little(?: +bit)?|bit)(?: +(?:more|further|farther))?|slightly)";
        const string ChineseDirection=@"(?:向|往)(?<dir>上|下)(?:滚动?|翻页?)"+
            @"(?:列表|页面|网页)?(?:[，,]?(?:"+LittleZh+@"|(?:快|慢)(?:一点(?:点|儿)?|点儿?|些)"+
            @"|(?:一直|继续)(?:向|往)\k<dir>滚动?))?";
        const string EnglishDirection=@"scroll +(?<dir>up|down)(?: +the +(?:list|page))?"+
            @"(?:(?: +| *, *)(?:"+LittleEn+@"|a +little +more +slowly))?";
        const string Direction=@"\A(?:"+ChineseDirection+"|"+EnglishDirection+@")\z";
        const string FinalDirection=@"\A(?:(?:再|继续|接着)"+ChineseDirection+
            @"|(?:再|继续)?(?:向|往)(?<dir>上|下)(?:"+LittleZh+@")?|(?<dir>上|下)(?:滚动?|翻页?)|"+
            @"(?:滚动?|翻页)(?:向|往)?(?<dir>上|下)|"+
            @"(?:(?:go|move|keep +going|keep +scrolling|continue +scrolling) +)?(?<dir>up|down)(?: +"+LittleEn+@")?)\z";
        const string Stop=@"停|停下|停下来|停止|别动|取消|停止操作|(?:停止|结束|关闭|退出|取消)(?:语音)?滚动(?:模式)?"+
            @"|stop|cancel|(?:stop|cancel|end|exit|disable|turn +off) +(?:the +)?(?:voice +)?scroll(?:ing)?(?: +mode)?";
        const string Pause=@"暂停(?:一下)?(?:滚动)?|暂停(?:语音)?滚动一下|暂停语音滚动|停一停|停一下|"+
            @"pause(?: +(?:the +)?(?:voice +)?scroll(?:ing)?)?";
        const string Resume=@"继续(?:滚动?|翻页)?|恢复(?:滚动)?|接着滚动?|继续语音滚动|"+
            @"resume|continue|(?:resume|continue|keep) +(?:voice +)?scrolling|keep +going";
        const string Speed=@"(?:再|速度|滚动?|速度调|滚动速度)?(?<rate>快|慢)(?:一点(?:点|儿)?|点儿?|些|一些)|"+
            @"(?<rate>加速|减速|加快|减慢)(?:滚动)?(?:速度)?(?:一点)?|"+
            @"(?:scroll +|go +)?(?:(?:a +little|a +bit|slightly) +)?(?<rate>faster|slower)|"+
            @"(?<rate>speed) +(?:it +)?up|(?<rate>slow) +(?:it +)?down|"+
            @"(?<rate>increase|decrease) +(?:the +)?(?:scroll(?:ing)? +)?speed";

        static string Clean(string text)
        {
            if(string.IsNullOrWhiteSpace(text) || text.Length>120 || Has(text,Unsafe))return null;
            string s=Regex.Replace(text.Trim(),@"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])","",Options,Timeout);
            s=Regex.Replace(s,Lead,"",Options,Timeout);
            s=Regex.Replace(s,@"(?<=[\u3400-\u9fff]) *[，,] *(?=[\u3400-\u9fff])","，",Options,Timeout);
            return Regex.Replace(s,@"(?:(?: *[,，] *| +)please|吧)? *[。.！!]?\z","",Options,Timeout);
        }
        // Only a read-only head start in an approved whole-page session.
        // A fragment never supplies either direction vote.
        internal static bool Opening(string text)
        {
            try {
                string s=Clean(text);
                return s!=null && Exact(s,@"scroll|(?:向|往)[上下]");
            } catch(RegexMatchTimeoutException) { return false; }
        }
        static Match MatchDirection(string s,bool partial)
        {
            var m=Regex.Match(s,Direction,Options,Timeout);
            return m.Success || partial?m:Regex.Match(s,FinalDirection,Options,Timeout);
        }
        internal static bool SingleStep(string text)
        {
            try {
                string s=Clean(text);
                if(s==null)return false;
                return MatchDirection(s,false).Groups["once"].Success;
            } catch(RegexMatchTimeoutException) { return false; }
        }
        internal static int Pace(string text)
        {
            try {
                string s=Clean(text);
                if(s==null || !MatchDirection(s,false).Success)return 0;
                if(Has(s,@"慢|slowly\z"))return -1;
                return Has(s,"快")?1:0;
            } catch(RegexMatchTimeoutException) { return 0; }
        }
        // A partial result can move only after the host corroborates it with
        // another complete direction. Never accept a prefix of a longer clause.
        internal static string Control(string text,bool partial)
        {
            try {
                string s=Clean(text);
                if(s==null)return null;
                if(Exact(s,Stop) || Exact(s,@"(?<halt>停止|停下|停)(?:[，,。！!]?\k<halt>){1,2}|stop(?:(?: *[,!.] *| +)stop){1,2}"))return "stop";
                if(Exact(s,Pause))return "pause";
                var direction=MatchDirection(s,partial);
                if(direction.Success) {
                    string dir=direction.Groups["dir"].Value;
                    return dir=="下" || dir.Equals("down",StringComparison.OrdinalIgnoreCase)?"down":"up";
                }
                if(partial)return null;
                if(Exact(s,Resume))return "resume";
                if(Exact(s,@"先暂停|稍停一下|等一下|停一会儿?|hold +on|wait|pause +for +a +(?:moment|second)"))return "pause";
                if(Exact(s,@"结束|stop +now|stop +scrolling +now"))return "stop";
                if(Exact(s,@"scroll +more +slowly"))return "slower";
                if(Exact(s,@"scroll +more +quickly"))return "faster";
                var speed=Regex.Match(s,@"\A(?:"+Speed+@")\z",Options,Timeout);
                if(!speed.Success)return null;
                string rate=speed.Groups["rate"].Value.ToLowerInvariant();
                return Exact(rate,@"快|加速|加快|faster|speed|increase")?"faster":"slower";
            } catch(RegexMatchTimeoutException) { return null; }
        }
    }
}
