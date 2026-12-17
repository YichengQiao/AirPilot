using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // A single changed value may be proposed for a single named field.
    // The caller must bind both names on the same surface and approve the edit.
    internal sealed class WatchRequest
    {
        internal string Source, Destination;

        const string Label = @"[a-zA-Z0-9\u3400-\u9fff _-]{1,48}?";
        const string Chinese = @"\A(?:请帮我|请|帮我)? *(?:等到|等待|等|当(?!前))? *(?<source>"+Label+
            @") *(?:有变化|变化|变更|更新)(?:之后|以后|后|时) *(?:[，,] *)?(?:把|将) *新(?:的)? *(?<value>"+Label+
            @") *(?:填入|写入|复制到|放入) *(?<dest>"+Label+@")\z";
        const string English = @"\A(?:please +)?(?:when|after|once) +(?:the +)?(?<source>"+Label+
            @") +changes(?: *[,，] *| +)(?:put|copy|write) +(?:the +)?new +(?<value>"+Label+
            @") +(?:in|into|to) +(?:the +)?(?<dest>"+Label+@")\z";
        const string Write = @"填入|填写|填到|填进|放入|放到|写入|写到|输入|复制|拷贝|粘贴|粘到|追加|替换|改成|改为|设置?为|录入|转移|发送|提交|保存|删除|点击|"+
            @"\b(?:put|place|copy|write|enter|type|fill|paste|set|append|replace|insert|add|update|populate|move|transfer|send|submit|save|delete|click)\b";
        const string Change = @"有变化|变化|变更|变动|有变|改变|变了|更新|刷新|修改|更改|改动|变成|变为|"+
            @"\b(?:changes?|changed|changing|updates?|updated|updating|refresh(?:es|ed)?|modified|different|becomes?)\b";

        static Match Find(string s,string pattern)
        {
            return Regex.Match(s,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        }

        // Recognize intent more broadly than the accepted grammar, so an
        // uncertain conditional write cannot fall through to a literal edit.
        static bool Suspected(string s)
        {
            var change=Find(s,Change);
            if(!change.Success)return false;
            string after=s.Substring(change.Index+change.Length);
            var marker=Find(s,@"等|当|如果|一旦|若|观察|监测|监控|监听|"+
                @"\b(?:when|whenever|after|once|upon|before|until|if|as +soon +as|watch|wait +for|monitor)\b");
            // A preceding step may itself mention a change (e.g. a timer button).
            bool conditional=(marker.Success && (marker.Index<change.Index || Find(s.Substring(marker.Index),Change).Success)) ||
                Find(s,@"(?:"+Change+@") *(?:之|以)?(?:后|时|了|就|再|然后)").Success ||
                (Find(after,@"\A *[,，]").Success && Find(after,Write).Success);
            if(!conditional)return false;
            if(!Find(s,Write).Success && !Find(after,@"\bchange\b|\A(?:之后|以后|后|时)?[,， ]*(?:(?:把|将) *新|(?:the +)?new +.+? +(?:in|to|into)\b)").Success)
                return false;
            // Preserve ordinary read-only watches even on labels like Save Count.
            if(Find(s,@"\A(?:等(?<field>"+Label+@")变化后[，, ]*(?:告诉我|读出)(?:新值|内容|新\k<field>)|"+
                @"(?:watch|wait for) (?:the )?(?<field>"+Label+@") to change(?: and (?:read|tell me) (?:the )?new (?:value|\k<field>))?|"+
                @"after (?:the )?(?<field>"+Label+@") changes,? (?:read|tell me) (?:the )?new (?:value|\k<field>))\z").Success)
                return false;
            const string quote=@"(?:""[^""]*""|“[^”]*”|‘[^’]*’|「[^」]*」|'[^']*')";
            return !Find(s,@"\A(?:(?:fill|set|append) +"+Label+@" +(?:with|to) +|type +|(?:在|往|向)?"+Label+
                @"(?:填入|写入|输入|追加) *|输入 *)"+quote+@"\z").Success;
        }

        static bool Field(string name)
        {
            if(!Find(name,@"\A[a-z\u3400-\u9fff][a-z0-9\u3400-\u9fff]*(?:[ _-][a-z0-9\u3400-\u9fff]+)*\z").Success)
                return false;
            return !Find(name.Replace('_',' '),Write+@"|窗口|应用|浏览器|地址栏|记事本|文档|文件|表格|工作表|表单|标签页|密码|口令|验证码|密钥|"+
                @"禁止|不|别|没|勿|未|除非|取消|停止|撤销|然后|同时|并|和|与|或|再|以及|如果|当(?!前)|若|一旦|等待|等|变化|更新|这个|那个|另一个|它|"+
                @"\b(?:the|and|or|then|also|instead|but|if|when|after|before|unless|no|not|never|stop|cancel|abort|undo|"+
                @"from|in|into|to|on|with|without|except|another|other|window|app|application|browser|edge|chrome|notepad|document|sheet|tab|"+
                @"it|this|that|either|both|password|passcode|secret|token|changes?|please|now|again|next)\b").Success;
        }

        // false: unrelated. true + null: refuse locally. true + request: bind and review.
        internal static bool Recognize(string text,out WatchRequest request)
        {
            request=null;
            string s=(text??"").Trim().TrimEnd('。','.','!','！');
            try {
                if(!Suspected(s))return false;
                if(s.Length>200)return true;
                var m=Find(s,Chinese);
                bool cn=m.Success;
                if(!cn)m=Find(s,English);
                if(!m.Success)return true;
                string src=m.Groups["source"].Value.Trim(), dest=m.Groups["dest"].Value.Trim();
                string value=m.Groups["value"].Value.Trim();
                if(!Field(src) || !Field(dest) || String.Equals(src,dest,StringComparison.OrdinalIgnoreCase) ||
                    (!String.Equals(value,cn?"值":"value",StringComparison.OrdinalIgnoreCase) &&
                     !String.Equals(value,src,StringComparison.OrdinalIgnoreCase)))return true;
                request=new WatchRequest { Source=src, Destination=dest };
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }
    }
}
