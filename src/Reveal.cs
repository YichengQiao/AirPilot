using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static string ListRequest(string request)
        {
            var m=Regex.Match(request.Trim().TrimEnd('。','.','!','！'),
                @"^(?:滚动列表[，, ]*(?:找到并)?点击|scroll (?:the )?list (?:and |to )(?:find and )?click )\s*(.{1,100})$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            return m.Success?m.Groups[1].Value.Trim():null;
        }

        // Consume malformed requests in this grammar locally. A request to
        // locate an edit must never become a click or a planner instruction.
        internal static bool FieldSearchRequest(string request,out string name)
        {
            name=null;
            if(string.IsNullOrWhiteSpace(request))return false;
            const RegexOptions options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
            var limit=TimeSpan.FromMilliseconds(100);
            try {
                string text=request.Trim().TrimEnd('。','.','!','！').TrimEnd();
                if(ListRequest(text)!=null)return false;
                const string lead=@"\A(?:(?:请帮我|请|帮我) *|please +)?";
                const string list=@"(?:滚动列表[，, ]*(?:找到|查找|定位|到)|在列表(?:中|里)(?:找到|查找|定位)|"+
                    @"scroll +(?:the +)?list +(?:to|and +find)\b|find +(?:the +)?field\b)";
                const string field=@"(?:滚动到.+(?:输入框|字段)|scroll +to +.+ +field)";
                if(!Regex.IsMatch(text,lead+"(?:"+list+"|"+field+@")",options,limit))return false;
                if(request.Length>180 || Regex.IsMatch(request,@"[\p{C}\p{Zl}\p{Zp}\u034F\uFE00-\uFE0F]",options,limit) ||
                    Local.Commands(text).Length!=1)return true;
                const string label=@"(?<name>[\p{L}\p{N}][\p{L}\p{N}\p{M} _-]{0,99}?)";
                const string quoted=@"(?:"+label+"|「"+label+"」|“"+label+"”|\""+label+"\")";
                var match=Regex.Match(text,lead+"(?:"+
                    @"(?:滚动列表[，, ]*(?:找到|查找|定位|到)|在列表(?:中|里)(?:找到|查找|定位)) *"+quoted+
                    @"|滚动到 *"+quoted+@" *(?:输入框|字段)"+
                    @"|scroll +(?:the +)?list +(?:to +(?:find +)?|and +find +)"+quoted+
                    @"|find +(?:the +)?field +"+quoted+@" +in +(?:the +)?list"+
                    @"|scroll +to +(?:the +)?"+quoted+@" +field)\z",options,limit);
                if(!match.Success)return true;
                string value=match.Groups["name"].Value.Trim();
                if(value.Length==0 || Regex.IsMatch(value,@"(?:然后|接着|并且|再填|填入|写入|输入文字|点击|提交|删除|发送|取消|不要|别动|"+
                    @"\b(?:and|then|or|click|type|fill|enter|write|submit|delete|send|cancel|stop|not)\b)",options,limit) ||
                    Rules.Restricted(new Step { Op="set" },new Node { Name=value }))return true;
                name=value;
                return true;
            } catch(RegexMatchTimeoutException) { return true; }
        }

        async Task FindListField(Target window,string name,string actionMode,Desktop.SpeechView onset,CancellationToken stop)
        {
            previous=null;
            if(name==null || (calc!=null && calc.Owns(window))) {
                Notice(L("请只指定列表中一个输入框的名称。","Name a single text field in the list."),true);
                return;
            }
            int sound=voice.OnsetVersion;
            long draft=Interlocked.Read(ref draftChangedAt);
            Action authorize=()=>{
                stop.ThrowIfCancellationRequested();
                if(voice.OnsetVersion!=sound || Interlocked.Read(ref draftChangedAt)!=draft)
                    throw new OperationCanceledException(stop);
            };
            status.Text=L("正在查找输入框…","Looking for the field…");
            var first=await Snapshot(window,false,stop,beforeRead:authorize);
            authorize();
            if(onset!=null && (!onset.SameWindow(first) || !onset.SameChoices(Desktop.ChoiceStamp(first)))) {
                Notice(L("说话期间列表已变化，请重新指定。","The list changed during speech. Ask again."),true);
                return;
            }
            var item=await Task.Run(()=>Desktop.LocateField(first,name,stop),stop);
            authorize();
            if(item==null || (onset!=null && !onset.SameChoices(Desktop.ChoiceStamp(item.Scene)))) {
                Notice(L("找不到唯一且可核实的列表输入框。请检查名称和窗口。","Cannot locate one verifiable field in the list. Check the name and window."),true);
                return;
            }
            MakeRoom(item.Scene,item.ParentBox);
            if(item.Visible==null) {
                string detail=L("仅将列表滚动到「"+item.Name+"」并标出输入框。不会填写或点击。",
                    "Scroll to “"+item.Name+"” and highlight the field. No typing or clicking.");
                if(!string.IsNullOrEmpty(item.Context))detail=item.Context+"\n"+detail;
                if(actionMode!="background") {
                    Notice(detail);
                    Notice(L("未滚动或填写。请切换到后台后重新发出指令。",
                        "No scroll or edit. Switch to Background and ask again."));
                    return;
                }
                bool accept;
                try {
                    reviewing=item.Scene;
                    proposal=new Step { Op="reveal",Text=item.Name };
                    status.Text=L("等待确认 · 仅滚动","Review · scroll only");
                    accept=await Ask(L("滚动列表 · ","Scroll list · ")+item.ParentName,
                        WindowScope(item.Scene.Target)+"\n"+detail,L("确认执行","Run once"),stop);
                } finally { reviewing=null;proposal=null; }
                if(!accept) { Notice(L("已取消滚动。","Scroll canceled."));return; }
                authorize();
                status.Text=L("正在重新定位…","Locating the field…");
                var approved=item;
                item=await Task.Run(()=>Desktop.RevealField(approved,stop,authorize),stop);
                authorize();
            }
            var anchor=item==null || item.Stamp==null?null:GuideAnchor.Create(item.Scene,item.Visible.Id,item.Stamp);
            if(anchor==null || !await Task.Run(()=>Desktop.ListFieldBound(item.Scene,item.Visible,anchor.ListStamp,stop),stop)) {
                authorize();
                Notice(L("无法核实滚动位置或输入框，请检查列表后重新指定。",
                    "Cannot verify the list position or field. Check the list and ask again."),true);
                return;
            }
            authorize();
            if(target!=window || quitting)throw new OperationCanceledException(stop);
            Notice(L("已定位「"+item.Name+"」，未填写。","Found “"+item.Name+"”. No text entered."));
            BeginGuide(item.Scene,item.Visible,anchor);
        }

        async Task<Desktop.ListItem> FindInList(Shot first,string name,string actionMode,CancellationToken stop)
        {
            var item=await Task.Run(()=>Desktop.LocateButton(first,name,stop),stop);
            stop.ThrowIfCancellationRequested();
            if(item==null) {
                Notice(L("找不到唯一可滚动到的按钮。请检查列表和名称。",
                    "Cannot locate one button in a scrollable list. Check the list and name."),true);
                return null;
            }
            if(item.Visible!=null)return item;
            string detail=L("将列表滚动到「","Scroll to “")+name+L("」，点击前会再次确认。","”. Review again before clicking.");
            if(actionMode!="background") {
                Notice(detail);
                Notice(L("未滚动或点击。请切到后台重新提出请求。",
                    "No scroll or click. Switch to Background and ask again."));return null;
            }
            bool accept;
            try {
                reviewing=item.Scene; proposal=new Step{Op="reveal",Text=name};
                status.Text=L("1 / 2   只滚动列表","1 / 2   Scroll only");
                accept=await Ask(L("滚动列表 · ","Scroll list · ")+item.ParentName,
                    WindowScope(item.Scene.Target)+"\n"+detail,L("确认执行","Run once"),stop);
            } finally { reviewing=null; proposal=null; }
            if(!accept) { Notice(L("已取消滚动。","Scroll canceled."));return null; }
            status.Text=L("正在重新定位…","Locating the item…");
            var visible=await Task.Run(()=>Desktop.RevealButton(item,stop),stop);
            stop.ThrowIfCancellationRequested();
            if(visible==null) {
                Notice(L("未能核实滚动结果，已停止。","Could not verify the new position. Stopped."),true);return null;
            }
            Notice(L("已滚动到「","Scrolled to “")+name+L("」。","”."));
            return visible;
        }
    }
}
