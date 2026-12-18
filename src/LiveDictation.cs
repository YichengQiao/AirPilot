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
        // Each phrase has one replaceable transcript slot. Only the current
        // phrase can write, even if the next one has finished recording.
        sealed class DictationSession
        {
            internal int Number=1,Total=1;
            internal bool Continuous;
            internal DictationSession Next;
            internal string Prefix;
            internal readonly DictationText Text=new DictationText();
            internal int Phrase;
            internal string Pending;
            internal volatile bool Captured,Final;
            internal bool Attempted,Verified,Released,Writing;
            internal readonly System.Diagnostics.Stopwatch DraftClock=new System.Diagnostics.Stopwatch();
            internal TextBlock State,Transcript,Progress;
            internal TaskCompletionSource<bool> Signal=new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            internal void Offer(string value)
            {
                Pending=value;
                Signal.TrySetResult(true);
            }
            internal string Take()
            {
                var text=Pending;
                Pending=null;
                Signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return text;
            }
        }
        DictationSession dictation;
        partial void OnDictationVerified(bool final,string text);

        DictationSession SpokenPart(int phrase)
        {
            var d=dictation;
            if(d==null || phrase<=0)return null;
            if(!d.Continuous)return phrase==1?d:null;
            if(phrase==d.Number)return d;
            return phrase==2 && (d.Captured || d.Final)?d.Next:null;
        }

        void DictationBegan(int phrase)
        {
            var d=SpokenPart(phrase);
            if(d==null || d.Phrase!=0 || !takeover.Armed) { CancelTask();return; }
            d.Phrase=phrase;
            d.State.Text=d.Number==2?L("正在听写第 2 句","Listening to phrase 2"):L("正在听写","Listening to your phrase");
        }

        void DictationClosed(int phrase)
        {
            var d=SpokenPart(phrase);
            if(d==null || !d.Continuous || d.Phrase!=phrase || d.Captured) { CancelTask();return; }
            d.Captured=true;
            if(d.Next!=null) {
                d.State.Text=L("第 2 句 · 可以说话了","Phrase 2 · speak now");
                d.Transcript.Text=L("请说第二句。","Say your second phrase.");
            } else d.State.Text=L("正在结束收音","Finishing capture");
            Refresh();
        }

        void DictationPartial(int phrase,string text)
        {
            var d=SpokenPart(phrase);
            if(d==null || d.Captured || d.Final || !recording || !takeover.Armed || phrase!=d.Phrase)return;
            if(DictationText.IsHalt(text)) { Stop();return; }
            d.Transcript.Text=Short(text,155);
            var next=d.Text.Preview(text);
            if(next!=null)d.Offer(next);
        }

        void DictationFinal(int phrase,string text)
        {
            var d=SpokenPart(phrase);
            if(d==null || d.Final || !takeover.Armed || phrase!=d.Phrase ||
                (d!=dictation && !dictation.Final)) { CancelTask();return; }
            var value=DictationText.Final(text);
            if(value==null) { Stop();return; }
            d.Final=true;
            if(d.Next==null) {
                CloseLiveAudio();
                d.State.Text=L("正在核对整句","Checking the full phrase");
                d.Transcript.Text=Short(value,155);
            }
            d.Offer(value);
            Refresh();
        }

        async Task Dictate(Target chosen,string name,int id,string actionMode,Shot prior,Desktop.SpeechView onset,
            CancellationTokenSource source,int count)
        {
            var stop=source.Token;
            if((count!=1 && count!=2) || (id==0 && name==null) || actionMode=="drive" || (calc!=null && calc.Owns(chosen))) {
                Notice(L("请在后台指定一个空白文本框，例如「听写到备注」。",
                    "Choose one empty text field in Background. Try “Dictate into Notes”."),true);return;
            }
            var scene=await Snapshot(chosen,false,stop);
            stop.ThrowIfCancellationRequested();
            var fields=scene.Nodes.Where(n=>Desktop.DictationCandidate(scene,n)).ToList();
            Node field=null;
            if(id<0 && fields.Count>0) {
                field=await TransferChoice(L("请选择听写用的空白字段","Choose an empty field for dictation"),fields,
                    n=>n.Name,n=>"Dictation field "+n.Id,stop);
                if(field==null)return;
            } else if(id>0) {
                if(prior!=null && Rules.StillBound(prior,scene,new Step { Op="set", Id=id }))
                    field=fields.SingleOrDefault(n=>n.Id==id);
            } else if(id==0) {
                field=fields.SingleOrDefault(n=>string.Equals(n.Name,name,StringComparison.OrdinalIgnoreCase));
            }
            bool changed;
            if(field==null || (onset!=null && (!onset.SameWindow(scene) || !onset.Known(field,out changed) || changed))) {
                Notice(L("没有核实到唯一的空白字段。请选择可见的空白文本框。",
                    "No unique empty field verified. Choose a visible empty text box."),true);return;
            }
            MakeRoom(scene,field);
            if(!await Task.Run(()=>Desktop.GuideVisible(scene,field.Id,stop),stop)) {
                Notice(L("请先让整个目标字段可见，再重试。","Make the entire field visible and try again."),true);return;
            }
            stop.ThrowIfCancellationRequested();
            // The review may take 60s, followed by a fresh field check and
            // the 35s dictation. A stale overlay never extends either deadline.
            ShowLayer(Overlay.Follow(scene,field,field.Name,actionMode=="background"?105000:60000));
            if(actionMode!="background") {
                Notice(L("听写目标为「"+field.Name+"」。切换后还需确认，才会开启麦克风并写入。",
                    "Dictation target · "+field.Name+". Review in Background before enabling the microphone and writing."));
                int sequence=dispatchSequence;
                var button=Ui.Btn(L("切换到后台并核对","Review in Background"),delegate {
                    if(job!=null || target!=chosen || sequence!=dispatchSequence || input.Text.Length>0)return;
                    SelectMode("background");
                    Dispatch(count==2?L("听写两句","Dictate two phrases"):L("实时听写","Live dictation"),
                        scene,dictationId:field.Id,dictationCount:count);
                },Ui.Panel,Ui.Violet,34,12);
                button.HorizontalAlignment=HorizontalAlignment.Left;
                feed.Children.Add(button.Margin(0,8,0,0));Bottom();return;
            }
            var route=CurrentVoiceRoute(true);
            string recognizer=route.ReviewedRecognizer();
            if(recognizer==null) {
                Unmark();
                Notice(L("请使用本机语音启动器或已安装的 Windows 识别器。",
                    "Use the local speech launcher or an installed Windows speech recognizer."),true);return;
            }
            string origin=scene.Nodes.Where(n=>n.Role=="document").Select(n=>Desktop.DriveOrigin(n.Value))
                .FirstOrDefault(s=>s!=null);
            string location=WindowId(scene.Target,origin);
            try {
                string title=count==2 && route.CanPair?L("允许在「"+field.Name+"」听写两句？两句之间麦克风保持开启。",
                    "Dictate two phrases into "+field.Name+"? The microphone stays on between phrases."):
                    count==2?L("允许用麦克风在「"+field.Name+"」连续听写两句？",
                    "Allow two spoken phrases directly into "+field.Name+"?"):
                    L("允许用麦克风实时写入「"+field.Name+"」一句？","Allow one spoken phrase directly into "+field.Name+"?");
                string note=count==2 && route.CanPair?L("第一句后请停顿约 0.8 秒，再说第二句。共 35 秒，合计最多 512 个 UTF-16 单元。页面可见草稿。移动鼠标或按键会停止，已写文字保留。",
                    "Pause about 0.8 seconds after phrase 1. Both phrases share 35 seconds and 512 UTF-16 units. The app sees drafts. Move or type to stop and keep edits."):
                    count==2?L("第一句核对后自动重新收音，请等第二句提示。共 35 秒，合计最多 512 个 UTF-16 单元。页面可见草稿。移动鼠标或按键会停止，已写文字保留。",
                    "The microphone reopens after phrase 1 is verified. Wait for the next prompt. Both phrases share 35 seconds and 512 UTF-16 units. The app sees drafts. Move or type to stop and keep edits."):
                    L("稳定的片段会先写入，再按整句修正。页面能看到草稿。移动鼠标或按键会停止，已写文字保留。最长 35 秒。",
                    "Writes drafts, then corrects the full phrase. The app can see drafts. Move or type to stop and keep edits. Up to 35 seconds.");
                if(!await Ask(title,location+"\n"+recognizer+"\n"+note,
                    count==2?L("允许听写两句","Dictate two phrases"):L("允许听写一句","Dictate one phrase"),stop,liveInput:true)) {
                    Notice(L("已取消听写，未写入。","Dictation canceled. No text entered."));return;
                }
                stop.ThrowIfCancellationRequested();
                if(!takeover.Armed || overlay==null || !overlay.InPlace || !overlay.Painted)
                    throw new OperationCanceledException(stop);
                // Never reinterpret command audio queued before approval.
                CloseLiveAudio();
                status.Text=L("正在复核空白字段…","Checking the empty field…");
                var write=await LiveInputWork(token=>Desktop.Dictation(scene,field,token),stop);
                stop.ThrowIfCancellationRequested();
                if(overlay==null || !overlay.InPlace || !overlay.Painted || input.Text.Length!=0)
                    throw new OperationCanceledException(stop);
                await RecordDictation(chosen,scene,field,write,source,route,count);
            } finally { takeover.Disarm();Unmark(); }
        }

        async Task RecordDictation(Target chosen,Shot scene,Node field,Desktop.DictationWriter write,
            CancellationTokenSource source,VoiceRoute route,int count)
        {
            var stop=source.Token;
            var d=new DictationSession { Total=count,Continuous=count==2 && route.CanPair };
            var group=new StackPanel();
            d.State=Ui.Txt(count==2?L("第 1 句 · 可以说话了","Phrase 1 · speak now"):L("可以说话了","Speak now"),14,Ui.Mint,true);
            d.Transcript=Ui.Wrap(d.Continuous?L("两句之间停顿约 0.8 秒。","Pause about 0.8 seconds between phrases."):
                count==2?L("请说第一句，停顿后等第二句提示。","Say the first phrase, then wait for the next prompt."):
                L("请说一句要写入的正文。","Say one phrase to enter."),15,Ui.Ink);
            d.Progress=Ui.Wrap(L("移动鼠标或按键会停止听写。","Move the mouse or type to stop."),12,Ui.Soft);
            group.Children.Add(Ui.LineUp(null,Ui.Btn(L("停止听写","Stop dictation"),Stop,Ui.Line,Ui.Ink,29,10),d.State));
            group.Children.Add(Ui.Txt(field.Name,12,Ui.Violet,true).Margin(0,4,0,4));
            group.Children.Add(d.Transcript);
            group.Children.Add(d.Progress.Margin(0,8,0,0));
            var card=Ui.Box(group,Ui.Panel,12,"#385653");
            card.Padding=new Thickness(13,9,13,12);
            feed.Children.Add(card.Margin(0,5,0,2));
            if(d.Continuous)d.Next=new DictationSession { Number=2,Total=count,Continuous=true,
                State=d.State,Transcript=d.Transcript,Progress=d.Progress };
            dictationSurface=scene.Surface;
            dictation=d;
            try {
                source.CancelAfter(35000);
                StartVoice(true,null,route);
                // This predicate is also checked by the native worker after
                // its last UIA call. Only read thread-safe state here.
                Func<bool> authorized=()=>takeover.Owns(source) && !source.IsCancellationRequested;
                Bottom();
                var canceled=Task.Delay(Timeout.Infinite,stop);
                while(true) {
                    await Task.WhenAny(canceled,d.Signal.Task);
                    stop.ThrowIfCancellationRequested();
                    var fragment=d.Take();
                    // Keep the first draft immediate. Coalesce later drafts so
                    // autosaving pages receive fewer edits. A final, a newer
                    // preview or a stop wakes the consumer without queuing.
                    if(d.Continuous && !d.Final && d.DraftClock.IsRunning) {
                        int remaining=700-(int)d.DraftClock.ElapsedMilliseconds;
                        if(remaining>0) {
                            await Task.WhenAny(d.Signal.Task,Task.Delay(remaining,stop));
                            stop.ThrowIfCancellationRequested();
                            if(d.Signal.Task.IsCompleted)continue;
                        }
                    }
                    if(!authorized() || target!=chosen ||
                        overlay==null || !overlay.InPlace || input.Text.Length!=0)throw new OperationCanceledException(stop);
                    bool final=d.Final;
                    var writing=d;
                    Func<bool> draftCurrent=()=>!writing.Captured && !writing.Final && !writing.Text.Frozen &&
                        (writing.Continuous?voice.DictationAccepting(writing.Number):voice.DictationOpen);
                    // Once the source closes, skip any queued hypothesis.
                    // Only the full transcript should initiate a new write.
                    if(!final && !draftCurrent())continue;
                    // A buffered second phrase only acquires its prefix here,
                    // after the exact first value has been read back twice.
                    if(d.Number==2 && string.IsNullOrEmpty(d.Prefix))throw new OperationCanceledException(stop);
                    var text=d.Number==1?fragment:DictationText.Join(d.Prefix,fragment);
                    if(text==null) {
                        if(!final)continue;
                        Stop();
                        Notice(L("两句合并后超长或包含无法写入的内容，请检查字段。",
                            "The combined text is too long or contains unsupported characters. Check the field."),true);
                        return;
                    }
                    bool attempted=d.Attempted;
                    d.Attempted=true;
                    if(d.Continuous && !final)d.DraftClock.Restart();
                    d.Writing=true;
                    var receipt=await LiveInputWork(token=>write(text,token,final?null:draftCurrent,authorized),stop);
                    d.Writing=receipt!=null && !receipt.Verified;
                    if(!final && receipt==null) {
                        d.Attempted=attempted;
                        continue;
                    }
                    if(!receipt.Verified)break;
                    OnDictationVerified(final,text);
                    if(final) {
                        if(d.Number<d.Total) {
                            if(text.Length>=512) {
                                Notice(L("第一句已用完字段长度，请检查内容。","Phrase 1 reached the text limit. Check the field."),true);
                                break;
                            }
                            // An equal value is a read-only recheck. Never promote
                            // queued speech if the user or app changed the field.
                            if(!d.Continuous)d.State.Text=L("正在核对第一句…","Checking phrase 1…");
                            if(!authorized())throw new OperationCanceledException(stop);
                            var confirm=await LiveInputWork(token=>write(text,token,null,authorized),stop);
                            if(!confirm.Verified || (!d.Continuous && !voice.CaptureReleased) || !authorized() || quitting || target!=chosen ||
                                overlay==null || !overlay.InPlace || !overlay.Painted || input.Text.Length!=0)
                                throw new OperationCanceledException(stop);
                            d.Verified=true;
                            d=d.Next??new DictationSession { Number=2,Total=count,State=d.State,
                                Transcript=d.Transcript,Progress=d.Progress };
                            d.Prefix=text;
                            dictation=d;
                            if(d.Phrase==0) {
                                d.State.Text=L("第 2 句 · 可以说话了","Phrase 2 · speak now");
                                d.Transcript.Text=L("请说第二句。","Say your second phrase.");
                            }
                            d.Progress.Text=L("已核对第一句 · ","Phrase 1 verified · ")+Short(text,55);
                            if(!d.Continuous)StartVoice(true,null,route);
                            Bottom();
                            continue;
                        }
                        d.Verified=true;
                        previous=new Step {Op="set",Id=field.Id,Text=text,Why=field.Name,
                            RuntimeKey=field.RuntimeKey,Surface=scene.Surface};
                        break;
                    }
                    d.Progress.Text=L("已核对草稿 · ","Draft verified · ")+Short(text,55);
                }
            } catch(InvalidOperationException) {
                if(!d.Attempted)throw;
            } finally {
                CloseLiveAudio();
                dictation=null;
                dictationSurface=null;
                feed.Children.Remove(card);
                if(!quitting && (d.Attempted || d.Number>1) && !d.Verified)
                    Notice(L("听写未完成。请检查已写内容，不会自动覆盖或重试。",
                        "Dictation incomplete. Check any text already entered. No automatic retry."),true);
            }
            if(d.Verified && count==2)Notice(L("已写入「"+field.Name+"」并核对两句。麦克风已关闭。",
                "Both phrases verified in "+field.Name+". Microphone stopped."));
            else if(d.Verified)Notice(L("已写入「"+field.Name+"」并核对整句。麦克风已关闭。",
                "Full phrase verified in "+field.Name+". Microphone stopped."));
        }
    }
}
