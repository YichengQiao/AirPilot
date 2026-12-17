// Typed or synthetic speech integration tests for #20 and #21. The second app is a real
// multiline WinForms EDIT in a separate PID, not the user's installed editor.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static long EditorHandle;
        internal static int EditorReads;
        static partial void OnTreeRead(Target target)
        {
            if(target.Handle==EditorHandle)Interlocked.Increment(ref EditorReads);
        }
    }

    internal static class CrossAppTests
    {
        sealed class PlainText : Forms.Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        sealed class EditorBox : Forms.TextBox
        {
            internal int Writes;
            protected override void WndProc(ref Forms.Message m)
            {
                // A single EM_REPLACESEL can emit more than one TextChanged.
                const int WM_SETTEXT=0x000C, EM_REPLACESEL=0x00C2;
                if(m.Msg==WM_SETTEXT || m.Msg==EM_REPLACESEL) Writes++;
                base.WndProc(ref m);
            }
        }

        // The child reports every text change independently of UI Automation.
        // Its private stdin supports only fixed synthetic setup and drift cases.
        static int Editor(bool zh,string key)
        {
            Forms.Application.EnableVisualStyles();
            var form=new PlainText { Text=(zh?"纯文本文档":"Plain text document")+" · "+key,
                Width=570,Height=280,StartPosition=Forms.FormStartPosition.Manual,Left=50,Top=40 };
            var field=new EditorBox { Text="Delta 42",AccessibleName=zh?"正文":"Body",
                Multiline=true,Dock=Forms.DockStyle.Fill,AcceptsReturn=true };
            string caption=form.Text;
            form.Controls.Add(field);
            int changes=0;
            field.TextChanged+=delegate { changes++; };
            var timeout=new Forms.Timer { Interval=120000 };
            timeout.Tick+=delegate { form.Close(); };
            form.Shown+=delegate {
                timeout.Start();
                Task.Run(delegate {
                    string command;
                    while((command=Console.ReadLine())!=null) {
                        form.Invoke(new Action(delegate {
                            if(command=="change") field.Text="Delta 43";
                            if(command=="restore") field.Text="Delta 42";
                            if(command=="empty") field.Text="";
                            if(command=="line") field.Text="Delta 42\r\n";
                            if(command=="rename") form.Text=caption+" (different document)";
                            if(command=="resetTitle") form.Text=caption;
                            Console.WriteLine(field.Writes+"|"+changes+"|"+Convert.ToBase64String(Encoding.UTF8.GetBytes(field.Text)));
                        }));
                    }
                });
            };
            Forms.Application.Run(form);
            return 0;
        }

        static async Task<Target> WaitForWindow(Process child,string key)
        {
            for(int i=0;i<120;i++) {
                await Task.Delay(100);
                child.Refresh();
                if(child.HasExited) break;
                if(!child.MainWindowTitle.Contains(key)) continue;
                var t=new Target { Pid=child.Id,Born=child.StartTime.ToUniversalTime().Ticks,
                    Name=child.ProcessName,Title=child.MainWindowTitle,Handle=child.MainWindowHandle.ToInt64() };
                if(Desktop.Current(t)) return t;
            }
            throw new Exception("No isolated fixture window.");
        }

        static async Task Exercise(Cockpit host,string[] args)
        {
            var child=new ProcessStartInfo(typeof(CrossAppTests).Assembly.Location,"--editor "+args[0]+" "+args[2]) {
                CreateNoWindow=true, UseShellExecute=false, RedirectStandardInput=true,RedirectStandardOutput=true };
            using(var edge=Process.GetProcessById(int.Parse(args[4])))
            using(var edit=Process.Start(child)) {
                try {
                    if(!edge.ProcessName.Equals("msedge",StringComparison.OrdinalIgnoreCase) ||
                        edge.StartTime.ToUniversalTime().Ticks!=long.Parse(args[5]))
                        throw new Exception("Edge process identity changed.");
                    var page=await WaitForWindow(edge,args[2]);
                    var body=await WaitForWindow(edit,args[2]);
                    await host.CrossApp(page,body,edit,args[2],args[3],int.Parse(args[1]),args[6]);
                } finally {
                    if (!edit.HasExited) edit.CloseMainWindow();
                    if (!edit.WaitForExit(2000)) { edit.Kill(); edit.WaitForExit(); }
                }
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            if(args.Length==3 && args[0]=="--editor") return Editor(args[1]=="zh",args[2]);
            Preferences.Isolated=true;
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            bool zh=args[0]=="zh";
            bool sense=bool.Parse(args[7]);
            var audio=new SpokenDesktop { KeepAlive=true };
            var host=new Cockpit(new Preferences { Chinese=zh,Review=true,Locale=zh?"zh-CN":"en-US",
                PreferWindowsSpeech=zh && !sense, SpeechEndpoint=zh && !sense?"":Cockpit.TestSpeechUrl,
                SpeechModel=sense?"sensevoice":"whisper-1" },true,new VoiceInput(audio.Capture))
                { ShowActivated=false, Topmost=false };
            if(args[6]!="typed") host.transferSpeech=audio;
            int exit=1;
            host.Loaded+=async delegate {
                try {
                    await Exercise(host,args);
                    Console.WriteLine("PASS {0} #{1} {2} Edge + isolated editor",args[0],args[1],args[6]);
                    exit=0;
                } catch(Exception ex) { Console.Error.WriteLine(ex); }
                finally { host.Quit(); app.Shutdown(); }
            };
            app.Run(host);
            return exit;
        }
    }

    internal sealed partial class Cockpit
    {
        Target browser,document;
        Process textApp;
        string commandText,labRun,labUrl;
        bool toEditor;
        int selections;
        internal const string TestSpeechUrl="http://127.0.0.1:18239/v1/audio/transcriptions";
        internal SpokenDesktop transferSpeech;

        static void Require(bool ok,string message)
        {
            if(!ok) throw new Exception(message);
        }

        static Node One(Shot s,string role,string name)
        {
            return s.Nodes.Single(n=>n.Role==role && n.Name==name);
        }

        static IEnumerable<DependencyObject> Elements(DependencyObject parent)
        {
            yield return parent;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                foreach(var item in Elements(VisualTreeHelper.GetChild(parent,i))) yield return item;
        }

        static async Task AwaitUi(Func<bool> condition,string error)
        {
            for(int i=0;i<400;i++) {
                if(condition())return;
                await Task.Delay(25);
            }
            throw new TimeoutException(error);
        }

        static void PressUi(Button button)
        {
            Require(button.IsVisible && button.IsEnabled,"Button unavailable.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        bool FeedContains(string expected)
        {
            return Elements(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(expected));
        }

        struct EditCount
        {
            internal int Writes,Changes;
            internal bool OneWriteAfter(EditCount before)
            {
                Console.WriteLine("Observed editor write messages={0}, TextChanged notifications={1}",
                    Writes-before.Writes,Changes-before.Changes);
                // In an append, replacing the full selection briefly clears the
                // editor. A second notification would expose that intermediate state.
                return Writes==before.Writes+1 && Changes==before.Changes+1;
            }
        }

        async Task<EditCount> EditorState(string expected,string command="read")
        {
            textApp.StandardInput.WriteLine(command);
            var read=textApp.StandardOutput.ReadLineAsync();
            if(await Task.WhenAny(read,Task.Delay(4000))!=read) throw new TimeoutException("Editor did not respond.");
            var parts=(await read).Split('|');
            Require(parts.Length==3 && Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]))==expected,
                "Independent editor text mismatch, including line endings.");
            return new EditCount { Writes=int.Parse(parts[0]), Changes=int.Parse(parts[1]) };
        }

        async Task<Shot> CheckWindows(string body,string notes,string code="K7",string log="")
        {
            var page=await Snapshot(browser,false,CancellationToken.None);
            Require(page.Target.Title.Contains(labRun) && page.Nodes.Count(n=>n.Role=="document" &&
                n.Name=="AirPilot Lab "+labRun && n.Value==labUrl)==1,"Unexpected browser document.");
            Require(One(page,"field",L("标题","Title")).Value=="" &&
                One(page,"field",L("备注","Notes")).Value==notes &&
                One(page,"field",L("代号","Code")).Value==code,"Wrong form contents.");
            One(page,"text","Events"+log);
            var text=await Snapshot(document,false,CancellationToken.None);
            Require(text.Target.Title.Contains(labRun) && text.Nodes.Count(n=>n.Editable)==1 &&
                text.Nodes.Single(n=>n.Editable).Value==body,"Unexpected editor text or identity.");
            await EditorState(body);
            return page;
        }

        async Task WaitForForm()
        {
            for(int i=0;i<30;i++) {
                var s=await Snapshot(browser,false,CancellationToken.None);
                if (s.Nodes.Any(n=>n.Role=="document" && n.Name=="AirPilot Lab "+labRun && n.Value==labUrl) &&
                    s.Nodes.Any(n=>n.Role=="text" && n.Name=="Events")) {
                    browser.Title=s.Target.Title;
                    return;
                }
                await Task.Delay(150);
            }
            throw new TimeoutException("No initial lab document.");
        }

        async Task PickDestination(Target dest)
        {
            PressUi(targetButton);
            Func<Button> choice=()=>Elements(pop).OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetName(b)==dest.Title);
            await AwaitUi(()=>choice()!=null,"Destination not listed.");
            PressUi(choice());
            Require(target!=null && target.Handle==dest.Handle && target.Pid==dest.Pid &&
                target.Born==dest.Born && Desktop.Current(target),"Wrong destination selected.");
        }

        async Task<Button> StartCopy()
        {
            Require(decision==null && prefs.Provider=="local","Not ready for a local request.");
            var source=toEditor?browser:document;
            if(transferSpeech==null) {
                Require(job==null,"Another request is in progress.");
                input.Text=commandText;
                PressUi(send);
            }
            string name="Source window "+source.Handle;
            Func<Button> find=()=>Elements(feed).OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetName(b)==name);
            await AwaitUi(()=>find()!=null && find().IsVisible,"Expected fresh source-window authorization.");
            Require(Elements(feed).OfType<Button>().Count(b=>AutomationProperties.GetName(b).StartsWith("Source window "))==1 &&
                Desktop.Current(source) && decision==null && !FeedContains("Delta 42") && !FeedContains("K7"),
                "Wrong source choice, premature disclosure or reused authorization.");
            return find();
        }

        async Task<Button> GuidedChoice(string prefix,string label)
        {
            Func<Button> match=()=>Elements(feed).OfType<Button>().SingleOrDefault(b=>
                AutomationProperties.GetAutomationId(b).StartsWith(prefix) &&
                AutomationProperties.GetHelpText(b).Contains("  "+label));
            await AwaitUi(()=>decision!=null || job==null || (match()!=null && match().IsVisible),
                "Missing explicit choice for "+label);
            Require(job!=null && decision==null && match()!=null && match().IsEnabled,
                "An uncertain transcript skipped the choice of "+label);
            if(prefix=="Copy destination ") {
                Require(FeedContains("The copy direction was unclear.") && !FeedContains("Delta 42") &&
                    !Elements(feed).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b).StartsWith("Source ")),
                    "Source selected or disclosed before direction was clarified.");
            }
            return match();
        }

        async Task RequestCopy(string result,bool preview=false,bool guided=false)
        {
            var source=toEditor?browser:document;
            if(guided)PressUi(await GuidedChoice("Copy destination ","Notes"));
            PressUi(await StartCopy());
            selections++;
            if(guided)PressUi(await GuidedChoice("Source field ","Body"));
            await AwaitUi(()=>preview?job==null:decision!=null,"Missing preview or confirmation.");
            feed.UpdateLayout();
            var review=Elements(feed).OfType<TextBlock>().Select(t=>t.Text).ToArray();
            string src=toEditor?L("代号","Code"):L("正文","Body");
            string dest=toEditor?L("正文","Body"):L("备注","Notes");
            Require(review.Any(t=>t.EndsWith(L("写入后的完整内容","Full result")+Environment.NewLine+result,StringComparison.Ordinal)) &&
                review.Any(t=>t.StartsWith(Short(source.Title,60)+" · "+source.Pid+"  #",StringComparison.Ordinal) &&
                    t.Contains("  "+src+"  →  "+Short(target.Title,60)+" · "+target.Pid+"  #") &&
                    t.EndsWith("  "+dest,StringComparison.Ordinal)),
                "Expected both process identities and exact result in the review.");
            if(preview) Require(decision==null && FeedContains(L("仅预览","Preview only")),"Unexpected preview state.");
        }

        async Task Decide(bool yes,bool changed=false,bool targetChanged=false)
        {
            var pending=decision;
            string label=yes?L("确认执行","Run once"):L("取消","Cancel");
            PressUi(Elements(feed).OfType<Button>().Single(b=>b.Content as string==label));
            await AwaitUi(()=>job==null && decision==null,"Transfer did not finish.");
            Require(pending.Task.IsCompleted && await pending.Task==yes,"Wrong decision.");
            string outcome=targetChanged?"Something changed. Preview the target again.":
                changed?L("来源已变化，未复制。","Source changed. Nothing copied."):
                yes?L("已写入并读回核对。","Copied and verified."):L("已取消。","Canceled.");
            feed.UpdateLayout();
            if(!FeedContains(outcome))
                throw new Exception("Expected "+outcome+" Last notice: "+Elements(feed).OfType<TextBlock>().Last().Text);
            Require(previous==null && !recent.Any(r=>r.Contains("Delta 42") || r.Contains("K7")),
                "Copied text leaked into command history or follow-up state.");
        }

        async Task SpokenCopy(string result,EditCount initial,bool drift,bool guided,bool direction)
        {
            var audio=transferSpeech;
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,commandText));
            string transcript=null,error=null;
            long final=-1;
            voice.SpeechStarted+=delegate { audio.Starts++; audio.StartTime=audio.elapsed.ElapsedMilliseconds; };
            voice.Final+=text=>{
                audio.Finals++; transcript=text; final=audio.elapsed.ElapsedMilliseconds;
                Console.WriteLine("Transcript {0}",text);
            };
            voice.Error+=text=>{error=text;Console.WriteLine("Recognizer error {0}",text);};
            PressUi(Elements(modes.Root).OfType<Button>().Single(b=>b.Content as string==L("后台","Background")));
            StartVoice(true,null);
            try {
                Require(live && recording && voice.Endpoint==(prefs.PreferWindowsSpeech?"":TestSpeechUrl),"Unexpected speech engine.");
                await Task.Delay(400);
                audio.Say(pcm);
                Console.WriteLine("{0} synthetic request {1}",prefs.PreferWindowsSpeech?"SAPI":voice.Model,commandText);
                string original="Delta 42";
                if(drift) {
                    Require(toEditor,"Drift requires the controlled editor as destination.");
                    await AwaitUi(()=>heardViews.Count==1 && heardViews.Values.Single().Status==TaskStatus.RanToCompletion,
                        "No completed speech-onset snapshot.");
                    Require(heardViews.Values.Single().Result!=null,"Onset snapshot failed.");
                    original="Delta 43";
                    initial=await EditorState(original,"change");
                    long at=audio.elapsed.ElapsedMilliseconds;
                    Require(audio.Finals==0 && at<audio.SpeechEnd,"Destination changed too late.");
                    Console.WriteLine("Changed destination during speech at {0} ms",at);
                }
                for(int i=0;i<1000 && transcript==null && error==null;i++) await Task.Delay(25);
                Require(error==null && audio.Starts==1 && audio.Finals==1 && final>=audio.StartTime,
                    "Expected one spoken request with one final.");
                Console.WriteLine("Onset {0} ms, speech end {1} ms, final {2} ms",audio.StartTime,audio.SpeechEnd,final);
                bool match=string.Equals(transcript.Trim().TrimEnd('。','.'),commandText,StringComparison.OrdinalIgnoreCase);
                if(guided || direction) {
                    TransferRequest unclear;
                    Require(!match && !toEditor && !Ui.Chinese && TransferRequest.Recognize(transcript,out unclear) &&
                        unclear==null && TransferRequest.CanClarifyCopy(transcript),
                        "The recognition result did not exercise the ambiguous-speech fallback.");
                    Console.WriteLine("Raw mismatch retained. Explicit destination and source fields required.");
                } else if(!match) {
                    Stop();
                    await AwaitUi(()=>job==null && decision==null,"Unexpected transcript could not be stopped.");
                    await CheckWindows(original,"");
                    Require((await EditorState(original)).Equals(initial) && selections==0,
                        "An unexpected transcript changed the editor or selected a source.");
                    throw new Exception("Transcript mismatch. No authorization or writes.");
                }
                if(drift) {
                    PressUi(await StartCopy());
                    await AwaitUi(()=>job==null || decision!=null,"Missing speech drift refusal.");
                    Require(decision==null && job==null && heardViews.Count==0 &&
                        FeedContains(L("说话期间目标字段已变化，请重新核对。","A target field changed during speech. Please review it again.")),
                        "The changed destination reached approval or escaped validation.");
                    await CheckWindows(original,"");
                    Require((await EditorState(original)).Equals(initial),"The changed destination received a write.");
                    Console.WriteLine("OK new destination preserved without approval or write");
                    return;
                }
                var route=Stopwatch.StartNew();
                if(direction) {
                    int generation=voiceGeneration;
                    var old=await GuidedChoice("Copy destination ","Notes");
                    Require(choicesPending!=null && choicesPending.CopyQuestion && FeedContains("From [source field]") &&
                        Desktop.EditorReads==0,"Missing direction prompt or premature source read.");
                    Ui.ToPng(frame,System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"copy-direction-en.png"),1.5);
                    const string answer="From Body to Notes";
                    var reply=await Task.Run(()=>SpokenDesktop.Synthesize(false,answer));
                    var previousJob=job.Token;
                    await Task.Delay(Math.Max(0,pcm.Length/32+100-(int)audio.elapsed.ElapsedMilliseconds));
                    error=null;transcript=null;final=-1;
                    audio.Say(reply);
                    await AwaitUi(()=>audio.Starts>0 || error!=null,"Second utterance did not start.");
                    Require(previousJob.IsCancellationRequested && decision==null,"Old picker still active at speech onset.");
                    old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await AwaitUi(()=>transcript!=null || error!=null,"No reply transcript.");
                    Require(error==null && audio.Starts==1 && audio.Finals==1 && generation==voiceGeneration &&
                        string.Equals(transcript.Trim().TrimEnd('.'),answer,StringComparison.OrdinalIgnoreCase),
                        "Direction reply was not transcribed faithfully.");
                    Console.WriteLine("Reply onset {0} ms, speech end {1} ms, final {2} ms",audio.StartTime,audio.SpeechEnd,final);
                    await StartCopy();
                    Require(Desktop.EditorReads==0 && !FeedContains("Delta 42") && FeedContains("Check the copy direction") &&
                        choicesPending==null,"Direction reply granted access or skipped verification.");
                }
                await RequestCopy(result,false,guided);
                long review=audio.elapsed.ElapsedMilliseconds;
                if(direction)Require(Desktop.EditorReads==1,"Expected one authorized source capture before approval.");
                await CheckWindows("Delta 42","");
                Require((await EditorState("Delta 42")).Equals(initial) && job!=null && decision!=null &&
                    live && audio.Finals==1 && audio.Starts==1 && heardViews.Count==0 && selections==1,
                    "Unexpected write before approval or stale speech context.");
                await Decide(true);
                await CheckWindows(result,toEditor?"":result,"K7",toEditor?"":" notes");
                var actual=await EditorState(result);
                Require(toEditor?actual.OneWriteAfter(initial):actual.Equals(initial),"Unexpected editor write count.");
                Require(audio.Starts==1 && audio.Finals==1 && live && job==null,"Unexpected repeat or session change.");
                Console.WriteLine("Speech end to full review {0} ms, to approved read-back {1} ms",
                    review-audio.SpeechEnd,audio.elapsed.ElapsedMilliseconds-audio.SpeechEnd);
                if(direction) {
                    Console.WriteLine("Initial final to result {0} ms, one window selection and one write approval.",route.ElapsedMilliseconds);
                    await Task.Delay(5000);
                    await CheckWindows("Delta 42","Delta 42","K7"," notes");
                    Require((await EditorState("Delta 42")).Equals(initial) && live && job==null &&
                        decision==null && selections==1,"Late action or stale continuation.");
                }
            } finally { Stop(); }
        }

        internal async Task CrossApp(Target page,Target body,Process editor,string key,string url,int id,string variant)
        {
            browser=page;document=body;textApp=editor;labRun=key;labUrl=url;
            Require(page.Pid!=body.Pid && (id==20 || id==21),"Invalid fixture pairing.");
            availableWindows=()=>new List<Target> { browser,document };
            await WaitForForm();
            toEditor=id==21;
            commandText=toEditor?L("把浏览器中的代号追加到纯文本文档另起一行",
                "Append the code from the browser on a new line in the text document"):
                L("把纯文本文档的正文填入浏览器的备注","Put the plain text document's contents in Notes in the browser");
            if(variant=="rephrased") {
                Require(!toEditor && transferSpeech!=null,"Rephrased mode is only for spoken #20.");
                commandText=L("把文本文档的正文复制到浏览器的备注","Copy Body from the text document to Notes in the browser");
            }
            await CheckWindows("Delta 42","");
            var initial=await EditorState("Delta 42");
            await PickDestination(toEditor?document:browser);
            string result=toEditor?"Delta 42\r\nK7":"Delta 42";
            if(transferSpeech!=null) {
                if(variant=="guided") {
                    // A deliberately ambiguous control must allow cancellation
                    // without reading a second window, even if only one is listed.
                    var first=await Snapshot(browser,false,CancellationToken.None);
                    var available=availableWindows;
                    int enumerations=0;
                    Desktop.EditorHandle=document.Handle;
                    Desktop.EditorReads=0;
                    availableWindows=()=>{Interlocked.Increment(ref enumerations);return available();};
                    try {
                        Dispatch("Put the plain text documents contents and notes in the browser.",null,0,
                            Task.FromResult(new Desktop.SpeechView(first)));
                        await GuidedChoice("Copy destination ","Notes");
                        PressUi(Elements(feed).OfType<Button>().Single(b=>b.Content as string=="Cancel"));
                        await AwaitUi(()=>job==null,"Cancel did not end the picker.");
                        Require(enumerations==0 && decision==null && !FeedContains("Delta 42") &&
                            FeedContains("Canceled."),"Canceled clarification read another window.");
                        Dispatch("Put the plain text documents contents and notes in the browser.",null,0,
                            Task.FromResult(new Desktop.SpeechView(first)));
                        PressUi(await GuidedChoice("Copy destination ","Notes"));
                        var choose=await StartCopy();
                        await EditorState("Delta 42","rename");
                        PressUi(choose);
                        await AwaitUi(()=>job==null,"A changed source was not rejected.");
                        Require(enumerations==1 && decision==null && !FeedContains("Delta 42") &&
                            FeedContains("Source window changed."),"Changed source reached field selection.");
                        await EditorState("Delta 42","resetTitle");
                        Require(Desktop.EditorReads==0,"The stale source was read before rejection.");
                    } finally { availableWindows=available; }
                    await CheckWindows("Delta 42","");
                    Require(Desktop.EditorReads==1,"The read counter did not observe a positive control.");
                    Console.WriteLine("OK changed source title rejected before UIA tree read, positive control observed.");
                }
                if(variant=="direction") {
                    Desktop.EditorHandle=document.Handle;
                    Desktop.EditorReads=0;
                    var first=await Snapshot(browser,false,CancellationToken.None);
                    var windows=availableWindows;
                    int enumerations=0;
                    availableWindows=()=>{Interlocked.Increment(ref enumerations);return windows();};
                    const string unclear="Put the plain text documents contents and notes in the browser.";
                    foreach(string bad in new[]{"From Body to Notes and save","From Body to Missing","From Password to Notes","From Body"}) {
                        Dispatch(unclear,null,0,Task.FromResult(new Desktop.SpeechView(first)));
                        await GuidedChoice("Copy destination ","Notes");
                        input.Text=bad;Submit(true);
                        await AwaitUi(()=>job==null && input.Text.Length==0,"Invalid pair reached a picker.");
                        Require(Desktop.EditorReads==0 && enumerations==0 && decision==null && choicesPending==null,
                            "Invalid direction looked at another window.");
                    }
                    Dispatch(unclear,null,0,Task.FromResult(new Desktop.SpeechView(first)));
                    await GuidedChoice("Copy destination ","Notes");
                    input.Text="从正文到备注";Submit(true);
                    await StartCopy();
                    Require(enumerations==1 && Desktop.EditorReads==0 && FeedContains("Check the copy direction"),
                        "Typed reply failed to stop before source access.");
                    PressUi(Elements(feed).OfType<Button>().Single(b=>b.Content as string=="Cancel"));
                    await AwaitUi(()=>job==null,"Typed direction cancellation did not finish.");
                    Require(Desktop.EditorReads==0 && decision==null,"Canceled reply read source or requested approval.");
                    Dispatch(unclear,null,0,Task.FromResult(new Desktop.SpeechView(first)));
                    await GuidedChoice("Copy destination ","Notes");
                    input.Text="From Absent to Notes";Submit(true);
                    PressUi(await StartCopy());
                    await AwaitUi(()=>job==null,"A missing source fell back to revealing other fields.");
                    feed.UpdateLayout();
                    Require(Desktop.EditorReads==1 && decision==null && !FeedContains("Delta 42") &&
                        FeedContains("No unique readable source."),"Missing source exposed unrelated field values.");
                    Desktop.EditorReads=0;
                    availableWindows=windows;
                    Console.WriteLine("OK extra action, missing or protected fields, incomplete answer, typed Chinese direction and cancellation.");
                }
                await SpokenCopy(result,initial,variant=="drift",variant=="guided",variant=="direction");
                return;
            }
            await RequestCopy(result,true);
            await CheckWindows("Delta 42","");
            PressUi(Elements(modes.Root).OfType<Button>().Single(b=>b.Content as string==L("后台","Background")));
            await StartCopy();
            PressUi(Elements(feed).OfType<Button>().Single(b=>b.Content as string==L("取消","Cancel")));
            await AwaitUi(()=>job==null,"Source choice cancellation did not finish.");
            Require(decision==null && FeedContains(L("已取消。","Canceled.")) && !FeedContains("Delta 42") &&
                !FeedContains("K7"),"Canceled selection disclosed content or reached approval.");
            await CheckWindows("Delta 42","");
            await RequestCopy(result);
            await Decide(false);
            await CheckWindows("Delta 42","");
            Require((await EditorState("Delta 42")).Equals(initial),"Preview or cancel edited the document.");
            Console.WriteLine("OK preview, source cancellation and approval refusal emitted no changes");
            await RequestCopy(result);
            var changed=await EditorState("Delta 43","change");
            await Decide(true,!toEditor,toEditor);
            await CheckWindows("Delta 43","");
            Require((await EditorState("Delta 43")).Equals(changed),"Changed editor was overwritten.");
            var baseline=await EditorState("Delta 42","restore");
            Console.WriteLine("OK changed editor {0} refused",toEditor?"destination":"source");
            var elapsed=Stopwatch.StartNew();
            await RequestCopy(result);
            await Decide(true);
            await CheckWindows(result,toEditor?"":result,"K7",toEditor?"":" notes");
            var actual=await EditorState(result);
            Require(toEditor?actual.OneWriteAfter(baseline):actual.Equals(baseline),"Unexpected editor write count.");
            Console.WriteLine("OK exact copy with explicit source selection and approval, {0} ms",elapsed.ElapsedMilliseconds);
            if(toEditor) {
                baseline=await EditorState("Delta 42\r\n","line");
                await RequestCopy(result);
                await Decide(true);
                await CheckWindows(result,"");
                Require((await EditorState(result)).OneWriteAfter(baseline),"Unexpected write count after line break.");
                baseline=await EditorState("","empty");
                await RequestCopy("K7");
                await Decide(true);
                var current=await CheckWindows("K7","");
                var changes=await EditorState("K7");
                Require(changes.OneWriteAfter(baseline),"Unexpected write count in empty editor.");
                await RequestCopy("K7\r\nK7");
                var tick=new Step { Op="click",Id=One(current,"button",L("四秒后换代号","Change code in 4s")).Id };
                await Task.Run(()=>Desktop.Execute(current,tick,false,CancellationToken.None));
                await Task.Delay(4400);
                await CheckWindows("K7","","M4"," timer");
                await Decide(true,true);
                await CheckWindows("K7","","M4"," timer");
                Require((await EditorState("K7")).Equals(changes),"Changed browser source reached the editor.");
                Console.WriteLine("OK exact CRLF, existing line break, empty destination and changed browser source");
            }
            Require(selections==(toEditor?7:4),"Wrong number of individual source selections.");
            Console.WriteLine("OK {0} one-use source selections",selections);
        }
    }
}
