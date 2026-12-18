using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // A guide can move. A review or a prior write cannot move with it.
        // All anchor updates and lifetime changes run on the dispatcher.
        const int GuideDuration=20000;
        const int GuidePaintBudget=2000;
        sealed class GuideSession
        {
            internal GuideAnchor Anchor;
            internal FieldHint Promoted;
            internal Target Window;
            internal Overlay Layer;
            internal readonly Stopwatch Age=Stopwatch.StartNew();
            internal readonly CancellationTokenSource Life=new CancellationTokenSource();
            internal readonly DispatcherTimer Expiry=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(GuideDuration) };
            internal readonly DispatcherTimer PaintCheck=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(40) };
            internal long WaitingSince;
            internal bool Stale;
            internal string Caption,Instructions;
            internal Border Card;
            internal TextBlock Title,Hint;
            internal Button Review;
            internal Action RevokeReview;
            internal int Remaining { get { return GuideDuration-(int)Age.ElapsedMilliseconds; } }
        }
        internal sealed class GuidedRequest
        {
            internal GuideAnchor Anchor;
            internal Step Intent;
            internal string OriginalValue;
            internal FieldHint Hint;
            internal bool RevisingPreview;
        }
        GuideSession tracking;
        partial void GuideObservation(Shot sample,string reason);
        partial void SuppressGuidePaint(ref bool suppressed);

        GuideSession CurrentGuide(bool allowPromotedHint=false)
        {
            var guide=tracking;
            if(guide==null || quitting || guide.Window!=target || guide.Life.IsCancellationRequested ||
                (guide.PaintCheck.IsEnabled && guide.Age.ElapsedMilliseconds-guide.WaitingSince>=GuidePaintBudget) ||
                guide.Remaining<=0 || overlay==null || guide.Layer!=overlay || !overlay.Following ||
                !overlay.Painted || !overlay.InPlace)return null;
            bool suppressed=false;
            SuppressGuidePaint(ref suppressed);
            if(suppressed)return null;
            // Only AdjacentHint may inspect the old, already drawn outline
            // during promotion. It separately checks the earlier speech onset.
            if(overlay.FollowingPaintedAt==0)
                return allowPromotedHint && guide.Promoted!=null && overlay.HintPaintedAt>0 ? guide:null;
            if(guide.PaintCheck.IsEnabled) {
                guide.PaintCheck.Stop();
                ShowGuideStatus(guide);
            }
            return guide;
        }

        void ShowGuideStatus(GuideSession guide)
        {
            bool waiting=guide.PaintCheck.IsEnabled;
            guide.Title.Text=waiting?L("正在对齐标注…","Aligning the marker…"):
                guide.Stale?L("内容需重新核对","Check the value"):guide.Caption;
            guide.Hint.Text=waiting?L("标注显示后再继续。","Wait for the marker before continuing."):
                guide.Stale?L("请重新高亮控件，再继续操作。","Highlight the control again before continuing."):guide.Instructions;
            if(guide.Review!=null)guide.Review.IsEnabled=!waiting && !guide.Stale;
        }

        // Independent of the UIA walk, which may still be waiting for Edge.
        // Repeated samples and replacement layers share one alignment budget.
        void CheckGuidePaint(GuideSession guide)
        {
            if(guide!=tracking || quitting || target!=guide.Window || guide.Life.IsCancellationRequested ||
                guide.Remaining<=0 || CurrentGuide()==guide)return;
            if(!guide.PaintCheck.IsEnabled) {
                guide.WaitingSince=guide.Age.ElapsedMilliseconds;
                guide.PaintCheck.Start();
                ShowGuideStatus(guide);
            } else if(guide.Age.ElapsedMilliseconds-guide.WaitingSince>=GuidePaintBudget) {
                GuideObservation(null,"Paint timeout");
                RetireGuide(guide,false);
                Notice(L("标注未能与窗口对齐，已停止跟随。请等窗口停止移动或缩放后重新高亮。",
                    "The marker could not align with the window. Wait for moving or scaling to finish, then highlight again."),true);
            }
        }

        void EndGuide()
        {
            var guide=tracking;
            if(guide==null)return;
            tracking=null;
            if(guide.RevokeReview!=null)guide.RevokeReview();
            guide.Expiry.Stop();
            guide.PaintCheck.Stop();
            guide.Layer=null;
            guide.Life.Cancel();
            guide.Card.IsEnabled=false;
            feed.Children.Remove(guide.Card);
        }

        void RetireGuide(GuideSession guide,bool changed)
        {
            if(tracking!=guide)return;
            Unmark();
            if(!quitting) {
                Refresh();
                if(changed)Notice(L("目标被遮挡或已变化，已停止跟随。请重新指定。",
                    "The target changed or is covered. Highlight it again."),true);
            }
        }

        void PaintGuide(GuideSession guide,Shot shot,Node n)
        {
            if(guide!=tracking || guide.Window!=target || guide.Remaining<=0)return;
            if(overlay==null || !overlay.Following || !overlay.InPlace || !guide.Anchor.SamePlacement(shot,n)) {
                guide.Promoted=null;
                guide.Anchor.Placed(shot,n);
                ShowLayer(Overlay.Follow(shot,n,Short(n.Name,60),guide.Remaining));
            }
            if(overlay!=null && guide.Layer!=overlay) {
                var layer=guide.Layer=overlay;
                layer.Closed+=delegate { if(guide.Layer==layer)CheckGuidePaint(guide); };
                layer.DpiChanged+=delegate { if(guide.Layer==layer)CheckGuidePaint(guide); };
            }
            CheckGuidePaint(guide);
        }

        void InvalidateGuide(GuideSession guide)
        {
            guide.Anchor.InvalidateReplies();
            guide.Stale=true;
            ShowGuideStatus(guide);
        }

        async void ObserveGuide(GuideSession guide,Target window)
        {
            var token=guide.Life.Token;
            int moving=0;
            try {
                while(tracking==guide && guide.Remaining>0) {
                    await Task.Delay(290,token);
                    if(quitting || target!=window || tracking!=guide)return;
                    if(guide.Age.ElapsedMilliseconds>2600)guide.Promoted=null;
                    Shot sample=null;
                    try { sample=await Snapshot(window,false,token); }
                    catch(InvalidOperationException) {
                        // A drag can span both ends of a UIA walk. Do not
                        // display or accept a reply until a complete new walk.
                        if(tracking!=guide || token.IsCancellationRequested)return;
                        if(overlay!=null && overlay.InPlace)throw;
                        CloseLayer();
                    }
                    if(sample==null) {
                        await Task.Delay(150,token);
                        sample=await Snapshot(window,false,token);
                    }
                    if(tracking!=guide || token.IsCancellationRequested || target!=window)return;
                    var n=guide.Anchor.Resolve(sample);
                    if(guide.Anchor.ListStamp!=null) {
                        if(n==null || !guide.Anchor.SamePlacement(sample,n) ||
                            !await Task.Run(()=>Desktop.ListFieldBound(sample,n,guide.Anchor.ListStamp,token),token)) {
                            if(tracking==guide && !token.IsCancellationRequested)InvalidateListReply(guide.Anchor);
                            return;
                        }
                    } else if(n==null || !await Task.Run(()=>Desktop.GuideVisible(sample,n.Id,token),token)) {
                        if(tracking!=guide || token.IsCancellationRequested)return;
                        GuideObservation(sample,n==null?"Identity":"Visibility");
                        // The compositor and the control tree can resize on
                        // different frames. Drop the pointer immediately. Only
                        // a fresh, complete frame with the same identity can
                        // restore it. No action or reply is possible meanwhile.
                        if(n!=null && moving++<2) {
                            CloseLayer();
                            if(!Desktop.CompleteControlTree(sample))InvalidateGuide(guide);
                            continue;
                        }
                        RetireGuide(guide,true);
                        return;
                    }
                    if(tracking!=guide || token.IsCancellationRequested || target!=window)return;
                    moving=0;
                    PaintGuide(guide,sample,n);
                    // A detected edit permanently disables value-based replies
                    // for this mark, even when the field is later restored.
                    if(!guide.Anchor.Unchanged(sample,n))InvalidateGuide(guide);
                    sample=null; n=null;
                }
            } catch(OperationCanceledException) {
            } catch(Exception e) {
                GuideObservation(null,e.GetType().Name);
                RetireGuide(guide,true);
            } finally {
                RetireGuide(guide,false);
                guide.Life.Dispose();
            }
        }

        GuideSession BeginGuide(Shot scene,Node node,GuideAnchor anchor,FieldHint handoff=null)
        {
            var guide=new GuideSession { Anchor=anchor,Window=target };
            if(handoff!=null && handoff==fieldHint && ConfirmedLayer(handoff)) {
                guide.Promoted=handoff;
                overlay.FollowField(Short(node.Name,60),GuideDuration);
                fieldHint=null;
            } else Unmark();
            var stack=new StackPanel();
            var title=guide.Title=Ui.Txt(L("正在跟随 · ","Following · ")+Short(node.Name,30),13,Ui.Mint,true);
            var end=Ui.Btn(L("结束跟随","Stop following"),()=>RetireGuide(guide,false),Ui.Line,Ui.Ink,28,10);
            stack.Children.Add(Ui.LineUp(null,end,title));
            string hint=node.Role=="button"?L("可以说或输入「点击它」","Say or type “Click it”"):
                node.Role=="checkbox"?L("可以说或输入「切换它」","Say or type “Toggle it”"):
                node.Editable?L("可以说或输入「在这里填入周五」","Say or type “Type Friday here”"):
                L("可以说或输入「这里的内容是什么」","Say or type “What is in it?”");
            stack.Children.Add(guide.Hint=Ui.Wrap(hint+L("。仅观察此窗口，20 秒后结束。"," · This window only, for 20 seconds."),
                12,Ui.Soft).Margin(0,4,0,0));
            guide.Caption=guide.Title.Text;
            guide.Instructions=guide.Hint.Text;
            guide.Card=Ui.Box(stack,Ui.Panel,11,"#385653");
            guide.Card.Padding=new Thickness(12,8,12,10);
            feed.Children.Add(guide.Card.Margin(0,5,0,2));
            tracking=guide;
            guide.PaintCheck.Tick+=delegate { CheckGuidePaint(guide); };
            guide.Expiry.Tick+=delegate { RetireGuide(guide,false); };
            guide.Expiry.Start();
            try { PaintGuide(guide,scene,node); }
            catch {
                RetireGuide(guide,false);
                guide.Life.Dispose();
                throw;
            }
            ObserveGuide(guide,target);
            Bottom();
            return guide;
        }

        static bool GuideStillValid(Shot scene,GuidedRequest follow,Step step,CancellationToken token)
        {
            var n=follow.Anchor.Resolve(scene);
            if(n==null || n.Id!=step.Id || !follow.Anchor.SamePlacement(scene,n) ||
                !follow.Anchor.Unchanged(scene,n))return false;
            var bound=GuideReply.Bind(follow.Intent,n);
            return bound!=null && bound.Op==step.Op && bound.Text==step.Text &&
                GuideFieldVisible(scene,n,follow.Anchor,token);
        }

        static bool GuideFieldVisible(Shot scene,Node field,GuideAnchor anchor,CancellationToken stop)
        {
            if(anchor.ListStamp==null)return Desktop.GuideVisible(scene,field.Id,stop);
            if(Desktop.ListFieldBound(scene,field,anchor.ListStamp,stop))return anchor.Unchanged(scene,field);
            anchor.InvalidateReplies();
            return false;
        }

        void OfferGuidedReview(GuideSession guide,GuidedRequest follow,string request)
        {
            var composer=input;
            int sequence=dispatchSequence,generation=voiceGeneration,sound=voice.OnsetVersion;
            var route=commandRoute;
            Func<bool> freshTurn=()=>tracking==guide && !quitting && !picker && composer==input &&
                composer.Text.Length==0 && !PendingSpeech && dispatchSequence==sequence &&
                voiceGeneration==generation && commandRoute==route && voice.OnsetVersion==sound;
            var next=guide.Review=Ui.Btn(L("切换到后台并核对","Review in Background"),()=>{
                if(tracking!=guide || guide.Review==null)return;
                // The audio thread can already have detected an onset while
                // the dispatcher is still showing the old review button.
                if(!freshTurn()) { guide.RevokeReview();return; }
                if(job!=null || CurrentGuide()!=guide || !guide.Review.IsEnabled)return;
                var fresh=new GuidedRequest { Anchor=guide.Anchor,Intent=follow.Intent };
                SelectMode("background");
                Dispatch(request,null,0,null,null,fresh);
            },"#48467C",Ui.Ink,34,13);
            // Retire just this proposed action. The visible read-only guide
            // can still answer a new, explicit question about its control.
            TextChangedEventHandler edited=delegate {
                if(composer.Text.Length!=0 && guide.RevokeReview!=null)guide.RevokeReview();
            };
            Action<int> heard=delegate { if(guide.RevokeReview!=null)guide.RevokeReview(); };
            guide.RevokeReview=()=>{
                composer.TextChanged-=edited;
                voice.PhraseStarted-=heard;
                guide.RevokeReview=null;
                guide.Review=null;
                next.IsEnabled=false;
                next.Visibility=Visibility.Collapsed;
                if(tracking!=guide)return;
                guide.Instructions=L("原操作已取消。请重新指定要做的操作。",
                    "Previous action canceled. Say or type a new request.");
                ShowGuideStatus(guide);
            };
            composer.TextChanged+=edited;
            voice.PhraseStarted+=heard;
            if(!freshTurn()) { guide.RevokeReview();return; }
            next.IsEnabled=!guide.PaintCheck.IsEnabled && !guide.Stale;
            ((StackPanel)guide.Card.Child).Children.Add(next.Margin(0,8,0,0));
            Bottom();
        }
    }
}
