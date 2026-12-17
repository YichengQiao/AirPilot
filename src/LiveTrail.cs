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
    public static partial class Desktop
    {
        // UIA focus is read from the same selected-window walk as the marks.
        // Never query the global focused element or move the user's focus.
        internal static int TrailFocus(Shot scene)
        {
            Frame frame;
            return Frames.TryGetValue(scene,out frame) && !frame.Incomplete && !frame.AmbiguousFocus?frame.FocusedId:0;
        }
    }
    internal sealed partial class Cockpit
    {
        const int TrailDuration=60000;
        partial void OnTrailCheck(Shot scene,string stage);
        sealed class TrailSession
        {
            internal TrailPlan Plan;
            internal readonly Stopwatch Clock=Stopwatch.StartNew();
            internal readonly CancellationTokenSource Life=new CancellationTokenSource();
            internal readonly DispatcherTimer Expiry=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
            internal Border Card;
            internal TextBlock Step,Heading,Hint,Remaining;
            internal Button Back,Next;
            internal Border[] Lines;
            internal string[] Captions;
            internal string Surface;
            internal int Left { get { return TrailDuration-(int)Clock.ElapsedMilliseconds; } }
        }
        TrailSession trail;
        TrailSession CurrentTrail()
        {
            return trail!=null && trail.Left>0 && overlay!=null && overlay.IsTrail && overlay.InPlace &&
                overlay.Painted && overlay.TrailIndex==trail.Plan.Index ? trail:null;
        }
        void EndTrail()
        {
            var session=trail;
            if(session==null)return;
            trail=null;
            session.Expiry.Stop();
            session.Life.Cancel();
            session.Card.IsEnabled=false;
            feed.Children.Remove(session.Card);
        }
        void RetireTrail(TrailSession session,bool changed)
        {
            if(session==null || session!=trail)return;
            Unmark();
            if(quitting)return;
            Refresh();
            Notice(changed?L("有标注被遮挡或目标已变化。请核对窗口后重新开始。",
                "A marked control changed or is covered. Check the window and start again."):
                L("分步指引已结束，未替你操作。","Walkthrough ended. You stayed in control."),changed);
        }
        void TrailUnavailable()
        {
            Notice(L("请让至少两个名称明确的普通字段完整可见，或试试「依次标注标题、备注和保存」。",
                "Show at least two uniquely named fields, or try “Show me Title, Notes and Save in order”."),true);
        }
        async Task StartTrail(Target window,TrailRequest request,Desktop.SpeechView onset,CancellationToken stop)
        {
            if(request==null || (calc!=null && calc.Owns(window))) { TrailUnavailable();return; }
            var scene=await Snapshot(window,false,stop);
            if(onset!=null && !onset.SameWindow(scene)) { TrailUnavailable();return; }
            var nodes=TrailPlan.Select(scene,request.Names,n=>Desktop.TrailCandidate(scene,n.Id));
            await BeginTrail(scene,nodes,null,stop);
        }
        async Task BeginTrail(Shot scene,Node[] nodes,Step[] steps,CancellationToken stop)
        {
            var plan=TrailPlan.Create(scene,nodes,steps);
            if(plan==null || !Desktop.CompleteControlTree(scene)) { TrailUnavailable();return; }
            int x=nodes.Min(n=>n.X),y=nodes.Min(n=>n.Y);
            MakeRoom(scene,new Node {X=x,Y=y,W=nodes.Max(n=>n.X+n.W)-x,H=nodes.Max(n=>n.Y+n.H)-y});
            await Dispatcher.Yield(DispatcherPriority.Background);
            if(!await Task.Run(()=>Desktop.TrailVisible(scene,nodes.Select(n=>n.Id).ToArray(),stop),stop)) {
                Notice(L("请让每一项都完整可见，再开始指引。","Keep every marked control visible and try again."),true);
                return;
            }
            stop.ThrowIfCancellationRequested();
            Unmark();
            previous=null;
            plan.Observe(nodes,Desktop.TrailFocus(scene),false);
            var session=new TrailSession {Plan=plan,Surface=Desktop.SpeechView.SurfaceStamp(scene),
                Captions=nodes.Select((n,i)=>steps==null?n.Name:Description(scene,steps[i])).ToArray()};
            // Keep callbacks in a separate scope from the UIA shot and the
            // original plan. The layer copies only window and control bounds.
            AttachTrail(session,Overlay.Trail(scene,nodes,plan.Index,session.Left));
        }
        void AttachTrail(TrailSession session,Overlay layer)
        {
            var plan=session.Plan;
            var stack=new StackPanel();
            session.Heading=Ui.Txt("",13,Ui.Mint,true);
            session.Remaining=Ui.Txt("60 s",12,Ui.Soft);
            var end=Ui.Btn(L("结束指引","End guide"),()=>RetireTrail(session,false),Ui.Line,Ui.Ink,28,10);
            stack.Children.Add(Ui.LineUp(null,Ui.Row(session.Remaining.Margin(0,5,9,0),end),session.Heading));
            var bars=new System.Windows.Controls.Primitives.UniformGrid { Rows=1,Columns=plan.Count };
            session.Lines=new Border[plan.Count];
            for(int i=0;i<plan.Count;i++) {
                var bar=new Border { Height=4,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,0,4,0) };
                bars.Children.Add(session.Lines[i]=bar);
            }
            stack.Children.Add(bars.Margin(0,8,0,10));
            stack.Children.Add(session.Step=Ui.Wrap("",16,Ui.Ink));
            session.Hint=Ui.Wrap("",12,Ui.Soft);
            stack.Children.Add(session.Hint.Margin(0,5,0,10));
            session.Back=Ui.Btn(L("上一步","Back"),()=>MoveTrail(session,"back"),Ui.Line,Ui.Ink,30,14);
            session.Next=Ui.Btn(L("下一步","Next"),()=>MoveTrail(session,"next"),"#48467C",Ui.Ink,30,14);
            stack.Children.Add(Ui.Row(session.Back,session.Next.Margin(8,0,0,0)));
            var card=session.Card=Ui.Box(stack,Ui.Panel,12,"#385653");
            card.Padding=new Thickness(13,9,13,12);
            feed.Children.Add(card.Margin(0,4,0,3));
            trail=session;
            session.Expiry.Tick+=delegate {
                if(trail!=session)return;
                if(session.Left<=0) {RetireTrail(session,false);return;}
                session.Remaining.Text=((session.Left+999)/1000)+" s";
            };
            session.Expiry.Start();
            try {
                ShowLayer(layer);
                UpdateTrailCard(session);
                Bottom();
                ObserveTrail(session,target);
            } catch {
                RetireTrail(session,true);session.Life.Dispose();throw;
            }
        }
        void UpdateTrailCard(TrailSession session)
        {
            var plan=session.Plan;
            session.Heading.Text=L("分步指引","Walkthrough")+"   "+(plan.Index+1)+" / "+plan.Count;
            for(int i=0;i<plan.Count;i++)session.Lines[i].Background=Ui.B(i==plan.Index?Ui.Mint:i<plan.Index?"#7772BF":Ui.Line);
            session.Step.Text=Short(session.Captions[plan.Index],160);
            session.Hint.Text=plan.ChecksValue ?
                (plan.Matched?L("内容已匹配。请核对窗口。","Value matched. Check the window."):
                L("请自己操作，内容匹配后会指向下一项。","Make the change yourself. A match advances the guide.")):
                plan.HasGoals?L("请自行核对并操作，指引不会点击。","Review and act yourself. The guide won’t click."):
                L("在窗口中选择一项，或说「下一步」。仅标注，不操作。","Select a marked control or say “Next”. The guide won’t act.");
            session.Back.IsEnabled=plan.Index>0;
            session.Next.Content=plan.Index+1==plan.Count?L("完成指引","Finish guide"):L("下一步","Next");
        }
        void MoveTrail(TrailSession session,string control)
        {
            if(session==null || trail!=session || quitting || job!=null)return;
            if(control=="end") { RetireTrail(session,false);return; }
            if(CurrentTrail()!=session || PendingSpeech || input.Text.Length>0)return;
            var plan=session.Plan;
            int index;
            if(control=="next") {
                if(plan.Index+1==plan.Count) { RetireTrail(session,false);return; }
                index=plan.Index+1;
            } else if(control=="back")index=plan.Index-1;
            else if(control=="first")index=0;
            else if(int.TryParse(control,out index))index--;
            else return;
            if(index<0 || index>=plan.Count) {
                status.Text=L("没有这一步，请查看编号。","Check the numbers in this guide.");return;
            }
            plan.Seek(index);
            // Render only after a fresh validation of all destinations.
            session.Next.IsEnabled=session.Back.IsEnabled=false;
            status.Text=L("正在核对标注…","Checking the marks…");
        }
        bool TrailWindowMoved(TrailSession session,Target window)
        {
            int l,t,w,h;
            return !quitting && session==trail && target==window && session.Left>0 &&
                Desktop.Bounds(window,out l,out t,out w,out h) && session.Plan.Current.Moved(window,l,t,w,h);
        }
        void SuspendTrail(TrailSession session)
        {
            CloseLayer();
            session.Plan.Recheck();
            session.Next.IsEnabled=session.Back.IsEnabled=false;
            session.Hint.Text=L("正在重新定位标注…","Locating the marks again…");
        }
        async void ObserveTrail(TrailSession session,Target window)
        {
            var token=session.Life.Token;
            int moving=0;
            try {
                while(session==trail && !token.IsCancellationRequested) {
                    await Task.Delay(270,token);
                    if(target!=window || quitting || session!=trail)return;
                    int revision=session.Plan.Revision;
                    Shot shot;
                    try { shot=await Snapshot(window,false,token); }
                    catch(InvalidOperationException) {
                        // Guard rejects a walk straddling a move. Only retry
                        // observation when the same HWND actually moved.
                        if(!TrailWindowMoved(session,window) || moving++>=2)throw;
                        SuspendTrail(session);
                        OnTrailCheck(null,"Window moved during read");
                        continue;
                    }
                    if(target!=window || session!=trail || token.IsCancellationRequested)return;
                    var plan=session.Plan;
                    var members=plan.Resolve(shot);
                    bool reflow=false;
                    if(members==null || !await Task.Run(()=>Desktop.TrailVisible(shot,members.Select(n=>n.Id).ToArray(),token,
                        ()=>reflow=true),token)) {
                        if(token.IsCancellationRequested || session!=trail)return;
                        if(members!=null && (reflow || TrailWindowMoved(session,window)) && moving++<2) {
                            SuspendTrail(session);
                            OnTrailCheck(shot,"Reflow");
                            continue;
                        }
                        OnTrailCheck(shot,members==null?"Identity":"Visibility");
                        RetireTrail(session,true);return;
                    }
                    moving=0;
                    if(session!=trail || target!=window || token.IsCancellationRequested)return;
                    if(session.Left<=0) { RetireTrail(session,false);return; }
                    // A navigation request can arrive during the UIA walk.
                    // Baseline the chosen step after that request, never before.
                    if(plan.Revision!=revision)continue;
                    bool changed=plan.Place(shot,members);
                    if(changed)plan.Recheck();
                    bool prior=plan.Matched;
                    bool active=CurrentTrail()==session;
                    plan.Observe(members,Desktop.TrailFocus(shot),active && input.Text.Length==0 && !PendingSpeech && !picker);
                    session.Surface=Desktop.SpeechView.SurfaceStamp(shot);
                    if(overlay==null || !overlay.IsTrail || !overlay.InPlace) {
                        ShowLayer(Overlay.Trail(shot,members,plan.Index,session.Left));
                        changed=true;
                    } else if(changed || overlay.TrailIndex!=plan.Index) {
                        overlay.PlaceTrail(shot,members,plan.Index);
                        changed=true;
                    }
                    if(changed || prior!=plan.Matched || !session.Next.IsEnabled) {
                        UpdateTrailCard(session);session.Next.IsEnabled=true;
                        Refresh();
                    }
                    shot=null;members=null;
                }
            } catch(OperationCanceledException) {
            } catch(Exception error) {
                OnTrailCheck(null,error.GetType().Name);
                RetireTrail(session,true);
            } finally {
                RetireTrail(session,false);session.Life.Dispose();
            }
        }
    }
}
