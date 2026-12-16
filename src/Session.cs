using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Bridge bridge;
        int dispatchSequence;
        void ConfigureBridge()
        {
            if (demo) return;
            if (bridge!=null) { bridge.Dispose(); bridge=null; }
            if (!prefs.AllowBridge) return;
            try {
                bridge = new Bridge(delegate(string proposal) {
                    return Dispatcher.Invoke(new Func<bool>(() => {
                        if (quitting || !prefs.AllowBridge || job!=null || recording || decision!=null ||
                            OwnedWindows.Count>0 || !string.IsNullOrWhiteSpace(input.Text) ||
                            string.IsNullOrWhiteSpace(proposal) || proposal.Length>4000) return false;
                        Reveal(); Compact(false); SelectMode("preview");
                        suppressDraft=true;
                        try { Use(proposal); } finally { suppressDraft=false; }
                        Notice(L("本机 MCP 提案 · 请核对文字并手动发送。","Local MCP suggestion · review and send manually."),true);
                        return true;
                    }));
                });
            } catch(Exception e) { Notice(e.Message,true); }
        }
        void UI(Action action)
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(action);
        }
        void BindVoice()
        {
            voice.Partial += text => {
                int at=voiceGeneration;
                UI(()=> { if(recording && voiceGeneration==at) { input.Text=text; input.CaretIndex=text.Length; } });
            };
            voice.Error += text => {
                int at=voiceGeneration;
                UI(()=> { if(voiceGeneration==at){Compact(false);HidePicker(); Notice(text,true);} });
            };
            voice.Final += text => {
                int at=voiceGeneration;
                UI(()=> {
                    if(voiceGeneration!=at || quitting || string.IsNullOrWhiteSpace(text))return;
                    if(Local.StopWord(text)) { Stop();return; }
                    if (job!=null) CancelTask();
                    input.Text=text;
                    if (live) Dispatch(text);
                    else { status.Text=L("核对转写后按 Enter","Review transcript · Enter to run"); input.Focus(); }
                });
            };
            voice.Stopped += delegate {
                int at=voiceGeneration;
                UI(()=> { if (at==voiceGeneration) {
                    recording=heldMic=live=false; Refresh();
                    if(input.Text.Length>0) status.Text=L("核对转写后按 Enter","Review transcript · Enter to run");
                } });
            };
        }
        void VoiceOptions()
        {
            if(recording || job!=null) { Stop();return; }
            Popup(L("语音输入","Speak a command"));
            ExampleMenu("\uE720",L("持续聆听","Hands-free listening"),()=>StartVoice(true,null),L("直到停止","Until stopped"));
            ExampleMenu("\uE8E5",L("从 WAV 文件转写","Transcribe a WAV file"),()=>{
                var dialog=new OpenFileDialog {Filter="PCM audio (*.wav)|*.wav"};
                if(dialog.ShowDialog(this)==true) StartVoice(false,dialog.FileName);
            });
            ExampleMenu("\uE713",L("识别器和朗读设置","Speech settings"),Configure);
            pop.Children.Add(Ui.Wrap(L("按住麦克风或 Ctrl + Alt + V 说话，松开后核对文字。持续聆听会自动提交每句话。说“停止”或连按两次 Esc 结束。",
                "Hold the mic or Ctrl + Alt + V, then review the transcript. Hands-free mode submits each phrase until you say “stop” or press Esc twice."),13,Ui.Soft).Margin(3,7,3,0));
        }
        void StartVoice(bool continuous,string path)
        {
            CancelDraft();
            selectionGeneration++;
            HidePicker();
            if(continuous && target==null){ Notice(L("请先选择一个窗口。","Choose a window first."),true);return; }
            voiceGeneration++; voice.Cancel(); voiceGeneration++; voice.Silence();
            voice.Language=string.IsNullOrEmpty(prefs.Locale)?(Ui.Chinese?"zh-CN":"en-US"):prefs.Locale;
            voice.Endpoint=prefs.SpeechEndpoint; voice.Model=prefs.SpeechModel; voice.Key=prefs.SpeechKey;
            recording=true; live=continuous; input.Clear(); Refresh();
            if(path==null) voice.Start(continuous); else voice.LoadWave(path);
        }
        void HoldBegin()
        {
            if (OwnedWindows.Count>0) return;
            if(job!=null) CancelTask();
            Reveal();
            if(recording) {Stop();return;}
            heldMic=true; StartVoice(false,null);
        }
        void HoldEnd() { if(heldMic) {heldMic=false;voice.Finish();} }
        void CancelTask()
        {
            var c=job;
            if(c!=null) c.Cancel();
            if(decision!=null) decision.TrySetResult(false);
            Unmark();
        }
        void Stop()
        {
            CancelDraft();
            selectionGeneration++;
            if(inspection!=null) HidePicker();
            bool hadWork=recording||job!=null;
            voiceGeneration++; recording=heldMic=live=false;
            voice.Cancel(); voice.Silence(); CancelTask();
            if (hadWork) status.Text=L("正在停止…","Stopping…");
            Refresh();
        }
        void Unmark()
        {
            if (overlay!=null) { var old=overlay; overlay=null; old.Close(); }
        }
        void Mark(Shot shot,Step step,string text,int ms)
        {
            Unmark();
            OpenOverlay(new Overlay(shot,step,Short(text,65),ms));
        }
        void MarkList(Shot shot,Step[] steps,int ms)
        {
            Unmark();
            OpenOverlay(new Overlay(shot,steps[0],"",ms,steps));
        }
        void OpenOverlay(Overlay value)
        {
            overlay=value;
            var layer=overlay;
            layer.Closed+=delegate { if(overlay==layer) {overlay=null;Refresh();} };
            overlay.Show(); Refresh();
        }
        void Bottom()
        {
            scroller.ScrollToEnd(); Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(scroller.ScrollToEnd));
        }
        void Notice(string message, bool warn=false)
        {
            if(string.IsNullOrWhiteSpace(message))return;
            var icon=Ui.Icon(warn?"\uE7BA":"\uE73E",13,warn?"#FFBE89":Ui.Mint).Margin(0,3,9,0);
            icon.VerticalAlignment=VerticalAlignment.Top;
            feed.Children.Add(Ui.LineUp(icon,null,Ui.Wrap(message,13,warn?"#FFCA9A":Ui.Soft)).Margin(4,6,2,4));
            Bottom();
        }
        void Reply(string message)
        {
            Notice(message);
            if(prefs.Speak && !recording && !demo) {
                voice.Language=string.IsNullOrEmpty(prefs.Locale)?(Ui.Chinese?"zh-CN":"en-US"):prefs.Locale;
                voice.Speak(message);
            }
        }
        void BeginFeed(string text)
        {
            feed.Children.Clear();
            var head=Ui.LineUp(Ui.Row(Ui.Logo(23),Ui.Txt("AirPilot",13,Ui.Ink,true).Margin(6,0,0,0)),null,
                Ui.Txt(L("  /  当前任务","  /  Current task"),12,Ui.Muted)).Margin(1,5,0,7);
            var bubble=Ui.Box(Ui.Wrap(Short(text,460),14,Ui.Ink),"#2E3050",11);
            bubble.HorizontalAlignment=HorizontalAlignment.Right; bubble.MaxWidth=340;
            bubble.Padding=new Thickness(13,8,13,8);
            feed.Children.Add(bubble.Margin(0,4,0,7)); feed.Children.Add(head);
        }
        string Description(Shot shot,Step step)
        {
            var n=Rules.Bound(shot,step);
            string at=n!=null?(string.IsNullOrEmpty(n.Name)?n.Role+" #"+n.Id:n.Name):
                step.X>=0?"("+step.X+", "+step.Y+")":"";
            switch(step.Op) {
                case "set":return L("填写","Fill")+"  "+at+"   →   "+step.Text;
                case "append":return L("追加","Append")+"  "+at+"   →   "+step.Text;
                case "type":return L("键入","Type")+"  "+step.Text;
                case "keys":return L("按键","Press")+"  "+step.Text;
                case "click":return L("点击","Click")+"  "+at;
                case "double":return L("双击","Double click")+"  "+at;
                case "focus":return L("聚焦","Focus")+"  "+at;
                case "toggle":return L("切换","Toggle")+"  "+at;
                case "scroll":return (step.Amount>0?L("向下滚动","Scroll down"):L("向上滚动","Scroll up"))+"  × "+Math.Abs(step.Amount);
                case "drag":return L("拖动","Drag")+"  "+at+" → ("+step.X2+", "+step.Y2+")";
                case "highlight": case "point": case "arrow":return L("标注","Mark")+"  "+at;
                default:return step.Text ?? "";
            }
        }
        async Task<bool> Ask(string title,string details,string yes,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            decision=result;
            var row=new StackPanel();
            row.Children.Add(Ui.Txt(title,13,Ui.Violet,true));
            var info = new ScrollViewer { MaxHeight=100, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Content=Ui.Wrap(details,13,Ui.Ink) };
            row.Children.Add(info.Margin(0,5,0,10));
            var accept=Ui.Btn(yes,()=>result.TrySetResult(true),Ui.Mint,Ui.Ground,33,17);
            var no=Ui.Btn(L("取消","Cancel"),()=>result.TrySetResult(false),"#33384D",Ui.Ink,33,16);
            var buttons=Ui.Row(accept,no.Margin(7,0,0,0));
            row.Children.Add(buttons);
            var card=Ui.Box(row,Ui.Panel,12,"#535582");
            card.Padding=new Thickness(13,10,13,12);
            feed.Children.Add(card.Margin(0,4,0,3)); Bottom();
            try {
                var winner=await Task.WhenAny(result.Task,Task.Delay(60000,token));
                token.ThrowIfCancellationRequested();
                return winner==result.Task && await result.Task;
            } finally {
                decision=null; feed.Children.Remove(card);
            }
        }
        void Submit()
        {
            if(job!=null||recording) {Stop();return;}
            if(string.IsNullOrWhiteSpace(input.Text)) { input.Focus();return; }
            Dispatch(input.Text.Trim());
        }
        async void Dispatch(string request, bool requireReview=false)
        {
            CancelDraft();
            int sequence=++dispatchSequence, generation=voiceGeneration;
            if (job!=null) {
                var running=job; CancelTask();
                for(int i=0;i<25 && running==job;i++) await Task.Delay(30);
                if (job!=null || !live || quitting || generation!=voiceGeneration || sequence!=dispatchSequence) return;
            }
            if(Local.StopWord(request)){Stop();return;}
            if(target==null){ Choose(); return; }
            selectionGeneration++; HidePicker(); Compact(false); Unmark(); voice.Silence();
            lastTyped=request; recent.Remove(request); recent.Insert(0,request);
            if(recent.Count>30)recent.RemoveRange(30,recent.Count-30);
            input.Clear(); BeginFeed(request);
            var source=new CancellationTokenSource();
            source.CancelAfter(TimeSpan.FromMinutes(4));
            job=source; Refresh();
            try {
                if(prefs.KeepHistory){
                    // Session-only requests must stay private if history is enabled later.
                    prefs.History.Remove(request); prefs.History.Insert(0,request);
                    if(prefs.History.Count>30) prefs.History.RemoveRange(30,prefs.History.Count-30);
                    prefs.Write();
                }
                string actual=mode;
                const string tail="，先让我看一下";
                if(request.EndsWith(tail,StringComparison.Ordinal)) {
                    request=request.Substring(0,request.Length-tail.Length);
                    actual="preview";
                }
                await ProcessTask(target,request,actual,source.Token,requireReview);
            } catch(OperationCanceledException) { Notice(L("已停止。","Stopped."),true); }
            catch(Exception e){ Notice(Short(e.Message,380),true); }
            finally {
                if(shortcuts!=null)shortcuts.TakingControl=false;
                job=null; source.Dispose(); Refresh();
                if (IsActive) input.Focus();
            }
        }
        async Task<Shot> Snapshot(Target t,bool image,CancellationToken stop)
        {
            var work=Task.Run(()=>Desktop.Capture(t,image,stop),stop);
            if (await Task.WhenAny(work,Task.Delay(8000,stop)) != work) {
                stop.ThrowIfCancellationRequested();
                throw new TimeoutException(L("读取窗口超时。","Window capture timed out."));
            }
            stop.ThrowIfCancellationRequested();
            return await work;
        }
        static Step Remember(Step step,Node node)
        {
            return new Step { Op=step.Op, Id=step.Id, Text=step.Text, Amount=step.Amount, Why=node==null?"":node.Name };
        }
        void ReviewAgain(Target chosen,string request)
        {
            var run=Ui.Btn(L("切换到后台并重新预览","Review in Background"),()=>{
                if(job!=null || recording || target!=chosen) return;
                SelectMode("background"); Dispatch(request,true); },Ui.Panel,Ui.Violet,35);
            run.HorizontalAlignment=HorizontalAlignment.Left;
            feed.Children.Add(run.Margin(0,10,0,0)); Bottom();
        }
        async Task<Receipt> ApplyApproved(Shot scene,Step step,bool driving,CancellationToken stop,
                                          Func<Shot,bool> checkSequence=null)
        {
            stop.ThrowIfCancellationRequested();
            if(driving) {
                if(shortcuts==null || !shortcuts.Watch(true))throw new InvalidOperationException(
                    L("无法监测键鼠中断，已禁用接管。","Cannot monitor takeover. Drive is disabled."));
                shortcuts.TakingControl=true;
            }
            try {
                var current=await Snapshot(scene.Target,false,stop);
                if (!Rules.StillBound(scene,current,step) || (checkSequence!=null && !checkSequence(current))) {
                    Notice(L("窗口或控件已变化，请重新预览。","Target changed. Preview again."),true);return null;
                }
                status.Text=L("正在执行…","Working…");
                var receipt=await Task.Run(()=>Desktop.Execute(scene,step,driving,stop,checkSequence),stop);
                stop.ThrowIfCancellationRequested();
                return receipt;
            } finally { if(shortcuts!=null)shortcuts.TakingControl=false; }
        }
        internal async Task ProcessTask(Target chosen,string request,string actionMode,CancellationToken stop,bool requireReview=false)
        {
            bool driving=actionMode=="drive";
            bool preview=actionMode=="preview", guide=actionMode=="guide";
            var config=prefs.Profile();
            var log=new StringBuilder();
            string prior="";
            bool model=false;
            string approvedTitle=null;
            string[] clauses=LocalSequence.Split(request);
            for(int turn=0;turn<12;turn++) {
                stop.ThrowIfCancellationRequested();
                status.Text=L("正在读取所选窗口…","Reading window…");
                Shot scene=await Snapshot(chosen,model && config.SendImage,stop);
                if(chosen.Title!=scene.Target.Title) previous=null;
                chosen.Title=scene.Target.Title;
                targetName.Text=scene.Target.Title;
                Step step=null;
                if (!model) {
                    if(clauses.Length>1 && (config.Provider=="local" || Local.Parse(scene,clauses[0],previous)!=null)) {
                        await SequenceAsync(scene,request,clauses,actionMode,stop);
                        return;
                    }
                    if(clauses.Length==1) step=Local.Parse(scene,request,previous);
                }
                if (step==null) {
                    if(config.Provider=="local") {
                        Notice(L("没有找到唯一匹配的控件。可使用控件名称或编号，复杂任务请在设置里选择模型。",
                            "No unique local match. Try a control name or number, or configure a planner."),true);
                        foreach(var n in scene.Nodes.Where(n=>n.Enabled && (n.Editable || n.Role=="button" || n.Role=="checkbox")).Take(10))
                            feed.Children.Add(Ui.Txt("#"+n.Id+"    "+n.Name,12,Ui.Soft).Margin(19,3,3,0));
                        Bottom(); return;
                    }
                    if (!model || approvedTitle!=scene.Target.Title) {
                        model=true;
                        string destination=Planner.Destination(config).GetLeftPart(UriPartial.Authority);
                        bool share=await Ask(L("允许本次任务访问模型？","Allow this model for this task?"),
                            destination+"  ·  "+config.Model+"\n"+scene.Target.Title+"\n"+
                            L("发送指令、当前任务步骤、标题和控件内容。","Shares the task, steps, window title and control content.")+
                            (config.SendImage?L("包含可用的窗口截图。"," Includes available window images."):""),
                            L("允许本次","Allow once"),stop);
                        if(!share) { Notice(L("已取消，未发送。","Canceled before sharing."));return; }
                        approvedTitle=scene.Target.Title;
                        scene=await Snapshot(chosen,config.SendImage,stop);
                        if(scene.Target.Title!=approvedTitle) throw new InvalidOperationException(L("窗口标题发生变化，未分享。","Window title changed. Sharing canceled."));
                    }
                    status.Text=config.Model+"  ·  "+L("规划中…","Planning…");
                    step=await Task.Run(()=>Planner.NextAsync(config,scene,request,log.ToString(),actionMode,
                        msg=>UI(()=>{if (job!=null && !stop.IsCancellationRequested) status.Text=Short(msg,48);}),stop),stop);
                }
                stop.ThrowIfCancellationRequested();
                Rules.Validate(scene,step);
                var node=Rules.Bound(scene,step);
                string action=Description(scene,step);
                if (step.Op=="done" || step.Op=="say") { Reply(action.Length>0?action:L("任务结束","Task finished"));return; }
                if (step.Op=="wait") { await Task.Delay(Math.Max(100,Math.Min(3000,step.Amount)),stop);continue; }
                if (action==prior) { Notice(L("操作重复，已暂停。","Repeated action stopped."),true);return; }
                prior=action;
                string caption=step.Why.Length>0?step.Why:action;
                bool restricted=Rules.Restricted(step,node);
                bool mark=step.Id>0 || step.X>=0;
                if(preview || guide || restricted || !Rules.Writes(step)) {
                    if(mark) Mark(scene,step,caption,8500);
                    if(restricted)Notice(L("敏感操作需要你亲自完成。","This action needs your direct input."),true);
                    else Notice(guide?L("指引模式 · 不会操作","Guide only · no input"):L("仅预览 · 未写入","Preview only · no input"));
                    Reply(action);
                    if(step.Why.Length>0) Notice(step.Why);
                    if (preview && !restricted && Rules.Writes(step) && !live)
                        ReviewAgain(chosen,request);
                    return;
                }
                if(!driving && (step.Op=="keys" || step.Op=="drag" || step.Op=="type" || step.Op=="double" ||
                    step.Op=="focus" || (step.Op=="click" && step.Id==0))) {
                    Notice(L("此操作需要接管模式。请切换后重新确认。","This action requires Drive. Switch modes and review again."),true);return;
                }
                if (requireReview || model || prefs.Review || driving || step.Op!="scroll") {
                    if(mark) Mark(scene,step,action,60000);
                    status.Text=L("等待你确认…","Waiting for review…");
                    string scope=Short(scene.Target.Title,70);
                    bool accept;
                    try {
                        string position=model?L("第 "+(turn+1)+" 步","Step "+(turn+1))+"  ·  ":"";
                        accept=await Ask(position+(driving?L("接管","Drive"):L("后台","Background"))+"  ·  "+scope,
                            action+(model && step.Why.Length>0?"\n"+step.Why:""),
                            driving?L("允许接管一次","Allow Drive once"):L("确认执行","Run once"),stop);
                    } finally { Unmark(); }
                    if(!accept) {Notice(L("已取消本步。","Step canceled."));return;}
                }
                Receipt receipt=await ApplyApproved(scene,step,driving,stop);
                if(receipt==null)return;
                Notice(action);
                string detail=receipt.Detail;
                if (receipt.Verified && Ui.Chinese) detail=step.Op=="set" || step.Op=="append" ? "已读回并核对文字。" : "已核对操作结果。";
                if (!receipt.Verified && Ui.Chinese) detail="指令已发出，请检查目标窗口。";
                if(receipt.Verified) Reply(detail); else Notice(detail,true);
                if(!model) {
                    previous=receipt.Verified ? Remember(step,node) : null;
                    return;
                }
                log.AppendLine(action+" => "+receipt.Detail);
                if (!receipt.Verified) {
                    // UIA Invoke may return before the destination finishes.
                    // Only a person can confirm this effect. Never retry it.
                    if (step.Op!="click" || node==null || turn==11) return;
                    status.Text=L("等待你核对结果…","Waiting for you to check the result…");
                    bool resume=await Ask(L("目标窗口已按预期变化吗？","Did the window change as expected?"),
                        L("请在目标应用中核对结果。继续将重新读取所选窗口并请求模型规划下一步，后续操作仍需确认。",
                          "Check the app first. Continuing shares a fresh view with the selected model. The next action still needs approval."),
                        L("已核对，继续","Verified, continue"),stop);
                    if(!resume) { Notice(L("任务已结束。","Task ended."));return; }
                    log.AppendLine("The user confirmed this click produced the intended result. Do not repeat it.");
                }
                await Task.Delay(170,stop);
            }
            Notice(L("已达到 12 步上限。","Reached the 12-step limit."),true);
        }
    }
}
