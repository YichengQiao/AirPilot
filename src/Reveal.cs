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
