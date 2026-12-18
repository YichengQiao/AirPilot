using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    // Numbers refer to the displayed order, never to a UI Automation ID.
    // The answer can select one item, but cannot authorize any action.
    internal sealed class ControlChoices
    {
        internal string Stamp, Request, Mode;
        internal int[] Ids;
        internal bool Horizontal, Vertical, Spoken, CopyQuestion;
        internal TransferRequest Direction;
        internal readonly Stopwatch Age=Stopwatch.StartNew();
        internal int RemainingMs { get { return (int)Math.Max(0,60000-Age.ElapsedMilliseconds); } }
        internal bool Active { get { return RemainingMs>0; } }
        internal volatile bool Obscured;
        internal int AnswerSound;

        static readonly string[] English={ "first","second","third","fourth","fifth","sixth",
            "seventh","eighth","ninth","tenth","eleventh","twelfth" };
        static readonly string[] Cardinal={ "one","two","three","four","five","six",
            "seven","eight","nine","ten","eleven","twelve" };
        static readonly string[] Chinese={ "一","二","三","四","五","六","七","八","九","十","十一","十二" };
        static readonly Regex AnswerPrefix=new Regex(
            @"\A(?:(?:请)?(?:选择|选)? *(?:第 *[0-9一二三四五六七八九十]+ *(?:个|项)|[左右上下](?:边|面|侧))|"+
            @"(?:please +)?(?:(?:choose|pick|select) +)?(?:the +)?(?:(?:option|number|choice) +(?:[0-9]+|"+
            string.Join("|",Cardinal)+@")\b|(?:left|right|top|bottom)(?:-hand)? +one\b|(?:"+
            string.Join("|",English)+@") +(?:one|option)\b)|(?:please +)?(?:choose|pick|select) +(?:the +)?"+
            @"(?:option|number|choice|left|right|top|bottom|"+string.Join("|",English)+@")\b)",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        static readonly Regex Answer=new Regex(
            @"\A(?:(?:请)?(?:选择|选)? *第 *(?<n>[0-9]{1,2}|[一二三四五六七八九十]{1,2}) *(?:个|项|个选项)?|"+
            @"(?:请)?(?:选择|选)? *(?<side>左|右|上|下)(?:边|面|侧)(?:的|那个|的那个)?|"+
            @"(?:please +)?(?:(?:choose|pick|select) +)?(?:the +)?(?:(?<ord>"+string.Join("|",English)+
            @")(?: +one| +option)?|(?<side>left|right|top|bottom)(?:-hand)? +one|"+
            @"(?:option|number|choice) +(?<n>[0-9]{1,2}|"+string.Join("|",Cardinal)+@")))\z",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

        // A recognized but unusable answer is handled locally, including when
        // its list expired or the next phrase overtook the first one.
        internal static bool Parse(string text,ControlChoices list,out int rank)
        {
            rank=0;
            if(string.IsNullOrWhiteSpace(text))return false;
            var s=text.Trim().TrimEnd('。','.','!','！').ToLowerInvariant();
            var m=s.Length>100?Match.Empty:Answer.Match(s);
            if(!m.Success) return AnswerPrefix.IsMatch(s) ||
                (list!=null && Regex.IsMatch(s,@"\A(?:请)?(?:选择|选) *[左右上下]"));
            if(list==null || !list.Active || list.CopyQuestion)return true;
            string side=m.Groups["side"].Value, n=m.Groups["n"].Value;
            if(side.Length>0) {
                if(list.Ids.Length!=2)return true;
                if(list.Horizontal && (side=="left" || side=="左"))rank=1;
                if(list.Horizontal && (side=="right" || side=="右"))rank=2;
                if(list.Vertical && (side=="top" || side=="上"))rank=1;
                if(list.Vertical && (side=="bottom" || side=="下"))rank=2;
            } else if(m.Groups["ord"].Success)rank=Array.IndexOf(English,m.Groups["ord"].Value)+1;
            else if(!int.TryParse(n,out rank))
                rank=Math.Max(Array.IndexOf(Chinese,n),Array.IndexOf(Cardinal,n))+1;
            if(rank>list.Ids.Length || rank>12)rank=0;
            return true;
        }
    }

    public static partial class Desktop
    {
        // Edge may update the selected tab's accessibility status between
        // Preview and Background. Apply the same tab normalization as the
        // original choice, with the exact window, page and target still bound.
        internal static bool ChoicePreviewBound(Shot preview,Shot current,ControlChoices choices,int selected)
        {
            return selected>0 && SameSurface(preview,current) &&
                Rules.StillBound(preview,current,new Step { Id=selected }) &&
                choices.Stamp==ChoiceStamp(preview) && choices.Stamp==ChoiceStamp(current);
        }

        // A covering window need not change a single UIA property. Check the
        // complete displayed group, even when the selected item is still clear.
        internal static bool ChoicesVisible(Shot scene,ControlChoices list,CancellationToken stop,int selected=0)
        {
            stop.ThrowIfCancellationRequested();
            if(list.CopyQuestion || list.Obscured || !list.Active || !CompleteControlTree(scene) ||
                list.Stamp!=ChoiceStamp(scene))return false;
            bool found=selected==0;
            foreach(int id in list.Ids.Take(12)) {
                if(id==selected)found=true;
                else if(!GuideVisible(scene,id,stop))return false;
            }
            // Leave the chosen target until last on the native dispatch path.
            return found && (selected==0 || GuideVisible(scene,selected,stop)) && !list.Obscured && list.Active;
        }
    }

    internal sealed partial class Cockpit
    {
        ControlChoices choicesPending;
        StackPanel choicePanel;
        CancellationTokenSource choicesLifetime;
        ControlChoices TakeChoices(long detected=0)
        {
            var choices=choicesPending;
            if(choices!=null && !choices.CopyQuestion) {
                if(overlay==null || !overlay.Numbered || !overlay.InPlace || overlay.NumberedPaintedAt==0 ||
                    (detected!=0 && overlay.NumberedPaintedAt>detected))choices=null;
                else choices.AnswerSound=voice.OnsetVersion;
            }
            choicesPending=null;
            var lifetime=choicesLifetime;
            choicesLifetime=null;
            if(lifetime!=null)lifetime.Cancel();
            if(overlay!=null && overlay.Numbered)Unmark();
            if(choicePanel!=null) {
                choicePanel.IsEnabled=false;
                var retired=choicePanel;
                choicePanel=null;
                feed.Children.Remove(retired);
            }
            return choices;
        }
        void ChoicesChanged()
        {
            Notice(L("候选目标已变化、被遮挡或已过期。请确认目标可见后重新发出指令。",
                "Choices changed, are covered or have expired. Clear the view and repeat the request."),true);
        }
        async void ObserveChoices(ControlChoices list,Target window,Overlay layer)
        {
            var life=choicesLifetime=new CancellationTokenSource();
            var token=life.Token;
            try {
                while(list.Active && choicesPending==list && overlay==layer) {
                    await Task.Delay(Math.Min(700,list.RemainingMs),token);
                    if(quitting || choicesPending!=list || overlay!=layer || !layer.InPlace || !list.Active)break;
                    var now=await Snapshot(window,false,token);
                    if(!await Task.Run(()=>Desktop.ChoicesVisible(now,list,token),token))break;
                }
                if(!quitting && choicesPending==list && !token.IsCancellationRequested) {
                    TakeChoices();
                    ChoicesChanged();
                }
            } catch(OperationCanceledException) {
            } catch(Exception) {
                if(!quitting && choicesPending==list) {
                    TakeChoices();
                    Notice(L("无法核实候选控件，请重新发出指令。","Could not verify the choices. Repeat the request."),true);
                }
            } finally {
                if(choicesLifetime==life)choicesLifetime=null;
                life.Dispose();
            }
        }
        async Task Clarify(Shot scene,string request,List<Step> options,string actionMode,Desktop.SpeechView onset,
            CancellationToken stop)
        {
            previous=null;
            string stamp=Desktop.ChoiceStamp(scene);
            if(!Desktop.CompleteControlTree(scene) || (onset!=null && !onset.SameChoices(stamp))) {
                Notice(L("候选控件不完整或已变化，请重新指定。","Choices changed or are incomplete. Name the control again."),true);
                return;
            }
            var choices=options.Select(s=>Rules.Bound(scene,s)).ToList();
            bool row=choices.Max(n=>n.Y)-choices.Min(n=>n.Y)<choices.Min(n=>n.H)/2.0;
            var ordered=(row?choices.OrderBy(n=>n.X):choices.OrderBy(n=>n.Y).ThenBy(n=>n.X)).ToList();
            var a=ordered[0];var b=ordered[1];
            var list=new ControlChoices { Stamp=stamp, Request=request, Mode=actionMode, Spoken=onset!=null,
                Ids=ordered.Select(n=>n.Id).ToArray(), Horizontal=row && a.X+a.W<=b.X,
                Vertical=!row && a.Y+a.H<=b.Y && Math.Abs(a.X-b.X)<Math.Min(a.W,b.W)/2.0 };
            var window=target;
            int sound=voice.OnsetVersion;
            var boxes=ordered.Take(12).ToArray();
            int x=boxes.Min(n=>n.X),y=boxes.Min(n=>n.Y);
            MakeRoom(scene,new Node { X=x,Y=y,W=boxes.Max(n=>n.X+n.W)-x,H=boxes.Max(n=>n.Y+n.H)-y });
            if(!await Task.Run(()=>Desktop.ChoicesVisible(scene,list,stop),stop)) {
                stop.ThrowIfCancellationRequested();
                ChoicesChanged();
                return;
            }
            stop.ThrowIfCancellationRequested();
            if(target!=window || voice.OnsetVersion!=sound)throw new OperationCanceledException(stop);
            var layer=Overlay.Choices(scene,list.Ids,list.RemainingMs);
            ShowLayer(layer);
            try {
                // A spoken answer can start before the first WPF render.
                var wait=Stopwatch.StartNew();
                while(overlay==layer && !layer.Painted && wait.ElapsedMilliseconds<2000)
                    await Task.Delay(16,stop);
                stop.ThrowIfCancellationRequested();
                if(target!=window || voice.OnsetVersion!=sound)throw new OperationCanceledException(stop);
                if(overlay!=layer || !layer.Painted || !layer.InPlace || !list.Active) {
                    ChoicesChanged();
                    return;
                }
                choicesPending=list;
            } finally {
                if(choicesPending!=list && overlay==layer)Unmark();
            }
            Notice(L("没有找到唯一匹配的控件。","No unique local match."),true);
            choicePanel=new StackPanel();
            string direction=row?L("从左到右","Left to right"):L("从上到下","Top to bottom");
            string sample=list.Ids.Length==2 && list.Horizontal?L("选第二个","Choose the right one"):L("选第二个","Choose the second one");
            choicePanel.Children.Add(Ui.Wrap(direction+L(" · 可以说或输入「"," · Say or type “")+sample+L("」","”"),13,Ui.Soft).Margin(3,3,3,7));
            for(int i=0;i<Math.Min(12,ordered.Count);i++) {
                int rank=i+1;
                var field=ordered[i];
                string label=rank+"     "+field.Name+"   ·   #"+field.Id;
                var pick=Ui.Btn(Ui.LineUp(null,Ui.Txt(L("选择","Select"),12,Ui.Mint).Margin(8,0,0,0),
                    Ui.Txt(label)),delegate {
                        if(job!=null || choicesPending!=list || (recording && !live) || input.Text.Length!=0 ||
                            voice.OnsetVersion!=sound || PendingSpeech)return;
                        Dispatch(L("选第"+rank+"个","Option "+rank));
                    },Ui.Panel,Ui.Ink,36,12,label);
                pick.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                choicePanel.Children.Add(pick.Margin(0,2,0,2));
            }
            feed.Children.Add(choicePanel);
            if(choices.Count>12)Notice(L("仅列出前 12 项，请补充控件名称。","First 12 shown. Please narrow the name."));
            Bottom();
            ObserveChoices(list,window,layer);
        }
    }
}
