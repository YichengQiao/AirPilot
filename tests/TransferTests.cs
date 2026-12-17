// Synthetic frames by default. The optional WPF test only touches two practice notes created here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    public static partial class Desktop
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        static Shot Fixture(bool source, string text)
        {
            var shot = new Shot {
                Target = new Target { Handle = source ? 11 : 22, Pid = source ? 101 : 202, Born = 42, Title = "Same caption" },
                Surface = "tab1", Sensitive = source
            };
            var digest = Digest(text);
            shot.Nodes.Add(new Node { Id=1, Name=source ? "Code" : "Notes", Role="field",
                Enabled=true, Editable=!source, Value=text, ValueHash=Convert.ToBase64String(digest), RuntimeKey="1,2" });
            var frame = new Frame { Root=new[] { 3,4 }, Class="fixture", Caption=shot.Target.Title };
            frame.Anchors.Add(1,new Anchor { RuntimeId=new[] { 1,2 }, ValueDigest=digest });
            Frames.Add(shot,frame);
            return shot;
        }

        static void ExpectAppend(string before, string input, string result, TransferKind kind=TransferKind.NewLine)
        {
            var from=Fixture(true,input);
            var to=Fixture(false,before);
            var edit=PlanTransfer(from,from.Nodes[0],to,to.Nodes[0],kind);
            Check(edit!=null && edit.Op=="append" && edit.Id==1 && before+edit.Text==result,
                "Append must write only the approved suffix");
            Rules.Validate(to,edit);
            Check(from.Nodes[0].Value==input && to.Nodes[0].Value==before,"Planning changed a field");
            Check(!Rules.StillBound(to,Fixture(false,before+"X"),edit),"Edited destination retained append approval");
        }

        static void ExpectRequest(string text,string source,string destination,TransferKind kind)
        {
            TransferRequest request;
            Check(TransferRequest.Recognize(text,out request) && request!=null &&
                request.Source==source && request.Destination==destination && request.Kind==kind,
                "Wrong transfer request: "+text);
        }

        static void Verify()
        {
            foreach(var value in new[]{"K7"," Title  \r\n\r\n  \n正文","e\u0301","🧑‍💻","\nK7\r",new string('x',512)})
                Check(ReviewableCopyText(value),"Visible outbound text rejected");
            foreach(var value in new[]{null,"","  \r\n","K\u200b7","K\u202e7","K7\r\n\u200b","K7\n\t",
                "K\u200d7","A\n\u0301x","K\u00017","K\ud8007",new string('y',513)})
                Check(!ReviewableCopyText(value),"Hidden or invalid text reached outbound review");
            ExpectRequest("把纯文本文档的正文填入浏览器的备注","正文","备注",TransferKind.Replace);
            ExpectRequest("Put the plain text document's contents in Notes in the browser","contents","Notes",TransferKind.Replace);
            ExpectRequest("把浏览器中的代号追加到纯文本文档另起一行","代号","纯文本文档",TransferKind.NewLine);
            ExpectRequest("Append the code from the browser on a new line in the text document","code","text document",TransferKind.NewLine);
            ExpectRequest("把另一个窗口的标题填入备注","标题","备注",TransferKind.Replace);
            ExpectRequest("把另一个窗口的标题追加到备注","标题","备注",TransferKind.Append);
            ExpectRequest("把另一个窗口的标题换行追加到备注","标题","备注",TransferKind.NewLine);
            ExpectRequest("把另一个窗口的标题追加到备注，另起一行","标题","备注",TransferKind.NewLine);
            ExpectRequest("Copy Title from another window to Notes","Title","Notes",TransferKind.Replace);
            ExpectRequest("Append Title from another window to Notes","Title","Notes",TransferKind.Append);
            ExpectRequest("Fill Notes with Title from another window","Title","Notes",TransferKind.Replace);
            TransferRequest parsed;
            Check(TransferRequest.Recognize("Put the plain text documents contents and notes in the browser.",out parsed)
                && parsed==null,"Unclear possessive or preposition must be clarified locally");
            foreach(var ambiguous in new[] { "Put the plain text documents, contents, and notes in the browser.",
                "Put the plain text document's contents and notes in the browser.",
                "Fill Notes with the text document's contents", "Fill Notes with the text document’s contents",
                "Copy Code from another window to Notes or Title" })
                Check(TransferRequest.Recognize(ambiguous,out parsed) && parsed==null,
                    "Ambiguous transfer escaped local refusal: "+ambiguous);
            Check(TransferRequest.CanClarifyCopy("Put the plain text documents contents and notes in the browser.") &&
                TransferRequest.CanClarifyCopy("Please copy the source window field to my form.") &&
                TransferRequest.CanClarifyCopy("把另一个窗口的正文复制过来。"),"Missing manual direction picker.");
            foreach(var no in new[]{"Click the document then copy","Copy the document then save",
                "Copy the browser field and delete it","Put the text document contents in Notes or Title",
                "Transfer the browser field but not the name","Append the text document body to Notes",
                "Put the document contents. Stop.","把浏览器的标题复制到备注然后发送","请不要把浏览器的正文复制到备注",
                "把另一个窗口的内容追加到标题","Copy █","Copy "+new string('x',240)})
                Check(!TransferRequest.CanClarifyCopy(no),"Unexpected replace picker: "+no);
            foreach(var literal in new[] { "在备注填入「把另一个窗口的标题填入备注」", "Fill Notes with ‘Copy title from another window’",
                "Fill Title with Friday", "浏览器中的标题是什么？", "Put the sum of spreadsheet cells B1 and B2 into Title in the browser" })
                Check(!TransferRequest.Recognize(literal,out parsed),"Literal write or unrelated request hijacked");
            Check(TransferRequest.Recognize("Copy Title from another window to Notes then click Save",out parsed) && parsed==null,
                "Multi-step transfer must not fall through to a planner");
            var body=new Node { Name="Body" };
            var choices=new[] { body, new Node { Name="Notes" } };
            Check(TransferRequest.Unique(choices,"正文")==body && TransferRequest.Unique(choices,"contents")==body &&
                TransferRequest.Unique(choices,"纯文本文档")==body && TransferRequest.Unique(choices,"text document")==body,
                "Bilingual document aliases");
            Check(TransferRequest.Unique(new[]{ body,new Node { Name="Body" } },"Body")==null,"Ambiguous source silently selected");
            var from=Fixture(true,"K7");
            var to=Fixture(false,"Delta 42");
            Node field=from.Nodes[0], dest=to.Nodes[0];
            Check(TransferField(from,field,true) && !TransferField(from,field,false),"Read-only named field eligibility");
            var replace=PlanTransfer(from,field,to,dest,TransferKind.Replace);
            Check(replace!=null && replace.Op=="set" && replace.Text=="K7","Replace must not include old text");
            ExpectAppend("Delta 42","K7","Delta 42K7",TransferKind.Append);
            ExpectAppend("Delta 42\r\n","K7","Delta 42\r\nK7",TransferKind.Append);
            ExpectAppend("","K7","K7",TransferKind.Append);
            ExpectAppend("Delta 42","K7","Delta 42\r\nK7");
            ExpectAppend("","K7","K7");
            ExpectAppend("Delta 42\n","K7","Delta 42\nK7");
            ExpectAppend("Delta 42\r\n","K7","Delta 42\r\nK7");
            ExpectAppend("第一行","\r\n第二行","第一行\r\n第二行");
            string a=new string('a',512), b=new string('b',512);
            ExpectAppend(a,b,a+"\r\n"+b);
            Check(PlanTransfer(from,field,from,field,TransferKind.NewLine)==null,"Same window accepted");
            Check(PlanTransfer(from,Fixture(true,"K7").Nodes[0],to,dest,TransferKind.Replace)==null,"Foreign field accepted");
            foreach (var change in new Action<Node>[] {
                n=>n.ValueHash=null, n=>n.ValueHash="tampered", n=>n.ValueClipped=true, n=>n.Enabled=false,
                n=>n.RuntimeKey="", n=>n.Name="Password", n=>n.Name="API key", n=>n.Name="验证码",
                n=>n.Name="提交", n=>n.Name="Address and search bar", n=>n.Role="checkbox"
            }) {
                var bad=Fixture(true,"K7");
                change(bad.Nodes[0]);
                Check(PlanTransfer(bad,bad.Nodes[0],to,dest,TransferKind.Replace)==null,"Unsafe source accepted");
                bad=Fixture(false,"Delta 42");
                change(bad.Nodes[0]);
                Check(PlanTransfer(from,field,bad,bad.Nodes[0],TransferKind.NewLine)==null,"Unsafe destination accepted");
            }
            var hidden=Fixture(true,"K7");
            hidden.Nodes[0].Name="";
            Check(!TransferField(hidden,hidden.Nodes[0],true),"Unnamed field in sensitive window");
            var doc=Fixture(false,"https://example.invalid/page");
            doc.Nodes[0].Role="document";
            Check(!TransferField(doc,doc.Nodes[0],true) && !TransferField(doc,doc.Nodes[0],false),"Document URL accepted");
            var note=Fixture(false,"Delta 42");
            note.Nodes[0].Role="document";
            Check(TransferField(note,note.Nodes[0],true),"Editable plain text document rejected");
            Check(SameTransferSource(from,field,Fixture(true,"K7")),"Unmodified source rejected");
            Check(!SameTransferSource(from,field,Fixture(true,"K8")),"Edited source accepted");
            foreach (var change in new Action<Shot>[] {
                s=>s.Surface="tab2", s=>s.Target.Born++, s=>s.Nodes[0].RuntimeKey="1,3",
                s=>s.Nodes[0].ValueClipped=true, s=>Frames.GetOrCreateValue(s).Root[0]++
            }) {
                var fresh=Fixture(true,"K7");
                change(fresh);
                Check(!SameTransferSource(from,field,fresh),"Replaced or unsafe source accepted");
            }
            var changed=Fixture(false,"Edited");
            Check(!Rules.StillBound(to,changed,replace),"Changed destination retained approval");
        }

        [STAThread]
        static int Main(string[] args)
        {
            try { Verify(); Console.WriteLine("PASS local transfer policy, full previews and stale approvals"); }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            if (args.Length == 0) return 0;
            Preferences.Isolated=true;
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            var window=new Cockpit(new Preferences { Chinese=false, Review=false },true);
            int status=1;
            window.Loaded+=async delegate {
                try {
                    await window.TransferExercise(args[0]);
                    Console.WriteLine("PASS desktop transfer with separate WPF practice notes");
                    status=0;
                } catch(Exception error) { Console.Error.WriteLine(error); }
                finally { window.Quit(); app.Shutdown(); }
            };
            app.Run(window);
            return status;
        }
    }

    internal sealed partial class Cockpit
    {
        static async Task<Target> PracticeTarget(Process process)
        {
            await Until(()=> {
                process.Refresh();
                return process.MainWindowHandle!=IntPtr.Zero && process.MainWindowTitle=="AirPilot  /  Practice note";
            });
            return new Target { Handle=process.MainWindowHandle.ToInt64(), Born=process.StartTime.ToUniversalTime().Ticks,
                Pid=process.Id, Name=process.ProcessName, Title=process.MainWindowTitle };
        }

        async Task<Shot> SeedField(Target note,string name,string value)
        {
            var before=await Snapshot(note,false,CancellationToken.None);
            var step=new Step { Op="set", Id=Local.Find(before,name,true).Id, Text=value };
            var receipt=await Task.Run(()=>Desktop.Execute(before,step,false,CancellationToken.None));
            Check(receipt.Verified,"Seed "+name);
            return await Snapshot(note,false,CancellationToken.None);
        }

        async Task ClickTransferChoice(string id)
        {
            Func<Button> find=()=>Visuals(feed).OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
            await Until(()=>find()!=null || job==null);
            var button=find();
            Check(button!=null && decision==null,"Explicit "+id);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        async Task ExpectTransferReview(string result)
        {
            // The ScrollViewer can be awaiting its first layout when the
            // decision becomes available. Wait for the actual review text.
            string expected="Full result"+Environment.NewLine+result;
            await Until(()=>decision!=null && Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.EndsWith(expected)));
        }

        async Task NaturalTransfer(Target source,Target destination,int fieldId,int destId)
        {
            availableWindows=()=>new List<Target> { source,destination };
            string choose="Source window "+source.Handle;
            Func<Task<Shot>> read=()=>Snapshot(destination,false,CancellationToken.None);
            SelectMode("preview");
            Dispatch("把另一个窗口的标题填入备注");
            await ClickTransferChoice(choose);
            await Until(()=>job==null);
            Check(Local.Find(await read(),"Notes",true).Value=="Delta 42\r\nK7","Natural copy preview did not write");
            SelectMode("background");
            Dispatch("Copy Title from another window to Notes");
            await Until(()=>Visuals(feed).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)==choose));
            Stop();
            await Until(()=>job==null);
            Check(!Visuals(feed).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)==choose),"Stopped source selection removed");
            Dispatch("把另一个窗口的标题填入备注");
            await ClickTransferChoice(choose);
            await Until(()=>decision!=null);
            await SeedField(source,"Title","Green");
            Accept(); await Until(()=>job==null);
            Check(Local.Find(await read(),"Notes",true).Value=="Delta 42\r\nK7","Natural copy rejected stale source");

            Dispatch("Put the plain text document's contents in Notes in the browser");
            await ClickTransferChoice(choose);
            await ClickTransferChoice("Source field "+fieldId);
            await Until(()=>decision!=null);
            Accept(); await Until(()=>job==null);
            Check(Local.Find(await read(),"Notes",true).Value=="Green","Explicit fallback field copied once");
            await SeedField(source,"Title","K7");
            Dispatch("把浏览器中的代号追加到纯文本文档另起一行");
            await ClickTransferChoice(choose);
            await ClickTransferChoice("Source field "+fieldId);
            await ClickTransferChoice("Destination field "+destId);
            await ExpectTransferReview("Green\r\nK7");
            Accept(); await Until(()=>job==null);
            Check(Local.Find(await read(),"Notes",true).Value=="Green\r\nK7","Natural newline append");
            Dispatch("Append Title from another window to Notes");
            await ClickTransferChoice(choose);
            await ExpectTransferReview("Green\r\nK7K7");
            Accept(); await Until(()=>job==null);
            Check(Local.Find(await read(),"Notes",true).Value=="Green\r\nK7K7","Natural inline append without newline");
            Check(!recent.Any(t=>t.Contains("K7") || t.Contains("Green")) && !prefs.History.Any(),"No source value in history");
        }

        internal async Task TransferExercise(string app)
        {
            var launch=new ProcessStartInfo(app,"--practice en") { UseShellExecute=false };
            using(var first=Process.Start(launch))
            using(var second=Process.Start(launch))
            try {
                var source=await PracticeTarget(first);
                var destination=await PracticeTarget(second);
                Check(source.Pid!=destination.Pid && source.Handle!=destination.Handle,"Distinct practice targets");
                availableWindows=()=>new List<Target> { destination };
                Choose();
                await Until(()=>Visuals(pop).OfType<Button>().Any(b=>b.ToolTip as string==destination.Title));
                Visuals(pop).OfType<Button>().Single(b=>b.ToolTip as string==destination.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(target==destination,"Selected fixture destination in the UI");
                var from=await SeedField(source,"Title","K7");
                var to=await SeedField(destination,"Notes","Delta 42");
                Node field=Local.Find(from,"Title",true), dest=Local.Find(to,"Notes",true);
                Func<Task<Shot>> read=()=>Snapshot(destination,false,CancellationToken.None);
                const string expected="Delta 42\r\nK7";

                SelectMode("preview");
                await Transfer(from,field,to,dest,true);
                Check(decision==null && Local.Find(await read(),"Notes",true).Value=="Delta 42","Append preview leaves target intact");
                SelectMode("background");
                var pending=Transfer(from,field,to,dest,true);
                Check(decision!=null,"Append always requires approval with Review disabled");
                await Until(()=>Visuals(feed).OfType<TextBlock>().Any(t=>t.Text.Contains("Single-line") && t.Text.EndsWith(expected)));
                Visuals(feed).OfType<Button>().Single(b=>b.Content as string=="Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await pending;
                Check(Local.Find(await read(),"Notes",true).Value=="Delta 42","Declined append made no write");

                pending=Transfer(from,field,to,dest,true);
                await SeedField(destination,"Notes","Changed");
                Accept();
                await pending;
                Check(Local.Find(await read(),"Notes",true).Value=="Changed","Destination edit invalidated approval");
                to=await SeedField(destination,"Notes","Delta 42");
                dest=Local.Find(to,"Notes",true);
                ChooseDestination(from,field);
                string tip="#"+dest.Id+"  Notes · Append on a new line";
                await Until(()=>Visuals(pop).OfType<Button>().Any(b=>b.ToolTip as string==tip));
                var append=Visuals(pop).OfType<Button>().Single(b=>b.ToolTip as string==tip);
                append.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(decision!=null,"Append menu opened review");
                Accept();
                await Until(()=>job==null);
                var after=await read();
                Check(Local.Find(after,"Notes",true).Value==expected,"Exact CRLF read-back in Notes");
                Check(Local.Find(after,"Title",true).Value=="" && Local.Find(await Snapshot(source,false,CancellationToken.None),"Title",true).Value=="K7",
                    "Only the selected destination changed");
                Check(!recent.Any() && !prefs.History.Any(),"No transfer history");
                var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
                listener.Start();
                try {
                    var profile=Planner.Defaults("compatible");
                    profile.Endpoint="http://"+listener.LocalEndpoint+"/v1";
                    profile.SendImage=true;
                    prefs.Provider="compatible"; prefs.Profiles[prefs.Provider]=profile;
                    await NaturalTransfer(source,destination,field.Id,dest.Id);
                    Dispatch("Copy Title from another window to Notes then click Save");
                    await Until(()=>job==null || decision!=null);
                    Check(decision==null && !listener.Pending(),"No planner fallback or model traffic for transfers");
                } finally { listener.Stop(); }
            } finally {
                foreach(var p in new[]{first,second}) if(!p.HasExited) { p.CloseMainWindow(); p.WaitForExit(3000); }
            }
        }
    }
}
