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
        Shot reviewing;
        Step proposal;
        GuideAnchor proposalAnchor;
        PairedField proposalPair;
        RunProgress sequenceProgress;
        int sequenceLength;
        int hintGeneration;
        void ConfigureBridge()
        {
            if (demo) return;
            if (bridge!=null) { bridge.Dispose(); bridge=null; }
            if (!prefs.AllowBridge) return;
            try {
                bridge = new Bridge(delegate(string proposal) {
                    return Dispatcher.Invoke(new Func<bool>(() => {
                        if (quitting || !prefs.AllowBridge || job!=null || recording || decision!=null || windowSwitch!=null ||
                            OwnedWindows.Count>0 || !string.IsNullOrWhiteSpace(input.Text) ||
                            string.IsNullOrWhiteSpace(proposal) || proposal.Length>4000) return false;
                        Reveal(); Compact(false); SelectMode("preview"); Use(proposal);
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
            // Build() can run again after settings are saved. Bind only once.
            speechMeter.Tick+=UpdateSpeechMeter;
            voice.Post = UI;
            voice.UseLocalPauseCheck();
            voice.RevokeInput=RevokeForSpeech;
            voice.DictationHalt=DictationText.IsHalt;
            // Command speech interrupts an approved sequence. A separate,
            // approved dictation consumes only the reviewed number of onsets.
            voice.PhraseStarted += id=>SpeechBegan(id,voice.DetectedAt);
            voice.PhraseMissed += SpeechMissed;
            voice.PhrasePartial += DictationPartial;
            voice.PhrasePartial += (id,text)=>ScrollWords(id,text,false);
            voice.PhrasePartial += (id,text)=>ShowToggleWords(id,text,false);
            voice.PhrasePartial += CommandPartial;
            voice.CommandSegmentClosed+=CommandTranscribing;
            voice.DictationSegmentClosed+=DictationClosed;
            voice.DictationCaptured+=delegate {
                if(toggling!=null) {
                    toggling.Released=true;
                    if(!toggling.Verified)toggling.State.Text=L("正在核对整句","Checking the full phrase");
                    Refresh();return;
                }
                if(dictation==null)return;
                var last=dictation.Next??dictation;
                last.Released=true;
                last.Captured=true;
                last.State.Text=L("已收音，正在转写","Transcribing the phrase");
                Refresh();
            };
            voice.Partial += text => {
                if(!recording || LiveInputActive)return;
                if(live)return;
                input.Text=text; input.CaretIndex=text.Length;
            };
            voice.Error += text => {
                if(LiveInputActive)CancelTask();
                Compact(false); HidePicker(); Notice(OfflineStopped?OfflineStoppedMessage:text,true);
            };
            voice.PhraseReady += SpeechReady;
            voice.Stopped += delegate {
                ForgetWindowPair();
                commandRoute=null;
                if(job!=null && job==spokenReviewJob)CancelTask();
                if(recording && live && takeover.Armed)takeover.Interrupt();
                EndListeningViews();
                hintGeneration++;
                recording=heldMic=live=false; Refresh();
                if(input.Text.Length>0) status.Text=L("核对转写后按 Enter","Review transcript · Enter to run");
            };
        }

        // At most one accessibility check at a time. While it runs, retain
        // only the newest hypothesis, never a queue of screen snapshots.
        sealed class SpeechHypothesis
        {
            internal string Words;
            internal int Generation,Sound;
            internal SpokenTurn Turn;
            internal Target Window;
        }
        SpeechHypothesis latestHint;
        bool readingHint;
        partial void BeforeHintVisibility(int phrase,string words,CancellationToken stop);

        bool HintCurrent(SpeechHypothesis hint)
        {
            return hint!=null && hint.Generation==hintGeneration && hint.Sound==voice.OnsetVersion &&
                PendingSpeech && hint.Turn==spokenTurn && target==hint.Window && listeningViews!=null &&
                !listeningViews.IsCancellationRequested && recording && live && !quitting && !LiveInputActive &&
                job==null && input.Text.Length==0 && tracking==null && trail==null && watchingPicture==null &&
                (commandRoute==null || voice.CommandSession(hint.Turn.Phrase));
        }

        async void HearPartial(string text)
        {
            if(input.Text.Length!=0 || !live || string.IsNullOrWhiteSpace(text))return;
            if(Local.StopWord(text)) { Stop();return; }
            takeover.Interrupt();
            if(!PendingSpeech || job!=null || tracking!=null || trail!=null || watchingPicture!=null ||
                target==null || (calc!=null && calc.Owns(target)))return;
            if(latestHint!=null && HintCurrent(latestHint) &&
                (latestHint.Words==text || CheckboxRequest.JoinedPreview(latestHint.Words,text)))return;
            latestHint=new SpeechHypothesis { Words=text,Generation=hintGeneration,Sound=voice.OnsetVersion,
                Turn=spokenTurn,Window=target };
            if(readingHint)return;
            readingHint=true;
            try {
                while(latestHint!=null) {
                    var hint=latestHint;
                    try {
                        // Only the Windows recognizer needs debouncing. Changes
                        // during a shared read can use its result for this turn.
                        if(string.IsNullOrEmpty(voice.Endpoint) || !voice.WhisperPartials)await Task.Delay(100);
                        if(!HintCurrent(hint))continue;
                        var shot=await ReadSpeechHint(hint.Window);
                        if(shot==null || !HintCurrent(hint) || !HintCurrent(latestHint))continue;
                        hint=latestHint;
                        await PaintSpeechHint(shot,hint);
                    } catch(Exception) {
                        if(latestHint==hint && HintCurrent(hint))ClearSpeechHint();
                    }
                    finally {
                        // A change during visibility checking needs a new read.
                        // Never let an old completion discard a newer phrase.
                        if(latestHint==hint)latestHint=null;
                    }
                }
            } finally { readingHint=false; }
        }

        bool HintVisible(Shot shot,Node node,SpeechHypothesis hint,CancellationToken stop)
        {
            BeforeHintVisibility(hint.Turn.Phrase,hint.Words,stop);
            return Desktop.GuideVisible(shot,node.Id,stop);
        }

        // Keep one outline as the transcript grows, but verify the control
        // is still visible before extending its lifetime.
        async Task PointWhileListening(Shot shot,Node node,string name,SpeechHypothesis hint,CancellationToken token)
        {
            string caption=Short(L("聆听中 · ","Hearing · ")+name,65);
            if(overlay!=null && !overlay.SameSpeechPointer(shot,node.Id,caption))ClearSpeechHint();
            bool visible=await Task.Run(()=>HintVisible(shot,node,hint,token),token);
            if(latestHint!=hint || !HintCurrent(hint))return;
            if(!visible || !CanHint(shot,node) || (node.Role=="checkbox" && !voice.CommandSession(hint.Turn.Phrase))) {
                ClearSpeechHint();return;
            }
            if(overlay!=null && overlay.SameSpeechPointer(shot,node.Id,caption)) {
                overlay.RefreshPointer(2600);return;
            }
            var layer=Overlay.SpeechPointer(shot,node,caption);
            if(layer==null)ClearSpeechHint();
            else ShowLayer(layer);
        }

        // A partial may draw a temporary outline, never authorize an input.
        async Task PaintSpeechHint(Shot shot,SpeechHypothesis hint)
        {
            string text=hint.Words,boxName;
            bool desired;
            var token=listeningViews.Token;
            if(CheckboxRequest.Parse(text,out boxName,out desired)) {
                var box=boxName==null?null:NamedCheckbox(shot,boxName);
                if(!CanHint(shot,box)) { ClearSpeechHint();return; }
                await PointWhileListening(shot,box,CheckboxAction(box,desired),hint,token);
                return;
            }
            var n=SpokenField.EditPrefix(shot,text);
            var step=n==null?Local.Parse(shot,Local.Commands(text)[0],previous):null;
            if(step!=null)n=Rules.Bound(shot,step);
            if(!CanHint(shot,n) || (step!=null && Rules.Restricted(step,n))) { ClearSpeechHint();return; }
            if(step==null || step.Op=="set" || step.Op=="append") {
                if(!Desktop.TrailCandidate(shot,n.Id) ||
                    GuideReply.Bind(new Step { Op="highlight" },n)==null) { ClearSpeechHint();return; }
                await PointWhileListening(shot,n,n.Name,hint,token);
                return;
            }
            var item=PrepareFieldHint(shot,n,step,text);
            if(item==null) {
                await PointWhileListening(shot,n,n.Name,hint,token);
                return;
            }
            if(item==fieldHint)return;
            ClearSpeechHint();
            if(!await Task.Run(()=>HintVisible(shot,n,hint,token),token) || latestHint!=hint ||
                !HintCurrent(hint) || !item.Matches(shot,n))return;
            item.Created=System.Diagnostics.Stopwatch.GetTimestamp();
            ShowLayer(Overlay.FieldHint(shot,n,L("聆听中 · ","Hearing · ")+Short(n.Name,60),item.Serial));
            fieldHint=item;
        }
        void VoiceOptions()
        {
            if(recording || job!=null) { Stop();return; }
            Popup(L("语音输入","Speak a command"));
            if(CanShowOfflineSpeech)
                ExampleMenu("\uE720",L("离线语音","Offline speech"),ShowOfflineSpeech,
                    OfflineLabel);
            if(offlineVoice==null && prefs.Bilingual) {
                bool useChinese=prefs.Locale!="zh-CN";
                ExampleMenu("\uE8C1",useChinese?L("切换到中文语音","Switch to Chinese speech"):
                    L("切换到英文语音","Switch to English speech"),delegate {
                        if(recording || job!=null)return;
                        prefs.SelectLocalVoice(useChinese);
                        HidePicker();
                        status.Text=useChinese?"中文 · SenseVoice":"English · Whisper Base.en";
                    },useChinese?"SenseVoice":"Whisper Base.en");
                if(useChinese)pop.Children.Add(Ui.Wrap(L("英文持续聆听在本机用 SenseVoice 提示位置，Whisper 核对整句。按住说话只使用 Whisper。",
                    "For hands-free English, local SenseVoice previews the target and Whisper transcribes the full phrase. Hold to speak uses Whisper alone."),12,Ui.Soft).Margin(3,4,3,6));
            }
            ExampleMenu("\uE720",L("持续聆听","Hands-free listening"),()=>{HidePicker();ToggleListening();},L("直到停止","Until stopped"));
            pop.Children.Add(Ui.Wrap(L("说「放弃当前任务」可继续聆听。说「切换窗口」或点顶部窗口名可更换目标。",
                "Say “Drop this task” to keep listening. Say “Switch windows” or select the window name to change targets."),12,Ui.Soft).Margin(3,3,3,6));
            ExampleMenu("\uE8CB",L("语音滚动","Voice scrolling"),delegate {
                if(job!=null || recording)return;
                HidePicker();
                if(target==null){ Choose();return; }
                if(input.Text.Length!=0) { Notice(L("请先处理输入框里的指令。","Finish the current draft first."),true);return; }
                Dispatch(L("开始语音滚动","Start voice scrolling"));
            },L("限时 30 秒","30 seconds"));
            ExampleMenu("\uE73A",L("语音开关","Voice toggle"),delegate {
                if(job!=null || recording)return;
                HidePicker();
                if(target==null){ Choose();return; }
                if(input.Text.Length!=0) { Notice(L("请先处理输入框里的指令。","Finish the current draft first."),true);return; }
                Dispatch(L("语音开关","Voice toggle"));
            },L("一个复选框 · 一次","One checkbox · Once"));
            Action<int> chooseDictation=count=>{
                if(job!=null || recording)return;
                HidePicker();
                if(target==null){ Choose();return; }
                if(input.Text.Length!=0) { Notice(L("请先处理输入框里的指令。","Finish the current draft first."),true);return; }
                Dispatch(count==1?L("实时听写","Live dictation"):L("听写两句","Dictate two phrases"),
                    dictationId:-1,dictationCount:count);
            };
            ExampleMenu("\uE70F",L("实时听写到空白字段","Dictate into an empty field"),()=>chooseDictation(1),
                L("仅一句","One phrase"));
            ExampleMenu("\uE8C4",L("分两句听写到空白字段","Dictate two phrases"),()=>chooseDictation(2),
                L("共 35 秒","35 s total"));
            ExampleMenu("\uE8E5",L("从 WAV 文件转写","Transcribe a WAV file"),()=>{
                var dialog=new OpenFileDialog {Filter="PCM audio (*.wav)|*.wav"};
                if(dialog.ShowDialog(this)==true) StartVoice(false,dialog.FileName);
            });
            ExampleMenu("\uE713",L("识别器和朗读设置","Speech settings"),Configure);
            pop.Children.Add(Ui.Wrap(L("按住麦克风或 Ctrl + Alt + V 说话，松开后核对文字。持续聆听会自动提交每句话。说“停止”或连按两次 Esc 结束。",
                "Hold the mic or Ctrl + Alt + V, then review the transcript. Hands-free mode submits each phrase until you say “stop” or press Esc twice."),13,Ui.Soft).Margin(3,7,3,0));
            pop.Children.Add(Ui.Wrap(L("从开口到收到转写，持续聆听会在本机抽查所选窗口的控件，只短时保留指纹。",
                "From speech onset until transcription, hands-free mode samples controls in the selected window and briefly keeps local fingerprints."),12,Ui.Soft).Margin(3,5,3,0));
        }
        // Resolve the recognizer once. A reviewed Windows session must fail
        // closed if its language pack disappears, never switch to an HTTP URL.
        sealed class VoiceRoute
        {
            readonly string language,endpoint,model,key,hint;
            readonly bool partials,windows,localDictation;
            readonly PortableSpeech offline;

            internal VoiceRoute(Preferences settings,bool continuous,PortableSpeech worker=null,bool chinese=false)
            {
                if(worker!=null) {
                    offline=worker;
                    language=chinese?"zh-CN":"en-US";
                    endpoint=key="";
                    model="sensevoice";
                    partials=localDictation=continuous;
                    return;
                }
                language=string.IsNullOrEmpty(settings.Locale)?(Ui.Chinese?"zh-CN":"en-US"):settings.Locale;
                windows=(settings.PreferWindowsSpeech || string.IsNullOrWhiteSpace(settings.SpeechEndpoint)) &&
                    VoiceInput.Languages().Contains(language,StringComparer.OrdinalIgnoreCase);
                endpoint=windows?"":settings.SpeechEndpoint;
                key=windows?"":settings.SpeechKey;
                model=settings.SpeechModel;
                partials=Preferences.Isolated && (endpoint==Preferences.LocalVoiceUrl ||
                    (settings.Bilingual && endpoint==Preferences.MixedVoiceUrl));
                if(continuous && partials && settings.Bilingual && language=="en-US" &&
                    model=="whisper-1" && endpoint==Preferences.LocalVoiceUrl && string.IsNullOrEmpty(key))
                    hint=Preferences.MixedVoiceUrl;
                localDictation=continuous && partials && string.IsNullOrEmpty(key) &&
                    (settings.Bilingual ? hint!=null || (endpoint==Preferences.MixedVoiceUrl && model=="sensevoice")
                                        : settings.SingleSense && endpoint==Preferences.LocalVoiceUrl && model=="sensevoice");
            }

            internal bool CanPair { get { return localDictation; } }
            internal bool Unavailable { get { return offline!=null && !offline.Available; } }
            internal bool MissingRecognizer { get { return offline==null && !windows && string.IsNullOrWhiteSpace(endpoint); } }

            internal string CheckboxPrompt(bool check)
            {
                if(language.StartsWith("zh",StringComparison.OrdinalIgnoreCase))
                    return check?"勾选这个选项":"取消勾选这个选项";
                return check?"Check this box":"Uncheck this box";
            }

            internal string ReviewedRecognizer()
            {
                if(offline!=null)return "SenseVoice · "+language+" · "+L("离线","Offline");
                if(windows)return "Windows · "+language;
                if(!string.IsNullOrEmpty(key))return null;
                if(endpoint==Preferences.LocalVoiceUrl && model=="whisper-1")
                    return (hint!=null?"SenseVoice + Whisper":"Whisper")+" · "+language;
                if((endpoint==Preferences.LocalVoiceUrl || endpoint==Preferences.MixedVoiceUrl) &&
                    model=="sensevoice")return "SenseVoice · "+language;
                return null;
            }

            internal void Apply(VoiceInput input)
            {
                input.PortableTranscribe=offline==null?null:
                    (Func<byte[],string,CancellationToken,string>)offline.Transcribe;
                input.Language=language;
                input.Endpoint=endpoint;
                input.Key=key;
                input.Model=model;
                input.WhisperPartials=partials;
                input.HintEndpoint=hint;
                input.LocalDictationPreviews=localDictation;
            }
        }

        void StartVoice(bool continuous,string path,VoiceRoute approved=null)
        {
            if(LiveInputActive!=(approved!=null)) { Stop();return; }
            var route=approved??CurrentVoiceRoute(continuous);
            if(approved==null && route.MissingRecognizer && CanShowOfflineSpeech && !recording && job==null) {
                heldMic=false;
                ShowOfflineSpeech();
                if(picker)pop.Children.Insert(1,Ui.Wrap(L("Windows 缺少所选语言的识别器。可启用离线语音，或在设置中选择其他识别器。",
                    "Windows has no recognizer for this language. Enable offline speech or change the recognizer in Settings."),13,Ui.Mint).Margin(2,0,2,8));
                return;
            }
            BeginVoice(continuous,path,route);
        }
        void BeginVoice(bool continuous,string path,VoiceRoute route)
        {
            if(route.Unavailable) {
                heldMic=false;
                if(recording || job!=null || windowSwitch!=null)Stop();
                if(!recording && job==null && OfflineStopped)ShowOfflineSpeech();
                else Notice(OfflineStoppedMessage,true);
                return;
            }
            ForgetWindowPair();
            selectionGeneration++;
            hintGeneration++;
            HidePicker();
            if(continuous && target==null){ Notice(L("请先选择一个窗口。","Choose a window first."),true);return; }
            EndListeningViews();
            voiceGeneration++; voice.Cancel(); voice.Silence();
            route.Apply(voice);
            commandRoute=continuous && !LiveInputActive?route:null;
            recording=true; live=continuous; input.Clear(); Refresh();
            if(toggling!=null) {
                var session=toggling;
                voice.StartToggle(job.Token,session.Intent.Freeze,
                    (id,text,final,voiced)=>ObserveToggle(session,id,text,final,voiced),
                    ()=>session.Intent.Listen(1,null,false,0));
            } else if(scrolling!=null)voice.StartScrolling(job.Token,scrolling.Motion.Freeze);
            else if(dictation!=null && dictation.Continuous)voice.StartPairedDictation(job.Token);
            else if(dictation!=null)voice.StartDictation(job.Token);
            else if(path==null) voice.Start(continuous); else voice.LoadWave(path);
        }
        void HoldBegin()
        {
            if (OwnedWindows.Count>0 || offlineSetup!=null) return;
            if(LiveInputActive) {Stop();return;}
            if(job!=null) CancelTask();
            Reveal();
            if(recording) {Stop();return;}
            heldMic=true; StartVoice(false,null);
        }
        void HoldEnd() { if(heldMic) {heldMic=false;voice.Finish();} }
        void CancelTask()
        {
            var c=job;
            if(decision!=null) decision.TrySetResult(false);
            if(c!=null) c.Cancel();
            Unmark();
        }
        void Stop()
        {
            CancelLiveSubmit();
            liveDraft=null;
            if(offlineSetup!=null)HidePicker();
            ForgetWindowPair();
            if(windowSwitch!=null)HidePicker();
            commandRoute=null;
            selectionGeneration++; hintGeneration++; dispatchSequence++;
            previous=null;
            TakeChoices();
            if(inspection!=null) HidePicker();
            bool hadWork=recording||job!=null;
            voiceGeneration++; recording=heldMic=live=false;
            CancelTask();
            EndListeningViews();
            voice.Cancel(); voice.Silence();
            if (hadWork) status.Text=L("正在停止…","Stopping…");
            Refresh();
        }
        void Unmark()
        {
            bool wasWatching=watchingPicture!=null;
            bool wasGuiding=trail!=null;
            EndTrail();
            EndPicture();
            EndGuide();
            CloseLayer();
            if((wasWatching || wasGuiding) && !quitting)Refresh();
        }
        void CloseLayer()
        {
            fieldHint=null;
            if (overlay!=null) { var old=overlay; overlay=null; old.Close(); }
        }
        void Mark(Shot shot,Step step,string text,int ms)
        {
            ShowLayer(new Overlay(shot,step,Short(text,65),ms));
        }
        void ShowLayer(Overlay layer)
        {
            if(!layer.IsTrail)EndTrail();
            if(!layer.Picture)EndPicture();
            if(!layer.Following)EndGuide();
            CloseLayer();
            overlay=layer;
            layer.Closed+=delegate { if(overlay==layer) {
                overlay=null;
                fieldHint=null;
                // The layer can notice a move and close between two UIA
                // samples, even if the window returns to the exact same place.
                // Explicit replacement clears overlay before closing the old one.
                if(layer.IsTrail && trail!=null)SuspendTrail(trail);
                if(layer.Numbered && choicesPending!=null && !choicesPending.CopyQuestion) {
                    TakeChoices();
                    if(!quitting)ChoicesChanged();
                }
                if(LiveInputActive || layer.CountingDown)takeover.Interrupt();
                if(layer.Picture)EndPicture();
                Refresh();
            } };
            layer.Show(); Refresh();
        }
        void Bottom()
        {
            scroller.ScrollToEnd(); Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(scroller.ScrollToEnd));
        }
        FrameworkElement Notice(string message, bool warn=false)
        {
            if(string.IsNullOrWhiteSpace(message))return null;
            var icon=Ui.Icon(warn?"\uE7BA":"\uE73E",13,warn?"#FFBE89":Ui.Mint).Margin(0,3,9,0);
            icon.VerticalAlignment=VerticalAlignment.Top;
            var line=Ui.LineUp(icon,null,Ui.Wrap(message,13,warn?"#FFCA9A":Ui.Soft)).Margin(4,6,2,4);
            feed.Children.Add(line);
            Bottom();
            return line;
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
        bool CanMonitorInput()
        {
#if AIRPILOT_DRIVE_LAB
            if(demo && Preferences.Isolated && Desktop.LabDriveReady(target))return true;
#endif
            return shortcuts!=null && shortcuts.Watch(true);
        }
        async Task<bool> Ask(string title,string details,string yes,CancellationToken token,LocalSequence group=null,
            byte[] previewImage=null,bool drive=false,bool liveInput=false,CopyOffer offer=null,CheckBox reviewOption=null,
            SpokenValueChoice valueChoice=null,InstructionReview instructions=null,bool paired=false,ControlChoices numberedChoice=null)
        {
            token.ThrowIfCancellationRequested();
            // Review requires physical input. Keep the previous Drive lease
            // through re-planning, then release it before showing the buttons.
            RetireResolvingFill(job);
            takeover.Disarm();
            int sound=voice.OnsetVersion;
            var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            decision=result;
            var row=new StackPanel();
            row.Children.Add(Ui.Wrap(title,13,Ui.Violet));
            var info = new ScrollViewer { MaxHeight=100, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Content=Ui.Wrap(details,13,Ui.Ink) };
            row.Children.Add(info.Margin(0,5,0,10));
            if(reviewOption!=null)row.Children.Add(reviewOption);
            if(instructions!=null)instructions.AddTo(row);
            bool ready=numberedChoice==null && previewImage==null && !liveInput && offer==null && instructions==null && !paired &&
                (valueChoice==null || !valueChoice.Revised);
            if(previewImage!=null)row.Children.Add(LocalPreview(previewImage).Margin(0,0,0,7));
            Action<bool> approve=allSteps=>{
                if(!ready || decision!=result || result.Task.IsCompleted || token.IsCancellationRequested ||
                    job==null || job.Token!=token || (allSteps && group==null))return;
                if(offer!=null && offer.Pair!=null && offer.Draft!=Interlocked.Read(ref draftChangedAt)) {
                    result.TrySetResult(false);
                    return;
                }
                bool monitor=allSteps || drive || liveInput;
                if(monitor && (drive || !demo) && !CanMonitorInput()) {
                    Notice(L("无法监测键鼠，已停止。","Cannot monitor input. Stopped."),true);
                    result.TrySetResult(false);
                    return;
                }
                // Arm before the dispatcher can handle another keyboard/mouse
                // event. A current audio onset may have raced the review.
                if(reviewOption!=null)reviewOption.IsEnabled=false;
                if(instructions!=null)instructions.Freeze();
                if(monitor)takeover.Arm(job);
                if(sound!=voice.OnsetVersion || (offer!=null && !offer.Current) ||
                    (numberedChoice!=null && (!numberedChoice.Active || numberedChoice.Obscured ||
                        numberedChoice.AnswerSound!=sound)) ||
                    token.IsCancellationRequested || !result.TrySetResult(true)) {
                    if(monitor)takeover.Disarm();
                    result.TrySetResult(false);
                    return;
                }
                if(allSteps) {
                    group.Approved=true;
                    sequenceLength=group.Count;
                    sequenceProgress=new RunProgress(group.Count);
                }
            };
            var accept=Ui.Btn(yes,()=>approve(false),
                Ui.Mint,Ui.Ground,33,17);
            if(!ready) {
                accept.IsEnabled=false;
                accept.Loaded+=async delegate {
                    if(offer!=null && decision==result && !token.IsCancellationRequested)offer.Loaded();
                    // A double-click on the previous choice must not also
                    // authorize a numbered action, cross-window write, live input or sharing.
                    await Task.Delay(Math.Max(600,System.Windows.Forms.SystemInformation.DoubleClickTime));
                    if(decision==result && !token.IsCancellationRequested && accept.IsLoaded)
                        accept.IsEnabled=ready=true;
                };
            }
            var no=Ui.Btn(L("取消","Cancel"),()=>result.TrySetResult(false),"#33384D",Ui.Ink,33,16);
            var buttons=Ui.Row(accept,no.Margin(7,0,0,0));
            if(valueChoice!=null) {
                valueChoice.Sound=sound;
                offeredValue=valueChoice;
                valueChoice.LoadedAt=0;
                accept.Loaded+=delegate {
                    if(decision==result && !token.IsCancellationRequested)
                        valueChoice.LoadedAt=System.Diagnostics.Stopwatch.GetTimestamp();
                };
                AddValueChoices(row,buttons,valueChoice,proposal.Text,text=>{
                    // Finish the old decision synchronously. A stale routed
                    // click must never change a newer proposal or approve it.
                    if(decision!=result || token.IsCancellationRequested || job==null || job.Token!=token ||
                        sound!=voice.OnsetVersion || !result.TrySetResult(false))return;
                    valueChoice.Edit=text==null;
                    valueChoice.Next=text;
                });
            }
            if(group!=null) {
                if(group.Foreground) {
                    string label=L("激活窗口并逐字键入。","Drive activates the window and types. ");
                    if(group.EndsInButton)label+=L("最后会点击按钮。","It clicks the final button. ");
                    label+=live && recording ? L("移动鼠标、按键或开口可中断。","Move, press a key or speak to stop. "):
                        L("移动鼠标或按键中断。","Move the mouse or press a key to stop. ");
                    label+=L("保留已输入的文字。","Text already typed stays.");
                    row.Children.Add(Ui.Wrap(label,12,Ui.Soft).Margin(0,0,0,8));
                    row.Children.Add(Ui.Btn(L("允许前台连续执行 "+group.Count+" 步","Drive all "+group.Count+" steps"),
                        ()=>approve(true),"#48467C",Ui.Ink,33,13).Margin(0,0,0,6));
                } else {
                    var all=Ui.Btn(L("执行全部 "+group.Count+" 步","Run all "+group.Count),()=>approve(true),"#48467C",Ui.Ink,33,13);
                    buttons.Children.Insert(1,all.Margin(7,0,0,0));
                    string tip=live && recording && group.EndsInButton
                        ? L("默认只执行当前一步。执行全部时，最后一次点击前会倒计时 3 秒。开口、移动鼠标或按键可中断。",
                            "Run once approves step 1 only. Run all counts down 3 seconds before the final click. Speak, move or type to stop.")
                        : L("默认只执行当前一步。连续执行时，移动鼠标或按键可中断。",
                            "Run once approves step 1 only. Move the mouse or type to stop a sequence.");
                    row.Children.Add(Ui.Wrap(tip,12,Ui.Soft).Margin(0,0,0,8));
                }
            }
            row.Children.Add(buttons);
            var card=Ui.Box(row,Ui.Panel,12,"#535582");
            card.Padding=new Thickness(13,10,13,12);
            feed.Children.Add(card.Margin(0,4,0,3)); Bottom();
            try {
                int remaining=numberedChoice!=null?numberedChoice.RemainingMs:offer==null?60000:offer.RemainingMs;
                var winner=await Task.WhenAny(result.Task,Task.Delay(remaining,token));
                token.ThrowIfCancellationRequested();
                return winner==result.Task && await result.Task;
            } finally {
                offeredValue=null;
                decision=null; feed.Children.Remove(card);
            }
        }
        void Submit(bool typed=false)
        {
            if(liveSubmit!=null) { if(!typed)Stop();return; }
            if(typed && liveDraft!=null && !string.IsNullOrWhiteSpace(input.Text)) { SubmitAfterLiveInput();return; }
            if((job!=null||recording) && (!typed || (recording&&!live) || string.IsNullOrWhiteSpace(input.Text))) {Stop();return;}
            if(string.IsNullOrWhiteSpace(input.Text)) { input.Focus();return; }
            if(typed && !LiveInputActive && HandleTaskStop(input.Text,true,0))return;
            if(typed && !LiveInputActive && HandleWindowReturn(input.Text,true,0))return;
            if(typed && recording && live && !LiveInputActive && SwitchRequest(input.Text)) {
                ChooseListeningWindow(true);
                return;
            }
            var typedRevision=typed?TakeTypedEdit():null;
            // An onset can already be in the audio queue while the UI still
            // shows the previous turn. It must not cancel the new typed edit.
            if(typed && ListeningForCommands && ((PendingSpeech && spokenTurn.CancelPrefix) || !voice.RetireCommands())) {
                Stop();
                return;
            }
            Dispatch(input.Text.Trim(),typedRevision:typedRevision);
        }
        async void Dispatch(string request, Shot previewed=null, int selectedId=0, Task<Desktop.SpeechView> heard=null,
            SpokenTurn spoken=null,GuidedRequest guided=null,int dictationId=0,Desktop.ScrollRegion scrollTarget=null,
            int dictationCount=1,int toggleId=0,SpokenPreview review=null,ValueReply typedRevision=null,
            ControlChoices reviewedChoices=null)
        {
            hintGeneration++;
            if(Local.StopWord(request)){Stop();return;}
            if(review!=null) {
                if(!ListeningForCommands || mode!="background" || review.Sound!=voice.OnsetVersion ||
                    !voice.CommandSession(review.ActivePhrase))return;
                if(review.Edit!=null)guided=new GuidedRequest { Anchor=review.Anchor,Intent=review.Edit.Field };
                else toggleId=review.Id;
            }
            bool fresh=review==null && guided==null && previewed==null && selectedId==0 && dictationId==0 && scrollTarget==null;
            if(fresh && TransferRequest.PairedIntent(request)) {
                await DispatchPairedCopy(request,heard,spoken);
                return;
            }
            // A spoken correction belongs to the approval visible when that
            // phrase started. Never attach a late final to a newer review.
            var copy=!fresh?null:spoken!=null?spoken.Copy:PendingSpeech?null:PendingCopy();
            int copySound=voice.OnsetVersion;
            bool superseding=spoken==null && PendingSpeech;
            if(superseding) {
                previous=null;
                EndListeningViews();
            }
            ValueReply valueReply=review==null?null:review.Edit;
            bool? originalValue;
            if(fresh && SpokenCommand.ValueReply(request,out originalValue)) {
                valueReply=spoken!=null?spoken.Value:superseding?null:PendingValue(false);
                previous=null;
                lastTyped="";
                if(valueReply!=null) {
                    valueReply.Sound=voice.OnsetVersion;
                    valueReply.Phrase=spoken==null?0:spoken.Phrase;
                }
                if(!originalValue.HasValue || valueReply==null || !ValueReplyCurrent(valueReply) ||
                    (!originalValue.Value && valueReply.Heard==valueReply.Suggested)) {
                    if(spoken==null && job!=null)CancelTask();
                    Notice(L("请在有对应选项的确认卡上单独说「保留原文」或「用建议格式」。",
                        "Say “Use the original” or “Use the suggestion” on its own while reviewing that option."),true);
                    return;
                }
                valueReply.Field.Text=originalValue.Value?valueReply.Heard:valueReply.Suggested;
                if(valueReply.Anchor!=null)
                    guided=new GuidedRequest { Anchor=valueReply.Anchor,Intent=valueReply.Field };
            }
            string newName=null;
            bool reviewStep=false;
            var interrupted=fresh && spoken!=null?spoken.InterruptedFill:null;
            string replacement=typedRevision!=null || (interrupted!=null && interrupted.Field!=null)?
                SpokenCommand.QuickValue(request):null;
            if(typedRevision!=null && replacement==null && Local.IsFollowUp(request)) {
                input.Clear();Unmark();RefuseFieldChange();return;
            }
            if(fresh && valueReply==null && copy==null && (replacement!=null ||
                SpokenCommand.FieldReply(request,out newName,out reviewStep))) {
                var before=spoken!=null?spoken.Change:superseding?null:typedRevision??PendingValue(false);
                if(typedRevision!=null && replacement!=null) {
                    typedRevision.KeepField=true;
                    typedRevision.Heard=typedRevision.Suggested=typedRevision.Field.Text=replacement;
                }
                if(before==null && interrupted!=null && !reviewStep)before=interrupted.Reply(request,replacement);
                valueReply=await ResolveFieldChange(before,newName,reviewStep,heard,spoken);
                if(valueReply==null)return;
                guided=new GuidedRequest { Anchor=valueReply.Anchor,Intent=valueReply.Field,RevisingPreview=mode=="preview" };
                fresh=false;
            }
            string destination=null;
            bool redirect=fresh && TransferRequest.Redirect(request,out destination,copy!=null);
            var activeTrail=CurrentTrail();
            if(spoken!=null && (spoken.Trail!=activeTrail || (activeTrail!=null &&
                spoken.TrailRevision!=activeTrail.Plan.Revision)))activeTrail=null;
            var move=fresh && (trail!=null || (spoken!=null && spoken.Trail!=null))?TrailRequest.Control(request,spoken!=null):null;
            if(move!=null) {
                int serial=++dispatchSequence;
                input.Clear();
                if(move=="end" && activeTrail!=null) { RetireTrail(activeTrail,false);return; }
                var baseline=heard==null?null:await heard;
                if(serial!=dispatchSequence || quitting || input.Text.Length>0)return;
                if(activeTrail==null || CurrentTrail()!=activeTrail ||
                    (heard!=null && (baseline==null || !baseline.StayedOn(activeTrail.Surface) ||
                    spoken==null || spoken.TrailRevision!=activeTrail.Plan.Revision))) {
                    status.Text=L("指引已变化，请重新指定。","The guide changed. Ask again.");return;
                }
                MoveTrail(activeTrail,move);
                return;
            }
            var available=TakeChoices();
            if(spoken!=null)available=spoken.Choices;
            int rank=0;
            TransferRequest direction=null;
            TrailRequest walkthrough=null;
            bool tour=fresh && !redirect && TrailRequest.Parse(request,out walkthrough,spoken!=null);
            bool awaitingPair=available!=null && available.CopyQuestion;
            bool pair=!redirect && !tour && TransferRequest.DirectionReply(request,out direction,awaitingPair);
            bool answer=!redirect && !tour && selectedId==0 && ControlChoices.Parse(request,available,out rank);
            VisualRequest visual=null;
            string dictateName=null;
            bool dictate=dictationId!=0 || (!redirect && !tour && guided==null && !answer && !pair && selectedId==0 &&
                DictationText.Parse(request,out dictateName,out dictationCount));
            string areaName=scrollTarget==null?null:scrollTarget.Name;
            bool scroll=scrollTarget!=null || (!redirect && !tour && !dictate && guided==null && !answer && !pair && selectedId==0 &&
                ScrollSpeech.Parse(request,out areaName));
            string toggleName=null;
            bool toggle=toggleId!=0 || (!redirect && !tour && !dictate && !scroll && guided==null && !answer &&
                !pair && selectedId==0 && ToggleSpeech.Parse(request,out toggleName));
            // A request for a specific final state must not be reduced to
            // an unconditional toggle by a local plan or a model fallback.
            const string tail="，先让我看一下";
            string boxName=null;
            bool desiredOn=false;
            bool checkbox=fresh && !redirect && !tour && !dictate && !scroll && !toggle && !answer && !pair &&
                CheckboxRequest.Parse(request.EndsWith(tail,StringComparison.Ordinal)?
                    request.Substring(0,request.Length-tail.Length):request,out boxName,out desiredOn);
            bool liveRequest=dictate || scroll || toggle || checkbox || tour || redirect;
            bool picture=!liveRequest && guided==null && !answer && !pair && selectedId==0 && VisualRequest.Parse(request,out visual);
            Step intent;
            string guidedValue;
            if(!liveRequest && !picture && guided==null && !answer && !pair && selectedId==0 &&
                GuideReply.TryParse(request,out intent,out guidedValue)) {
                var mark=CurrentGuide();
                if(spoken!=null && spoken.Guide!=mark)mark=null;
                guided=new GuidedRequest { Intent=intent, OriginalValue=guidedValue,
                    Anchor=activeTrail!=null?activeTrail.Plan.Current:mark==null?null:mark.Anchor };
                if(guided.Anchor==null && CanContinueField(spoken,intent)) {
                    guided.Anchor=spoken.Early.Anchor;
                    guided.Hint=spoken.Early;
                }
            }
            if(guided!=null || picture || liveRequest)previous=null;
            int sequence=++dispatchSequence, generation=voiceGeneration;
            var promoting=guided!=null && guided.Hint!=null && guided.Hint==fieldHint?fieldHint:null;
            if(promoting!=null)promoting.Sequence=sequence;
            var chosen=target;
            bool steering=!liveRequest && !picture && guided==null && (spoken!=null ? spoken.Interrupted : job!=null || superseding) && Local.IsFollowUp(request);
            var correction=!steering ? null : spoken!=null ? spoken.Draft :
                DraftAvailable && !superseding ? proposal : null;
            var original=correction==null || spoken!=null ? null : reviewing;
            // An interrupted guided proposal still needs its original visibility
            // and binding checks. Capture the anchor before cancelling the card.
            var retained=correction==null?null:spoken==null?proposalAnchor:spoken.DraftAnchor;
            if(retained!=null)guided=new GuidedRequest { Anchor=retained,RevisingPreview=spoken!=null && spoken.RevisingPreview };
            var pairedField=valueReply!=null?valueReply.Pair:correction==null?null:
                spoken==null?proposalPair:spoken.DraftPair;
            if (job!=null) {
                string draft=input.Text;
                var running=job; CancelTask();
                for(int i=0;i<160 && running==job;i++) await Task.Delay(25);
                if (quitting || generation!=voiceGeneration || sequence!=dispatchSequence || chosen!=target) return;
                if(input.Text!=draft) {
                    status.Text=L("已保留新输入 · 按 Enter 提交","Draft kept · press Enter to submit");
                    return;
                }
                if (job!=null) { Notice(L("上一步还未停止，请核对目标后重试。","Still stopping. Check the target before retrying."),true);return; }
            }
            if(picture && (visual==null || visual.Kind!="track")) {
                if(spoken!=null && visual!=null && visual.Kind!="stop") {
                    var session=watchingPicture;
                    var baseline=heard==null?null:await heard;
                    if(quitting || sequence!=dispatchSequence || generation!=voiceGeneration ||
                        chosen!=target || session!=watchingPicture || input.Text.Length>0)return;
                    // A brief switch away and back, observed during speech,
                    // also invalidates an otherwise current picture match.
                    if(session!=null && (baseline==null || !baseline.StayedOn(session.SurfaceStamp))) {
                        FinishPicture(session,true);
                        return;
                    }
                }
                PictureQuestion(visual,request,spoken);
                return;
            }
            if (steering && correction==null) {
                Notice(L("已停止。请指定要修改的字段。","Stopped. Name the field to change."),true);return;
            }
            if((answer && rank==0) || (pair && (!awaitingPair || direction==null || !available.Active))) {
                previous=null;
                Unmark(); input.Clear();BeginFeed(request);
                Notice(L("没有可用的对应选项，请重新指定目标。","No matching active choice. Name the control again."),true);
                return;
            }
            if(answer) {
                selectedId=available.Ids[rank-1];
                request=available.Request;
            }
            if(pair)available.Direction=direction;
            if(guided!=null && (guided.Anchor==null || (guided.Intent==null && correction==null))) {
                Unmark(); input.Clear(); BeginFeed(request); lastTyped="";
                if(spoken!=null && spoken.Guide!=null && spoken.Guide.Stale && spoken.Guide.Anchor.ListStamp!=null)
                    Notice(L("说话期间目标字段已变化或无法核实，请重新高亮。",
                        "A target field changed during speech or could not be verified. Highlight it again."),true);
                else Notice(L("请先高亮一个明确的控件，再说要做的单个操作。",
                    "Highlight one control first, then request a single action."),true);
                return;
            }
            if(target==null){ Choose(); return; }
            selectionGeneration++; HidePicker(); Compact(false);
            if(promoting==null)Unmark();
            voice.Silence();
            // A reply belongs only to this question. Preserve the original
            // request (including preview-only suffixes) for history and pins.
            // A late final can arrive after an interrupted run has retired.
            // A context-dependent correction is never a replayable command.
            bool ephemeral=valueReply!=null || guided!=null || liveRequest ||
                ((spoken!=null || (previous!=null && previous.ListStamp!=null)) && Local.IsFollowUp(request));
            if(ephemeral)lastTyped="";
            else if(!answer && !pair) {
                lastTyped=request; recent.Remove(request); recent.Insert(0,request);
                if(recent.Count>30)recent.RemoveRange(30,recent.Count-30);
            }
            input.Clear();
            PairedWork followPair=null;
            if(pairedField!=null) {
                if(guided==null || !AtPairedField(pairedField) || (valueReply!=null && !ValueReplyCurrent(valueReply)))return;
                followPair=BindPairedWork(pairedField,voice.OnsetVersion,valueReply!=null?valueReply.Phrase:
                    spoken==null?0:spoken.Phrase);
                if(followPair==null || !followPair.Current())return;
                ShowWindowPair();
                Notice(request);
            } else if(spoken!=null && spoken.Parts!=null && valueReply!=null) {
                BeginFeed(spoken.Transcript);
                Notice(L("分段核对 · ","Heard in two parts · ")+spoken.Parts.First+" → "+spoken.Parts.Next);
            } else BeginFeed(request);
            if(steering && spoken!=null && spoken.RevisingWrite)
                Notice(L("已停止后续步骤。只核对刚写入的字段。","Remaining steps stopped. Reviewing only the last field written."));
            if(answer)Notice(L("已选第 "+rank+" 个，重新核对中。","Option "+rank+" selected. Checking the window again."));
            var source=new CancellationTokenSource();
            source.CancelAfter(TimeSpan.FromMinutes(4));
            if(review!=null || valueReply!=null || followPair!=null)spokenReviewJob=source;
            if(fresh && spoken!=null && spoken.Opening!=null && spoken.Opening.Field!=null &&
                !liveRequest && !picture && !answer && !pair && guided==null && valueReply==null) {
                resolvingFill=spoken.Opening;
                resolvingFill.Sequence=sequence;
                resolvingFill.Owner=source;
            }
            job=source; Refresh();
            try {
                if(prefs.KeepHistory && !ephemeral && !answer && !pair){
                    // Session-only requests must stay private if history is enabled later.
                    prefs.History.Remove(request); prefs.History.Insert(0,request);
                    if(prefs.History.Count>30) prefs.History.RemoveRange(30,prefs.History.Count-30);
                    prefs.Write();
                }
                string actual=answer || pair?available.Mode:mode;
                if(guided!=null && activeTrail!=null)actual="guide";
                if(!answer && !pair && request.EndsWith(tail,StringComparison.Ordinal)) {
                    request=request.Substring(0,request.Length-tail.Length);
                    actual="preview";
                }
                var onset=heard==null ? null : await heard;
                source.Token.ThrowIfCancellationRequested();
                if(heard!=null && onset==null) {
                    Notice(L("开口时未能核实所选窗口，请重新说一次。","Could not verify the window when speech began. Please repeat."),true);
                    return;
                }
                if(redirect) {
                    await RedirectCopy(copy,destination,actual,onset,source.Token,copySound,spoken==null?0:spoken.Phrase);
                    return;
                }
                if(tour) {
                    await StartTrail(chosen,walkthrough,onset,source.Token);
                    return;
                }
                if(toggle || checkbox) {
                    await VoiceToggle(chosen,checkbox?boxName:toggleName,toggleId,actual,previewed,onset,source,
                        checkbox?(bool?)desiredOn:review==null?null:review.Desired,
                        review!=null?review.Phrase:spoken==null?0:spoken.Phrase,review);
                    return;
                }
                if(scroll) {
                    await VoiceScroll(chosen,areaName,actual,scrollTarget,onset,source);
                    return;
                }
                if(dictate) {
                    await Dictate(chosen,dictateName,dictationId,actual,previewed,onset,source,dictationCount);
                    return;
                }
                await ProcessTask(target,request,actual,source.Token,previewed,original,correction,selectedId,onset,
                    spoken==null?null:spoken.Original,answer || pair?available:reviewedChoices,guided,visual,valueReply,
                    spoken==null?0:spoken.Phrase,followPair,spoken==null?null:spoken.Transcript);
            } catch(OperationCanceledException) { previous=null; ReportInterruption(false); }
            catch(Exception e){ previous=null; Notice(Short(e.Message,380),true); }
            finally {
                takeover.Disarm();
                EndRevisionOffer(source);
                if(promoting!=null && fieldHint==promoting)ClearSpeechHint();
                if(sequenceProgress!=null) {
                    if(sequenceProgress.Verified!=sequenceLength) {
                        previous=null;
                        Notice(sequenceProgress.Summary(Ui.Chinese),true);
                    }
                    sequenceProgress=null;
                    sequenceLength=0;
                }
                if(spokenReviewJob==source)spokenReviewJob=null;
                RetireResolvingFill(source);
                job=null; source.Dispose(); Refresh();
                if (IsActive) input.Focus();
            }
        }
        async Task<Shot> Snapshot(Target t,bool image,CancellationToken stop,bool copySource=false,Action beforeRead=null)
        {
            var link=calc;
            if(link!=null && link.Owns(t)) {
                if(beforeRead!=null)beforeRead();
                if(copySource)Desktop.CheckCopySource(t);
                var view=await link.View(stop);
                if(copySource)Desktop.CheckCopySource(t);
                return view;
            }
            var work=Task.Run(()=>{
                // A newer utterance or draft can arrive while this read waits
                // for a worker. Check its authority again before reading UIA.
                if(beforeRead!=null)beforeRead();
                return copySource?Desktop.CaptureCopySource(t,stop):Desktop.Capture(t,image,stop);
            },stop);
            if (await Task.WhenAny(work,Task.Delay(8000,stop)) != work) {
                stop.ThrowIfCancellationRequested();
                throw new TimeoutException(L("读取窗口超时。","Window capture timed out."));
            }
            stop.ThrowIfCancellationRequested();
            return await work;
        }
        // Audio and physical takeover revoke ownership before the asynchronous
        // cancellation callback runs. Do not rely solely on a live token.
        Action DriveAuthority(CancellationTokenSource owner,CancellationToken stop,int sound,bool listening,int phrase)
        {
            bool matches=owner!=null && owner.Token==stop;
            return delegate {
                if(!matches || stop.IsCancellationRequested || !takeover.Owns(owner) ||
                    (listening && !voice.CommandSession(phrase)) || voice.OnsetVersion!=sound)
                    throw new OperationCanceledException(stop);
            };
        }

        internal async Task ProcessTask(Target chosen,string request,string actionMode,CancellationToken stop,Shot previewed=null,
            Shot original=null, Step correction=null,int selectedId=0,Desktop.SpeechView onset=null,
            Desktop.SpeechView pending=null,ControlChoices choices=null,GuidedRequest guided=null,VisualRequest visual=null,
            ValueReply valueReply=null,int spokenPhrase=0,PairedWork paired=null,string transcript=null)
        {
            if(paired==null && valueReply==null && visual==null && guided==null && choices==null) {
                string fieldName;
                if(FieldSearchRequest(request,out fieldName)) {
                    await FindListField(chosen,fieldName,actionMode,onset,stop);
                    return;
                }
                if(await TrySheetRequest(chosen,request,actionMode,stop,onset))return;
            }
            bool driving=actionMode=="drive";
            bool preview=actionMode=="preview", guide=actionMode=="guide";
            bool revisingPreview=preview && guided!=null && guided.RevisingPreview;
            bool numbered=choices!=null && !choices.CopyQuestion;
            bool requireReview=previewed!=null || choices!=null || guided!=null || paired!=null;
            var config=Planner.Snapshot(prefs.Profile());
            var mouseSpeed=prefs.MouseSpeed;
            var log=new StringBuilder();
            string prior="";
            bool model=false;
            string approvedSurface=null;
            var commands=Local.Commands(request);
            Shot planStart=null;
            Step[] plan=null;
            LocalSequence group=null;
            int approvalSound=0;
            Action sequenceAuthority=null;
            TextBlock[] progressRows=null;
            Border progressPanel=null;
            for(int turn=0;turn<12;turn++) {
                stop.ThrowIfCancellationRequested();
                status.Text=L("正在读取所选窗口…","Reading window…");
                Shot scene=await Snapshot(chosen,model && config.SendImage,stop,paired!=null);
                if(paired!=null)paired.Check(stop);
                if(onset!=null && !onset.SameWindow(scene)) {
                    Notice(L("说话期间窗口或标签页已改变，请重新发出指令。",
                        "The window or tab changed during speech. Please repeat the request."),true);return;
                }
                if(turn==0 && previewed!=null && !(numbered
                    ? Desktop.ChoicePreviewBound(previewed,scene,choices,selectedId)
                    : Rules.StillBound(previewed,scene,new Step()))) {
                    Notice(L("预览后窗口或内容已变化，请重新输入。","The preview changed. Enter a fresh request."),true);return;
                }
                if(choices!=null && (!choices.Active || (onset!=null && !onset.SameChoices(choices.Stamp)) ||
                    (numbered ? !await Task.Run(()=>Desktop.ChoicesVisible(scene,choices,stop,selectedId),stop) :
                        !Desktop.CompleteControlTree(scene) || choices.Stamp!=Desktop.ChoiceStamp(scene)))) {
                    stop.ThrowIfCancellationRequested();
                    ChoicesChanged();
                    return;
                }
                if(numbered && voice.OnsetVersion!=choices.AnswerSound)throw new OperationCanceledException(stop);
                if(previous!=null && previous.Surface!=scene.Surface) previous=null;
                chosen.Title=scene.Target.Title;
                ShowTargetName(chosen);
                if(visual!=null) {
                    if(!PictureMode(scene,config,visual.Grounding,actionMode)) {
                        Notice(L("请在预览或指引中选择 Edge 网页图片，并启用本机视觉模型和图片权限。",
                            "Choose an Edge page in Preview or Guide. Enable the local vision model and image access."),true);
                        return;
                    }
                    await PictureGuide(scene,config,visual.Grounding,actionMode,stop,visual);
                    return;
                }
                if(choices!=null && choices.CopyQuestion) {
                    await TryTransferRequest(scene,request,actionMode,stop,onset,choices.Direction);
                    return;
                }
                if(paired==null && valueReply==null && guided==null && turn==0 && correction==null && choices==null) {
                    WatchRequest watch;
                    if(WatchRequest.Recognize(request,out watch)) {
                        previous=null;
                        await WatchCopy(scene,watch,actionMode,stop,onset);
                        return;
                    }
                    if(await TryTransferRequest(scene,request,actionMode,stop,onset))return;
                }
                Step step=null;
                SpokenValueChoice valueChoice=null;
                Desktop.ListItem listItem=null;
                if(paired!=null && paired.Command!=null) {
                    step=Desktop.BindArrival(scene,paired.Command);
                    if(!paired.Matches(scene,step)) {
                        if(AtPairedField(paired.Field))windowPair.Field=null;
                        if(!Desktop.CheckRejectedPage(scene,paired.Field.Name))
                            Notice(L("已切回，无法核实页面。等页面就绪后，在当前窗口重说操作即可，无需再切回。",
                                "Switched back. Could not verify the page. Once it is ready, repeat just the action in this window."),true);
                        else Notice(L("已切回，但没有找到唯一且可核实的输入框。请核对字段全名，在当前窗口重说操作。",
                            "Switched back. No unique verified field. Check the full field name and repeat just the action in this window."),true);
                        return;
                    }
                } else if(valueReply!=null) {
                    step=valueReply.Field;
                    if(!ValueReplyCurrent(valueReply) || !valueReply.Baseline.Unchanged(scene,step) ||
                        !CanReviewValue(Rules.Bound(scene,step),step,step.Text) ||
                        (guided!=null && !await Task.Run(()=>GuideStillValid(scene,guided,step,stop),stop))) {
                        Notice(L("窗口或字段已变化，请重新指定。","The window or field changed. Name it again."),true);
                        return;
                    }
                    valueChoice=new SpokenValueChoice(valueReply.Heard,valueReply.Suggested) { Revised=true };
                    requireReview=true;
                } else if(guided!=null) {
                    var match=guided.Anchor.Resolve(scene);
                    if(guided.Hint!=null && (!guided.Hint.Confirmed || guided.Hint.Generation!=voiceGeneration ||
                        !guided.Hint.Matches(scene,match) || onset==null ||
                        !onset.Unchanged(scene,new Step { Op="set",Id=guided.Hint.Id }))) {
                        Notice(L("两句话之间字段已变化，请重新高亮。","The field changed between phrases. Highlight it again."),true);
                        return;
                    }
                    if(correction!=null && match!=null && match.Id==correction.Id && commands.Length==1 &&
                        (pending!=null?pending.Unchanged(scene,correction):original!=null && Rules.StillBound(original,scene,correction))) {
                        var draft=new Step { Op="set",Id=match.Id,Text=match.Value,Why=match.Name,
                            Surface=scene.Surface,RuntimeKey=match.RuntimeKey };
                        var revised=Local.Parse(scene,request,draft,correction.Text);
                        if(revised!=null && revised.Op=="set" && revised.Id==match.Id) {
                            guided.Intent=revised;
                        }
                    }
                    step=GuideReply.Bind(guided.Intent,match);
                    if(step==null || !guided.Anchor.SamePlacement(scene,match) || !guided.Anchor.Unchanged(scene,match) ||
                        !await Task.Run(()=>GuideFieldVisible(scene,match,guided.Anchor,stop),stop)) {
                        Notice(correction!=null
                            ? L("无法核实这次修改。请重新指定字段。","Cannot verify this change. Name the field again.")
                            : L("标注目标不再匹配，或不支持此操作。请重新指定。",
                                "The highlighted target changed or does not support this action. Name it again."),true);
                        return;
                    }
                    stop.ThrowIfCancellationRequested();
                    if(step.Op=="read") {
                        bool changed;
                        if(!Desktop.TransferField(scene,match,true,true) ||
                            (onset!=null && (!onset.Known(match,out changed) || changed))) {
                            Notice(L("无法核实这个字段的内容。","Cannot verify the contents of this field."),true);
                            return;
                        }
                        Reply(match.Name+"   ·   "+(match.Value.Length==0?L("空白","Empty"):match.Value));
                        BeginGuide(scene,match,guided.Anchor);
                        return;
                    }
                } else if (!model && commands.Length>1) {
                    if (turn==0) {
                        if(commands.Length>12) { Notice(L("请分成每组最多 12 步。","Use up to 12 steps per request."),true);return; }
                        plan=commands.Select(c=>Local.Parse(scene,c,null)).ToArray();
                        if(plan.Any(s=>s==null || Rules.Restricted(s,Rules.Bound(scene,s)) ||
                                (!preview && !guide && !driving && Rules.RequiresDrive(s))) ||
                            plan.Take(plan.Length-1).Any(s=>s.Op!="set" && s.Op!="append" && s.Op!="toggle") ||
                            plan.Where(s=>s.Id!=0).GroupBy(s=>s.Id).Any(g=>g.Count()>1)) {
                            Notice(L("无法安全定位每一步。请分别输入，或给要填写的正文加引号。",
                                "Cannot safely match every step. Try separate commands or quote literal text."),true);return;
                        }
                        planStart=scene;
                        if(guide && plan.Length<=TrailPlan.Limit &&
                            plan.All(p=>p.Id>0 && (p.Op=="set" || p.Op=="append" || p.Op=="toggle" || p.Op=="click"))) {
                            foreach(var actionStep in plan)Rules.Validate(scene,actionStep);
                            await BeginTrail(scene,plan.Select(p=>Rules.Bound(scene,p)).ToArray(),plan,stop);
                            return;
                        }
                        progressRows=new TextBlock[plan.Length];
                        var list=new StackPanel();
                        for (int i=0;i<plan.Length;i++) {
                            Rules.Validate(scene,plan[i]);
                            progressRows[i]=Ui.Wrap((i+1)+"     "+Description(scene,plan[i]),13,Ui.Soft);
                            list.Children.Add(progressRows[i].Margin(12,5,12,5));
                        }
                        progressPanel=Ui.Box(list,Ui.Panel,9).Margin(0,4,0,6);
                        feed.Children.Add(progressPanel);
                        if(actionMode=="background" && (demo || CanMonitorInput()))
                            group=LocalSequence.Create(scene,plan);
                        if(driving && Desktop.CompleteControlTree(scene) && CanMonitorInput())
                            group=await Task.Run(()=>LocalSequence.Create(scene,plan,true,Desktop.DriveScope),stop);
                    }
                    step=plan[turn];
                    progressRows[turn].Foreground=Ui.B(Ui.Violet);
                    progressRows[turn].FontWeight=FontWeights.SemiBold;
                    if (!Rules.StillBound(planStart,scene,step) ||
                        (group!=null && group.Approved && !group.Foreground && !group.Matches(scene,turn))) {
                        EndRevisionOffer(job);
                        Notice(L("后续目标已变化，已停止。","A later target changed. Stopped."),true);return;
                    }
                    requireReview=true;
                } else if (!model) {
                    var context=previous;
                    if(correction!=null) {
                        if (pending!=null ? !pending.Unchanged(scene,correction) :
                            original==null || !Rules.StillBound(original,scene,correction)) {
                            Notice(L("正在修改的目标已变化，请重新指定。","The pending field changed. Specify it again."),true);return;
                        }
                        var field=Rules.Bound(scene,correction);
                        context=new Step { Op="set",Id=field.Id,Text=field.Value,Why=field.Name,
                            Surface=scene.Surface,RuntimeKey=field.RuntimeKey };
                    }
                    if(correction==null && await WatchField(scene,request,stop,onset)) return;
                    string item=correction==null?ListRequest(request):null;
                    if(item!=null) {
                        var shown=await FindInList(scene,item,actionMode,stop);
                        if(shown==null)return;
                        listItem=shown;
                        scene=shown.Scene;
                        step=new Step{ Op="click",Id=shown.Visible.Id };
                        requireReview=true;
                    } else {
                        var alternatives=new List<Step>();
                        step=Local.Parse(scene,request,context,correction==null ? null : correction.Text,alternatives);
                        if(selectedId!=0) {
                            step=alternatives.SingleOrDefault(s=>s.Id==selectedId);
                            if((previewed==null && choices==null) || step==null || (choices!=null &&
                                !alternatives.Select(s=>s.Id).OrderBy(id=>id).SequenceEqual(choices.Ids.OrderBy(id=>id)))) {
                                Notice(L("候选目标已变化。","The available choices changed."),true);return;
                            }
                        } else if(alternatives.Count>1) {
                            await Clarify(scene,request,alternatives,actionMode,onset,stop);return;
                        }
                        if(onset!=null && step==null && guide && correction==null) {
                            var suggestion=SpokenCommand.GuideSuggestion(scene,request);
                            if(suggestion!=null && !Rules.Restricted(new Step{Op="set"},suggestion)) {
                                step=new Step{Op="highlight",Id=suggestion.Id,
                                    Why=L("可能是这个字段 · ","Possible field · ")+suggestion.Name};
                            }
                        }
                    }
                    // "Change to ..." inherits the field's verified list,
                    // even after the original highlight has been retired.
                    if(context!=null && context.ListStamp!=null && Local.IsFollowUp(request)) {
                        // Consume even an unresolvable reply. Restoring the
                        // old value later must not revive a failed match.
                        previous=null;
                        var retained=step==null?null:GuideAnchor.Create(scene,step.Id,context.ListStamp);
                        if(retained==null || !await CheckListReply(retained,scene,stop)) {
                            Notice(L("列表或分组已变化，请重新指定输入框。","The list or group changed. Name the field again."),true);
                            return;
                        }
                        guided=new GuidedRequest { Anchor=retained,Intent=step };
                    }
                    if(step==null && Local.IsFollowUp(request)) {
                        Notice(L("找不到仍然有效的上一步，请明确指定目标。","No matching previous step. Name the target again."),true);return;
                    }
                }
                if (step==null) {
                    if(!model && PictureMode(scene,config,request,actionMode)) {
                        await PictureGuide(scene,config,request,actionMode,stop);return;
                    }
                    if(config.Provider=="local") {
                        Notice(L("没有找到唯一匹配的控件。可使用控件名称或编号，复杂任务请在设置里选择模型。",
                            "No unique local match. Try a control name or number, or configure a planner."),true);
                        foreach(var n in scene.Nodes.Where(n=>n.Enabled && (n.Editable || n.Role=="button" || n.Role=="checkbox")).Take(10))
                            feed.Children.Add(Ui.Txt("#"+n.Id+"    "+n.Name,12,Ui.Soft).Margin(19,3,3,0));
                        if(onset!=null && choices==null && correction==null && paired==null)
                            OfferTranscriptEdit(transcript,spokenPhrase,scene,onset);
                        Bottom(); return;
                    }
                    if (!model || approvedSurface!=scene.Surface) {
                        model=true;
                        var endpoint=Planner.Destination(config);
                        string destination=endpoint.GetLeftPart(UriPartial.Authority);
                        var preferences=config.CustomInstructions.Length==0 ||
                            Planner.UseGrounding(config,endpoint,request,actionMode)?null:
                            new InstructionReview(config.CustomInstructions);
                        status.Text=L("等待模型访问授权","Waiting for model permission");
                        bool share=await Ask(L("允许本次任务访问模型？","Allow this model for this task?"),
                            destination+"  ·  "+config.Model+"\n"+WindowScope(scene.Target)+"\n"+
                            L("发送指令、当前任务步骤、标题和控件内容。","Shares the task, steps, window title and control content.")+
                            (config.SendImage?L("包含可用的窗口截图。"," Includes available window images."):""),
                            L("允许本次","Allow once"),stop,instructions:preferences);
                        if(!share) { Notice(L("已取消，未发送。","Canceled before sharing."));return; }
                        config.CustomInstructions=preferences==null?"":preferences.Approved;
                        approvedSurface=scene.Surface;
                        scene=await Snapshot(chosen,config.SendImage,stop);
                        if(scene.Surface!=approvedSurface) throw new InvalidOperationException(L("窗口或标签页已变化，未分享。","Window or tab changed. Sharing canceled."));
                    }
                    if(config.SendImage && scene.Jpeg==null && turn==0)
                        Notice(scene.Sensitive ? L("已隐藏受保护画面，仅使用控件。","Protected image withheld. Using controls only.") :
                            L("画面为空，已改用控件。可还原窗口后重试。","Blank image. Using controls only. Restore the window to retry."),true);
                    status.Text=config.Model+"  ·  "+L("规划中…","Planning…");
                    step=await Task.Run(()=>Planner.NextAsync(config,scene,request,log.ToString(),actionMode,
                        msg=>UI(()=>{if (job!=null && !stop.IsCancellationRequested) status.Text=Short(msg,48);}),stop),stop);
                }
                stop.ThrowIfCancellationRequested();
                if(paired!=null && paired.Command==null && !paired.Matches(scene,step)) {
                    Notice(L("无法核实原窗口中的唯一字段。请重新指定。",
                        "Could not verify the unique field in the paired window. Name the field again."),true);
                    return;
                }
                if(valueReply==null && !model && plan==null &&
                    (paired!=null?paired.Spoken:choices==null?onset!=null:choices.Spoken) &&
                    (step.Op=="set" || step.Op=="append")) {
                    var field=Rules.Bound(scene,step);
                    string heard=guided!=null && correction==null?guided.OriginalValue??step.Text:step.Text;
                    string suggested=step.Op=="set" && (guided==null || correction!=null)
                        ? SpokenCommand.DisplayValue(request,field,heard):step.Text;
                    bool canChoose=CanReviewValue(field,step,heard);
                    if(suggested!=heard && (preview || guide || canChoose)) {
                        if(preview || guide)Notice(L("语音格式建议 · ","Suggested formatting · ")+heard+"  →  "+suggested);
                        step.Text=suggested;
                        if(guided!=null)guided.Intent=step;
                    }
                    if(!guide && canChoose && (!preview || (mode=="preview" && (spokenPhrase>0 || (paired!=null && paired.ArrivalPhrase>0)) &&
                        choices==null && ((guided==null && correction==null) || revisingPreview) && commands.Length==1))) {
                        valueChoice=new SpokenValueChoice(heard,suggested);
                        requireReview=true;
                    }
                }
                Rules.Validate(scene,step);
                if(turn==0 && onset!=null && (plan??new[]{step}).Any(s=>!onset.Unchanged(scene,s))) {
                    Notice(L("说话期间目标字段已变化，请重新核对。","A target field changed during speech. Please review it again."),true);
                    return;
                }
                var node=Rules.Bound(scene,step);
                string choicePrefix="";
                if(numbered) {
                    int ordinal=Array.IndexOf(choices.Ids,selectedId)+1;
                    choicePrefix=L("第 "+ordinal+" 项","Option "+ordinal)+" · ";
                }
                string action=choicePrefix+Description(scene,step);
                if (step.Op=="done" || step.Op=="say") { Reply(action.Length>0?action:L("任务结束","Task finished"));return; }
                if (step.Op=="wait") { await Task.Delay(Math.Max(100,Math.Min(3000,step.Amount)),stop);continue; }
                if (action==prior) { Notice(L("操作重复，已暂停。","Repeated action stopped."),true);return; }
                prior=action;
                string caption=step.Why.Length>0?step.Why:action;
                bool restricted=Rules.Restricted(step,node);
                bool mark=step.Id>0 || step.X>=0;
                if(preview || guide || restricted || !Rules.Writes(step)) {
                    if(model && mark) {
                        var latest=await Snapshot(chosen,step.Id==0,stop);
                        if(!await Task.Run(()=>Desktop.SameMark(scene,latest,step),stop)) {
                            Notice(L("画面或目标已改变。请重新请求标注。","The view changed. Ask for a fresh annotation."),true);
                            return;
                        }
                        stop.ThrowIfCancellationRequested();
                    }
                    bool followable=mark && node!=null && !restricted && !revisingPreview && choices==null && listItem==null &&
                        (guided!=null || ((step.Op=="highlight" || step.Op=="point") &&
                            (model || string.IsNullOrEmpty(step.Why)))) &&
                        GuideReply.Bind(new Step { Op="highlight" },node)!=null;
                    var anchor=!followable?null:guided!=null?guided.Anchor:GuideAnchor.Create(scene,node.Id);
                    if(paired!=null && step.Op=="highlight" && anchor==null) {
                        Notice(L("无法核实高亮目标。","Could not verify the highlight target."),true);return;
                    }
                    if(anchor!=null && guided==null)MakeRoom(scene,node);
                    if(anchor!=null && guided==null && !await Task.Run(()=>Desktop.GuideVisible(scene,node.Id,stop),stop)) {
                        Notice(L("控件可能被遮挡或已变化。请移开遮挡并重新标注。",
                            "The control may be covered or changed. Clear the view and highlight it again."),true);
                        return;
                    }
                    stop.ThrowIfCancellationRequested();
                    if(paired!=null)paired.Check(stop);
                    if(preview && (spokenPhrase>0 || valueReply!=null) && Rules.Writes(step))previous=null;
                    if(mark && anchor==null)Mark(scene,step,caption,8500);
                    if(restricted)Notice(L("敏感操作需要你亲自完成。","This action needs your direct input."),true);
                    else if(guide || preview)Notice(guide?L("指引模式 · 不会操作","Guide only · no input"):L("仅预览 · 未写入","Preview only · no input"));
                    Reply(action);
                    if(step.Why.Length>0) Notice(step.Why);
                    if(anchor!=null) {
                        previous=null;
                        var tracked=BeginGuide(scene,node,anchor,guided==null?null:guided.Hint);
                        if(guided!=null && Rules.Writes(step))OfferGuidedReview(tracked,guided,request);
                    } else if(preview && !restricted && valueChoice!=null) {
                        OfferSpokenPreview(scene,node,spokenPhrase,step,valueChoice,paired:paired,
                            typedOrdinal:valueReply==null?0:valueReply.TypedOrdinal,priorAnchor:guided==null?null:guided.Anchor);
                    } else if (preview && !restricted && Rules.Writes(step) && !live)
                    {
                        var run=Ui.Btn(L("切换到后台并重新预览","Review in Background"),()=>{
                            if(job!=null || recording || target!=chosen) return;
                            SelectMode("background"); Dispatch(request,scene,selectedId,reviewedChoices:choices); },Ui.Panel,Ui.Violet,35);
                        run.HorizontalAlignment=HorizontalAlignment.Left;
                        feed.Children.Add(run.Margin(0,10,0,0)); Bottom();
                    }
                    return;
                }
                if(!driving && Rules.RequiresDrive(step)) {
                    Notice(L("此操作需要接管模式。请切换后重新确认。","This action requires Drive. Switch modes and review again."),true);return;
                }
                if(driving && scene.Sensitive && step.Op=="double") {
                    Notice(L("无法核实整个窗口，已阻止双击。请手动双击，或使用指引模式定位控件。",
                        "Could not verify the entire window. Double-click blocked. Use Guide to locate the control or double-click it yourself."),true);
                    return;
                }
                int reviewSound=voice.OnsetVersion;
                if(paired!=null)paired.Check(stop);
                var reviewOwner=job;
                bool reviewListening=recording && live;
                if(valueReply!=null && !ValueReplyCurrent(valueReply))throw new OperationCanceledException(stop);
                if ((group==null || !group.Approved) && (requireReview || model || prefs.Review || driving || step.Op!="scroll")) {
                    string progress=plan!=null ? (turn+1)+" / "+plan.Length+"   " :
                        model ? L("第 "+(turn+1)+" 步   ","Step "+(turn+1)+"   ") : "";
                    status.Text=progress+(live?L("等待确认 · 可说话或键入改口","Review · speak or type to revise"):
                        L("等待确认 · 输入新指令可改口","Review · type to steer"));
                    string site=null;
                    if(group!=null && group.Foreground && (scene.Target.Name=="msedge" || scene.Target.Name=="chrome")) {
                        site=Desktop.DriveOrigin(scene.Nodes.Single(n=>n.Role=="document").Value);
                        if(site=="file://")site=L("本地文件","Local file");
                    }
                    string scope=WindowScope(scene.Target,site);
                    bool accept;
                    while(true) {
                        if(paired!=null)paired.Check(stop);
                        if(mark) Mark(scene,step,action,60000);
                        try {
                            reviewing=scene; proposal=step; proposalAnchor=guided==null?null:guided.Anchor;
                            proposalPair=paired==null?null:paired.Field;
                            if(proposalPair!=null && proposalAnchor==null)
                                proposalAnchor=GuideAnchor.Create(scene,step.Id);
                            if(group!=null)progressPanel.Visibility=Visibility.Collapsed;
                            string details=group==null ? action+(model && step.Why.Length>0?"\n"+step.Why:"") :
                                string.Join("\n",plan.Select((s,i)=>(i+1)+"    "+Description(scene,s)));
                            if(driving && guided==null && group==null &&
                                (step.Op=="double" || step.Op=="drag" || (step.Op=="click" && step.Id==0))) {
                                string rate=mouseSpeed==PointerSpeed.Fast?L("快","Fast"):
                                    mouseSpeed==PointerSpeed.Normal?L("常规","Normal"):L("慢","Slow");
                                details+="\n"+L("鼠标速度 · ","Mouse speed · ")+rate+
                                    L("。移动鼠标或按键可中断。",". Move the mouse or press a key to stop.");
                            }
                            accept=await Ask(progress+(driving?L("接管","Drive"):L("后台","Background"))+"  ·  "+scope,
                                details,driving?L("允许接管一次","Allow Drive once"):L("确认执行","Run once"),stop,
                                group,null,driving,valueChoice:valueChoice,paired:paired!=null,numberedChoice:numbered?choices:null);
                        } finally {
                            if(progressPanel!=null)progressPanel.Visibility=Visibility.Visible;
                            reviewing=null; proposal=null; proposalAnchor=null; proposalPair=null; Unmark();
                        }
                        if(accept || valueChoice==null || (!valueChoice.Edit && valueChoice.Next==null))break;
                        step=await ReviseSpokenValue(chosen,scene,step,valueChoice,guided,reviewSound,stop,paired);
                        if(step==null) { previous=null;return; }
                        action=choicePrefix+Description(scene,step);
                        valueChoice.Revised=true;
                        valueChoice.Edit=false;
                        valueChoice.Next=null;
                    }
                    if(!accept) {previous=null;Notice(L("已取消本步。","Step canceled."));return;}
                    if(group!=null && !group.Approved)group=null;
                    if(group!=null)approvalSound=reviewSound;
                    if(group!=null && group.Foreground)
                        sequenceAuthority=DriveAuthority(reviewOwner,stop,reviewSound,reviewListening,spokenPhrase);
                }
                stop.ThrowIfCancellationRequested();
                if(paired!=null)paired.Check(stop);
                if((driving || group!=null) && !takeover.Armed)throw new OperationCanceledException(stop);
                Receipt receipt;
                try {
                    int index=turn;
                    Func<Shot,bool> guard=null;
                    if(numbered)guard=s=>Desktop.ChoicesVisible(s,choices,stop,selectedId);
                    if(paired!=null || guided!=null)guard=s=>
                        (paired==null || paired.Matches(s,step)) && (guided==null || GuideStillValid(s,guided,step,stop));
                    var progress=sequenceProgress;
                    bool countdown=group!=null && CountFinalClick(group,index);
                    if(group!=null) {
                        progress.Begin(index);
                        guard=s=>group.Matches(s,index) && (!countdown || Desktop.GuideVisible(s,step.Id,stop));
                        if(countdown) {
                            MakeRoom(scene,node);
                            if(!await Task.Run(()=>guard(scene),stop))throw CountdownLost();
                            stop.ThrowIfCancellationRequested();
                        }
                        Mark(scene,step,action,countdown?9000:5000);
                        status.Text=(turn+1)+" / "+group.Count+L("   移动鼠标或按键可中断","   Move or type to stop");
                        if(turn>0) {
                            if(countdown)await BeforeFinalClick(chosen,group.Count,guard,stop);
                            else await Task.Delay(650,stop);
                            // Speech detaches the lease before it cancels the token.
                            if(!takeover.Armed)throw new OperationCanceledException(stop);
                            stop.ThrowIfCancellationRequested();
                        }
                    }
                    if(group!=null && group.Foreground) {
                        // The native path reads and verifies the whole plan on
                        // its worker before activating or changing focus.
                        receipt=await Task.Run(()=>Desktop.ExecuteFocused(scene,step,index==0?0:plan[index-1].Id,stop,
                            (s,prefix)=>group.MatchesStep(step,index) && (prefix==null?group.Matches(s,index):
                                group.MatchesPartial(s,index,prefix)),progress.Sending,sequenceAuthority),stop);
                        progress.Finish(receipt.Verified);
                    } else {
                        var current=await Snapshot(chosen,false,stop,paired!=null);
                        if(paired!=null)paired.Check(stop);
                        if (!Rules.StillBound(scene,current,step) ||
                            (guard!=null && !(guided==null && !numbered && !countdown?guard(current):await Task.Run(()=>guard(current),stop)))) {
                            EndRevisionOffer(job);
                            Notice(L("窗口或控件已变化，请重新预览。","Target changed. Preview again."),true);return;
                        }
                        if(group!=null) {
                            var owner=job;
                            var next=PrepareRevision(scene,group,index,step);
                            receipt=await Task.Run(()=>BackgroundStep(scene,step,guard,owner,progress,next,approvalSound),stop);
                        } else {
                            status.Text=L("正在执行…","Working…");
                            // Audio can revoke an edit before its onset reaches
                            // the dispatcher. Check again at the actual write.
                            Func<bool> editAllowed=null;
                            Action signal=null;
                            if(numbered) {
                                Func<bool> valid=()=>choices.Active && !choices.Obscured && voice.OnsetVersion==choices.AnswerSound;
                                if(step.Op=="set" || step.Op=="append")editAllowed=valid;
                                signal=()=>{ if(!valid())throw new OperationCanceledException(stop); };
                            } else if(paired!=null)editAllowed=paired.CanWrite;
                            else if(valueReply!=null)
                                editAllowed=()=>voice.OnsetVersion==valueReply.Sound && voice.CommandSession(valueReply.Phrase);
                            else if(onset!=null || live) {
                                if(step.Op=="set" || step.Op=="append")
                                    editAllowed=()=>voice.OnsetVersion==reviewSound;
                                else if(guided!=null)
                                    signal=()=>{ if(voice.OnsetVersion!=reviewSound)throw new OperationCanceledException(stop); };
                            }
                            bool drive=driving && guided==null;
                            Action authority=drive?DriveAuthority(reviewOwner,stop,reviewSound,reviewListening,spokenPhrase):null;
                            if(drive) {
                                if(numbered) {
                                    var checkDrive=authority;
                                    var checkChoice=signal;
                                    authority=()=>{ checkDrive();checkChoice(); };
                                }
                                signal=authority;
                                // Classic edits can block while selecting text. Recheck
                                // the same authority after selection as well as before it.
                                if(step.Op=="set" || step.Op=="append") {
                                    var allowed=editAllowed;
                                    editAllowed=()=>{ authority();return allowed==null || allowed(); };
                                }
                            }
                            if(guided!=null)step.ListStamp=guided.Anchor.ListStamp;
                            receipt=await Task.Run(()=>Desktop.Execute(scene,step,drive,stop,guard,listItem,signal,
                                editAllowed,mouseSpeed,authority,paired!=null),stop);
                        }
                    }
                } finally {
                    if(driving && !model && group==null)takeover.Disarm();
                    if(group!=null)Unmark();
                }
                stop.ThrowIfCancellationRequested();
                if(plan==null) Notice(action);
                else if(receipt.Verified) {
                    progressRows[turn].Foreground=Ui.B(Ui.Mint);
                    progressRows[turn].Text="✓    "+action;
                }
                string detail=receipt.Detail;
                if (receipt.Verified && Ui.Chinese) detail=step.Op=="set" || step.Op=="append" ? "已读回并核对文字。" : "已核对操作结果。";
                if (!receipt.Verified && Ui.Chinese) detail="指令已发出，请检查目标窗口。";
                if(!receipt.Verified) Notice(detail,true);
                else if(plan==null || turn==plan.Length-1) Reply(detail);
                if(!model) {
                    previous=Desktop.FollowUp(scene,step,receipt);
                    if (plan!=null && turn+1<plan.Length) {
                        if (!receipt.Verified) {
                            Notice(L("结果未核实，后续步骤已停止。","Unverified result. Remaining steps stopped."),true);return;
                        }
                        continue;
                    }
                    return;
                }
                log.AppendLine(action+" => "+receipt.Detail);
                if(!receipt.Verified) return;
                await Task.Delay(170,stop);
            }
            Notice(L("已达到 12 步上限。","Reached the 12-step limit."),true);
        }
    }
}
