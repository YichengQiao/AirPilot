using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class VoiceToggleSession
        {
            internal readonly Shot Scene;
            internal readonly Node Field;
            internal readonly bool DesiredOn;
            internal readonly ToggleIntent Intent;
            internal TextBlock State,Words;
            internal bool Started,Released,Final,Confirmed,Verified;
            internal TaskCompletionSource<bool> Signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal VoiceToggleSession(Shot scene,Node field)
            {
                Scene=scene;Field=field;
                DesiredOn=field.Value=="Off";
                Intent=new ToggleIntent(DesiredOn);
            }
        }

        VoiceToggleSession toggling;
        partial void OnToggleReviewStart(CancellationToken stop,bool background);
        partial void OnToggleReviewStage(string stage);
        partial void OnToggleReviewRejected(Shot scene,string name,bool selected);
        partial void OnToggleHeard(int phrase,string text,bool final,int voiced);
        partial void BeforeToggleClaim();
        partial void OnToggleSent();
        partial void OnToggleVerified();
        partial void OnToggleVisual(UIElement visual,bool checking);
        partial void OnCheckboxOutcome(bool desired,bool changed);

        void ToggleHearing(int phrase)
        {
            var s=toggling;
            if(s==null)return;
            if(phrase!=1 || s.Started || !takeover.Armed) { s.Intent.End();CancelTask();return; }
            s.Started=true;
            s.State.Text=L("正在听开关口令","Listening for the checkbox command");
        }

        // Called synchronously by the recognizer. Never touch the UI or
        // signal a native write from here. A later result can invalidate a
        // proposed click even while the dispatcher or provider is stalled.
        void ObserveToggle(VoiceToggleSession s,int phrase,string text,bool final,int voiced)
        {
            s.Intent.Hear(phrase,text,s.Field.Name,final,voiced);
            OnToggleHeard(phrase,text,final,voiced);
        }

        // Only the dispatcher can wake the consumer. It sees the latest
        // intent, never a delayed copy of an earlier approval.
        void ShowToggleWords(int phrase,string text,bool final)
        {
            var s=toggling;
            if(s==null || !recording || s.Final)return;
            if(!s.Started || phrase!=1 || !takeover.Armed) { s.Intent.End();CancelTask();return; }
            string word=ToggleSpeech.Control(text,s.Field.Name,!final);
            s.Words.Text=Short(text,125);
            if(word=="stop" || (!final && s.Intent.Ended && !s.Intent.Claimed)) {
                s.Intent.End();
                Stop();return;
            }
            if(final) {
                s.Final=true;
                s.Confirmed=word==(s.DesiredOn?"on":"off");
                CloseLiveAudio();
                Refresh();
            }
            s.Signal.TrySetResult(true);
        }

        static string ToggleLabel(Node field)
        {
            return field.Name+(field.Value=="Off"?L(" · 未勾选"," · Unchecked"):L(" · 已勾选"," · Checked"));
        }

        static string CheckboxAction(Node field,bool desired)
        {
            string action=desired?L("勾选","Check"):L("取消勾选","Uncheck");
            return action+L("「"+field.Name+"」"," “"+field.Name+"”");
        }

        static Node NamedCheckbox(Shot scene,string name)
        {
            var matches=scene.Nodes.Where(n=>n.Role=="checkbox" &&
                string.Equals(n.Name,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length==1 && ToggleSpeech.Label(matches[0].Name) &&
                Desktop.ToggleCandidate(scene,matches[0])?matches[0]:null;
        }

        async Task VoiceToggle(Target chosen,string name,int id,string actionMode,Shot prior,
            Desktop.SpeechView onset,CancellationTokenSource source,bool? desired,int phrase,SpokenPreview reviewBox)
        {
            var stop=source.Token;
            int sound=voice.OnsetVersion;
            OnToggleReviewStart(stop,actionMode=="background");
            if((id==0 && name==null) || actionMode=="drive" || (calc!=null && calc.Owns(chosen))) {
                if(desired.HasValue) {
                    Notice(L("未操作。请在普通窗口的后台模式下单独说「勾选」或「取消勾选」，再加上复选框名称。",
                        "No change. In Background, say Check or Uncheck followed by one checkbox name."),true);
                    return;
                }
                Notice(L("请选择普通窗口，在后台输入「语音开关」和复选框名称。",
                    "Choose a regular window in Background and enter “Voice toggle” followed by the checkbox name."),true);
                return;
            }
            OnToggleReviewStage("snapshot");
            var scene=await Snapshot(chosen,false,stop);
            OnToggleReviewStage("selection");
            stop.ThrowIfCancellationRequested();
            var fields=scene.Nodes.Where(n=>n.Role=="checkbox" && Desktop.ToggleCandidate(scene,n) &&
                ToggleSpeech.Label(n.Name));
            Node field=null;
            if(reviewBox!=null) {
                // A state-specific preview can never turn into an open-ended
                // voice-toggle session, or invert a state changed elsewhere.
                var match=reviewBox.Anchor.Resolve(scene);
                if(desired.HasValue && match!=null && match.Id==id && reviewBox.Anchor.SamePlacement(scene,match) &&
                    reviewBox.Anchor.Unchanged(scene,match) && sound==reviewBox.Sound && voice.CommandSession(phrase))
                    field=fields.SingleOrDefault(n=>n==match);
            } else if(id>0) {
                if(prior!=null && Rules.StillBound(prior,scene,new Step {Op="toggle",Id=id}))
                    field=fields.SingleOrDefault(n=>n.Id==id);
            } else if(name.Length==0 && fields.Any()) {
                field=await TransferChoice(L("选择一个复选框","Choose one checkbox"),fields.ToList(),
                    ToggleLabel,n=>"Voice toggle "+n.Id,stop);
                if(field==null)return;
            } else field=NamedCheckbox(scene,name);
            bool changed;
            if(field==null || (onset!=null && (!onset.SameWindow(scene) || !onset.Known(field,out changed) || changed))) {
                OnToggleReviewRejected(scene,name,field!=null);
                Notice(L("未找到可核实的复选框。请确认名称唯一、状态明确且整个复选框可见。",
                    "Choose a fully visible checkbox with a unique name and a clear checked or unchecked state."),true);
                return;
            }

            OnToggleReviewStage("placement");
            MakeRoom(scene,field);
            OnToggleReviewStage("preflight");
            await LiveInputWork(token=>{Desktop.CheckToggle(scene,field,token);return true;},stop);
            if(desired.HasValue) {
                OnToggleReviewStage("state-command");
                await SetCheckbox(chosen,scene,field,desired.Value,actionMode,source,sound,phrase);
                return;
            }
            OnToggleReviewStage("outline");
            var s=new VoiceToggleSession(scene,field);
            string label=CheckboxAction(field,s.DesiredOn);
            ShowLayer(Overlay.Follow(scene,field,label,actionMode=="background"?90000:60000));
            if(actionMode!="background") {
                OnToggleReviewStage("preview");
                int sequence=dispatchSequence;
                Notice(L("只标出目标。切换到后台核对后才能用语音"+label+"。",
                    "Outlined the checkbox. Review in Background to allow a voice action."));
                var review=Ui.Btn(L("切换到后台并核对","Review in Background"),delegate {
                    if(job!=null || target!=chosen || sequence!=dispatchSequence || input.Text.Length!=0 ||
                        overlay==null || !overlay.InPlace || !overlay.Painted)return;
                    SelectMode("background");
                    Dispatch(L("语音开关","Voice toggle"),scene,toggleId:field.Id);
                },Ui.Panel,Ui.Violet,34,12);
                review.HorizontalAlignment=HorizontalAlignment.Left;
                feed.Children.Add(review.Margin(0,8,0,0));Bottom();return;
            }
            try {
                OnToggleReviewStage("route");
                var route=new VoiceRoute(prefs,true);
                string recognizer=route.ReviewedRecognizer();
                if(recognizer==null) {
                    OnToggleReviewStage("recognizer-unavailable");
                    Notice(L("请使用本机语音启动器或已安装的 Windows 识别器。",
                        "Use the local speech launcher or an installed Windows recognizer."),true);return;
                }
                OnToggleReviewStage("card");
                var origin=scene.Nodes.Where(n=>n.Role=="document").Select(n=>Desktop.DriveOrigin(n.Value))
                    .FirstOrDefault(v=>v!=null);
                string question=L("允许用麦克风"+label+"一次？",label+" once by voice?");
                string hint=L("只听一句，最长 20 秒。可在说完前点击。移动鼠标或按键停止，已发出的点击无法撤回。",
                    "One phrase, up to 20 seconds. May click before you finish. Move or type to stop. A sent click cannot be undone.");
                string yes=s.DesiredOn?L("允许语音勾选","Allow voice check"):L("允许语音取消勾选","Allow voice uncheck");
                var wait=new CheckBox { Name="WaitForToggleFinal", IsChecked=false, Foreground=Ui.B(Ui.Ink),
                    Content=Ui.Wrap(L("等整句听清后再点击","Wait for the full phrase before clicking"),13,Ui.Ink),
                    Margin=new Thickness(0,0,0,9) };
                OnToggleReviewStage("approval");
                if(!await Ask(question,hint+"\n"+WindowId(chosen,origin)+"\n"+recognizer,yes,stop,
                    liveInput:true,reviewOption:wait)) {
                    Notice(L("已取消，未操作复选框。","Canceled. The checkbox was left alone."));return;
                }
                if(wait.IsChecked!=false)s.Intent.RequireFinal();
                CheckLiveTarget(chosen,stop);
                CloseLiveAudio();
                var binding=await LiveInputWork(token=>Desktop.CheckToggle(scene,field,token),stop);
                CheckLiveTarget(chosen,stop);
                await ListenForToggle(chosen,s,route,source,label,binding);
            } finally {
                s.Intent.End();
                takeover.Disarm();
                Unmark();
            }
        }

        // A finished command names the desired state. Keep the existing
        // audio session and give each actual change a separate review.
        async Task SetCheckbox(Target chosen,Shot scene,Node field,bool desired,string actionMode,
            CancellationTokenSource source,int sound,int phrase)
        {
            var stop=source.Token;
            Func<bool> current=()=>voice.OnsetVersion==sound && (phrase==0 || voice.CommandSession(phrase));
            stop.ThrowIfCancellationRequested();
            if(!current() || target!=chosen || input.Text.Length!=0 || quitting)throw new OperationCanceledException(stop);
            if(field.Value==(desired?"On":"Off")) {
                Notice(field.Name+(desired?L(" · 已勾选，无需操作。"," · Already checked. No change needed."):
                    L(" · 未勾选，无需操作。"," · Already unchecked. No change needed.")));
                OnCheckboxOutcome(desired,false);
                return;
            }
            string label=CheckboxAction(field,desired);
            string change=desired?L("未勾选 → 已勾选","Unchecked → Checked"):L("已勾选 → 未勾选","Checked → Unchecked");
            ShowLayer(Overlay.Follow(scene,field,label,actionMode=="background"?90000:60000));
            if(actionMode!="background") {
                Notice(label+" · "+change+L("。只标注，未点击。"," · Outlined only. No click sent."));
                if(actionMode=="preview" && mode=="preview" && phrase>0)
                    OfferSpokenPreview(scene,field,phrase,desired:desired);
                return;
            }
            bool claimed=false,verified=false;
            try {
                string origin=scene.Nodes.Where(n=>n.Role=="document").Select(n=>Desktop.DriveOrigin(n.Value))
                    .FirstOrDefault(v=>v!=null);
                string details=change+"\n"+WindowId(scene.Target,origin)+"\n"+WindowTitle(scene.Target);
                if(!await Ask(label,details,L("确认执行","Run once"),stop,liveInput:true)) {
                    Notice(L("未点击复选框。","No checkbox click was sent."));return;
                }
                CheckLiveTarget(chosen,stop);
                if(!current())throw new OperationCanceledException(stop);
                var result=await LiveInputWork(token=>{
                    var binding=Desktop.CheckToggle(scene,field,token);
                    return Desktop.LiveToggle(binding,token,()=>{
                        if(!current() || !takeover.Owns(source) || token.IsCancellationRequested)return false;
                        claimed=true;
                        return true;
                    });
                },stop);
                CheckLiveTarget(chosen,stop);
                if(result==null)throw new OperationCanceledException(stop);
                if(!result.Verified)return;
                verified=true;
                Notice(L("已核实"+label+"。","Verified · "+label+"."));
                OnCheckboxOutcome(desired,true);
            } finally {
                takeover.Disarm();
                Unmark();
                if(claimed && !verified)Notice(L("未能核实结果，请检查复选框。不会重试。",
                    "Could not verify the result. Check the box state. No retry will be sent."),true);
            }
        }

        void ShowToggleDispatch(VoiceToggleSession s,CancellationTokenSource source)
        {
            if(quitting || job!=source || source.IsCancellationRequested || toggling!=s ||
                s.Verified || !s.Intent.Claimed || !takeover.Owns(source))return;
            s.State.Text=L("点击已发出 · 正在核实","Click sent · Verifying");
            OnToggleVisual(s.State,true);
        }

        async Task ListenForToggle(Target chosen,VoiceToggleSession s,VoiceRoute route,CancellationTokenSource source,
            string label,Desktop.ToggleBinding binding)
        {
            var stop=source.Token;
            var group=new StackPanel();
            s.State=Ui.Txt(L("可以说话了","Ready to listen"),15,Ui.Mint,true);
            string example=route.CheckboxPrompt(s.DesiredOn);
            s.Words=Ui.Wrap(L("请说「"+example+"」","Say “"+example+"”"),14,Ui.Ink);
            group.Children.Add(Ui.LineUp(null,Ui.Btn(L("停止","Stop"),Stop,Ui.Line,Ui.Ink,29,10),s.State));
            group.Children.Add(Ui.Wrap(label,13,Ui.Violet).Margin(0,5,0,5));
            group.Children.Add(s.Words);
            string timing=s.Intent.FinalOnly?L("听完整句后点击一次","Click once after the full phrase"):L("仅一次","Once only");
            group.Children.Add(Ui.Wrap(timing+L(" · 移动鼠标或按键停止"," · Move or type to stop"),12,Ui.Soft).Margin(0,6,0,0));
            var card=Ui.Box(group,Ui.Panel,12,"#385653");
            card.Padding=new Thickness(13,9,13,12);
            feed.Children.Add(card.Margin(0,5,0,2));
            toggling=s;
            try {
                source.CancelAfter(20000);
                StartVoice(true,null,route);
                Bottom();
                var canceled=Task.Delay(Timeout.Infinite,stop);
                while(true) {
                    await Task.WhenAny(canceled,s.Signal.Task);
                    CheckLiveTarget(chosen,stop);
                    s.Signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int delay=s.Intent.PreparationDelay;
                    if(!s.Verified && delay>=0) {
                        // Space speculative reads, but never hold a ready
                        // command or restart this timer for repeated audio.
                        if(delay>0) {
                            var pause=Task.Delay(delay,stop);
                            while(!pause.IsCompleted && s.Intent.PreparationDelay>0) {
                                if(await Task.WhenAny(pause,s.Signal.Task)==pause)break;
                                s.Signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                            }
                            CheckLiveTarget(chosen,stop);
                        }
                        if(!s.Intent.BeginInspection()) {
                            if(s.Final || s.Intent.Ended)break;
                            continue;
                        }
                        s.State.Text=L("正在核对复选框","Checking checkbox");
                        var changed=await LiveInputWork(token=>Desktop.LiveToggle(binding,token,()=>{
                            if(!s.Intent.Ready)return false;
                            BeforeToggleClaim();
                            if(!takeover.Owns(source) || token.IsCancellationRequested || !s.Intent.Claim())return false;
                            OnToggleSent();
                            return true;
                        },()=>Dispatcher.BeginInvoke(new Action(()=>ShowToggleDispatch(s,source)))),stop);
                        CheckLiveTarget(chosen,stop);
                        // Only an unclaimed, superseded vote can return null.
                        // Keep this phrase open for fresh evidence. An unknown
                        // provider result always ends the session without retry.
                        if(changed==null) {
                            if(s.Intent.Ended || (s.Final && !s.Intent.Ready))break;
                            s.State.Text=s.Released?L("正在核对整句","Checking the full phrase"):
                                L("正在听开关口令","Listening for the checkbox command");
                            continue;
                        }
                        if(!changed.Verified)return;
                        s.Verified=true;
                        OnToggleVerified();
                        s.State.Text=L("已核实 · 正在听完这句","Verified · Finishing this phrase");
                        OnToggleVisual(s.State,false);
                    }
                    if(s.Final || (s.Intent.Ended && !s.Intent.Claimed))break;
                }
            } finally {
                s.Intent.End();
                CloseLiveAudio();
                toggling=null;
                feed.Children.Remove(card);
                if(!quitting) {
                    if(s.Verified) {
                        Notice(L("已核实"+label+"。","Verified · "+label+"."));
                        OnToggleVisual(feed.Children[feed.Children.Count-1],false);
                        if(!s.Final || !s.Confirmed)Notice(L("整句未确认这次操作，请检查结果。不会再次点击。",
                            "The full phrase did not confirm the action. Check the result. No further click will be sent."),true);
                    } else if(s.Intent.Claimed)Notice(L("未能核实结果，请检查复选框。不会重试。",
                        "Unable to verify the result. Check the checkbox. No retry will be sent."),true);
                    else Notice(L("未点击复选框。","No checkbox click was sent."));
                }
            }
        }
    }
}
