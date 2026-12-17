using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // A trail describes labels, never actions. The host must resolve every
    // label against the same visible form before drawing the first mark.
    internal sealed class TrailRequest
    {
        internal string[] Names;
        const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(80);
        const string Hidden=@"[\p{Cc}\p{Cf}\p{Cs}\p{Zl}\p{Zp}]";
        const string Lead=@"\A(?:请(?:帮我)?|麻烦(?:你)?|帮我|please\b|could you\b|can you\b) *[,，]? *";
        const string Sequence=@"(?:依次|按顺序|逐一|逐个|分别|一步步|一步一步)";
        const string FormZh=@"(?:"+Sequence+@"[，,]?)?(?:带我|教我|指导我)[，,]?(?:"+Sequence+@")?填(?:写)?(?:这[张份个]?|当前的?|该)?表";
        const string FormCue=@"\A(?:"+FormZh+
            @"|(?:(?:walk|guide|take) me through|show me how to fill)\b.{0,65}?\bform\b)";
        const string Form=FormZh+@"(?:单|格)?"+
            @"|(?:(?:walk|guide|take) me through (?:filling (?:out |in )?)?|show me how to fill (?:out |in )?)"+
            @"(?:(?:this|the|this current|the current) )?form(?:,? step by step)?";
        const string ListStart=@"\A(?:(?<ordered>"+Sequence+@"[，,]?)?(?:标注|标出|标记|圈出|高亮|指出)|"+
            @"(?:show me|highlight|mark|circle|outline|point out)\b) *[:：,，]? *";
        const string OrderEnd=@" *[,.]? (?:in (?:that )?order|in sequence|one by one|step by step)\z";
        const string Join=@"(?: *[、，,] *(?:(?:以及|还有|和|与)|and +)?| *(?:以及|还有|和|与) *| +and +)";
        const string Quoted=@"“[^”]*”|「[^」]*」|‘[^’]*’|""[^""]*""|(?<!\w)'[^']*'";
        const string Arrow=@"从(?<a>.+?)[，,]?画(?:一[条个支])?箭头[，,]?(?:指向|到|至)(?<b>.+)"+
            @"|从(?<a>.+?)到(?<b>.+?)画箭头|画(?:一[条个支])?从(?<a>.+?)到(?<b>.+?)的?箭头"+
            @"|draw (?:an? |the )?arrow,? from (?<a>.+?),? to (?<b>.+)";
        const string Avoid=@"(?:然后|接着|再|之后|同时|以及|并|还是|或者?|别动|不要|不能|禁止|取消|停止|点击|单击|双击|按下|勾选|"+
            @"选中|切换|输入|写入|填写|填入|追加|改成|修改|改为|设为|提交|发送|删除|清空|支付|购买|转账|复制|粘贴|打开|关闭|"+
            @"滚动|执行|密码|口令|验证码|密钥|令牌|银行卡|信用卡|箭头|圈出|标注|窗口|它|这个|那个|这里|那里|"+
            @"\b(?:or|and|then|also|after|before|if|but|not|never|(?<!-)do|stop|cancel|click|press|tap|toggle|select|type|write|"+
            @"enter|fill|append|change|set|submit|send|pay|delete|erase|buy|transfer|copy|paste|open|close|scroll|execute|"+
            @"password|passcode|otp|secret|token|credit card|arrow|circle|highlight|from|to(?!-)|window|it|this|that|these|those|them|here|there)\b)";

        static bool Has(string s,string pattern) { return Regex.IsMatch(s,pattern,Options,Limit); }
        static string Strip(string s,string pattern) { return Regex.Replace(s,pattern,"",Options,Limit); }
        static string Clean(string text)
        {
            string s=Regex.Replace(text.Trim(),@" +"," ",Options,Limit);
            s=Strip(s,@"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])");
            s=Strip(s,Lead);
            return Strip(s,@"(?:,? please|吧)? *[。.!！]?\z").Trim();
        }
        static string Name(string raw)
        {
            string s=Strip(raw.Trim(),@"\Athe +");
            s=Strip(s,@"(?:按钮|输入框|文本框|复选框|字段| (?:button|field|text box|check ?box))\z").Trim();
            if(Has(s,@"\A(?:"+Quoted+@")\z"))s=s.Substring(1,s.Length-2).Trim();
            if(!Has(s,@"\A[\p{L}\p{Nd}][\p{L}\p{M}\p{Nd} _-]{0,63}\z") ||
                Has(s,@"\A(?:\d+|the|all|both|everything|each|全部|所有|两个|第[一二三四五六\d]个)\z") ||
                Has(s.Normalize(NormalizationForm.FormKC),Avoid))return null;
            return s;
        }

        // true with no result reserves malformed trails for a local refusal.
        internal static bool Parse(string text,out TrailRequest result,bool speech=false)
        {
            result=null;
            if(string.IsNullOrWhiteSpace(text))return false;
            try {
                if(Has(text,Hidden)) {
                    TrailRequest ignored;
                    return Parse(Strip(text,Hidden),out ignored,speech) ||
                        Parse(Regex.Replace(text,Hidden," ",Options,Limit),out ignored,speech);
                }
                string s=Clean(text);
                // 带 and 代 are homophones. An isolated misheard form request
                // can only open a read-only guide. Never infer an edit.
                if(speech && s.StartsWith("代我",StringComparison.Ordinal)) {
                    string form="带"+s.Substring(1);
                    if(Has(form,@"\A(?:"+Form+@")\z"))s=form;
                }
                string route=Strip(s,@"\A(?:不要|别|请勿|勿|禁止|don't |don’t |do not |never ) *");
                bool unsafeText=text.Length>450 || route!=s;
                if(Has(route,FormCue)) {
                    if(!unsafeText && Has(route,@"\A(?:"+Form+@")\z"))result=new TrailRequest { Names=new string[0] };
                    return true;
                }
                // In a direct edit even an unquoted example is field content.
                var edit=Regex.Match(route,@"\A(?:把|将|从)[^，,。、]{1,65}?(?:改为|改成|设为|填入|填写|写入|输入(?!框)|追加|复制|粘贴)",Options,Limit);
                if(edit.Success && !Has(edit.Value,@"圈出来|圈起来|标出来|标出|高亮|箭头"))return false;
                string[] parts;
                if(Has(route,@"\A(?:从.*箭头|画(?:一[条个支])?从.*箭头|draw (?:an? |the )?arrow,? from\b)")) {
                    var arrow=Regex.Match(route,@"\A(?:"+Arrow+@")\z",Options,Limit);
                    if(!arrow.Success)return true;
                    parts=new[]{arrow.Groups["a"].Value,arrow.Groups["b"].Value};
                    if(Has(parts[0],Join) || Has(parts[1],Join))return true;
                } else {
                    var start=Regex.Match(route,ListStart,Options,Limit);
                    bool ordered=start.Groups["ordered"].Success;
                    string labels;
                    if(start.Success) {
                        labels=route.Substring(start.Length);
                        if(Has(labels,@"\A(?:how|why|where|what|when|which|whether)\b"))return false;
                        ordered|=Has(labels,OrderEnd);
                        labels=Strip(labels,OrderEnd);
                    } else {
                        var tail=Regex.Match(route,@"\A(?:把|将)(?<labels>.+?)(?:都|依次|分别)?(?:圈出来|圈起来|标出来|标出|高亮)(?<rest>.*)\z",Options,Limit);
                        if(!tail.Success)return false;
                        labels=tail.Groups["labels"].Value;
                        unsafeText|=tail.Groups["rest"].Length>0;
                    }
                    // A single quoted control can contain a list separator.
                    string unquoted=Strip(labels,Quoted);
                    if(!ordered && !Has(unquoted,Join))
                        return Has(unquoted,@"或(?:者)?| +(?:or\b|and\z)");
                    parts=Regex.Split(labels,Join,Options,Limit);
                }
                if(unsafeText || parts.Length<2 || parts.Length>6)return true;
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<parts.Length;i++) {
                    parts[i]=Name(parts[i]);
                    if(parts[i]==null || !seen.Add(parts[i].Normalize(NormalizationForm.FormKC)))return true;
                }
                result=new TrailRequest { Names=parts };
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        static readonly string[] Numbers={"一|one|first|1st","二|两|two|second|2nd","三|three|third|3rd",
            "四|four|fourth|4th","五|five|fifth|5th","六|six|sixth|6th"};
        internal static string Control(string text,bool speech=false)
        {
            if(string.IsNullOrWhiteSpace(text) || text.Length>80 || Has(text,Hidden))return null;
            try {
                string s=Clean(text);
                if(speech && Has(s,@"\Aand (?:the )?(?:guide|tour|walkthrough)\z"))return "end";
                if(Has(s,@"\A(?:下一[步个项]|继续|(?:go to (?:the )?)?next(?: step| one)?|continue)\z"))return "next";
                if(Has(s,@"\A(?:(?:回到|返回)?上一[步个项]|退一步|(?:go )?back(?: one step)?|(?:go to (?:the )?)?previous(?: step| one)?)\z"))return "back";
                if(Has(s,@"\A(?:(?:回到|返回)第一[步个项]|从头开始|重新开始|重来|restart(?: (?:the )?guide)?|start (?:over|again)|(?:go )?back to (?:the )?(?:first(?: step)?|beginning|step (?:1|one))|first(?: step)?)\z"))return "first";
                if(Has(s,@"\A(?:(?:结束|退出|停止|关闭|取消)(?:这个|本次)?(?:指引|引导|讲解|导览)|(?:end|stop|exit|close|finish|cancel) (?:the |this )?(?:guide|tour|walkthrough|guidance)|end|finish|stop guiding me)\z"))return "end";
                var number=Regex.Match(s,@"\A(?:(?:跳到|转到|回到|去|看)?第 *(?<n>.) *[步项个]|"+
                    @"(?:(?:go to|jump to|show me) )?(?:the )?(?:step )?(?<n>[1-6]|[a-z]+|[1-6][a-z]{2})(?: step| one)?)\z",Options,Limit);
                if(!number.Success)return null;
                string value=number.Groups["n"].Value;
                for(int i=0;i<Numbers.Length;i++)
                    if(Has(value,@"\A(?:"+(i+1)+"|"+Numbers[i]+@")\z"))return (i+1).ToString();
            } catch(RegexMatchTimeoutException) {}
            return null;
        }
    }
}
