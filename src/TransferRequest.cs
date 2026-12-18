using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed class TransferRequest
    {
        internal string Source, Destination;
        internal TransferKind Kind;
        internal bool Outbound,Paired;

        const string ZhWindow = @"(?:另一个窗口|另一窗口|其他窗口|别的窗口|来源窗口|浏览器|Edge|纯文本文档|文本文档|记事本)";
        const string EnWindow = @"(?:another window|other window|source window|browser|Edge|(?:plain[ -]?)?text document|Notepad)";
        const string ZhOther = @"(?:另(?:外)?一(?:个)?|其他|其它|别的)窗口";
        const string EnOther = @"(?:another|(?:the +)?other) +window";
        const string ZhPair = @"(?:已)?配对(?:的)?窗口";
        const string EnPair = @"(?:the +)?paired +window";
        const string Label = @"[\p{L}\p{Nd}# _-]{1,48}?";
        const string Quoted = @"(?:""[^""]*""|“[^”]*”|‘[^’]*’|「[^」]*」|'[^']*')";
        const string ZhWrite = @"(?:填入|填写|写入|复制|拷贝|粘贴|追加|输入|改为|改成|替换为|设为)";
        const string EnWrite = @"\b(?:copy|put|append|transfer|fill|set|write|type|paste|move|insert|replace|overwrite|enter|change +to)\b";
        static Match Match(string text,string pattern)
        {
            return Regex.Match(text,pattern,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        }

        static string StripPrefix(string text)
        {
            string s=(text??"").Trim().TrimEnd('。','.');
            return s.Substring(Match(s,@"^(?:请帮我|请|帮我|please +)? *").Length);
        }

        // Detect both directions, including dropped possessives in speech.
        // A complete quoted value remains literal. An apostrophe in a noun,
        // or a quote before another command, cannot exempt the whole request.
        static bool QuotedValue(string text)
        {
            string s=StripPrefix(text);
            var prefix=Match(s,@"\A(?:(?:fill|set|append) +"+Label+@" +(?:with|to|=) +|(?:type|append|change to) +|"+
                @"(?:在|往|向)?"+Label+ZhWrite+@" *|"+ZhWrite+@" *)");
            return prefix.Success && Match(s.Substring(prefix.Length),@"\A"+Quoted+@"\z").Success;
        }

        static bool Suspected(string s)
        {
            if(Match(s,ZhWrite).Success && Match(s,ZhWindow+@"\s*(?:中|里|内)?\s*的|"+ZhOther).Success)return true;
            if(!Match(s,EnWrite).Success)return false;
            // Normalize whitespace for detection only. Parse the original text.
            s=Regex.Replace(s,@"\s+"," ",RegexOptions.None,TimeSpan.FromMilliseconds(100));
            return Match(s,@"\b"+EnOther+@"s?\b|\bfrom\s+(?:the\s+)?"+EnWindow+@"s?\b|\b"+EnWindow+@"(?:['’]s\b|s['’])|"+
                @"\btext +documents?[,，]? +(?:contents?|body|field|value)\b|"+
                @"(?:"+EnWrite+@"|\bwith|\bto|=)\s+(?:the\s+)?"+EnWindow+@"s?[,，]?\s+[\p{L}\p{Nd}#]").Success;
        }

        // Reserve even a damaged window reference before an ordinary edit,
        // picker or planner could claim it. Never repair it for execution.
        internal static bool PairedIntent(string text)
        {
            if(string.IsNullOrWhiteSpace(text))return false;
            try {
                string s=string.Join(" ",Local.Commands(text).Where(c=>!QuotedValue(c)));
                s=Regex.Replace(s,@"[\p{Cc}\p{Cf}]","",RegexOptions.None,TimeSpan.FromMilliseconds(100));
                string compact=Regex.Replace(s,@"[\s\p{P}]+","",RegexOptions.None,TimeSpan.FromMilliseconds(100));
                return Match(compact,@"配(?:对|對|队|兑)(?:的|另一个|其他|另一)?(?:窗口|应用)|(?:pair(?:ed|ing)?|pared|peared|linked)(?:windows?|apps?)").Success ||
                    (Match(s,@"复制|拷贝|\b(?:copy|transfer)\b").Success &&
                     (Match(compact,@"配对|配對|配兑|配队|配套窗口|(?:上一|前一)个?窗口|刚才的?窗口|(?:previous|last)window").Success ||
                      Match(s,@"\b(?:pair(?:ed|ing)?|unpaired|pared|peared)\b").Success));
            } catch(RegexMatchTimeoutException) { return true; }
        }

        // Apply the same veto to parsed labels and to the manual picker.
        // Neither missing labels nor a second action may turn a refusal into
        // permission to choose arbitrary fields.
        static bool Unsafe(string text)
        {
            return Match(text.Replace('_',' '),ZhWrite+"|"+EnWrite+
                @"|不|别|禁|勿|没|未|取消|停止|暂停|放弃|撤销|撤回|预览|删除|发送|提交|保存|点击|打开|执行|覆盖|同时|并|再|或|和|与|以及|然后|"+
                @"\b(?:no|not|never|stop|cancel|abort|undo|delete|send|save|click|submit|open|press|run|also|instead|"+
                @"unless|without|except|either|neither|nor|plus|and|or|but|then|repeat|preview|replacing|overwriting)\b").Success;
        }

        // true + null always stays local. In particular, inspect every step
        // before the ordinary parser can offer to execute a group of edits.
        internal static bool Recognize(string text,out TransferRequest request)
        {
            request=null;
            try {
                string s=StripPrefix(text);
                var commands=Local.Commands(s);
                if(PairedIntent(text)) {
                    if(commands.Length==1 && DictationLine.VisibleLine(text,200))
                        request=ParseOutbound(s,true);
                    return true;
                }
                // A connector may split the verb from the window reference.
                // Exclude only complete literal edits, not the remaining steps.
                if(!Suspected(string.Join(" ",commands.Where(c=>!QuotedValue(c)))))return false;
                if(s.Length>200 || commands.Length!=1)return true;
                request=Parse(s);
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        static TransferRequest Parse(string s)
        {
            if(OtherDestination(s))return ParseOutbound(s);
            bool zh=Match(s,@"^(?:把|将|从)?"+ZhWindow+@"(?:中|里|内)?的.*(?:填入|写入|复制|追加)").Success;
            Match m;
            if(zh) {
                m=Match(s,@"^(?:把|将|从)?"+ZhWindow+@"(?:中|里|内)?的 *(?<src>"+Label+@") *(?<line>另起一行|换行)?(?<verb>填入|写入|复制到|追加到) *"+
                    @"(?:(?:浏览器|Edge|当前窗口|这个窗口|文本文档|纯文本文档)(?:中|里)?的)?(?<dest>"+Label+@")(?:[,，]? *(?<line>另起一行|换行))?$");
            } else {
                m=Match(s,@"^(?<verb>put|copy|append|transfer) +(?:the +)?(?:"+EnWindow+@"['’]s +(?<src>"+Label+@")|"+
                    @"(?<src>"+Label+@") +from +(?:the +)?"+EnWindow+@")(?<line> +on a new line)? +(?:to|in|into) +(?:the +)?"+
                    @"(?<dest>"+Label+@")(?: +in (?:the )?(?:browser|current window|Edge))?(?<line> +on a new line)?$");
                if(!m.Success)
                    m=Match(s,@"^(?<verb>fill) +(?<dest>"+Label+@") +with +(?:the +)?(?<src>"+Label+@") +from +(?:the +)?"+EnWindow+@"$");
            }
            if(!m.Success) return null;
            string source=m.Groups["src"].Value.Trim(), dest=m.Groups["dest"].Value.Trim();
            if(source.Length==0 || dest.Length==0 || Unsafe(source+" "+dest))return null;
            bool append=Match(m.Groups["verb"].Value,@"^(追加到|append)$").Success;
            if(m.Groups["line"].Captures.Count>1 || (!append && m.Groups["line"].Success)) return null;
            return new TransferRequest { Source=source, Destination=dest,
                Kind=!append?TransferKind.Replace:m.Groups["line"].Success?TransferKind.NewLine:TransferKind.Append };
        }

        // An external destination must never be treated as an incoming copy,
        // even when a second source, a negation or a malformed label is heard.
        static bool OtherDestination(string s)
        {
            if(Match(s,ZhWrite+@"[\s\S]*"+ZhOther).Success)return true;
            var other=Match(s,@"\b(?:another|other)\s+windows?\b");
            if(!other.Success)return false;
            // Only a single source marker belongs to the old inbound grammar.
            // Never absorb a second window into a field label or a picker.
            return other.NextMatch().Success || !Match(s.Substring(0,other.Index),
                @"(?:\bfrom +|\A(?:copy|put|append|transfer) +)(?:the +)?\z").Success;
        }

        static bool OutboundField(string name)
        {
            if(!Match(name,@"\p{L}").Success || Unsafe(name) || Desktop.ProtectedTransferLabel(name))return false;
            return !Match(name.Replace('_',' '),@"窗口|浏览器|记事本|文本文档|应用|当前|这里|那里|那个|这个|它|从|到|向|把|将|如果|之后|之前|改用|换行|"+
                @"\b(?:windows?|apps?|applications?|browser|edge|notepad|document|from|to|into|in|on|of|for|with|"+
                @"if|when|after|before|unless|maybe|actually|this|that|it|here|there|another|other|the)\b").Success;
        }

        static TransferRequest ParseOutbound(string s,bool paired=false)
        {
            var m=Match(s,@"\A(?:把|将)? *(?:(?:当前|这个|本)窗口(?:中|里|内)?的 *)?(?<src>"+Label+
                @") *(?:复制|拷贝)到 *"+(paired?ZhPair:ZhOther)+@"(?:中|里|内)?的 *(?<dest>"+Label+@")\z");
            if(!m.Success)m=Match(s,@"\Acopy +(?:the +)?(?<src>"+Label+
                @")(?: +from +(?:this|the +current) +window)? +(?:to|into) +(?:the +)?(?<dest>"+Label+
                @") +in +"+(paired?EnPair:EnOther)+@"\z");
            if(!m.Success)return null;
            string source=m.Groups["src"].Value.Trim(), dest=m.Groups["dest"].Value.Trim();
            if(!OutboundField(source) || !OutboundField(dest))return null;
            if(paired && Match((source+" "+dest).Replace('_',' '),@"配对|上一个|那边|只要|请|切回|改填|顺便|帮我|同时|第.+个|"+
                @"还是|也许|可能|除非|等等|等下|算了|接着|听写|确认|核对|高亮|选择|勾选|吗|呢|是否|"+
                @"\b(?:pair(?:ed)?|previous|same|next|both|either|please|use|only|switch|highlight|toggle|choose|instead|"+
                @"perhaps|wait|check|dictate|confirm|review|anything|something|any|whatever)\b").Success)return null;
            return new TransferRequest { Source=source, Destination=dest, Kind=TransferKind.Replace, Outbound=true,Paired=paired };
        }

        const string RedirectZh=@"(?:改到|改(?:成|为)?(?:写|填|复制)到|改填|写到)";
        const string RedirectEn=@"(?:use|put +it +(?:in|into)|copy +(?:it +)?to)";
        const string TimeChange=@"\A改到 *(?:[0-9〇零一二两三四五六七八九十]+ *[点时:：]|今天|明天|后天|下周|(?:周|星期)[一二三四五六日天]|早上|上午|下午|晚上)";

        static bool RedirectHint(string part,bool pending)
        {
            string s=StripPrefix(part);
            if(QuotedValue(s))return false;
            // Ambiguous homophones during a copy are never field names or
            // fresh planner requests. Do not silently substitute 到 for 造/道.
            if(pending && Match(s,@"\A(?:改造|改(?:成|为)?写道)").Success)return true;
            // Preserve ordinary time corrections such as 改到十点.
            if(!pending && Match(s,TimeChange).Success)return false;
            if(Match(s,@"(?:\A|[，,。；;]|并且?|再|接着) *(?:(?:先|暂时)?(?:不要|别|禁止|勿|不|取消) *)?"+RedirectZh).Success)
                return true;
            if(!pending && !Match(s,@"\binstead\b").Success)return false;
            if(pending && Match(s,@"\A(?:put|copy) +it\z").Success)return true;
            return Match(s,@"(?:\A|[,;.]|\b(?:and|or|but) +) *(?:(?:do +not|don['’]t|never|not|instead) +)?"+
                RedirectEn+@"\b").Success;
        }

        // A redirection can only rename the destination of a pending copy.
        // A stale or unsafe reply stays local. Never interpret it as new text.
        internal static bool Redirect(string text,out string label,bool pending)
        {
            label=null;
            if(string.IsNullOrWhiteSpace(text))return false;
            try {
                string s=StripPrefix(text).TrimEnd('!','！').TrimEnd();
                // Detect interrupted or hidden words, but parse only the original.
                string route=Regex.Replace(s,@"\s+"," ",RegexOptions.None,TimeSpan.FromMilliseconds(100));
                route=Regex.Replace(route,@"[\p{Cc}\p{Cf}]","",RegexOptions.None,TimeSpan.FromMilliseconds(100));
                var parts=Local.Commands(route);
                if(!parts.Any(p=>RedirectHint(p,pending)))return false;
                if(!pending || parts.Length!=1 || !DictationLine.VisibleLine(text,160) || Match(s,TimeChange).Success)return true;
                var m=Match(s,@"\A(?:"+RedirectZh+@" *(?<name>"+Label+@") *(?:字段|输入框|文本框)?(?:里面|里|中|内)?|"+
                    RedirectEn+@" +(?:the +)?(?<name>"+Label+@")(?: +field)?,? +instead)\z");
                if(!m.Success)return true;
                string name=m.Groups["name"].Value.Trim();
                if(!OutboundField(name) || Match(name.Replace('_',' '),@"\A[这那里中内]\z|字段|输入框|文本框|这儿|那儿|此处|里面|改填|还是|顺便|接着|按下|"+
                    @"\b(?:fields?|pin|use|switch|toggle|highlight|please|rather|than|next|both|only)\b").Success)
                    return true;
                label=name;
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        // An unclear spoken copy can open a picker. It never supplies a
        // source, destination, value or action to the ordinary parser.
        internal static bool CanClarifyCopy(string text)
        {
            try {
                string s=StripPrefix(text);
                TransferRequest parsed;
                if(s.Length==0 || s.Length>200 || PairedIntent(text) || OtherDestination(s) || Match(s,@"[^\p{L}\p{Nd} #_-]").Success ||
                    !Recognize(text,out parsed) || parsed!=null || Local.Commands(s).Length!=1)return false;
                // "and" can be a misheard preposition between two labels.
                // Discard both labels. Never treat this as a parsed direction.
                var pair=Match(s,@"^(?:put|copy|transfer) +(?:the +)?"+EnWindow+@"s? +(?<a>"+Label+
                    @") +and +(?<b>"+Label+@") +in +(?:the +)?"+EnWindow+@"$");
                if(pair.Success)return !Unsafe(pair.Groups["a"].Value+" "+pair.Groups["b"].Value);
                var en=Match(s,@"^(?:put|copy|transfer) +");
                if(en.Success)return !Unsafe(s.Substring(en.Length));
                var zh=Match(s,@"^(?:把|将|从)?"+ZhWindow+@"(?:中|里|内)?的 *(?<a>"+Label+
                    @") *(?:填入|写入|复制)(?<b>"+Label+@")?$");
                return zh.Success && !Unsafe(zh.Groups["a"].Value+" "+zh.Groups["b"].Value);
            } catch(RegexMatchTimeoutException) { return false; }
        }

        // A direction is a complete new pair of labels. Neither side is
        // inferred from an earlier transcript. It only answers a live picker.
        internal static bool DirectionReply(string text,out TransferRequest reply,bool waiting=false)
        {
            reply=null;
            string s=StripPrefix(text);
            if(!Match(s,@"\A(?:从|from\b)").Success)return false;
            // A new standalone command can supersede the question normally.
            if(Match(s,@"\A从 *"+ZhWindow+@"(?:中|里|内)?的").Success && Match(s,ZhWrite).Success)return false;
            if(s.Length>200 || !Match(s,@"\A(?:从.+到|from +.+ +to +)").Success)return waiting;
            var m=Match(s,@"\A(?:从 *(?<a>"+Label+@") *到 *(?<b>"+Label+@")|from +(?:the +)?(?<a>"+
                Label+@") +to +(?:the +)?(?<b>"+Label+@"))\z");
            if(!m.Success)return true;
            string a=m.Groups["a"].Value.Trim(), b=m.Groups["b"].Value.Trim();
            string both=a+" "+b;
            if(a.Length==0 || b.Length==0 || Unsafe(both) || Desktop.ProtectedTransferLabel(a) || Desktop.ProtectedTransferLabel(b) ||
                Match(both,@"窗口|从|到|向|把|将|(?:\b(?:windows?|to|from|into|in|if|after|before|when|instead|maybe|actually)\b)").Success)
                return true;
            reply=new TransferRequest {Source=a,Destination=b,Kind=TransferKind.Replace};
            return true;
        }

        static string Key(string name)
        {
            string key=(name??"").Trim().TrimEnd(':','：').ToLowerInvariant();
            switch(key) {
                case "正文": case "文本文档": case "纯文本文档": case "text document": case "plain text document":
                case "contents": case "content": case "body": return "body";
                case "标题": return "title";
                case "备注": return "notes";
                case "代号": return "code";
                default:return key;
            }
        }

        internal static Node Unique(IEnumerable<Node> fields,string label)
        {
            string key=Key(label);
            if(key.Length==0)return null;
            var matches=fields.Where(n=>Key(n.Name)==key).Take(2).ToList();
            return matches.Count==1?matches[0]:null;
        }
    }

    internal sealed partial class Cockpit
    {
        async Task<T> TransferChoice<T>(string title,IList<T> choices,Func<T,string> label,Func<T,string> id,
            CancellationToken stop) where T:class
        {
            stop.ThrowIfCancellationRequested();
            var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var list=new StackPanel();
            foreach(var option in choices) {
                T item=option;
                string text=label(item);
                var button=Ui.Btn(Ui.Txt(text),()=>result.TrySetResult(item),Ui.Panel,Ui.Ink,
                    text.Contains("\n") || text.Contains("\r")?52:35,9,text);
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                AutomationProperties.SetName(button,id(item));
                AutomationProperties.SetAutomationId(button,id(item));
                AutomationProperties.SetHelpText(button,text);
                list.Children.Add(button.Margin(0,1,0,2));
            }
            var panel=new StackPanel();
            panel.Children.Add(Ui.Wrap(title,13,Ui.Violet).Margin(0,0,0,5));
            panel.Children.Add(new ScrollViewer { MaxHeight=165, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=list });
            panel.Children.Add(Ui.Btn(L("取消","Cancel"),()=>result.TrySetResult(null),Ui.Line).Margin(0,6,0,0));
            feed.Children.Add(panel); Bottom();
            try {
                var winner=await Task.WhenAny(result.Task,Task.Delay(60000,stop));
                stop.ThrowIfCancellationRequested();
                var selected=winner==result.Task?await result.Task:null;
                if(selected==null) Notice(L("已取消。","Canceled."));
                return selected;
            } finally { result.TrySetResult(null); feed.Children.Remove(panel); }
        }

        static Node NamedTransferField(Shot shot,string label,bool reading)
        {
            if(label==null || !Desktop.CompleteControlTree(shot))return null;
            var named=TransferRequest.Unique(shot.Nodes.Where(n=>n.Role=="field" || n.Editable),label);
            return Desktop.TransferField(shot,named,reading)?named:null;
        }

        async Task<Node> TransferFieldChoice(Shot shot,string label,bool reading,CancellationToken stop)
        {
            var fields=shot.Nodes.Where(n=>Desktop.TransferField(shot,n,reading)).ToList();
            if(fields.Count==0) {
                Notice(L("没有符合要求的短文本字段。","No eligible short text fields."),true);return null;
            }
            // Ineligible/duplicate fields must not silently redirect a named
            // copy to a different control with the same name or an alias.
            var unique=NamedTransferField(shot,label,reading);
            if(unique!=null)return unique;
            return await TransferChoice((reading?L("请选择来源字段","Choose a source field"):L("请选择目标字段","Choose a destination field"))+
                (label==null?"":" · "+label),fields,n=>"#"+n.Id+"  "+n.Name+" · "+Short(n.Value,24),
                n=>(reading?"Source field ":"Destination field ")+n.Id,stop);
        }

        async Task<bool> TryTransferRequest(Shot scene,string request,string actionMode,CancellationToken stop,
            Desktop.SpeechView onset=null,TransferRequest direction=null)
        {
            TransferRequest transfer=direction;
            if(direction==null && !TransferRequest.Recognize(request,out transfer)) return false;
            previous=null;
            // A paired transfer needs the dispatch-time listening lease.
            if(transfer!=null && transfer.Paired) {
                Notice(L("请在配对后重新发出复制指令。","Pair two windows and repeat the copy request."),true);
                return true;
            }
            if(transfer!=null && transfer.Outbound) {
                await CopyToWindow(scene,transfer,actionMode,stop,onset);
                return true;
            }
            bool guided=transfer==null && onset!=null && actionMode!="drive" && TransferRequest.CanClarifyCopy(request);
            if(transfer==null && !guided) {
                Notice(L("请一次复制一个字段，指明来源和目标。可以说「把另一个窗口的标题复制到备注」。",
                    "Name one source and one destination. Try “Copy Title from another window to Notes”."),true);
                return true;
            }
            Node dest=null;
            if(direction!=null) {
                dest=NamedTransferField(scene,direction.Destination,false);
                if(dest==null) {
                    Notice(L("无法核实唯一目标字段，未读取其他窗口。","No unique destination. No other window was read."),true);
                    return true;
                }
                Notice(L("核对复制方向 · ","Check the copy direction · ")+direction.Source+"  →  "+dest.Name);
            }
            if(guided) {
                var choices=scene.Nodes.Where(n=>Desktop.TransferField(scene,n,false) && !string.IsNullOrWhiteSpace(n.Name)).ToList();
                if(choices.Count==0) {
                    Notice(L("没有可选目标字段。请键入完整的复制指令。","No eligible destination. Type the full copy request."),true);
                    return true;
                }
                status.Text=L("请明确复制方向","Clarify the copy direction");
                var prompt=new ControlChoices {CopyQuestion=true,Stamp=Desktop.ChoiceStamp(scene),Mode=actionMode};
                string help="";
                if(Desktop.CompleteControlTree(scene) && onset.SameChoices(prompt.Stamp)) {
                    choicesPending=prompt;
                    help=L("\n也可以说或输入「从来源字段到目标字段」。",
                        "\nOr say or type “From [source field] to [destination field]”.");
                }
                try {
                    dest=await TransferChoice(L("没听清复制方向。请选择要替换的字段，或取消。",
                        "The copy direction was unclear. Choose a field to replace or cancel.")+help+
                        "\n"+Short(WindowTitle(scene.Target),75)+" · "+scene.Target.Pid,choices,
                        n=>L("替换","Replace")+"  #"+n.Id+"  "+n.Name,n=>"Copy destination "+n.Id,stop);
                } finally { if(choicesPending==prompt)TakeChoices(); }
                if(dest==null)return true;
                if(!await ConfirmCopyTarget(scene,dest,onset,stop))return true;
                // The user just requested a replacement. Discard all guessed
                // field names and require an explicit choice on the source.
                transfer=new TransferRequest { Kind=TransferKind.Replace };
            }
            var candidates=await Task.Run(availableWindows,stop);
            stop.ThrowIfCancellationRequested();
            var windows=candidates.Where(t=>t.Handle!=scene.Target.Handle).ToList();
            if(windows.Count==0) { Notice(L("未找到其他可见窗口。","No other visible window found."),true);return true; }
            status.Text=L("等待选择来源窗口","Choose the source window");
            var source=await TransferChoice(L("选择来源窗口后才会在本机读取字段","Select a source window to read its fields locally")+
                (guided?"":" · "+transfer.Source),windows,t=>WindowScope(t),t=>"Source window "+t.Handle,stop);
            if(source==null) return true;
            if(dest!=null && !await ConfirmCopyTarget(scene,dest,onset,stop))return true;
            var from=await Snapshot(source,false,stop,true);
            if(from.Target.Title!=source.Title) {
                Notice(L("来源窗口标题已变化，请重新选择。","The source title changed. Select it again."),true);return true;
            }
            var field=direction==null ? await TransferFieldChoice(from,transfer.Source,true,stop) :
                NamedTransferField(from,direction.Source,true);
            if(direction!=null && field==null) {
                Notice(L("没有唯一可读的来源字段，未复制。","No unique readable source. Nothing copied."),true);
                return true;
            }
            if(field==null) return true;
            if(dest!=null) {
                if(!await ConfirmCopyTarget(scene,dest,onset,stop))return true;
            } else dest=await TransferFieldChoice(scene,transfer.Destination,false,stop);
            if(dest==null) return true;
            if(onset!=null && !onset.Unchanged(scene,new Step{Op="set",Id=dest.Id})) {
                Notice(L("说话期间目标字段已变化，请重新核对。","A target field changed during speech. Please review it again."),true);
                return true;
            }
            status.Text=L("仅限本机 · 请核对字段","Local copy · review both fields");
            await ReviewTransfer(from,field,scene,dest,transfer.Kind,actionMode,stop,false,direction);
            return true;
        }

        async Task<bool> ConfirmCopyTarget(Shot scene,Node dest,Desktop.SpeechView onset,CancellationToken stop)
        {
            var step=new Step{Op="set",Id=dest.Id};
            var now=await Snapshot(scene.Target,false,stop);
            if((onset==null || onset.Unchanged(scene,step)) && Rules.StillBound(scene,now,step) &&
                Desktop.TransferField(now,Rules.Bound(now,step),false))return true;
            Notice(L("目标已变化，请重新选择。","The destination changed. Choose it again."),true);
            return false;
        }
    }
}
