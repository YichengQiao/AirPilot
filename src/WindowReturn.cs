using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // A return can carry one field operation. Never interpret its suffix
    // as a new free-form prompt, a previous reference or a model request.
    internal sealed class PairedCommand
    {
        internal readonly string Name,Value,Request;
        internal PairedCommand(string name,string value,string request)
        {
            Name=name; Value=value; Request=request;
        }

        internal static Node FindField(Shot scene,string name)
        {
            Node field=null;
            foreach(var node in scene.Nodes) {
                if(node.Role!="field" || !string.Equals(name,node.Name,StringComparison.OrdinalIgnoreCase))continue;
                if(field!=null)return null;
                field=node;
            }
            if(field==null || field.Id<=0 || !field.Enabled || !field.Editable ||
                string.IsNullOrEmpty(field.RuntimeKey) || field.ValueClipped ||
                Rules.Restricted(new Step { Op="set" },field))return null;
            return field;
        }

        internal Step Bind(Shot scene)
        {
            var field=FindField(scene,Name);
            return field==null?null:new Step { Op=Value==null?"highlight":"set",Id=field.Id,Text=Value??"" };
        }
    }

    internal static class WindowReturn
    {
        const string Chinese=@"(?:切回|换回|返回|回到)(?:上一个|上个|上一|刚才的|之前的|原来的|原)窗口";
        const string Destination=@"(?:switch +back|go +back|return|switch) +to +(?:the +)?(?:previous|last|other) +window";
        const string English=@"(?:"+Destination+@"|switch +back)";
        const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(60);
        const string Name=@"(?<name>[A-Za-z\u3400-\u9fff][A-Za-z0-9\u3400-\u9fff ]{0,47}?)";
        const string Value=@"(?<value>[A-Za-z0-9\u3400-\u9fff][A-Za-z0-9\u3400-\u9fff ]{0,79})";
        static readonly Regex Compound=new Regex(@"\A(?:"+
            @"(?:请|请帮我)?"+Chinese+@" *[,，]? *(?:然后再|然后|接着|并且|并) *(?<task>(?:高亮|标出) *"+Name+
            @"|(?:在|把|将)?"+Name+@" *(?:填入|写入|输入|改成|改为|设为) *"+Value+@")|"+
            @"(?:please +)?"+Destination+@" *,? +(?:and +then|and|then) +(?<task>highlight +"+Name+
            @"|(?:fill|set) +"+Name+@" +(?:with|to) +"+Value+@")) *[。！.!]?\z",Options,Limit);
        static readonly Regex UnsafePart=new Regex(
            @"取消|停止|别|不|不要|改成|改为|换成|改到|切回|返回|窗口|点击|单击|按下|保存|删除|发送|提交|"+
            @"打开|关闭|然后|接着|并|或|还是|高亮|填入|输入|写入|设为|追加|撤销|算了|等等|"+
            @"勾选|切换|按键|滚动|再(?:点|按|说|填|写|改|选|发|读|打开|关|去|把|将|做)|"+
            @"\b(?:no|not|never|cancel|stop|wait|undo|instead|maybe|or|and|then|but|if|switch|window|"+
            @"change|fill|set|type|append|click|press|highlight|open|close|delete|send|save|submit)\b",Options,Limit);

        // true reserves the request locally. Only an unambiguous literal
        // phrase makes 'allow' true. Do not repair a misheard destination.
        internal static bool Parse(string text,out bool allow,out PairedCommand command)
        {
            allow=false;
            command=null;
            if(string.IsNullOrWhiteSpace(text))return false;
            try {
                string s=text.Trim(' ');
                if(s.Length<=96 && !Regex.IsMatch(s,@"[^a-zA-Z\u3400-\u9fff .,!，。！]",RegexOptions.CultureInvariant,Limit)) {
                    allow=Regex.IsMatch(s,@"\A(?:(?:请|请帮我)?"+Chinese+@"|(?:please +)?"+English+
                        @"(?:,? +please)?) *[。！.!]?\z",Options,Limit);
                    if(allow)return true;
                }
                if(s.Length<=240) {
                    var m=Compound.Match(s);
                    if(m.Success) {
                        string name=m.Groups["name"].Value.TrimEnd();
                        string value=m.Groups["value"].Success?m.Groups["value"].Value.TrimEnd():null;
                        if(UnsafePart.IsMatch(name) || UnsafePart.IsMatch(value??"") ||
                            Regex.IsMatch(name,@"\A(?:这里|这个|那个|它|上一个|第.+个|it|here|this|that|the same|the first|the second)\z",Options,Limit))
                            return true;
                        command=new PairedCommand(name,value,m.Groups["task"].Value.TrimEnd());
                        allow=true;
                        return true;
                    }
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
