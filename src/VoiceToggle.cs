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
        partial void OnToggleHeard(int phrase,string text,bool final,int voiced);
        partial void BeforeToggleClaim();
        partial void OnToggleSent();
        partial void OnToggleVerified();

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

        async Task VoiceToggle(Target chosen,string name,int id,string actionMode,Shot prior,
            Desktop.SpeechView onset,CancellationTokenSource source)
        {
            var stop=source.Token;
            if((id==0 && name==null) || actionMode=="drive" || (calc!=null && calc.Owns(chosen))) {
                Notice(L("请选择普通窗口，在后台输入「语音开关」和复选框名称。",
                    "Choose a regular window in Background and enter “Voice toggle” followed by the checkbox name."),true);
                return;
            }
            var scene=await Snapshot(chosen,false,stop);
            stop.ThrowIfCancellationRequested();
            var fields=scene.Nodes.Where(n=>n.Role=="checkbox" && Desktop.ToggleCandidate(scene,n) &&
                ToggleSpeech.Label(n.Name)).ToList();
            Node field=null;
            if(id>0) {
                if(prior!=null && Rules.StillBound(prior,scene,new Step {Op="toggle",Id=id}))
                    field=fields.SingleOrDefault(n=>n.Id==id);
            } else if(name.Length==0 && fields.Count!=0) {
                field=await TransferChoice(L("选择一个复选框","Choose one checkbox"),fields,
                    ToggleLabel,n=>"Voice toggle "+n.Id,stop);
                if(field==null)return;
            } else field=fields.SingleOrDefault(n=>string.Equals(n.Name,name,StringComparison.OrdinalIgnoreCase));
            bool changed;
            if(field==null || (onset!=null && (!onset.SameWindow(scene) || !onset.Known(field,out changed) || changed))) {
                Notice(L("未找到可核实的复选框。请确认名称唯一、状态明确且整个复选框可见。",
                    "Choose a fully visible checkbox with a unique name and a clear checked or unchecked state."),true);
                return;
            }

            MakeRoom(scene,field);
            await LiveInputWork(token=>{Desktop.CheckToggle(scene,field,token);return true;},stop);
            var s=new VoiceToggleSession(scene,field);
            string action=s.DesiredOn?L("勾选","Check"):L("取消勾选","Uncheck");
            string label=action+L("「"+field.Name+"」"," “"+field.Name+"”");
            ShowLayer(Overlay.Follow(scene,field,label,actionMode=="background"?90000:60000));
            if(actionMode!="background") {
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
                var route=new VoiceRoute(prefs,true);
                string recognizer=route.ReviewedRecognizer();
                if(recognizer==null) {
                    Notice(L("请使用本机语音启动器或已安装的 Windows 识别器。",
                        "Use the local speech launcher or an installed Windows recognizer."),true);return;
                }
                var origin=scene.Nodes.Where(n=>n.Role=="document").Select(n=>Desktop.DriveOrigin(n.Value))
                    .FirstOrDefault(v=>v!=null);
                string question=L("允许用麦克风"+label+"一次？",label+" once by voice?");
                string hint=L("只听一句，最长 20 秒。可在说完前点击。移动鼠标或按键停止，已发出的点击无法撤回。",
                    "One phrase, up to 20 seconds. May click before you finish. Move or type to stop. A sent click cannot be undone.");
                string yes=s.DesiredOn?L("允许语音勾选","Allow voice check"):L("允许语音取消勾选","Allow voice uncheck");
                var wait=new CheckBox { Name="WaitForToggleFinal", IsChecked=false, Foreground=Ui.B(Ui.Ink),
                    Content=Ui.Wrap(L("等整句听清后再点击","Wait for the full phrase before clicking"),13,Ui.Ink),
                    Margin=new Thickness(0,0,0,9) };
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
                int inspected=0;
                while(true) {
                    await Task.WhenAny(canceled,s.Signal.Task);
                    CheckLiveTarget(chosen,stop);
                    s.Signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int proposal=s.Intent.Proposal;
                    if(!s.Verified && proposal>inspected) {
                        // Space out speculative reads before entering UIA.
                        // Never wait on an already checked snapshot.
                        int delay=s.Intent.PreparationDelay;
                        if(delay>0) {
                            await Task.Delay(delay,stop);
                            CheckLiveTarget(chosen,stop);
                            proposal=s.Intent.Proposal;
                            if(proposal<=inspected) {
                                if(s.Final || s.Intent.Ended)break;
                                continue;
                            }
                        }
                        inspected=proposal;
                        s.State.Text=L("正在核对复选框","Checking checkbox");
                        var changed=await LiveInputWork(token=>Desktop.LiveToggle(binding,token,()=>{
                            if(!s.Intent.Ready)return false;
                            BeforeToggleClaim();
                            if(!takeover.Owns(source) || token.IsCancellationRequested || !s.Intent.Claim())return false;
                            OnToggleSent();
                            return true;
                        }),stop);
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
