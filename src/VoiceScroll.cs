using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class ScrollSession
        {
            internal readonly ScrollMotion Motion=new ScrollMotion();
            internal readonly Stopwatch Clock=Stopwatch.StartNew();
            internal Desktop.ScrollRegion Region;
            internal TextBlock State,Words,Progress,Remaining;
            internal int Count;
            internal bool OpeningPrefix,Inspected;
            internal readonly TaskCompletionSource<bool> BindHint=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal long ContinueAfter;
            internal TaskCompletionSource<bool> Wake=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal void Signal()
            {
                var old=Wake;
                Wake=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                old.TrySetResult(true);
            }
        }
        ScrollSession scrolling;
        partial void OnScrollVerified(int direction,double position);
        partial void BeforeScrollClaim(int direction);
        partial void OnScrollSent(int direction);
        partial void OnScrollHeard(int phrase,string word,bool final);
        partial void OnSpokenScrollStop(int phrase,bool final);

        static string ScrollLabel(Desktop.ScrollRegion area)
        {
            if(area.WholePage)return L("整页","Whole page");
            return ScrollSpeech.WholePage(area.Name)?L("区域 · ","Area · ")+area.Name:area.Name;
        }

        void ScrollHearing(int phrase)
        {
            var s=scrolling;
            if(!takeover.Armed || job==null || job.IsCancellationRequested) { CancelTask();return; }
            if(!s.Motion.Hearing(phrase))return;
            s.ContinueAfter=0;
            s.State.Text=L("已停下，正在听","Paused to listen");
            s.Words.Text=L("请说滚动方向或速度","Say a direction or speed");
            s.Signal();
        }
        void ScrollWords(int phrase,string text,bool final)
        {
            var s=scrolling;
            if(s==null || !recording || !takeover.Armed || job==null || job.IsCancellationRequested)return;
            string word=ScrollSpeech.Control(text,!final);
            OnScrollHeard(phrase,word,final);
            if(word=="stop") {
                if(s.Motion.TryStop(phrase,final)) {
                    OnSpokenScrollStop(phrase,final);
                    Stop();
                }
                return;
            }
            if(!s.Motion.Listen(phrase,word,final,final && ScrollSpeech.SingleStep(text),
                final?ScrollSpeech.Pace(text):0,voice.ScrollVoiced))return;
            s.OpeningPrefix=phrase==1 && !final && word==null && !s.Inspected && s.Region.WholePage &&
                ScrollSpeech.Opening(text);
            // With 100 ms between hints, let the next voiced sample wake
            // the inspection. For fine frames the first direction can start
            // read-only binding. Sending still needs two fresh matching votes.
            bool sharedCandidate=voice.ScrollVoiced>0 && !voice.FineScroll && string.IsNullOrEmpty(voice.HintEndpoint) &&
                (word=="up" || word=="down") && s.Motion.Direction==0;
            if(phrase!=1 || final || (word!=null && !sharedCandidate))s.BindHint.TrySetResult(true);
            s.Words.Text=word==null && final ? L("没听清滚动口令，请重说。","Unclear scroll command. Please repeat.") :
                Short(text,75);
            int dir=s.Motion.Direction;
            // When a provisional step has already moved the page, leave a
            // full beat after the confirming transcript to hear "Pause".
            if(final && s.Motion.ContinuingTrial)s.ContinueAfter=s.Clock.ElapsedMilliseconds+s.Motion.Interval;
            s.State.Text=dir>0?L("正在向下滚动","Scrolling down"):dir<0?L("正在向上滚动","Scrolling up"):
                !final && word!="pause"?L("正在聆听","Listening"):L("已暂停","Paused");
            ScrollProgress(s);
            s.Signal();
        }
        void ScrollProgress(ScrollSession s)
        {
            string rate=s.Motion.Speed==0?L("慢速","Slow"):s.Motion.Speed==1?L("常速","Normal"):L("快速","Fast");
            s.Progress.Text=Short(ScrollLabel(s.Region),28)+"  ·  "+Math.Round(s.Region.Position)+"%  ·  "+rate;
        }
        async Task VoiceScroll(Target chosen,string name,string actionMode,Desktop.ScrollRegion prior,
            Desktop.SpeechView onset,CancellationTokenSource source)
        {
            var stop=source.Token;
            if(name==null || actionMode=="drive" || (calc!=null && calc.Owns(chosen))) {
                Notice(L("请选择普通窗口，在后台使用「开始语音滚动」。",
                    "Choose a regular window and use “Start voice scrolling” in Background."),true);return;
            }
            var area=prior;
            if(area==null) {
                var scene=await Snapshot(chosen,false,stop);
                if(onset!=null && !onset.SameWindow(scene))throw new OperationCanceledException(stop);
                var choices=await LiveInputWork(token=>Desktop.ScrollRegions(scene,token),stop);
                if(ScrollSpeech.WholePage(name)) {
                    area=choices.SingleOrDefault(r=>r.WholePage);
                    if(area==null) {
                        Notice(L("无法核实可滚动的整页。若只想滚动列表，请用「语音滚动」选择区域。",
                            "No verified scrollable page. Use “Voice scrolling” to choose a list instead."),true);
                        return;
                    }
                } else if(name.Length==0 && choices.Count>1) {
                    area=await TransferChoice(L("选择语音滚动区域","Choose an area to scroll"),choices,
                        ScrollLabel,r=>"Scroll area "+ScrollLabel(r),stop);
                    if(area==null)return;
                } else area=choices.SingleOrDefault(r=>name.Length==0 || string.Equals(r.Name,name,StringComparison.OrdinalIgnoreCase));
            }
            if(area==null || area.Scene.Target.Handle!=chosen.Handle) {
                Notice(L("未找到可核实的滚动区域。请让有名称的列表或页面完整可见。",
                    "No verified scroll area. Keep a named scrollable list or page fully visible."),true);return;
            }
            var restore=PlaceScrollPanel(area.Scene,area.Box);
            bool holdPreview=false;
            try {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if(PanelCoversScrollArea(area.Scene,area.Box)) {
                    Notice(L("面板遮住了滚动区域。请缩小目标窗口，或把面板移到另一台显示器，再试一次。",
                        "The panel covers the scroll area. Narrow the target window or move AirPilot to another display, then try again."),true);
                    return;
                }
                area=await LiveInputWork(token=>Desktop.ScrollStep(area,0,token),stop);
                string label=ScrollLabel(area);
                ShowLayer(Overlay.Follow(area.Scene,area.Box,label,actionMode=="background"?100000:60000));
                if(actionMode!="background") {
                    int sequence=dispatchSequence;
                    Notice(L("仅标出「"+label+"」。请切到后台并核对，批准后才能滚动。",
                        "Outlined "+label+". Review and approve in Background to scroll."));
                    var review=Ui.Btn(L("切换到后台并核对","Review in Background"),delegate {
                        if(area==null || job!=null || target!=chosen || sequence!=dispatchSequence || input.Text.Length!=0 ||
                            overlay==null || !overlay.InPlace || !overlay.Painted)return;
                        var selectedArea=area;
                        SelectMode("background");
                        Dispatch(L("开始语音滚动","Start voice scrolling"),scrollTarget:selectedArea);
                    },Ui.Panel,Ui.Violet,34,12);
                    review.HorizontalAlignment=HorizontalAlignment.Left;
                    var cancel=Ui.Btn(L("取消","Cancel"),Unmark,Ui.Line,Ui.Ink,34,12);
                    feed.Children.Add(Ui.Row(review,cancel.Margin(8,0,0,0)).Margin(0,8,0,0));Bottom();
                    // Keep the outlined area unobstructed until the preview is
                    // accepted or dismissed. Never leave the panel collapsed.
                    var layer=overlay;
                    layer.Closed+=delegate {
                        area=null;
                        review.IsEnabled=cancel.IsEnabled=false;
                        restore();
                    };
                    holdPreview=true;
                    return;
                }
                var route=CurrentVoiceRoute(true);
                string recognizer=route.ReviewedRecognizer();
                if(recognizer==null) {
                    Notice(L("请使用本机语音启动器或已安装的 Windows 识别器。",
                        "Use the local speech launcher or an installed Windows recognizer."),true);return;
                }
                var origin=area.Scene.Nodes.Where(n=>n.Role=="document").Select(n=>Desktop.DriveOrigin(n.Value))
                    .FirstOrDefault(v=>v!=null);
                string location=WindowId(chosen,origin);
                if(!await Ask(L("允许用麦克风滚动「"+label+"」？","Allow voice scrolling in "+label+"?"),
                    location+"\n"+recognizer+"\n"+L("限时 30 秒。方向明确时可在说完前滚动半屏，整句确认后持续滚动。移动鼠标或按键结束。",
                        "For 30 seconds. A clear direction can move half a view before you finish speaking. The full phrase can start continuous scrolling. Move or type to end."),
                    L("允许语音滚动","Allow voice scrolling"),stop,liveInput:true)) {
                    Notice(L("已取消，未滚动。","Canceled without scrolling."));return;
                }
                CheckLiveTarget(chosen,stop);
                CloseLiveAudio();
                area=await LiveInputWork(token=>Desktop.ScrollStep(area,0,token,checkProvider:true),stop);
                CheckLiveTarget(chosen,stop);
                await RunScroll(chosen,area,route,source);
            } finally {
                takeover.Disarm();
                if(!holdPreview) { Unmark();restore(); }
            }
        }
        async Task RunScroll(Target chosen,Desktop.ScrollRegion area,VoiceRoute route,CancellationTokenSource source)
        {
            var token=source.Token;
            var s=new ScrollSession { Region=area };
            var group=new StackPanel();
            s.State=Ui.Txt(L("可以说话了","Ready to listen"),15,Ui.Mint,true);
            // Demonstrate one step towards the side with more room. The
            // example is display-only and never becomes a direction vote.
            string step=area.Position>=50?L("请往上滚一点","Please scroll up a bit"):
                L("请向下滚动一点","Please scroll down a little");
            s.Words=Ui.Wrap(L("连续滚动　「向下滚动」或「向上滚动」\n只滚一次　「"+step+"」",
                "Keep scrolling · “Scroll down” or “Scroll up”\nOne step · “"+step+"”"),14,Ui.Ink);
            s.Progress=Ui.Txt("",13,Ui.Violet,true);
            s.Remaining=Ui.Txt("30 s",12,Ui.Soft);
            ScrollProgress(s);
            group.Children.Add(Ui.LineUp(null,Ui.Row(s.Remaining.Margin(0,6,10,0),
                Ui.Btn(L("结束滚动","End scrolling"),Stop,Ui.Line,Ui.Ink,29,10)),s.State));
            group.Children.Add(s.Progress.Margin(0,4,0,8));
            group.Children.Add(s.Words);
            group.Children.Add(Ui.Wrap(L("快一点   ·   慢一点   ·   暂停   ·   继续   ·   停止",
                "Speed up   ·   Slow down   ·   Pause   ·   Resume   ·   Stop"),12,Ui.Soft).Margin(0,9,0,0));
            var card=Ui.Box(group,Ui.Panel,12,"#385653");
            card.Padding=new Thickness(13,9,13,12);
            feed.Children.Add(card.Margin(0,5,0,2));
            var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(250)};
            timer.Tick+=delegate { s.Remaining.Text=Math.Max(0,30-(int)s.Clock.Elapsed.TotalSeconds)+" s"; };
            scrolling=s;
            try {
                scrollComposer(true);
                source.CancelAfter(30000);
                StartVoice(true,null,route);
                timer.Start();Bottom();
                long next=0,check=2200;
                while(true) {
                    CheckLiveTarget(chosen,token);
                    int direction;
                    int version=s.Motion.Plan(out direction);
                    long time=s.Clock.ElapsedMilliseconds;
                    long moveAfter=Math.Max(next,s.ContinueAfter);
                    bool preparing=direction==0 && time>=moveAfter && s.Motion.Prepare(version,ref direction);
                    bool inspecting=direction==0 && s.OpeningPrefix && !s.Inspected && s.Motion.CanInspect(version);
                    long due=direction==0 && !inspecting?check:moveAfter;
                    if(time<due) {
                        await Task.WhenAny(s.Wake.Task,Task.Delay((int)(due-time),token));
                        continue;
                    }
                    var region=s.Region;
                    // A whole-page inspection started on a prefix can run ahead
                    // of both directions. Bound the head start before binding,
                    // never waiting with a verified provider. Neither a timer
                    // nor a signal is authority to move.
                    Action<CancellationToken> align=null;
                    if(preparing || inspecting) {
                        var signal=inspecting?s.BindHint.Task:s.Wake.Task;
                        align=stop=>{
                            long remaining=(inspecting?300:90)-(s.Clock.ElapsedMilliseconds-time);
                            if(remaining>0) {
                                if(!signal.IsCompleted)signal.Wait((int)Math.Min(inspecting?225:25,remaining),stop);
                            }
                            stop.ThrowIfCancellationRequested();
                        };
                    }
                    Func<int?> pair=null;
                    if(inspecting) {
                        s.Inspected=true;
                        // Finish all read-only provider checks without trusting
                        // the prefix. Even a single direction is insufficient.
                        pair=()=>{
                            int? result=s.Motion.InspectedPair(ref version);
                            direction=result.GetValueOrDefault();
                            return result;
                        };
                    }
                    var updated=await LiveInputWork(stop=>Desktop.ScrollStep(region,direction,stop,()=>{
                        BeforeScrollClaim(direction);
                        if(!takeover.Owns(source) || stop.IsCancellationRequested)return false;
                        bool allowed=preparing?s.Motion.ClaimPrepared(ref version,direction):s.Motion.Claim(version);
                        if(!allowed)return false;
                        OnScrollSent(direction);
                        return true;
                    },beforeBind:align,inspectedPair:pair),token);
                    CheckLiveTarget(chosen,token);
                    s.Region=updated;
                    check=s.Clock.ElapsedMilliseconds+2200;
                    // A normal preparation may still have only one vote. A
                    // nonzero direction from the opening inspection already
                    // has two. Settle its boundary even when no send was needed.
                    if(direction==0 || (preparing && updated.Position==region.Position))continue;
                    if(updated.Position!=region.Position) {
                        s.Count++;
                        // Do not issue catch-up movements when the provider
                        // took longer than the requested interval. Leave a
                        // visible pause for the reader to interrupt.
                        long confirmedAt=s.Clock.ElapsedMilliseconds;
                        int interval=s.Motion.Interval;
                        next=confirmedAt-time>=interval ? confirmedAt+interval : Math.Max(time+interval,confirmedAt+360);
                        ScrollProgress(s);
                        OnScrollVerified(direction,updated.Position);
                    }
                    if(direction<0?updated.Position==0:updated.Position==100) {
                        if(s.Motion.Boundary(version))
                            s.State.Text=direction<0?L("已到顶部","At the top"):L("已到底部","At the bottom");
                    } else if(s.Motion.PausedAt(version) && updated.Position!=region.Position)
                        s.State.Text=L("已暂停","Paused");
                }
            } finally {
                timer.Stop();s.Motion.End();
                CloseLiveAudio();scrolling=null;
                scrollComposer(false);
                feed.Children.Remove(card);
                if(!quitting)Notice(L("语音滚动已结束，已核对 "+s.Count+" 次移动。",
                    "Voice scrolling ended. Verified movements · "+s.Count));
            }
        }
    }
}
