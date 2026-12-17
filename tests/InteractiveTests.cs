using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal static class TestHost
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Preferences.Isolated = true;
            bool cn=args.Contains("--zh");
            bool dictate=args.Contains("--dictation-only");
            if(!dictate && args.Contains("--speech"))return SpokenDesktop.Run(cn);
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            int status=1;
            var settings=new Preferences { Chinese=cn };
            VoiceInput silent=null;
            Func<int> captureTransitions=null;
            if(dictate) {
                // The fixture only supplies zero frames. No audio is queued,
                // so VAD never sends a request to the configured endpoint.
                var source=new SpokenDesktop { KeepAlive=true };
                int transitions=0;
                captureTransitions=()=>Volatile.Read(ref transitions);
                silent=new VoiceInput((send,stop,live)=>{
                    Interlocked.Increment(ref transitions);
                    try { source.Capture(send,stop,live); }
                    finally { Interlocked.Increment(ref transitions); }
                });
                settings=Program.StartupPreferences(new[]{"--offline","--speech-only","--bilingual",cn?"--zh":"--en"});
                if(!Preferences.Isolated || settings.Provider!="local" || settings.Profiles.Count!=0 ||
                    settings.Chinese!=cn || !settings.Bilingual || settings.PreferWindowsSpeech ||
                    settings.KeepHistory || settings.AllowBridge || settings.Speak || settings.History.Count!=0)
                    throw new Exception("Speech-only launcher did not isolate the local command session.");
            }
            var window=new Cockpit(settings,true,silent);
            if(dictate)window.Topmost=false;
            window.Loaded+=async delegate {
                try {
                    await window.Exercise(cn,args.Contains("--speech-view"),args.Contains("--guide-only"),captureTransitions,args.Contains("--trail-only"));
                    Console.WriteLine("PASS desktop workflow");
                    status=0;
                } catch(Exception e) { Console.WriteLine(e); }
                finally { window.Quit(); app.Shutdown(); }
            };
            app.Run(window);
            return status;
        }
    }
    internal sealed partial class Cockpit
    {
        string folder;
        static void Check(bool ok,string description)
        {
            if(!ok)throw new Exception("FAIL "+description);
            Console.WriteLine("OK "+description);
        }
        static async Task Until(Func<bool> condition)
        {
            for(int i=0;i<140;i++) { if(condition())return;await Task.Delay(50); }
            throw new TimeoutException("UI state timeout.");
        }
        async Task Snap(string name)
        {
            await Task.Delay(160);
            Ui.ToPng(frame,Path.Combine(folder,name+".png"),2);
            if(overlay!=null && overlay.IsVisible)
                Ui.ToPng(overlay,Path.Combine(folder,name+"-overlay.png"),1.25);
            if(target!=null && Desktop.Current(target)) {
                var shot=await Snapshot(target,true,CancellationToken.None);
                if(shot.Jpeg!=null)File.WriteAllBytes(Path.Combine(folder,name+"-app.jpg"),shot.Jpeg);
            }
        }
        static IEnumerable<DependencyObject> Visuals(DependencyObject obj)
        {
            if(obj==null)yield break;
            yield return obj;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                foreach(var child in Visuals(VisualTreeHelper.GetChild(obj,i)))yield return child;
        }
        void Accept()
        {
            var b=Visuals(feed).OfType<Button>().FirstOrDefault(btn=>btn.Content as string==L("确认执行","Run once"));
            Check(b!=null,"Review action accessible");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task SendExample(string text)
        {
            input.Text=text; send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null || decision!=null);
            await Task.Delay(100);
        }
        Button GroupButton()
        {
            return Visuals(feed).OfType<Button>().SingleOrDefault(b=>b.Content as string==L("执行全部 2 步","Run all 2"));
        }
        async Task StartGroup(string request)
        {
            await SendExample(request);
            var b=GroupButton();
            Check(decision!=null && b!=null,"Both commands offered as one explicit approval");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>takeover.Armed && status.Text.StartsWith("2 / 2"));
        }
        async Task BatchControl()
        {
            string title=L("标题","Title"), notes=L("备注","Notes");
            Func<Task<Shot>> read=()=>Snapshot(target,false,CancellationToken.None);
            string both=L("在标题填入 East，然后在备注填入 West","Fill Title with East, then fill Notes with West");
            string save=L("在标题填入 North，然后点击保存","Fill Title with North, then click Save");
            SelectMode("background");
            await SendExample(both);
            await Snap("whole-plan");
            var stale=GroupButton();
            Check(stale!=null,"Review shows full plan");
            Stop();await Until(()=>job==null);
            await SendExample(both);
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!takeover.Armed && !decision.Task.IsCompleted,"Expired group button cannot authorize a new run");
            GroupButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>takeover.Armed && status.Text.StartsWith("2 / 2"));
            takeover.Observe(false,512,Desktop.InputTag);
            takeover.Observe(true,256,Desktop.InputTag);
            takeover.Observe(true,257,0);
            takeover.Observe(false,514,0);
            Check(takeover.Armed && !job.IsCancellationRequested,"Own pointer events and key/button releases ignored");
            await Until(()=>job==null);
            var result=await read();
            Check(!takeover.Armed && Local.Find(result,title,true).Value=="East" && Local.Find(result,notes,true).Value=="West",
                "Whole plan completed once without a second approval");
            await SendExample(save);
            var original=await read();
            var change=new Step{Op="set",Id=Local.Find(original,title,true).Id,Text="User revision"};
            await Task.Run(()=>Desktop.Execute(original,change,false,CancellationToken.None));
            GroupButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null);
            Check(Local.Find(await read(),title,true).Value=="User revision","Changed first field invalidates group approval");
            await StartGroup(save);
            var before=job;
            takeover.Observe(false,512,0);
            Check(before.IsCancellationRequested,"Mouse move signals cancellation in the input callback");
            await Until(()=>job==null);
            await Task.Delay(5000);
            result=await read();
            Check(!takeover.Armed && Local.Find(result,title,true).Value=="North" &&
                !result.Nodes.Any(n=>n.Name.Contains("·  2")),"Mouse takeover suppressed Save for five seconds");
            var edit=new Step{Op="set",Id=Local.Find(result,notes,true).Id,Text="Keep"};
            await Task.Run(()=>Desktop.Execute(result,edit,false,CancellationToken.None));
            await StartGroup(both);
            takeover.Observe(true,256,0);
            await Until(()=>job==null);
            await Task.Delay(5000);
            result=await read();
            Check(Local.Find(result,title,true).Value=="East" && Local.Find(result,notes,true).Value=="Keep",
                "Key takeover suppressed the second write for five seconds");
            await StartGroup(both);
            recording=live=true;
            HearPartial(L("在标题填入南","Fill Title with South"));
            await Until(()=>job==null);
            Check(live && Local.Find(await read(),notes,true).Value=="Keep","Speaking interrupts a batch without committing a hypothesis");
            Stop();
            await StartGroup(save);
            var changed=await read();
            await Task.Run(()=>Desktop.Execute(changed,change,false,CancellationToken.None));
            await Until(()=>job==null);
            result=await read();
            Check(Local.Find(result,title,true).Value=="User revision" && !result.Nodes.Any(n=>n.Name.Contains("·  2")),
                "Edited first result invalidates the later Save");
            await SendExample(save);
            GroupButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null);
            await Task.Delay(350);
            Check((await read()).Nodes.Any(n=>n.Name.Contains("·  2")),"Only the uninterrupted plan invoked Save, exactly once");
        }
        async Task Steering()
        {
            string title=L("标题","Title"), notes=L("备注","Notes");
            Func<Task<Shot>> read=()=>Snapshot(target,false,CancellationToken.None);
            var start=await read();
            string initial=Local.Find(start,title,true).Value, oldNotes=Local.Find(start,notes,true).Value;
            string chain=L("在标题填入会议，然后在备注填入九点","Fill Title with Meeting, then fill Notes with Nine");
            SelectMode("preview");
            await SendExample(chain);
            var preview=await read();
            Check(decision==null && overlay!=null && Local.Find(preview,title,true).Value==initial &&
                Local.Find(preview,notes,true).Value==oldNotes,"Multi-step preview is read-only");
            SelectMode("background");
            await SendExample(chain);
            Check(decision!=null && proposal.Text==L("会议","Meeting"),"First step only");
            var old=decision;
            input.Text=L("改成例会","Change to Sync");
            var clock=Stopwatch.StartNew();
            Submit(true);
            await Until(()=>decision!=null && decision!=old);
            Check(old.Task.Status==TaskStatus.RanToCompletion && !await old.Task && proposal.Text==L("例会","Sync") &&
                Local.Find(await read(),title,true).Value==initial,"Typed correction supersedes pending action");
            Console.WriteLine("Steer to fresh review {0} ms",clock.ElapsedMilliseconds);
            Accept();await Until(()=>job==null);
            var result=await read();
            Check(Local.Find(result,title,true).Value==L("例会","Sync") &&
                Local.Find(result,notes,true).Value==oldNotes,"Steering dropped the old queue");
            await SendExample(chain);
            old=decision; Accept();
            await Until(()=>decision!=null && decision!=old);
            Check(proposal.Text==L("九点","Nine") && Local.Find(await read(),title,true).Value==L("会议","Meeting"),
                "Fresh review for step two after verified write");
            await Snap("second-step");
            Accept();await Until(()=>job==null);
            Check(Local.Find(await read(),notes,true).Value==L("九点","Nine"),"Two-step write verified");
            await SendExample(L("在备注填入「先记录，然后保存」","Fill Notes with “write then save”"));
            Check(decision!=null && proposal.Text==L("先记录，然后保存","write then save"),"Quoted connector remains literal");
            Stop();await Until(()=>job==null);
            await SendExample(L("在标题填入无效，然后点击不存在","Set Title to Wrong, then click Missing"));
            Check(decision==null && Local.Find(await read(),title,true).Value==L("会议","Meeting"),
                "Invalid second step refuses entire sequence");
            recording=live=true;
            SpeechBegan(1);
            await heardViews[1];
            HearPartial(L("在标题填入草稿","Fill Title with Draft"));
            await Until(()=>overlay!=null);
            Check(job==null && decision==null && Local.Find(await read(),title,true).Value==L("会议","Meeting"),
                "Live hypothesis marks without dispatch");
            HearPartial(L("停止","Stop"));
            Check(!live && overlay==null,"Spoken interruption clears hint");
            await SendExample(L("在备注填入周五九点","Fill Notes with Friday at nine"));
            old=decision;
            input.Text=L("改到十点","Change to Friday at ten"); Submit(true);
            await Until(()=>decision!=null && decision!=old);
            Check(proposal.Text==L("周五十点","Friday at ten"),"Revise the pending text, not the old field value");
            Stop();await Until(()=>job==null);
            await SendExample(L("在标题填入跳过，然后按下ctrl+a","Fill Title with Skip, then press ctrl+a"));
            Check(job==null && decision==null,"Reject a later Drive-only step before writing");
            await SendExample(L("点击保存","Click Save"));
            input.Text=L("改成忽略","Change to Ignore"); Submit(true);
            await Until(()=>job==null);
            Check(decision==null && Local.Find(await read(),title,true).Value==L("会议","Meeting"),
                "An unrelated review cannot redirect a correction");
            input.Clear();
            SelectMode("preview");
            await SendExample(L("在标题填入旧指令","Fill Title with Stale"));
            var rerun=Visuals(feed).OfType<Button>().Single(b=>b.Content as string==L("切换到后台并重新预览","Review in Background"));
            var first=await read();
            var update=new Step{Op="set",Id=Local.Find(first,title,true).Id,Text="Edited"};
            await Task.Run(()=>Desktop.Execute(first,update,false,CancellationToken.None));
            rerun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null || decision!=null);
            Check(decision==null && Local.Find(await read(),title,true).Value=="Edited","Stale preview cannot queue a new approval");
            string watch=L("等标题变化后，读出新值","Watch Title to change");
            Dispatch(watch);
            await Until(()=>status.Text.Contains(L("正在等待变化","Watching for a change")));
            var current=await read();
            update.Text="Signal 42";
            await Task.Run(()=>Desktop.Execute(current,update,false,CancellationToken.None));
            await Until(()=>job==null);
            Check(overlay!=null && Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.EndsWith("Signal 42")),
                "Local watch reports the new value");
            Dispatch(watch);
            await Until(()=>status.Text.Contains(L("正在等待变化","Watching for a change")));
            Stop(); await Until(()=>job==null);
            Check(overlay==null && decision==null,"Stopped watch leaves no pending action");
        }
        // Simulate the interval between VAD onset and the final transcript.
        // Only the standalone practice process receives background UIA edits.
        async Task SpeechOnsetChecks()
        {
            string title=L("标题","Title");
            string watch=L("等标题变化后，读出新值","Watch Title to change");
            string edit=L("在标题填入草稿","Fill Title with Draft");
            string changed=L("说话期间目标字段已变化","target field changed during speech");
            Func<Task<Shot>> read=()=>Snapshot(target,false,CancellationToken.None);
            Func<string,bool> reports=text=>Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(text));
            Func<string,Task> revise=async value=>{
                var shot=await read();
                var step=new Step { Op="set", Id=Local.Find(shot,title,true).Id, Text=value };
                var receipt=await Task.Run(()=>Desktop.Execute(shot,step,false,CancellationToken.None));
                Check(receipt.Verified,"Practice field changed during recognition");
            };
            SelectMode("background");
            input.Clear(); recording=live=true;
            try {
                SpeechBegan(1);
                Check(await heardViews[1]!=null,"First phrase captured before the field changed");
                await revise("Signal 81");
                SpeechBegan(2);
                Check(await heardViews[2]!=null,"Next phrase captured before the first transcript");
                Dispatch(watch,null,0,TakeSpeechView(1));
                await Until(()=>job==null || decision!=null || status.Text.Contains(L("正在等待变化","Watching for a change")));
                Check(job==null && decision==null && overlay!=null && reports(title+"  →  Signal 81") &&
                    TakeSpeechView(1)==null && heardViews.ContainsKey(2),
                    "Watch reported the earlier change without polling or consuming the second phrase");

                SpeechBegan(3);
                Check(await heardViews[3]!=null,"Sequence baseline available");
                await revise("Signal 82");
                Dispatch(edit,null,0,TakeSpeechView(2));
                await Until(()=>job==null || decision!=null);
                Check(decision==null && overlay==null && reports(changed),"Stale spoken edit never reached approval");
                Dispatch(L("在备注填入甲，然后在标题填入乙","Fill Notes with A, then fill Title with B"),
                    null,0,TakeSpeechView(3));
                await Until(()=>job==null || decision!=null);
                Check(decision==null && reports(changed),"Changed second field blocked the whole spoken sequence");

                // Simulate a tab switch without changing any control identity.
                var other=await read();
                other.Surface+="|previous tab";
                foreach(string request in new[] { watch, edit }) {
                    Dispatch(request,null,0,Task.FromResult(new Desktop.SpeechView(other)));
                    await Until(()=>job==null || decision!=null);
                    Check(decision==null && reports(L("说话期间窗口或标签页已改变","window or tab changed during speech")),
                        "A phrase from another surface was rejected");
                }
                Dispatch(edit,null,0,Task.FromResult<Desktop.SpeechView>(null));
                await Until(()=>job==null || decision!=null);
                Check(decision==null && reports(L("开口时未能核实","Could not verify the window")),
                    "Unavailable speech baseline did not fall back to a typed edit");

                for(int id=4;id<=9;id++) {
                    SpeechBegan(id);
                    await heardViews[id];
                }
                Check(heardViews.Count==5 && TakeSpeechView(4)==null,"Speech queue bounded to the five newest phrases");
                Dispatch(edit,null,0,TakeSpeechView(9));
                await Until(()=>job==null || decision!=null);
                Check(decision!=null && proposal!=null && proposal.Text==L("草稿","Draft"),
                    "Unchanged target still requires explicit approval");
                var token=listeningViews.Token;
                SpeechBegan(10);
                var pending=heardViews[10];
                Stop();
                await pending;
                await Until(()=>job==null);
                SpeechBegan(11);
                Check(token.IsCancellationRequested && !recording && !live && listeningViews==null &&
                    heardViews.Count==0 && decision==null && overlay==null && Local.Find(await read(),title,true).Value=="Signal 82",
                    "Stop revoked pending approval, queued and in-flight speech views and late onsets");
            } finally { Stop(); }
        }

        async Task CopyFields(bool cn)
        {
            using(var p=Process.Start(new ProcessStartInfo(Path.GetFullPath("out/AirPilot.exe"),"--practice "+(cn?"zh":"en")){UseShellExecute=false})) {
                try {
                    Target other=null;
                    for(int i=0;i<60 && other==null;i++) {
                        await Task.Delay(90);
                        other=await Task.Run(()=>Desktop.Windows().SingleOrDefault(t=>t.Pid==p.Id));
                    }
                    Check(other!=null && other.Title==target.Title && other.Handle!=target.Handle,"Same-title source is a separate process");
                    string title=L("标题","Title"), notes=L("备注","Notes");
                    Func<Target,Task<Shot>> read=t=>Snapshot(t,false,CancellationToken.None);
                    var empty=await read(other);
                    var fill=new Step { Op="set", Id=Local.Find(empty,title,true).Id, Text="Delta 42" };
                    await Task.Run(()=>Desktop.Execute(empty,fill,false,CancellationToken.None));
                    var from=await read(other);
                    var to=await read(target);
                    var dest=Local.Find(to,notes,true);
                    var field=Local.Find(from,title,true);
                    SelectMode("preview");
                    await Transfer(from,field,to,dest);
                    Check(decision==null && Local.Find(await read(target),notes,true).Value==dest.Value,"Copy preview without mutation");
                    SelectMode("background");
                    var pending=Transfer(from,field,to,dest);
                    fill.Text="Changed";
                    await Task.Run(()=>Desktop.Execute(from,fill,false,CancellationToken.None));
                    Accept();await pending;
                    Check(Local.Find(await read(target),notes,true).Value==dest.Value,"Source changed before approval, copy refused");
                    var current=await read(other);
                    pending=Transfer(current,Local.Find(current,title,true),to,dest);
                    Accept();await pending;
                    Check(Local.Find(await read(target),notes,true).Value=="Changed" &&
                        Local.Find(await read(other),title,true).Value=="Changed" &&
                        Local.Find(await read(other),notes,true).Value=="" && !recent.Contains("Changed"),
                        "Verified local copy, source and history unchanged");
                } finally {
                    if(!p.HasExited) { p.CloseMainWindow();p.WaitForExit(2500); }
                }
            }
        }
        async Task DeclineModel()
        {
            var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
            listener.Start();
            try {
                var cfg=Planner.Defaults("compatible");
                cfg.Endpoint="http://127.0.0.1:"+((System.Net.IPEndPoint)listener.LocalEndpoint).Port+"/v1";
                cfg.SendImage=true;
                prefs.Profiles[cfg.Provider]=cfg; prefs.Provider=cfg.Provider;
                await SendExample(L("哪个控件可以置顶？","Which control pins this note?"));
                Check(decision!=null && !listener.Pending(),"No model request before consent");
                var no=Visuals(feed).OfType<Button>().Single(b=>b.Content as string==L("取消","Cancel"));
                no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(()=>job==null);
                Check(!listener.Pending() && decision==null,"Denied model access makes zero requests");
            } finally { prefs.Provider="local"; listener.Stop(); }
        }
        // Real WPF controls and background UIA edits, synthetic phrase callbacks.
        // A capture transition is one entry to or exit from the silent source.
        async Task PracticeDictation(Func<int> captureTransitions)
        {
            string title=L("标题","Title"), notes=L("备注","Notes");
            string draft=L("周四例会","Thursday meeting");
            string final=L("周五例会，然后点击保存。","Friday meeting, then click Save.");
            Func<Task<Shot>> read=()=>Snapshot(target,false,CancellationToken.None);
            Func<string,Button> button=label=>Visuals(feed).OfType<Button>().SingleOrDefault(b=>b.Content as string==label);
            Func<string,bool> shows=text=>Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(text));
            Func<Shot,string,bool> exact=(s,value)=>Local.Find(s,notes,true).Value==value &&
                Local.Find(s,title,true).Value=="" && s.Nodes.Single(n=>n.Role=="checkbox").Value=="Off" &&
                !s.Nodes.Any(n=>n.Name.StartsWith(L("已保存到本窗口","Saved in this window")));
            SelectMode("preview");
            var initial=await read();
            var field=Local.Find(initial,notes,true);
            Check(field!=null && Desktop.DictationCandidate(initial,field) && exact(initial,""),"Fresh empty practice note");
            MakeRoom(initial,field);
            await Task.Delay(150);
            Check(await Task.Run(()=>Desktop.GuideVisible(initial,field.Id,CancellationToken.None)),
                "Practice Notes is unobstructed");

            VoiceOptions();
            string menu=L("实时听写到空白字段","Dictate into an empty field");
            var command=Visuals(pop).OfType<Button>().Single(b=>b.ToolTip as string==menu);
            command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Func<Button> choice=()=>Visuals(feed).OfType<Button>().SingleOrDefault(b=>b.ToolTip as string==notes &&
                System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="Dictation field "+field.Id);
            await Until(()=>choice()!=null || job==null);
            Check(choice()!=null && !recording && captureTransitions()==0,"Voice menu offers Notes without starting capture");
            choice().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null);
            var review=button(L("切换到后台并核对","Review in Background"));
            Check(review!=null && overlay!=null && mode=="preview" && decision==null && dictation==null &&
                !recording && captureTransitions()==0 && exact(await read(),""),
                "Preview does not enable the microphone or change either field");
            review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string allow=L("允许听写一句","Dictate one phrase");
            await Until(()=>button(allow)!=null || job==null);
            feed.UpdateLayout();
            var approval=decision;
            Console.WriteLine("Dictation review "+mode+" / "+string.Join(" | ",
                Visuals(feed).OfType<TextBlock>().Select(t=>t.Text)));
            Check(approval!=null && button(allow)!=null && mode=="background" &&
                shows(L("允许用麦克风实时写入「备注」一句？","Allow one spoken phrase directly into Notes?")) &&
                shows(L("SenseVoice · zh-CN","SenseVoice + Whisper · en-US")) &&
                !recording && captureTransitions()==0 && exact(await read(),""),
                "Background review identifies the exact field and recognizer before capture");
            await Until(()=>button(allow).IsEnabled && overlay!=null && overlay.InPlace && overlay.Painted);
            // Simulate a settings change while the review is open. Even if
            // the new route is valid for commands, it wasn't approved here.
            string reviewedLanguage=prefs.Locale;
            prefs.SelectLocalVoice(!Ui.Chinese);
            prefs.SpeechKey="test-only";
            Check(new VoiceRoute(prefs,true).ReviewedRecognizer()==null,
                "A credentialed service is not offered for dictation");
            button(allow).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null || (recording && dictation!=null && captureTransitions()==1));
            Check(recording && live && dictation!=null && takeover.Armed && decision==null &&
                voice.Endpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                captureTransitions()==1 && voice.Language==reviewedLanguage &&
                voice.Model==L("sensevoice","whisper-1") && string.IsNullOrEmpty(voice.Key) &&
                voice.HintEndpoint==(Ui.Chinese?null:Preferences.MixedVoiceUrl) &&
                voice.WhisperPartials,"Only the approved recognizer, language and silent source started");
            prefs.SpeechKey="";
            prefs.SelectLocalVoice(Ui.Chinese);

            SpeechBegan(1);
            DictationPartial(2,L("错误片段","Unrelated draft"));
            DictationPartial(1,draft);
            Check(!dictation.Attempted && exact(await read(),""),"A foreign phrase and a single hypothesis made no edit");
            DictationPartial(1,draft+L("上午"," in the morning"));
            await Until(()=>job==null || (dictation!=null && dictation.Progress.Text.Contains(L("已核对草稿","Draft verified"))));
            Check(dictation!=null && !dictation.Final && exact(await read(),draft),
                "The common prefix reached the real Notes field before the final");
            SpeechReady(1,final);
            await Until(()=>job==null && captureTransitions()==2);
            Check(!recording && !live && !takeover.Armed && dictation==null && decision==null && overlay==null &&
                previous!=null && previous.Op=="set" && previous.Text==final && previous.RuntimeKey==field.RuntimeKey &&
                exact(await read(),final),"Full phrase corrected the draft without executing its Save command");
            DictationPartial(1,draft);
            SpeechReady(1,L("点击保存","Click Save"));
            Check(job==null && decision==null && exact(await read(),final),"Late callbacks after shutdown did nothing");

            string replacement=L("周一例会","Monday meeting");
            await SendExample(L("改成","Change to ")+replacement);
            Check(decision!=null && decision!=approval && proposal!=null && proposal.Op=="set" &&
                proposal.Text==replacement && Rules.Bound(reviewing,proposal).RuntimeKey==field.RuntimeKey &&
                captureTransitions()==2 && exact(await read(),final),"Follow-up needs a new approval for the same Notes field");
            Accept();
            await Until(()=>job==null);
            Check(exact(await read(),replacement) && !recording && captureTransitions()==2,
                "Approved correction changed only Notes and did not reopen capture");
        }

        async Task PracticeTrail(bool cn)
        {
            folder=Path.GetFullPath(".build/shots-"+(cn?"zh":"en"));Directory.CreateDirectory(folder);
            SelectMode("guide");
            await SendExample(L("带我填写表单","Walk me through this form"));
            if(trail==null)throw new Exception(string.Join(" / ",Visuals(feed).OfType<TextBlock>().Select(t=>t.Text)));
            await Until(()=>CurrentTrail()!=null);
            Check(trail.Plan.Index==0 && trail.Plan.Count==3 && decision==null && !recording &&
                !overlay.IsHitTestVisible && !overlay.ShowActivated,"Practice form has three click-through marks");
            await Snap("walkthrough");
            await SendExample(L("下一步","Next step"));
            await Until(()=>CurrentTrail()!=null && trail.Plan.Index==1);
            await Snap("walkthrough-notes");
            await SendExample(L("回到第一步","Back to the first step"));
            await Until(()=>CurrentTrail()!=null && trail.Plan.Index==0);
            await SendExample(L("结束指引","End guide"));
            Check(trail==null && overlay==null && job==null && decision==null,"End removes marks");
            await SendExample(L("在标题填入 Plan，然后在备注填入 Friday，然后点击保存",
                "Fill Title with Plan, then fill Notes with Friday, then click Save"));
            await Until(()=>CurrentTrail()!=null);
            Check(trail.Plan.Count==3 && trail.Plan.HasGoals && !trail.Plan.Matched,"Guide only, first title");
            await Snap("walkthrough-plan");
            for(int i=0;i<2;i++) {
                var view=await Snapshot(target,false,CancellationToken.None);
                var n=trail.Plan.Current.Resolve(view);
                Check(n!=null && n.Value=="" && n.Name==(i==0?L("标题","Title"):L("备注","Notes")),"Target still empty");
                var edit=new Step { Op="set",Id=n.Id,Text=i==0?"Plan":"Friday" };
                var receipt=await Task.Run(()=>Desktop.Execute(view,edit,false,CancellationToken.None));
                Check(receipt.Verified,"Fixture edit verified");
                await Until(()=>CurrentTrail()!=null && trail.Plan.Index==i+1);
                if(i==0)await Snap("walkthrough-mid");
            }
            await Snap("walkthrough-save");
            var final=await Snapshot(target,false,CancellationToken.None);
            Check(trail.Plan.Current.Resolve(final).Role=="button" && decision==null && previous==null &&
                !final.Nodes.Any(n=>n.Name.Contains(L("已保存到本窗口","Saved in this window"))),"Guide did not click Save");
            Stop();
            Check(overlay==null && trail==null,"Stopped");
        }
        internal async Task Exercise(bool cn,bool speechViewOnly=false,bool guideOnly=false,Func<int> captureTransitions=null,bool trailOnly=false)
        {
            if(captureTransitions==null && !speechViewOnly && !guideOnly && !trailOnly) {
                folder=Path.GetFullPath(".build/shots-"+(cn?"zh":"en"));Directory.CreateDirectory(folder);
                await Snap("home");
                var config=new Settings(prefs,this);config.Show();
                await Task.Delay(220);
                Ui.ToPng((FrameworkElement)config.Content,Path.Combine(folder,"settings.png"),1.5);
                config.Close();
                Compact(true); await Snap("compact");Compact(false);
            }
            using(var p=Process.Start(new ProcessStartInfo(Path.GetFullPath("out/AirPilot.exe"),"--practice "+(cn?"zh":"en")){UseShellExecute=false})) {
                try {
                    await Until(()=>{
                        p.Refresh();
                        return p.MainWindowHandle!=IntPtr.Zero && p.MainWindowTitle=="AirPilot  /  "+L("练习便笺","Practice note");
                    });
                    var fixture=new Target { Pid=p.Id, Born=p.StartTime.ToUniversalTime().Ticks, Name=p.ProcessName,
                        Handle=p.MainWindowHandle.ToInt64(), Title=p.MainWindowTitle };
                    Check(Desktop.Current(fixture),"Unique practice process");
                    Select(fixture);
                    if(trailOnly) { await PracticeTrail(cn);return; }
                    if(captureTransitions!=null) { await PracticeDictation(captureTransitions);return; }
                    if(speechViewOnly) { await SpeechOnsetChecks(); return; }
                    Activate();
                    if(guideOnly) {
                        folder=Path.GetFullPath(".build/shots-"+(cn?"zh":"en"));Directory.CreateDirectory(folder);
                        SelectMode("background");
                        await SendExample(L("请问标题输入框在哪里？","Where is the Title field?"));
                        await Until(()=>CurrentGuide()!=null);
                        await Snap("following");
                        Check(decision==null && !Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(
                            L("仅预览","Preview only"))),"Background mark keeps its mode");
                        await SendExample(L("这里的内容是什么","What is in it?"));
                        await Until(()=>CurrentGuide()!=null);
                        Check(decision==null && Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(
                            L("空白","Empty"))),"Read an empty practice field locally");
                        await SendExample(L("置顶便笺复选框在哪里？","Where is the Pin note checkbox?"));
                        await Until(()=>CurrentGuide()!=null);
                        await SendExample(L("切换它","Toggle it"));
                        Check(decision!=null && proposal.Op=="toggle" && proposalAnchor!=null &&
                            Rules.Bound(reviewing,proposal).Name==L("置顶便笺","Pin note"),"Practice checkbox review");
                        Stop();
                        await Until(()=>job==null);
                        var clean=await Snapshot(target,false,CancellationToken.None);
                        Check(clean.Nodes.Single(n=>n.Role=="checkbox").Value=="Off" && tracking==null &&
                            overlay==null,"Cancelled toggle preserved the checkbox");
                        return;
                    }
                    string field=L("标题","Title");
                    string value=L("周五例会","Weekly review");
                    string request=L("在标题填入周五例会","Fill Title with Weekly review");
                    input.Text=request;
                    await Snap("ready");
                    Inspect(); await Until(()=>LiveUpdates>0); await Snap("inspect");HidePicker();
                    var snap=await Snapshot(target,true,CancellationToken.None);
                    Check(snap.Jpeg!=null && !snap.Sensitive,"Private image");
                    var action=Local.Parse(snap,request,null);
                    Check(action!=null && action.Text==value && Rules.Bound(snap,action).Name==field,"Local action");
                    await SendExample(request);
                    await Snap("preview");
                    Check(decision==null && overlay!=null,"Preview only");
                    var unchanged=await Snapshot(target,false,CancellationToken.None);
                    Check(Local.Find(unchanged,field,true).Value=="","No write");
                    SelectMode("background"); await SendExample(request);
                    Check(decision!=null,"Pending review");
                    await Snap("review");
                    Stop(); await Until(()=>job==null);
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),field,true).Value=="","Declined write");
                    await SendExample(request); Accept();
                    await Until(()=>job==null);
                    await Snap("result");
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),field,true).Value==value,"Verified exact text");
                    await SendExample(L("改成周一早会","Change to Monday sync"));
                    Check(decision!=null,"Contextual follow-up");Accept();await Until(()=>job==null);
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),field,true).Value==L("周一早会","Monday sync"),"Follow-up targets same field");
                    await SendExample(L("在备注填入明天上午十点","Fill Notes with Meet at ten"));
                    Accept();await Until(()=>job==null);
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),L("备注","Notes"),true).Value==L("明天上午十点","Meet at ten"),"Notes written");
                    await Snap("notes");
                    await SendExample(L("请问标题输入框在哪里？","Where is the Title field?"));
                    await Snap("following");
                    Check(CurrentGuide()!=null && decision==null,"Practice guide rendered for a location question");
                    await SendExample(L("这里的内容是什么","What is in it?"));
                    await Until(()=>CurrentGuide()!=null);
                    Check(decision==null && Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(L("周一早会","Monday sync"))),
                        "Local read-back from the highlighted practice field");
                    Stop();
                    Check(overlay==null && tracking==null,"Practice guide stopped");
                    SelectMode("guide");
                    await SendExample(L("点击保存","Click Save"));
                    Check(decision==null && overlay!=null,"Guidance only");
                    await Snap("guide");
                    Check(!(await Snapshot(target,false,CancellationToken.None)).Nodes.Any(n=>n.Name.Contains("·  1")),"Guide did not click");
                    SelectMode("background"); await SendExample(L("点击保存","Click Save"));
                    await Snap("approve-save");
                    Accept();await Until(()=>job==null);
                    await Snap("saved");
                    Check((await Snapshot(target,false,CancellationToken.None)).Nodes.Any(n=>n.Name.Contains("·  1")),"Exactly one save");
                    Favorite();History();await Snap("history");HidePicker();
                    await Steering();
                    await SpeechOnsetChecks();
                    await BatchControl();
                    await CopyFields(cn);
                    await DeclineModel();
                } finally {
                    if(!p.HasExited){p.CloseMainWindow();p.WaitForExit(2500);}
                }
            }
            Check(!Desktop.Current(target),"Closed window invalidated");
        }
    }
}
