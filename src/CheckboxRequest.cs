using System;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Ordinary commands specify a state. Neither opening a voice session nor
    // blindly inverting the current state is a valid interpretation.
    internal static class CheckboxRequest
    {
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(80);
        const string Marker=@"勾选|选中|(?<![a-z])(?:un[ -]?)?check(?![a-z])";
        const string Hidden=@"[\p{Cc}\p{Cf}\p{Cs}\p{Co}\p{Zl}\p{Zp}\u034f\ufe00-\ufe0f]";
        const string Quoted=@"(?:""[^""]*""|“[^“”]*”|‘[^‘’]*’|「[^「」]*」|『[^『』]*』|(?<!\w)'[^']*')";
        const string Lead=@"\A(?:(?:请帮我|请|帮我|麻烦你) *[,，]? *|please(?: *[,，] *| +))";
        const string Connector=@"(?:然后|接着|后|同时|再|并且?|以及|和|或者?|还要|[，,；;。.!！]|\b(?:and|or|then|also|but|next|plus)\b)";
        // Check is also a button name. Keep ordinary actions, location
        // questions and literal field contents with their original handlers.
        const string Other=@"\A(?:"+
            @"(?:click|double +click|press|toggle|select|highlight|show|point|mark|read|find|locate|focus|where|how|what|"+
            @"type|write|put|fill|append|set|change|dictate|copy|(?:start +)?(?:voice[ -]toggle|dictation))\b|"+
            @"(?:点击|点一下|单击|双击|聚焦|切换|高亮|标注|标出|找到|指出|读取|读出|查找|解释|如何|怎么|"+
            @"(?:开始|启动|启用|开启)?(?:语音开关|实时听写|听写))|"+
            @"(?:在|向|往|将|把)?[^，,。；;]{0,60}?(?<write>填写|填入|输入(?!框)|写入|追加|改为|改成|换成|设为|替换为))";
        const string Ambiguous=@"(?:另一个|窗口|浏览器|那里|这儿|那儿|此处|高亮的|取消|撤回|是否|以后|之前|接下来|"+
            @"以及|接着|也要|选项卡|点击|按下|复制|粘贴|听写|第[零一二两三四五六七八九十\d]+[个项行]|"+
            @"\A(?:[零一二两三四五六七八九十\d]+[个项次]?|此|上一个|下一个|左边|右边|a|an|some|two|three|four|five)\z|"+
            @"\b(?:window|browser|another|other|highlighted|before|after|again|twice|once|later|now|next|"+
            @"both|each|either|neither|nor|except|without|whether|when|while|only|in|into|from|with|first|second|third|"+
            @"select|copy|paste|read|highlight|scroll|dictate|dont|doesn|didn|isn|cannot|do|why|how|what|which)\b)";

        static bool Has(string text,string pattern)
        {
            return Regex.IsMatch(text,pattern,Options,Limit);
        }

        // A preview can collapse "Check Pin" to "Checkpin" while the
        // original name is being verified. This is only for deduplicating
        // an in-flight pointer. A joined form alone never identifies a box.
        internal static bool JoinedPreview(string prior,string next)
        {
            if(string.IsNullOrEmpty(prior) || string.IsNullOrEmpty(next) || prior.Length!=next.Length+1)return false;
            int space=prior.IndexOf(' ');
            if((space!=5 && space!=7) || !string.Equals(prior.Substring(0,space),space==5?"check":"uncheck",
                StringComparison.OrdinalIgnoreCase) || !string.Equals(prior.Remove(space,1),next,
                StringComparison.OrdinalIgnoreCase))return false;
            string label;
            bool desired;
            return Parse(prior,out label,out desired) && label!=null;
        }

        internal static bool UncheckAfterCancel(string text)
        {
            string name;
            bool desired;
            return Parse(text,out name,out desired) && name!=null && !desired &&
                text.Replace(" ","").IndexOf("取消",StringComparison.Ordinal)>=0;
        }

        // true + null consumes a suspicious request locally. A name is only
        // a request for an exact, unique and independently validated checkbox.
        internal static bool Parse(string text,out string label,out bool desiredOn)
        {
            label=null;
            desiredOn=false;
            if(string.IsNullOrWhiteSpace(text))return false;
            try {
                string s=Regex.Replace(text.Trim(),@"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])","",Options,Limit);
                s=Regex.Replace(s,Lead,"",Options,Limit);
                string route=Regex.Replace(s,Quoted,"_",Options,Limit);
                // Fold only for detection. Never rewrite a suspicious verb
                // or label into one which can pass exact target matching.
                string probe=Regex.Replace(route,Hidden,"",Options,Limit).Normalize(NormalizationForm.FormKC);
                var marker=Regex.Match(probe,Marker,Options,Limit);
                if(!marker.Success)return Has(route,Marker) || (Has(s,Marker) &&
                    Has(s,@"\A(?:不要|别|勿|请勿|禁止|do +not|don['’]?t|never)"));
                if(Has(probe,Connector+@" *(?:(?:请|帮我|不要|别|取消|自动|直接|也|"+
                    @"please|now|never|do +not|don['’]?t|after +that|also) *)*(?:"+Marker+")"))
                    return true;
                var other=Regex.Match(probe,Other,Options,Limit);
                if(other.Success && (!other.Groups["write"].Success || other.Groups["write"].Index<marker.Index))
                    return false;
                if(text.Length>192 || !Has(route,Marker) || Has(text,Hidden))return true;
                s=Regex.Replace(s,@"(?: +for +me)?(?:(?: *, *| +)please)? *[.!。！]?\z","",Options,Limit);
                var m=Regex.Match(s,@"\A(?:(?<off>取消)?(?:勾选|选中) *|(?<off>un[ -]?)?check +(?:the +)?)(?<name>.+)\z",Options,Limit);
                if(!m.Success)return true;
                string name=Regex.Replace(m.Groups["name"].Value,@"(?: *(?:复选框|选项)| +(?:check *)?box)\z","",Options,Limit).Trim();
                if(Has(name,@"\A"+Quoted+@"\z"))name=name.Substring(1,name.Length-2);
                if(!ToggleSpeech.Label(name) || Has(name.Replace('_',' '),Ambiguous))return true;
                label=name;
                desiredOn=!m.Groups["off"].Success;
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
            catch(ArgumentException) { return true; }
        }
    }
}
