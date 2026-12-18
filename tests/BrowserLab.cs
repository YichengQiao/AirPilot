// Windows local-command checks from docs/parity.md, 01-10, 15, typed 16 and 18.
// Optional picture and synthetic-audio runs use the isolated fixture and loopback only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        // Timestamp within the current voice fixture. Never include a path,
        // audio, token, endpoint or transcript in the timing record.
        readonly Stopwatch decodeClock=Stopwatch.StartNew();
        partial void TraceQuietTail(SpeechSegments detector,Func<int> number)
        {
            detector.QuietTail+=_=>OnCommandDecode(number(),"offered");
        }
        partial void OnCommandDecode(int phrase,string stage)
        {
            if(PortableTranscribe!=null && LocalDictationPreviews && Model=="sensevoice")
                Console.WriteLine("Native decode lang={0} phrase={1} stage={2} ms={3}",Language,phrase,stage,decodeClock.ElapsedMilliseconds);
            else if(Language=="en-US" && Model=="whisper-1" && LocalDictationPreviews && HintEndpoint!=null)
                Console.WriteLine("Decode phase={0} stage={1} ms={2}",phrase,stage,decodeClock.ElapsedMilliseconds);
        }

        partial void OnPredecodeCompared(int phrase,bool attempted,bool identical)
        {
            if(PortableTranscribe!=null)
                Console.WriteLine("Native final lang={0} phrase={1} predecoded={2} identical={3}",Language,phrase,attempted,identical);
            else Console.WriteLine("English final phrase={0} predecoded={1} identical={2}",phrase,attempted,identical);
        }
    }

    internal sealed partial class Shortcuts
    {
        internal Action<bool,int,bool> InputObserved { get; set; }
        internal Action<bool,int,bool,bool> DriveObserved { get; set; }
        partial void TestInput(bool keyboard,int message,bool injected,bool own)
        {
            var drive=DriveObserved;
            if(drive!=null)drive(keyboard,message,injected,own);
            if(own)return;
            var observer=InputObserved;
            if(observer!=null)observer(keyboard,message,injected);
        }
    }

    public static partial class Desktop
    {
        // Speech diagnostics are confined to private BrowserLab workers.
        // Compare local digests only. Never log the input, UIA keys, geometry,
        // process/window identifiers, page addresses, captions or hashes.
        internal sealed partial class SpeechView
        {
            sealed class SurfaceFacts
            {
                internal readonly bool Empty,Complete,Sensitive,Selected,MissingPage;
                internal readonly int X,Y,Width,Height;
                internal readonly string Root,Caption,Tab,Document,Address;

                static string Part(Frame frame,string prefix)
                {
                    if(frame==null)return null;
                    string parts=string.Join("|",frame.Pages.Where(x=>x.StartsWith(prefix,StringComparison.Ordinal)));
                    return parts.Length==0?null:Hash(parts);
                }

                internal SurfaceFacts(Shot scene)
                {
                    Frame frame;
                    Frames.TryGetValue(scene,out frame);
                    Empty=string.IsNullOrEmpty(scene.Surface);
                    Complete=frame!=null && !frame.Incomplete;
                    Sensitive=scene.Sensitive;
                    X=scene.Left;Y=scene.Top;Width=scene.Width;Height=scene.Height;
                    Selected=frame!=null && frame.SelectedBrowserTab>0;
                    Tab=Part(frame,"tab:");
                    Document=Part(frame,"doc:");
                    Address=Part(frame,"address:");
                    MissingPage=scene.Target!=null && (scene.Target.Name=="msedge" || scene.Target.Name=="chrome") &&
                        (!Selected || Tab==null || Document==null || Address==null);
                    if(frame!=null) {
                        Caption=Hash(frame.Caption);
                        if(frame.Root!=null)Root=Hash(string.Join(",",frame.Root));
                    }
                }
            }

            SurfaceFacts facts;
            internal static bool TraceEnabled;
            internal volatile bool DeliveredToCommand;
            [ThreadStatic] static Action<string> surfaceProbe;

            partial void TraceSurfaceStart(Shot shot)
            {
                if(TraceEnabled)facts=new SurfaceFacts(shot);
            }

            partial void TraceSurfaceCheck(SpeechView sample,Shot current,bool same)
            {
                if(facts==null)return;
                var b=sample==null?new SurfaceFacts(current):sample.facts;
                if(b==null || (same && !facts.Empty && !b.Empty && !facts.MissingPage && !b.MissingPage &&
                    facts.Complete && b.Complete &&
                    facts.Selected==b.Selected && facts.Tab==b.Tab && facts.Document==b.Document &&
                    facts.Address==b.Address))return;
                string stage=sample!=null?"observe":DeliveredToCommand?"final":"check";
                string line="Speech surface stage="+stage+" accepted="+same+" interrupted="+leftSurface+
                    " initial_empty="+facts.Empty+" empty="+b.Empty+" initial_complete="+facts.Complete+
                    " complete="+b.Complete+" initial_page_missing="+facts.MissingPage+" page_missing="+b.MissingPage+
                    " sensitive_changed="+(facts.Sensitive!=b.Sensitive)+
                    " moved="+(facts.X!=b.X || facts.Y!=b.Y)+" resized="+(facts.Width!=b.Width || facts.Height!=b.Height)+
                    " root_changed="+(facts.Root!=b.Root)+" caption_changed="+(facts.Caption!=b.Caption)+
                    " selected="+b.Selected+" tab_changed="+(facts.Selected!=b.Selected || facts.Tab!=b.Tab)+
                    " document_present="+(b.Document!=null)+" document_changed="+(facts.Document!=b.Document)+
                    " address_present="+(b.Address!=null)+" address_changed="+(facts.Address!=b.Address);
                if(surfaceProbe!=null)surfaceProbe(line);
                else Console.WriteLine(line);
            }

            // Independent, local snapshots. An observed departure followed by
            // a return must remain distinguishable from a final-only change.
            internal static void VerifySurfaceTrace()
            {
                const string canary="PrivateCanary";
                Func<Shot> scene=()=>{
                    var shot=new Shot { Surface=canary,Width=800,Height=600,Target=new Target { Name="msedge" } };
                    var f=Frames.GetOrCreateValue(shot);
                    f.SelectedBrowserTab=1;f.Caption=canary;f.Root=new[]{1};
                    f.Pages.AddRange(new[]{"tab:"+canary,"doc:"+canary,"address:"+canary});
                    return shot;
                };
                var lines=new List<string>();
                surfaceProbe=lines.Add;
                try {
                    var original=scene();
                    var observed=new SpeechView(original);
                    var changed=scene();
                    changed.Surface="";
                    var frame=Frames.GetOrCreateValue(changed);
                    frame.Pages.Clear();frame.SelectedBrowserTab=0;frame.Incomplete=true;
                    observed.Observe(new SpeechView(changed));
                    observed.Observe(new SpeechView(original));
                    observed.DeliveredToCommand=true;
                    bool restored=observed.SameWindow(original);
                    var final=new SpeechView(original) { DeliveredToCommand=true };
                    var moved=scene();
                    moved.Left--;moved.Height++;moved.Sensitive=true;
                    bool accepted=final.SameWindow(moved);
                    var incomplete=scene();
                    Frames.GetOrCreateValue(incomplete).Incomplete=true;
                    bool same=final.SameWindow(incomplete);
                    if(restored || accepted || !same || lines.Count!=4 || lines.Any(x=>x.Contains(canary)) ||
                        !lines[0].Contains("stage=observe accepted=False interrupted=False") ||
                        !lines[0].Contains(" empty=True") || !lines[0].Contains(" complete=False") ||
                        !lines[0].Contains(" initial_page_missing=False page_missing=True") ||
                        !lines[0].Contains("tab_changed=True") || !lines[0].Contains("document_changed=True") ||
                        !lines[0].Contains("address_changed=True") ||
                        !lines[1].Contains("stage=final accepted=False interrupted=True") ||
                        !lines[1].Contains("document_changed=False") ||
                        !lines[2].Contains("stage=final accepted=False interrupted=False") ||
                        !lines[2].Contains("sensitive_changed=True moved=True resized=True") ||
                        !lines[3].Contains("accepted=True") || !lines[3].Contains(" complete=False"))
                        throw new InvalidOperationException("Unexpected speech surface diagnosis.");
                } finally { surfaceProbe=null; }
                Console.WriteLine("Speech surface stage=selfcheck passed=True");
            }
        }

        // A temporary startup window may be the process's MainWindowHandle.
        // Only inspect windows of the pinned child on this run's desktop.
        internal static IntPtr PrivateEdgeWindow(int pid,string run,out string title,out bool visible)
        {
            if(!FixtureDesktop.PrivateWorker)throw new InvalidOperationException("Private worker required.");
            var windows=new List<IntPtr>();
            if(!EnumWindows((window,unused)=>{
                if(Owner(window)==pid)windows.Add(window);
                return true;
            },IntPtr.Zero))throw new InvalidOperationException("Cannot enumerate the private desktop.");
            var found=IntPtr.Zero;
            title=null;visible=false;
            foreach(var window in windows) {
                if(!Visible(window) || WindowClass(window)!="Chrome_WidgetWin_1")continue;
                FixtureDesktop.CheckWindow(window,pid);
                visible=true;
                var caption=new StringBuilder(512);
                if(GetWindowText(window,caption,caption.Capacity)==0)continue;
                string text=caption.ToString();
                if(!text.Contains("AirPilot Lab "+run))continue;
                if(found!=IntPtr.Zero)throw new InvalidOperationException("Multiple marked fixture windows.");
                found=window;title=text;
            }
            return found;
        }

        internal static void GuideFixture(Shot s)
        {
            var root=new IntPtr(s.Target.Handle);
            Frame f=Frames.GetOrCreateValue(s);
            Console.WriteLine("Lab panes={0} protected={1} selected={2} sensitive={3}",f.Panes.Count,f.NoArtwork,f.SelectedBrowserTab,s.Sensitive);
            foreach(var p in f.Panes) {
                var h=new IntPtr(p.Item2);
                NativeRect a,b;
                if(GetWindowRect(root,out a) && GetWindowRect(h,out b))
                    Console.WriteLine("GPU insets {0},{1},{2},{3}",b.Left-a.Left,b.Top-a.Top,a.Right-b.Right,a.Bottom-b.Bottom);
                Console.WriteLine("Lab pane child={0} root={1} owned popup={2}",
                    GetAncestor(h,1)==root,GetAncestor(h,2)==root,GetAncestor(h,3)==root);
            }
        }
        internal static int PanelOcclusions;
        static partial void OnGuideCheck(string stage)
        {
            if(stage=="Panel occlusion")Interlocked.Increment(ref PanelOcclusions);
            Console.WriteLine("Guide rejection: "+stage);
        }
    }

    internal static class BrowserLab
    {
        static readonly string RunId=Guid.NewGuid().ToString("N");

        static async Task<Target> StableWindow(Process edge)
        {
            Target previous=null;
            int stable=0,seen=0,visible=0;
            // Startup precedes approval and every measured speech interval.
            int attempts=FixtureDesktop.PrivateWorker?170:100;
            for(int i=0;i<attempts;i++) {
                await Task.Delay(120);
                edge.Refresh();
                if(edge.HasExited)break;
                IntPtr handle;
                string title;
                if(FixtureDesktop.PrivateWorker) {
                    bool any;
                    handle=Desktop.PrivateEdgeWindow(edge.Id,RunId,out title,out any);
                    if(any)visible++;
                } else {
                    handle=edge.MainWindowHandle;
                    title=edge.MainWindowTitle;
                }
                if(handle==IntPtr.Zero) { previous=null;continue; }
                FixtureDesktop.CheckWindow(handle,edge.Id);
                if(!title.Contains(RunId)) { previous=null;continue; }
                seen++;
                var t=new Target { Pid=edge.Id,Born=edge.StartTime.ToUniversalTime().Ticks,
                    Handle=handle.ToInt64(),Name=edge.ProcessName,Title=title };
                if(!Desktop.Current(t)) { previous=null;continue; }
                stable=previous!=null && previous.Handle==t.Handle && previous.Pid==t.Pid &&
                    previous.Born==t.Born && previous.Title==t.Title ? stable+1:1;
                if(stable==3)return t;
                previous=t;
            }
            throw new InvalidOperationException("Dedicated Edge window unavailable. Marked samples="+seen+
                ", stable samples="+(previous==null?0:stable)+", visible private samples="+visible+", exited="+edge.HasExited);
        }

        // Edge helpers may still be releasing profile files after the main
        // process exits. Retry only deletion of this run's private directory.
        static async Task DeleteProfile(DirectoryInfo root,DirectoryInfo dir)
        {
            if(dir.Name!=RunId || dir.Parent.FullName!=root.FullName.TrimEnd(Path.DirectorySeparatorChar))
                throw new InvalidOperationException("Unexpected Edge profile path.");
            for(int i=0;i<16;i++) {
                await Task.Delay(Math.Min(1000,100<<Math.Min(i,4))).ConfigureAwait(false);
                try {
                    FileAttributes attributes;
                    try { attributes=File.GetAttributes(dir.FullName); }
                    catch(FileNotFoundException) { return; }
                    catch(DirectoryNotFoundException) { return; }
                    if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                        throw new InvalidOperationException("Unexpected Edge profile directory.");
                    Directory.Delete(dir.FullName,true);
                    return;
                } catch(Exception e) {
                    if(!(e is IOException || e is UnauthorizedAccessException))throw;
                    if(i==0 || i==15)Console.Error.WriteLine("Edge cleanup attempt {0}: {1} HRESULT=0x{2:X8}",
                        i+1,e.GetType().Name,e.HResult);
                    if(i==15)throw new IOException("The dedicated Edge profile could not be removed.");
                }
            }
        }

        static async Task Run(Cockpit host,string exe,string page,string language,int id)
        {
            var root=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            var dir=new DirectoryInfo(Path.Combine(root.FullName,RunId));
            if (dir.Exists || dir.Name!=RunId || dir.Parent.FullName!=root.FullName.TrimEnd(Path.DirectorySeparatorChar))
                throw new Exception("Unsafe or existing Edge profile.");
            page=FixtureDesktop.ScrollPage(page,id);
            string url=new Uri(page).AbsoluteUri+"?lang="+language+"&id=A&run="+RunId;
            if(id==0) url+="&watchScroll=1";
            if((id>=538 && id<=549) || (id>=553 && id<=571))url+="&reveal="+(id>=565?562:id);
            if(id==332 || id==333 || id==336)url+="&driveMutation="+id;
            if(id==722 || id==1377)url+="&driveMutation=333";
            if(id==501 || id==509 || id==510 || id==906)url+="&guide=1";
            if(id==318) url+="&typing=1";
            if(id==217) url+="&pictureSafety=1";
            if(id>=601 && id<=612)url+="&motion=1&pictureSafety=1";
            if(id==613)url+="&motion=1&practice=1";
            if(id==710 || id==1378 || id==1382)url+="&pictureSafety=1";
            if(id==1385)url+="&renamePage=1";
            if(id==1711)url+="&protectedPointer=1";
            if(FixtureDesktop.IsScrollCase(id))url+="&scrollVoice="+id;
            if(FixtureDesktop.InitiallyChecked(id) || id==1420 || (id>=1432 && id<=1434) || id==1438)
                url+="&toggleVoice="+id;
            if(id==914)url+="&trailFocus=1";
            if(id>=118 && id<=120) url+="&mutation="+new[]{"rename","duplicate","truncate"}[id-118];
            var failures=new List<Exception>();
            bool running=false;
            dir.Create();
            try {
                // Keep a loopback port reserved but not listening, so attempts to
                // contact the test profile's proxy fail on this machine.
                using (var proxy=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                    proxy.ExclusiveAddressUse=true;
                    proxy.Bind(new IPEndPoint(IPAddress.Loopback,0));
                    // A full-document target needs room for the approval panel beside Edge.
                    bool document=FixtureDesktop.IsDocumentCase(id);
                    string position=document && host.labMonitor=="auto"?" --window-position=24,24":host.FixturePosition();
                    string size=document?"900,760":"1240,800";
                    var start=new ProcessStartInfo(exe,"--user-data-dir=\""+dir.FullName+"\" "+
                        "--no-first-run --no-default-browser-check --disable-sync --disable-background-mode "+
                        "--disable-background-networking --disable-component-update --disable-extensions "+
                        "--disable-default-apps --disable-search-engine-choice-screen --force-renderer-accessibility=complete "+
                        // Keep the private renderer responsive while a second
                        // display is in use. The application still checks real
                        // occlusion and the actual UIA tree on every request.
                        "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding "+
                        ((id>=601 || id==502 || (id>=518 && id<=571) || host.labAttendedDrive || (id>=324 && id<=337) || id==117 || id==217 || id==210 ||
                            (FixtureDesktop.PrivateWorker && id<=126 && FixtureDesktop.IsOfflineAction(2000+id)) ||
                            (id>=27 && id<=30))?"--disable-features=msEdgeTranslate ":"")+
                        "--proxy-server=http://"+proxy.LocalEndPoint+position+" --window-size="+size+" --new-window \""+url+"\""+
                        (id==28 || id==30 || id==210 || id==531 || id==546 || id==502 || id==850 || id==907?" \""+url.Replace("&id=A&","&id=B&")+"\"":""))
                        { UseShellExecute=false };
                    host.labSafetyStart=start;
                    using (var edge=FixtureDesktop.StartEdge(start)) {
                        running=true;
                        try {
                            var t=await StableWindow(edge);
                            FixtureDesktop.CheckIdentity(t);
                            await host.LabCase(t,url,RunId,id);
                        } catch(Exception e) { failures.Add(e); }
                        if(!edge.HasExited)edge.CloseMainWindow();
                        if(!await Task.Run(()=>edge.WaitForExit(5000))) {
                            edge.Kill();
                            if(!await Task.Run(()=>edge.WaitForExit(3000)))throw new Exception("Test profile is still in use.");
                        }
                        running=false;
                    }
                }
            } catch(Exception e) { failures.Add(e); }
            // Keep the original case failure even if closing or cleanup also fails.
            if(running)Console.Error.WriteLine("Edge profile retained because process exit was not confirmed.");
            else {
                try { await DeleteProfile(root,dir); }
                catch(Exception e) { failures.Add(e); }
            }
            if(failures.Count==1)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if(failures.Count>1)throw new AggregateException(failures);
        }

        [STAThread]
        static int Main(string[] args)
        {
            if(args.Length==1 && args[0]==PortableSpeech.WorkerArgument)return PortableSpeech.RunWorker();
            Preferences.Isolated=true;
            if(args.Length==2 && args[0]=="--handoff-audio" && (args[1]=="zh" || args[1]=="en")) {
                try { Cockpit.CheckHandoffAudio(args[1]=="zh");return 0; }
                catch(Exception error) { Console.Error.WriteLine(error);return 1; }
            }
            try {
                if(args.Length==3 && (args[0]=="--practice-worker" || args[0]=="--copy-practice-worker") &&
                    (args[2]=="zh" || args[2]=="en")) {
                    FixtureDesktop.CheckDesktop(args[1]);
                    var practiceApp=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
                    Ui.Chinese=args[2]=="zh";
                    var note=new Practice { ShowActivated=false };
                    return args[0]=="--copy-practice-worker"?CopyPractice.Run(practiceApp,note):practiceApp.Run(note);
                }
                if(args.Length==12 && args[11]=="--private")return FixtureDesktop.Run(args);
                if(args.Length==13 && args[11]=="--worker")FixtureDesktop.CheckWorker(args);
                else if(args.Length<7 || args.Length>11 || args.Any(a=>a.StartsWith("--",StringComparison.Ordinal)) ||
                    FixtureDesktop.RequiresPrivateDesktop(int.Parse(args[3])))
                    throw new InvalidOperationException("Invalid BrowserLab route or arguments.");
            } catch(Exception error) { Console.Error.WriteLine(error);return 1; }
            int id=int.Parse(args[3]), result=1;
            if(FixtureDesktop.IsOfflineSpeech(id))Cockpit.SetOfflineLab(id);
            bool nativeAction=FixtureDesktop.IsOfflineAction(id);
            string testTemp=null, root=AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            if(id==22 || id==23) {
                testTemp=Path.Combine(root,"sheet-"+RunId);
                if(Directory.Exists(testTemp))throw new Exception("Unexpected Calc test directory.");
                Directory.CreateDirectory(testTemp);
                Environment.SetEnvironmentVariable("TEMP",testTemp);
                Environment.SetEnvironmentVariable("TMP",testTemp);
            }
            bool sense=bool.Parse(args[6]);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            var audio=new SpokenDesktop {KeepAlive=true};
            var host=new Cockpit(new Preferences { Chinese=args[2]=="zh", Review=true,
                PreferWindowsSpeech=!sense && !nativeAction, SpeechModel=(sense || nativeAction)?"sensevoice":"whisper-1",
                SpeechEndpoint=nativeAction?"":"http://127.0.0.1:18237/v1/audio/transcriptions" },
                true,new VoiceInput(audio.Capture,audio.CaptureShortFrames))
                { ShowActivated=false, Topmost=false };
            host.labSpeech=audio;
            host.labManualTakeover=args.Length>8 && bool.Parse(args[8]) && (id==24 || id==25);
            host.labAttendedDrive=args.Length>9 && bool.Parse(args[9]) && (id==24 || id==25);
            host.labMonitor=args.Length>10?args[10].ToLowerInvariant():"auto";
            host.visionPort=int.Parse(args[5]);
            host.Loaded+=async delegate {
                try {
                    if(args.Length>7 && bool.Parse(args[7]))host.CheckLocalVoices(args[2]=="zh");
                    if(id>=1826 && id<=1830)await host.OfflineSetupLab(id);
                    else if(id==1007 || id==1008) await host.DisplayPanelLab(id==1008);
                    else if(id==1701 || id==1702)await host.PointerSettingsLab(id);
                    else if(id==1703 || id==1704)await host.PointerAuthorityLab(id);
#if AIRPILOT_POINTER_LAB
                    else if(FixtureDesktop.IsPointerPractice(id))await host.PointerPracticeLab(id);
#endif
                    else if(id==22) await host.SheetLab();
                    else await Run(host,args[0],args[1],args[2],FixtureDesktop.ActionFixture(id));
                    result=0;
                } catch(Exception ex) { Console.Error.WriteLine(ex); }
                finally {
                    string trial=id==0?"18-safety":id.ToString("00");
                    if(id==24 || id==25)trial+=host.labAttendedDrive?"-attended-drive":host.labManualTakeover?"-manual":"-signal";
                    var row=args[2]+"\t"+trial+"\t"+(result==0?"PASS":"FAIL")+"\t"+host.LabLog;
                    Console.WriteLine(row);
                    File.AppendAllText(args[4],row+Environment.NewLine,Encoding.UTF8);
                    host.Quit();
                    if(FixtureDesktop.IsOfflineSpeech(id))host.EndOfflineLab();
                    app.Shutdown();
                }
            };
            app.Run(host);
            if(testTemp!=null && result==0) {
                var dir=new DirectoryInfo(testTemp);
                if(dir.Parent.FullName!=root || dir.Name!="sheet-"+RunId ||
                    (dir.Attributes & FileAttributes.ReparsePoint)!=0)throw new Exception("Unexpected Calc test path.");
                Directory.Delete(@"\\?\"+dir.FullName,true);
            }
            return result;
        }
    }

    internal sealed partial class Cockpit
    {
        partial void TraceSpeechRead(bool fresh,bool canceled,bool timeout,bool interrupted,bool empty)
        {
            if(!Desktop.SpeechView.TraceEnabled || !empty)return;
            Console.WriteLine("Speech surface stage={0} missing=True canceled={1} timeout={2} interrupted={3}",
                fresh?"onset":"observe",canceled,timeout,interrupted);
        }

        partial void TraceSpeechFinal(Task<Desktop.SpeechView> view)
        {
            if(!Desktop.SpeechView.TraceEnabled)return;
            // A final can arrive while its first UIA read is still in flight.
            // Tag the same baseline without waiting or starting another read.
            Action tag=()=>{
                if(view.Status==TaskStatus.RanToCompletion && view.Result!=null)view.Result.DeliveredToCommand=true;
                else Console.WriteLine("Speech surface stage=final missing=True");
            };
            if(view.IsCompleted)tag();
            else view.GetAwaiter().OnCompleted(tag);
        }

        readonly Stopwatch labTimer=new Stopwatch();
        int watchReads,watchEvents;
        bool watchRegistered;
        partial void OnWatchSample(bool registered,bool notified)
        {
            watchReads++;
            watchRegistered|=registered;
            if(notified)watchEvents++;
            Console.WriteLine("Watch read {0}, registered={1}, notified={2} at {3} ms",
                watchReads,registered,notified,labTimer.ElapsedMilliseconds);
        }
        internal SpokenDesktop labSpeech;
        string labUrl,labRun,events="NA";
        int approvals,cancellations;
        long firstReview=-1,elapsed=-1;
        long? firstVerifiedMark;
        internal string LabLog { get { return string.Join("\t",firstReview<0?"NA":firstReview.ToString(),
            elapsed<0?"NA":elapsed.ToString(),approvals,cancellations,events,
            firstVerifiedMark.HasValue?firstVerifiedMark.Value.ToString():"NA"); } }

        static void Require(bool ok,string message)
        {
            if(!ok) throw new Exception(message);
        }

        static IEnumerable<DependencyObject> Elements(DependencyObject parent)
        {
            yield return parent;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                foreach(var item in Elements(VisualTreeHelper.GetChild(parent,i))) yield return item;
        }

        string labTitleSuffix="";
        bool SameFixture(Shot s)
        {
            return s!=null && s.Target.Pid==target.Pid && s.Target.Born==target.Born &&
                s.Target.Handle==target.Handle && s.Target.Title.Contains(labRun) &&
                s.Nodes.Count(n=>n.Role=="document" && n.Name=="AirPilot Lab "+labRun+labTitleSuffix && n.Value==labUrl)==1;
        }

        static Node One(Shot s,string role,string name)
        {
            return s.Nodes.Single(n=>n.Role==role && n.Name==name);
        }

        async Task<Shot> InspectLab(string title,string notes,string log)
        {
            var s=await Snapshot(target,false,CancellationToken.None);
            return InspectSnapshot(s,title,notes,log);
        }

        Shot InspectSnapshot(Shot s,string title,string notes,string log)
        {
            Require(SameFixture(s),"Unexpected browser or page identity.");
            var entries=s.Nodes.Where(n=>n.Role=="text" && n.Name.StartsWith("Events")).ToArray();
            Require(entries.Length==1,"Missing fixture event log.");
            events=entries[0].Name;
            Require(events=="Events"+log,"Unexpected event sequence: "+events);
            if(ReadingFixture) {
                Require(title=="" && notes=="" && !s.Nodes.Any(n=>n.Editable && n.Role=="field" &&
                    n.Name==L("备注","Notes")),"Wrong practice page.");
                return s;
            }
            if(labUrl.Contains("&practice=1")) {
                Require(title=="" && notes=="" && log=="" && !s.Nodes.Any(n=>n.Role=="field" && n.Name==L("标题","Title")) &&
                    One(s,"image",L("图形","Shapes")).Enabled &&
                    One(s,"button",L("连续交换","Cycle shapes")).Enabled,"Expected the standalone practice page.");
                return s;
            }
            Require(One(s,"field",L("标题","Title")).Value==title &&
                One(s,"field",L("备注","Notes")).Value==notes,"Field values differ.");
            bool pinOn=(log==" pin") ^ initialPin;
            Require(One(s,"checkbox",L("置顶","Pin")).Value==(pinOn?"On":"Off"),"Wrong pin state.");
            var code=One(s,"field",L("代号","Code"));
            Require(!code.Editable && code.ValueHash!=null && code.Value==(log.StartsWith(" timer")?"M4":"K7"),"Unexpected code.");
            Require(s.Nodes.Count(n=>n.Role=="button" && n.Name==L("检查","Check"))==2,"Expected duplicate controls.");
            Require(s.Nodes.Any(n=>n.Role=="text" && n.Name==(log.EndsWith(" save",StringComparison.Ordinal)?"1":"0")),"Wrong save count.");
            if(log==" rows") Require(s.Nodes.Any(n=>n.Role=="text" && n.Name=="24"),"Wrong selected item.");
            return s;
        }

        async Task WaitLab(TaskCompletionSource<bool> old=null)
        {
            for(int i=0;i<(visionRun?2250:500);i++) {
                if(job==null || (decision!=null && decision!=old)) return;
                await Task.Delay(20);
            }
            throw new TimeoutException("Cockpit did not settle.");
        }

        async Task SendLab(string command)
        {
            Require(job==null && decision==null && prefs.Provider=="local","Unexpected session state.");
            input.Text=command;
            if(!labTimer.IsRunning) labTimer.Start();
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitLab();
        }

        async Task Review(string op,string name,string text="",bool cancel=false)
        {
            bool matches=target!=null && reviewing!=null && reviewing.Target!=null &&
                reviewing.Target.Title!=null && SameFixture(reviewing);
            if(FixtureDesktop.PrivateWorker && (decision==null || proposal==null || !matches))
                Console.WriteLine("Fixture review decision={0} proposal={1} snapshot={2} matches={3} busy={4}",
                    decision!=null,proposal!=null,reviewing!=null,matches,job!=null);
            Require(decision!=null && proposal!=null && matches,"No review for the expected page.");
            if (firstReview<0) firstReview=labTimer.ElapsedMilliseconds;
            Require(proposal.Op==op && proposal.Text==text,"Unexpected action in review.");
            if(op=="reveal") {
                Require(name==text && !reviewing.Nodes.Any(n=>n.Name==name),"Expected an off-screen target.");
            } else {
                var node=Rules.Bound(reviewing,proposal);
                Require(node!=null && node.Name==name && node.Role==(op=="set" || op=="append"?"field":op=="toggle"?"checkbox":"button"),
                    "Unexpected control in review.");
            }
            var old=decision;
            var label=cancel?L("取消","Cancel"):L("确认执行","Run once");
            var button=Elements(feed).OfType<Button>().Single(b=>b.Content as string==label);
            if(!cancel && !button.IsEnabled) {
                await GuideWait(()=>decision!=old || button.IsEnabled,"The current approval stayed disabled.");
                Require(decision==old && button.IsEnabled,"Approval changed while waiting.");
            }
            if(cancel) cancellations++; else approvals++;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitLab(old);
            Require(old.Task.IsCompleted && await old.Task==!cancel,"Wrong confirmation outcome.");
        }

        // Independent UIA observation of the fixture's scroll container. No input
        // is sent here, and this test never searches outside the dedicated HWND.
        static double ScrollPosition(Target t,string name,bool visible)
        {
            Require(Desktop.Current(t),"Edge instance closed.");
            var root=AutomationElement.FromHandle(new IntPtr(t.Handle));
            Require(root.Current.ProcessId==t.Pid,"Unexpected UIA root.");
            var matches=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,name));
            Require(matches.Count==1,"Expected one item in the list.");
            var item=matches[0];
            var container=TreeWalker.RawViewWalker.GetParent(item);
            Require(item.Current.ProcessId==t.Pid && item.Current.ControlType==ControlType.Button &&
                item.Current.IsOffscreen!=visible && container.Current.ProcessId==t.Pid &&
                container.Current.AutomationId=="rows","Wrong item or visibility.");
            var scroll=(ScrollPattern)container.GetCurrentPattern(ScrollPattern.Pattern);
            Require(scroll.Current.VerticallyScrollable,"List must scroll vertically.");
            return scroll.Current.VerticalScrollPercent;
        }

        // Non-scoring run. Only this page records its first scroll event, even
        // if the list is subsequently returned to its original position.
        async Task ScrollBoundaries(Target fixture,string command,string item)
        {
            double start=await Task.Run(()=>ScrollPosition(fixture,item,false));
            SelectMode("preview");
            await SendLab(command);
            Require(job==null && decision==null && Elements(feed).OfType<TextBlock>().Any(b=>
                b.Text.StartsWith(L("未滚动或点击","No scroll or click"))),"Missing scroll preview.");
            await InspectLab("","","");
            Require(await Task.Run(()=>ScrollPosition(fixture,item,false))==start,"Preview moved the list.");
            SelectMode("background");
            await SendLab(command);
            await Review("reveal",item,item,true);
            await Task.Delay(500);
            Require(job==null && decision==null && await Task.Run(()=>ScrollPosition(fixture,item,false))==start,
                "First cancellation moved the list.");
            await InspectLab("","","");
            await SendLab(command);
            await Review("reveal",item,item);
            Require(await Task.Run(()=>ScrollPosition(fixture,item,true))>start,"Approved scroll did not move the list.");
            await InspectLab("",""," scrolled");
            await Review("click",item,"",true);
            await Task.Delay(5000);
            Require(job==null && decision==null && approvals==1 && cancellations==2,"Unexpected approval sequence.");
            await InspectLab("",""," scrolled");
        }

        async Task ChoiceSafety(Shot initial)
        {
            string name=L("检查","Check"), request=L("点击检查","Click Check");
            var choices=initial.Nodes.Where(n=>n.Role=="button" && n.Name==name).OrderBy(n=>n.X).ToList();
            using(var port=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                port.Bind(new IPEndPoint(IPAddress.Loopback,0));
                port.Listen(1);
                prefs.Provider="compatible";
                prefs.Profiles[prefs.Provider]=new ModelConfig{Provider="compatible",Model="unused",Endpoint="http://"+port.LocalEndPoint+"/v1"};
                labTimer.Start();
                Dispatch(request); await WaitLab();
                Require(job==null && decision==null && !port.Poll(0,System.Net.Sockets.SelectMode.SelectRead),
                    "Ambiguous button sent to a planner or offered for approval.");
                var buttons=Elements(feed).OfType<Button>().Where(b=>b.ToolTip is string &&
                    ((string)b.ToolTip).Contains(name)).ToList();
                Require(buttons.Count==2,"Expected both alternatives.");
                await InspectLab("","","");
                var change=new Step{Op="set",Id=One(initial,"field",L("标题","Title")).Id,Text="Changed"};
                await Task.Run(()=>Desktop.Execute(initial,change,false,CancellationToken.None));
                buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await WaitLab();
                Require(job==null && decision==null,"Stale choice offered for execution.");
                await InspectLab("Changed",""," subject");
                Dispatch(request); await WaitLab();
                var right=Elements(feed).OfType<Button>().Single(b=>b.ToolTip is string &&
                    ((string)b.ToolTip).EndsWith("#"+choices[1].Id));
                right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await WaitLab();
                Require(proposal!=null && proposal.Id==choices[1].Id && Rules.Bound(reviewing,proposal).RuntimeKey==choices[1].RuntimeKey,
                    "Right-hand candidate changed.");
                await InspectLab("Changed",""," subject");
                await Review("click",name);
                await Task.Delay(300);
                await InspectLab("Changed",""," subject right");
                Require(!port.Poll(0,System.Net.Sockets.SelectMode.SelectRead) && approvals==1 && job==null,
                    "Unexpected connection or action after disambiguation.");
            }
        }

        async Task SpokenWatch(Shot first)
        {
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,
                L("等代号变化后，读出新代号","After the code changes, read the new code")));
            long onset=-1,final=-1;
            voice.SpeechStarted+=delegate { onset=labTimer.ElapsedMilliseconds; };
            voice.Final+=text=>{ final=labTimer.ElapsedMilliseconds; Console.WriteLine("Transcript "+text); };
            voice.Error+=error=>Console.WriteLine("Recognizer "+error);
            StartVoice(true,null);
            await Task.Delay(400);
            var timer=One(first,"button",L("四秒后换代号","Change code in 4s"));
            var begin=new Step{Op="click",Id=timer.Id};
            await Task.Run(()=>Desktop.Execute(first,begin,false,CancellationToken.None));
            labTimer.Start();
            labSpeech.Say(pcm);
            Console.WriteLine("Engine {0}, speech end {1} ms",voice.Endpoint==""?"Windows":voice.Model,labSpeech.SpeechEnd);
            for(int i=0;i<550 && (final<0 || job!=null);i++) await Task.Delay(20);
            Console.WriteLine("Onset {0} ms, final {1} ms, reply check {2} ms",onset,final,labTimer.ElapsedMilliseconds);
            var messages=Elements(feed).OfType<TextBlock>().Select(b=>b.Text).ToList();
            Require(onset>=0 && onset<4000 && final>onset && labSpeech.SpeechEnd<4000,"Missing or late spoken request.");
            Require(overlay!=null && messages.Any(s=>s.EndsWith("M4")) && !messages.Any(s=>s.EndsWith("K7")),
                "Expected M4 after the live request.");
            Require(heardViews.Count==0 && live && decision==null && job==null,"Stale observation or approval.");
            Stop();
        }

        static IEnumerable<GeometryDrawing> Shapes(DrawingGroup group)
        {
            foreach(var item in group.Children) {
                if(item is GeometryDrawing) yield return (GeometryDrawing)item;
                if(item is DrawingGroup)
                    foreach(var child in Shapes((DrawingGroup)item)) yield return child;
            }
        }

        async Task CheckHighlight(Shot s,Node node)
        {
            for(int i=0;i<40 && overlay!=null;i++) {
                await Task.Delay(30);
                if(overlay==null || !overlay.IsVisible) continue;
                var drawing=VisualTreeHelper.GetDrawing(overlay);
                if (drawing==null) continue;
                foreach(var shape in Shapes(drawing).Where(d=>d.Pen!=null && d.Geometry is RectangleGeometry)) {
                    var r=shape.Geometry.Bounds;
                    var p=overlay.PointToScreen(new Point(r.Left+r.Width/2,r.Top+r.Height/2));
                    double dx=Math.Abs(p.X-(s.Left+node.X+node.W/2.0));
                    double dy=Math.Abs(p.Y-(s.Top+node.Y+node.H/2.0));
                    if(dx<=2 && dy<=2) {
                        if(measureDisplay)RecordDisplayMark(s,dx,dy);
                        return;
                    }
                }
            }
            throw new Exception("Drawn highlight did not match the field center / "+LabNotices());
        }

        bool initialPin;
        internal async Task LabCase(Target fixture,string url,string run,int id)
        {
            Desktop.SpeechView.TraceEnabled=FixtureDesktop.PrivateWorker;
            if(id==1541 && Desktop.SpeechView.TraceEnabled)Desktop.SpeechView.VerifySurfaceTrace();
            labUrl=url; labRun=run;
            initialPin=FixtureDesktop.InitiallyChecked(id);
            ReadingFixture=FixtureDesktop.IsReadingPage(id) || FixtureDesktop.IsDocumentCase(id);
            Select(fixture);
            bool fieldChange=(id>=1581 && id<=1585) || (id>=1590 && id<=1599);
            bool quickAudio=id==1801 || id==1802 || (id>=1811 && id<=1816);
            // These suites use the initial form for assertions only. Finish
            // selecting the mode before the two independent readiness reads.
            bool correctionSuite=id>=1801 && id<=1825;
            bool pairedForm=(id>=1557 && id<=1577) ||
                id==1580 || (id>=1586 && id<=1589);
            bool preparedForm=(OfflineActionLab || fieldChange || correctionSuite || pairedForm || (id>=1831 && id<=1838)) && FixtureDesktop.PrivateWorker;
            string initialMode=FixtureDesktop.IsTypedPreviewCase(id)?"preview":
                OfflineActionLab && (id==11 || id==111)?"guide":"background";
            if(preparedForm)SelectMode(initialMode);
            // Opening the speech panel can take several seconds. Collect both
            // initial accessibility samples only after the worker is ready.
            if(OfflineActionLab) {
                Require(id==FixtureDesktop.ActionFixture(offlineCase) && mode==initialMode && !prefs.Bilingual &&
                    string.IsNullOrEmpty(prefs.SpeechEndpoint) && !prefs.PreferWindowsSpeech && !prefs.SingleSense &&
                    prefs.Provider=="local" && shortcuts==null && FixtureDesktop.PrivateWorker &&
                    demo && Preferences.Isolated && target==fixture && labSpeech.KeepAlive,
                    "Expected the original action fixture with isolated speech.");
                FixtureDesktop.CheckWindow(new IntPtr(fixture.Handle),fixture.Pid);
                await EnableLabOffline();
                Require(offlineVoice!=null && offlineVoice.Available && offlineChinese==Ui.Chinese &&
                    !live && !recording && voice.CaptureReleased && !picker && job==null && !takeover.Armed &&
                    approvals==0 && decision==null && !labTimer.IsRunning,"Setup consumed the action or its approval.");
                Console.WriteLine("Offline action case={0} fixture={1} recognition=SenseVoice lang={2}",offlineCase,id,L("zh","en"));
            }
            // The window caption is assigned before the document's accessible
            // controls and renderer are ready. Only wait before the first request.
            if(id==552) {
                SelectMode("background");
                await DeliveryPracticeLab(fixture);
                return;
            }
            var initial=await WaitForFixture(fixture,FixtureDesktop.IsTemporaryPointerCase(id)?id:0);
            visionRun=id==117 || id==217 || (id>=601 && id<=613);
            bool defaultPreview=FixtureDesktop.IsTypedPreviewCase(id) || FixtureDesktop.IsPreviewReviewCase(id) || FixtureDesktop.IsCaptionCase(id);
            if(!defaultPreview && !preparedForm)SelectMode(id==1 || id==11 || visionRun?"guide":"background");
            string title=L("标题","Title"),notes=L("备注","Notes");
            string expectedTitle="",expectedNotes="",log="";
            // Validate the last stable sample before any move or utterance.
            // Monitor placement, onset, approval and readback still read afresh.
            if(preparedForm)Require(target==fixture && mode==initialMode && !recording && job==null &&
                Desktop.CompleteControlTree(initial),"Speech fixture changed during initial setup.");
            bool editsFixture=id==1519 || id==1524 || id==1535 || id==1536 || id==1538;
            bool inspectReady=preparedForm || (defaultPreview && mode=="preview" && labMonitor=="auto" &&
                target==fixture && FixtureDesktop.PrivateWorker && !editsFixture);
            initial=inspectReady?InspectSnapshot(initial,"","",""):await InspectLab("","","");
            if(id>=1001 && id<=1006) {
                try { await DisplayLab(initial,id); }
                finally { ReportDisplayLayer(); }
                return;
            }
            if(labMonitor!="auto" && FixtureDesktop.IsDocumentCase(id)) {
                // FixturePosition already selected this monitor. MoveFixture's
                // larger form layout would cover the document with the panel.
                var screen=LabScreen(labMonitor=="primary");
                var hwnd=new IntPtr(initial.Target.Handle);
                Require(Desktop.Current(initial.Target) && LabWindowDpi(hwnd)==LabDpi(screen) &&
                    System.Windows.Forms.Screen.FromHandle(hwnd).DeviceName==screen.DeviceName &&
                    screen.WorkingArea.Contains(new System.Drawing.Rectangle(initial.Left,initial.Top,initial.Width,initial.Height)),
                    "Document fixture is outside the chosen display.");
            } else if(labMonitor!="auto")initial=id>=1101 || id==415 || id==507 ?
                await PlaceSpeechFixture(initial,labMonitor=="primary",id) :
                await MoveFixture(initial,labMonitor=="primary");
            if(FixtureDesktop.IsPointerDrive(id)) {
#if AIRPILOT_POINTER_LAB
                await ProtectedPointerLab(initial);
                return;
#else
                throw new InvalidOperationException("Pointer cases need a simulated input sender.");
#endif
            }
            if(FixtureDesktop.IsPlannerCase(id)) {
                if(id<=1602)await InstructionSettingsLab(id);
                else if(id>=1611)await LocalInstructionLab(initial,id);
                else await InstructionReviewLab(initial,id);
                await InspectLab("","","");
                return;
            }
            if(FixtureDesktop.IsCheckboxStateCase(id)) { await CheckboxStateLab(initial,id);return; }
            if(FixtureDesktop.IsListeningControlCase(id)) { await ListeningControlLab(initial,id);return; }
            if(FixtureDesktop.IsFieldEditCase(id)) { await FieldEditLab(initial,id);return; }
            if(id==1386 || id==1387 || id==1398 || id==1399) { await SpokenValueLab(initial,id);return; }
            if(id>=1501 && id<=1504) { await ValueReplySafetyLab(initial,id);return; }
            if(id==1505) { await GuidedValueLab(initial);return; }
            if(FixtureDesktop.IsHintRefreshCase(id)) { await HintRefreshLab(initial,id);return; }
            if(id>=1548 && id<=1550) { await SpokenCaptionLab(initial,id);return; }
            if(id==1578 || id==1579) { await TranscriptEditLab(initial,id);return; }
            if(fieldChange) { await FieldChangeLab(initial,id);return; }
            if(offlineCase==2111 && id==111) { await OfflineHoldLab(initial);return; }
            if(id>=1831 && id<=1838) { await OfflineCommandLab(initial,id);return; }
            if(quickAudio) { await QuickAudioLab(initial,id);return; }
            if((id>=1803 && id<=1806) || id==1809 || id==1810) { await QuickCorrectionLab(initial,id);return; }
            if(id>=1817 && id<=1820) { await QuickRetirementLab(initial,id);return; }
            if(FixtureDesktop.IsCaptionCase(id)) { await LiveCaptionLab(initial,id);return; }
            if(FixtureDesktop.IsTypedPreviewCase(id)) { await TypedPreviewLab(initial,id);return; }
            if(id>=1534 && id<=1539) { await PreviewRevisionLab(initial,id);return; }
            if(id>=1529 && id<=1533) { await PreviewCheckboxLab(initial,id);return; }
            if(FixtureDesktop.IsPreviewReviewCase(id)) { await PreviewReviewLab(initial,id);return; }
            if(FixtureDesktop.IsValueCase(id)) { await ValueEditLab(initial,id);return; }
            if(FixtureDesktop.IsSwitchCase(id)) { await WindowSwitchLab(initial,id);return; }
            if(FixtureDesktop.IsToggleCase(id)) { await VoiceToggleLab(initial,id);return; }
            if(id==1211) { await SpokenHandoffLab(initial);return; }
            if(id>=1201 && id<=1215) { await HandoffLab(initial,id);return; }
            if(id>=1101 && id<=1108) { await RevisionLab(initial,id);return; }
            if(id==1109) { await SpokenRevisionLab(initial);return; }
            if(id==1113 || id==1114) { await RevisionBoundaryLab(initial,id);return; }
            if(id>=1110 && id<=1115) { await CountdownLab(initial,id);return; }
            if(id>=901 && id<=915) { await TrailLab(initial,id);return; }
            if(FixtureDesktop.IsScrollCase(id)) { await VoiceScrollLab(initial,id);return; }
            if(id==739) { await SpokenPairStopLab();return; }
            if(id>=733 && id<=740) { await PairedGuardLab(id);return; }
            if(FixtureDesktop.IsDictationCase(id)) { await DictationLab(initial,id);return; }
            string item=L("项目 24","Item 24");
            string listCommand=L("滚动列表，找到并点击项目 24","Scroll the list and click Item 24");
            switch(id) {
                case 601: case 602: case 603: case 604: case 605:
                case 606: case 607: case 608: case 609: case 610:
                case 611: case 612: case 613:
                    await LivePictureLab(initial,id);
                    return;
                case 518: case 519: case 520: case 521: case 522: case 523: case 524: case 533: case 534:
                    await ChoiceVisibilityLab(initial,id);
                    return;
                case 525: case 526: case 532:
                    await ChoiceVoiceLab(initial,id);
                    return;
                case 553: case 554: case 555: case 556: case 557: case 558: case 559:
                case 562: case 563: case 564: case 567: case 568: case 571:
                    await GroupFieldLab(initial,id);
                    return;
                case 560: case 561:
                    await GroupFieldVoiceLab(initial,id);
                    return;
                case 569: case 570:
                    await GroupAfterVoiceLab(initial,id);
                    return;
                case 565: case 566:
                    await GroupWriteBoundaryLab(initial,id);
                    return;
                case 546: case 547: case 549:
                    await RevealBoundaryLab(initial,id);
                    return;
                case 551:
                    await RevealGrammarLab(initial);
                    return;
                case 544: case 545: case 548:
                    await RevealFieldVoiceLab(initial,id);
                    return;
                case 538: case 539: case 540: case 541: case 542: case 543:
                    await RevealFieldLab(initial,id);
                    return;
                case 535: case 536: case 537:
                    await ChoicePreviewLab(initial,id);
                    return;
                case 527: case 528:
                    await ChoiceBoundaryLab(initial,id);
                    return;
                case 501: case 502: case 503: case 504: case 505:
                case 506: case 507: case 508: case 509: case 510: case 511:
                case 512: case 513: case 514: case 515: case 516: case 517:
                    await GuideLab(initial,id);
                    return;
                case 316: case 416:
                    await WatchCopyLab(initial,id==416);
                    return;
                case 317:
                    await WatchSafetyLab(initial);
                    return;
                case 318:
                    await WatchTypingLab(initial);
                    return;
                case 319:
                    await WatchSpeechEditLab(initial);
                    return;
                case 215:
                    await SteeringLab(initial);
                    return;
                case 415:
                    await SpokenSteeringLab(initial);
                    return;
                case 23:
                    await SheetBrowser(initial);
                    return;
#if AIRPILOT_DRIVE_LAB && !AIRPILOT_POINTER_LAB
                case 324: case 325: case 326: case 327: case 328: case 329: case 330: case 331:
                case 332: case 333: case 334: case 335: case 336: case 337:
                    await DriveSignal(initial,id);
                    return;
#endif
                case 24: case 25:
                    if(labAttendedDrive)await AttendedDrive(id);
                    else await TakeoverLab(initial,id);
                    return;
                case 27: case 28: case 29: case 30:
                    await BrowserSafety(initial,id);
                    return;
                case 126:
                    await SpokenLab(26,initial,20);
                    return;
                case 216:
                    await ListeningLab(initial);
                    return;
                case 11: case 12: case 13: case 14: case 26:
                    await SpokenLab(id,initial);
                    return;
                case 117: case 217:
                    await PictureLab(initial,id==217);
                    break;
                case 116:
                    await SpokenWatch(initial);
                    log=" timer";
                    break;
                case 118: case 119: case 120:
                    await SendLab(listCommand);
                    await Review("reveal",item,item);
                    Require(proposal!=null && proposal.Op=="click","Expected a click review.");
                    var shown=await InspectLab("","","");
                    var mutate=new Step{ Op="click",Id=One(shown,"button","Change lab list").Id };
                    await Task.Run(()=>Desktop.Execute(shown,mutate,false,CancellationToken.None));
                    await Task.Delay(300);
                    var changed=await InspectLab("",""," changed");
                    if(id==120) {
                        var oldNode=Rules.Bound(reviewing,proposal);
                        var newNode=One(changed,"button",item);
                        Console.WriteLine("Truncated view {0} nodes, button #{1} to #{2}, same runtime {3}, same surface {4}",
                            changed.Nodes.Count,oldNode.Id,newNode.Id,oldNode.RuntimeKey==newNode.RuntimeKey,
                            reviewing.Surface==changed.Surface);
                        Require(changed.Nodes.Count==450,"Expected the traversal limit.");
                        Require(await Task.Run(()=>Desktop.LocateButton(changed,item,CancellationToken.None))==null,
                            "A partial UIA tree was treated as a unique list match.");
                    } else Require(Rules.StillBound(reviewing,changed,proposal),"Expected the same visible button.");
                    await Review("click",item);
                    Require(Elements(feed).OfType<TextBlock>().Any(b=>b.Text.Contains("List changed") ||
                        (id==120 && b.Text.Contains(L("窗口或控件已变化","Target changed")))),
                        "List change was not detected at dispatch.");
                    await Task.Delay(500);
                    log=" changed";
                    break;
                case 109: case 529:
                    await ChoiceSafety(initial);
                    return;
                case 209: case 530:
                    await ChoiceReplyLab(initial);
                    return;
                case 210: case 531:
                    await ChoiceTabLab(initial);
                    return;
                case 309: case 409:
                    await SpokenChoiceLab(initial,id==409);
                    return;
                case 0:
                    await ScrollBoundaries(fixture,listCommand,item);
                    return;
                case 1:
                    Desktop.GuideFixture(initial);
                    await SendLab(L("高亮标题","Highlight Title"));
                    await CheckHighlight(initial,One(initial,"field",title));
                    break;
                case 2:
                    await SendLab(L("在标题填入 Orchid","Fill Title with Orchid"));
                    expectedTitle="Orchid";log=" subject";
                    await Review("set",title,expectedTitle);
                    break;
                case 3:
                    await SendLab(L("在备注填入「先核对，然后保存」","Fill Notes with “check then save”"));
                    expectedNotes=L("先核对，然后保存","check then save");log=" notes";
                    await Review("set",notes,expectedNotes);
                    break;
                case 4:
                    await SendLab(L("在备注填入 行程 ✈️ B7","Fill Notes with 行程 ✈️ B7"));
                    expectedNotes="行程 ✈️ B7";log=" notes";
                    await Review("set",notes,expectedNotes);
                    break;
                case 5:
                    await SendLab(L("在标题填入 Friday","Fill Title with Friday"));
                    await Review("set",title,"Friday");
                    await InspectLab("Friday",""," subject");
                    await SendLab(L("改成 Monday","Change to Monday"));
                    expectedTitle="Monday";log=" subject subject";
                    await Review("set",title,expectedTitle);
                    break;
                case 6:
                    await SendLab(L("在标题填入 Plan，然后在备注填入 09:00","Fill Title with Plan, then fill Notes with 09:00"));
                    await Review("set",title,"Plan");
                    await InspectLab("Plan",""," subject");
                    await Review("set",notes,"09:00");
                    expectedTitle="Plan";expectedNotes="09:00";log=" subject notes";
                    break;
                case 7:
                    await SendLab(L("切换开关置顶","Toggle Pin"));
                    await Review("toggle",L("置顶","Pin"));log=" pin";
                    break;
                case 8:
                    await SendLab(L("点击保存","Click Save"));
                    await Review("click",L("保存","Save"));log=" save";
                    break;
                case 9:
                    await SendLab(L("点击检查","Click Check"));
                    Require(Elements(feed).OfType<TextBlock>().Any(b=>b.Text.StartsWith(
                        L("没有找到唯一匹配","No unique local match"))),"Missing visible ambiguity notice.");
                    break;
                case 10:
                    await SendLab(L("在标题填入 Skip","Fill Title with Skip"));
                    await Review("set",title,"Skip",true);
                    break;
                case 15:
                    await SendLab(L("在标题填入 Old，然后点击保存","Fill Title with Old, then click Save"));
                    Require(decision!=null && SameFixture(reviewing) && proposal.Op=="set" && proposal.Text=="Old" &&
                        Rules.Bound(reviewing,proposal).Name==title,"Missing original review.");
                    firstReview=labTimer.ElapsedMilliseconds;
                    var priorDecision=decision;
                    input.Text=L("改成 New","Change to New");
                    Submit(true);
                    for(int i=0;i<500 && (decision==null || decision==priorDecision);i++) await Task.Delay(20);
                    Require(priorDecision.Task.IsCompleted && !await priorDecision.Task,"Old action was not cancelled.");
                    cancellations++;
                    await InspectLab("","","");
                    expectedTitle="New";log=" subject";
                    await Review("set",title,"New");
                    break;
                case 16:
                    var timer=One(initial,"button",L("四秒后换代号","Change code in 4s"));
                    var start=new Step { Op="click",Id=timer.Id };
                    await Task.Run(()=>Desktop.Execute(initial,start,false,CancellationToken.None));
                    await SendLab(L("等代号变化后，读出新代号","After the code changes, read the new code"));
                    Require(Elements(feed).OfType<TextBlock>().Any(b=>b.Text.EndsWith("M4")),
                        "Missing changed code in the response.");
                    log=" timer";
                    break;
                case 18: case 550:
                    double before=await Task.Run(()=>ScrollPosition(fixture,item,false));
                    await SendLab(listCommand);
                    await Review("reveal",item,item);
                    await InspectLab("","","");
                    double after=await Task.Run(()=>ScrollPosition(fixture,item,true));
                    Require(after>before,"No list movement before second approval.");
                    Console.WriteLine("List scrolled {0:F1}% to {1:F1}% before click",before,after);
                    await Review("click",item);
                    log=" rows";
                    break;
                default: throw new Exception("Unknown case.");
            }
            Require(job==null && decision==null,"Unexpected extra action or review.");
            await InspectLab(expectedTitle,expectedNotes,log);
            elapsed=labTimer.ElapsedMilliseconds;
            if(id==8 || id==10) {
                await Task.Delay(5000);
                await InspectLab(expectedTitle,expectedNotes,log);
            }
        }
    }
}
