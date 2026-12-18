// BrowserLab, its Edge fixture and optional Practice child share a noninteractive
// desktop without changing the operator's foreground window or display settings.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AirPilot
{
    internal static class FixtureDesktop
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Startup
        {
            internal int Size;
            internal string Reserved,Desktop,Title;
            internal int X,Y,Width,Height,CharsX,CharsY,Fill,Flags;
            internal short Show,Length;
            internal IntPtr Bytes,Input,Output,Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Child { internal IntPtr Process,Thread; internal int Pid,Tid; }
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,int flags,int access,IntPtr security);
        [DllImport("user32.dll",SetLastError=true)] static extern bool CloseDesktop(IntPtr desk);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr parameter,string caption,
            uint flags,uint milliseconds,out IntPtr result);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr desk,int index,StringBuilder value,int size,out int used);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateProcess(string file,StringBuilder command,IntPtr process,IntPtr thread,bool inherit,
            int flags,IntPtr environment,string directory,ref Startup startup,out Child child);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle,uint timeout);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process,out int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process,uint code);

        const uint WaitTimeout=258;
        static string workerDesktop,workerEdge,switchId;

        internal static bool PrivateWorker
        {
            get {
                if(workerDesktop==null)return false;
                if(!Named(GetThreadDesktop(GetCurrentThreadId()),workerDesktop))
                    throw new InvalidOperationException("The worker left its private desktop.");
                return true;
            }
        }

        internal static bool IsCheckboxStateCase(int test) { return test>=1346 && test<=1361; }
        internal static bool IsListeningControlCase(int test) { return test>=1362 && test<=1372; }
        internal static bool IsFieldEditCase(int test) { return test>=1373 && test<=1385; }
        internal static bool IsValueCase(int test) { return test>=1386 && test<=1399 || test>=1501 && test<=1505; }
        internal static bool IsTemporaryPointerCase(int test) { return test>=1551 && test<=1556; }
        internal static bool IsHintRefreshCase(int test) { return test>=1506 && test<=1517 || IsTemporaryPointerCase(test); }
        internal static bool IsPreviewReviewCase(int test) { return test>=1518 && test<=1539; }
        internal static bool IsCaptionCase(int test) { return test>=1540 && test<=1550; }
        internal static bool IsTypedPreviewCase(int test) { return test>=1841 && test<=1850; }
        internal static bool IsPairedCopyCase(int test) { return test>=1901 && test<=1911; }
        internal static bool IsSwitchCase(int test)
        {
            return (test>=1301 && test<=1345) || (test>=1557 && test<=1599) || (test>=1801 && test<=1825) ||
                IsTypedPreviewCase(test) || IsPairedCopyCase(test) || test==1912 ||
                IsCheckboxStateCase(test) || IsListeningControlCase(test) ||
                IsFieldEditCase(test) || IsValueCase(test) || IsHintRefreshCase(test) || IsPreviewReviewCase(test) || IsCaptionCase(test);
        }
        internal static bool IsToggleCase(int test) { return test>=1401 && test<=1440; }
        internal static bool IsPlannerCase(int test) { return test>=1601 && test<=1613; }
        internal static bool IsPointerCase(int test) { return test>=1701 && test<=1704; }
        internal static bool IsPointerDrive(int test) { return test>=1705 && test<=1711; }
        internal static bool IsPointerPractice(int test) { return IsPointerDrive(test) && test!=1711; }
        internal static bool IsSpokenToggle(int test)
        {
            return test==1402 || test==1410 || test==1411 || test==1417 || test==1418 ||
                test==1422 || test==1423 || (test>=1425 && test<=1427) || test==1430 || test==1431 ||
                test==1435 || test==1436 || test==1437;
        }
        internal static bool InitiallyChecked(int test) { return test==1412 || test==1418 || test==1426; }
        internal static bool IsDictationCase(int test) { return test>=701 && test<=743; }
        internal static bool IsScrollCase(int test) { return test>=801 && test<=851; }
        internal static bool IsSpokenScroll(int test)
        {
            return test==802 || test==817 || test==820 || test==831 || test==832 || test==834 || test==849 || StartsAtMiddle(test);
        }
        internal static bool StartsUp(int test) { return test==835 || test==836 || test==842; }
        internal static bool StartsAtMiddle(int test) { return StartsUp(test) || test==840 || test==841; }
        internal static bool IsReadingPage(int test) { return test==815 || test==817; }
        internal static bool IsDocumentCase(int test)
        {
            return (test>=818 && test<=824) || test==827 || (test>=831 && test<=846);
        }
        // Add 2000 to an existing case to run the same page and action
        // through Offline speech. Reject all non-enumerated combinations.
        internal static bool IsOfflineAction(int test)
        {
            switch(test) {
                case 2011: case 2012: case 2013: case 2014: case 2026: case 2111: case 2113: case 2126: case 2213: case 2313: case 2525: case 2526: case 2532: case 2544: case 2545: case 2548: case 2560: case 2561: case 2569: case 2570:
                case 2701: case 2703: case 2707: case 2709: case 2713: case 2720: case 2721: case 2723: case 2724: case 2730: case 2732:
                case 3841: case 3842: case 3843: case 3901: case 3908: case 3909:
                case 2739: case 3109: case 3333: case 3362: case 3368: case 3573: case 3807: case 3808:
                case 2803: case 2820: case 2832: case 2835: case 2836: case 2840: case 2841: case 2842: case 2843: case 2849:
                case 3403: case 3410: case 3411: case 3414: case 3417: case 3418: case 3425: case 3426: case 3430: case 3431: case 3435: case 3436:
                    return true;
                default: return false;
            }
        }
        internal static bool IsOfflineCommandAudio(int test)
        {
            return test>=1831 && test<=1838 || test==3109 || test==3333 || test==3362 ||
                test==3573 || test==3807 || test==3808 || (test>=3841 && test<=3843) || test==3901 || test==3908 || test==3909;
        }
        internal static bool IsOfflineSpeech(int test)
        {
            return (test>=1826 && test<=1838) || IsOfflineAction(test);
        }
        internal static int ActionFixture(int test)
        {
            // Exercise the same rejected English utterance on the #13 form.
            return test==2113 || test==2213 || test==2313?13:IsOfflineAction(test)?test-2000:test;
        }

        internal static bool RequiresPrivateDesktop(int test)
        {
            return test==1008 || (test>=516 && test<=571) || IsOfflineSpeech(test) || IsSwitchCase(test) || IsToggleCase(test) || IsPlannerCase(test) ||
                IsPointerCase(test) || IsPointerDrive(test) ||
                (IsScrollCase(test) && test>=817) || (IsDictationCase(test) && test>=719);
        }

        internal static string ScrollPage(string page,int test)
        {
            if(test==552)return Path.Combine(Path.GetDirectoryName(page),"delivery.html");
            if(IsReadingPage(test))return Path.Combine(Path.GetDirectoryName(page),"voice-scroll.html");
            if(IsDocumentCase(test))return Path.Combine(Path.GetDirectoryName(page),"page-scroll.html");
            return page;
        }

        static bool Named(IntPtr handle,string expected)
        {
            var name=new StringBuilder(128);
            int used;
            return handle!=IntPtr.Zero && GetUserObjectInformation(handle,2,name,name.Capacity*2,out used) &&
                string.Equals(name.ToString(),expected,StringComparison.OrdinalIgnoreCase);
        }

        static string Log(string id)
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desktop-"+id+".log");
        }

        static void Validate(string[] args)
        {
            int test,port;
            bool sense,bilingual;
            if(!int.TryParse(args[3],out test) || !int.TryParse(args[5],out port) || port<1024 || port>65535 ||
                (args[2]!="zh" && args[2]!="en") || !bool.TryParse(args[6],out sense) ||
                !bool.TryParse(args[7],out bilingual) || (sense && bilingual) ||
                (IsOfflineSpeech(test) && (sense || bilingual)) || ((test==2113 || test==2213 || test==2313 || test==3909) && args[2]!="en") ||
                ((test==720 || test==721 || test==723 || test==724 || test==730 || (test>=732 && test<=740) || IsSpokenScroll(test) || test==1109 || test==1211 ||
                  test==1301 || test==1312 || test==1321 || test==1333 || test==1346 || test==1360 ||
                  test==1362 || test==1386 || test==1398 || test==1518 || test==1529 || test==1539 ||
                  (test>=1548 && test<=1550) || test==1557 || test==1558 || test==1573 || test==1578 || test==1581 || test==1582 || test==1590 ||
                  test==1592 || test==1608 || test==1613 || test==1704 || test==1709 ||
                  test==1801 || test==1802 || test==1807 || test==1808 || (test>=1811 && test<=1816) ||
                  test==1901 || test==1908 || IsSpokenToggle(test)) && !bilingual) ||
                args[8]!="False" || args[9]!="False" ||
                !new[]{"auto","primary","secondary"}.Contains(args[10],StringComparer.OrdinalIgnoreCase) ||
                !(test==1007 || test==1008 || test>=501 && test<=524 || test>=527 && test<=531 || test>=533 && test<=543 || test==546 || test==547 || test>=549 && test<=559 || test>=562 && test<=568 || test==571 || IsOfflineSpeech(test) || IsDictationCase(test) || IsScrollCase(test) ||
                  test>=1101 && test<=1115 || test>=1201 && test<=1215 || IsSwitchCase(test) ||
                  IsToggleCase(test) || IsPlannerCase(test) || IsPointerCase(test) || IsPointerDrive(test)))
                throw new InvalidOperationException("Expected an isolated guidance, speech or window switch case.");
            var edge=new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles}
                .Select(f=>Path.Combine(Environment.GetFolderPath(f),@"Microsoft\Edge\Application\msedge.exe"));
            var root=AppDomain.CurrentDomain.BaseDirectory;
            var page=Path.GetFullPath(Path.Combine(root,@"..\..\tests\fixtures\lab.html"));
            var fixture=ScrollPage(page,ActionFixture(test));
            string log=Path.GetFileName(args[4]);
            Guid result;
            if(!Named(GetProcessWindowStation(),"WinSta0") ||
                (test==1007 || test==1008 || (test>=1826 && test<=1830) || IsPointerCase(test) || IsPointerPractice(test)
                    ? args[0]!="unused" : !edge.Contains(args[0],StringComparer.OrdinalIgnoreCase)) ||
                !string.Equals(page,args[1],StringComparison.OrdinalIgnoreCase) ||
                log.Length!=44 || !Guid.TryParseExact(log.Substring(8,32),"N",out result) ||
                !string.Equals(args[4],Path.Combine(root,"results-"+result.ToString("N")+".tsv"),StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(page) || !File.Exists(args[4]) ||
                !File.Exists(fixture) || (File.GetAttributes(fixture)&FileAttributes.ReparsePoint)!=0 ||
                ((File.GetAttributes(page)|File.GetAttributes(args[4]))&FileAttributes.ReparsePoint)!=0 ||
                args.Any(a=>a.Contains("\"") || a.EndsWith("\\",StringComparison.Ordinal)))
                throw new InvalidOperationException("Invalid private browser arguments.");
        }

        internal static void CheckDesktop(string id)
        {
            Guid marker;
            if(!Guid.TryParseExact(id,"N",out marker) || id!=marker.ToString("N") ||
                !Named(GetProcessWindowStation(),"WinSta0") ||
                !Named(GetThreadDesktop(GetCurrentThreadId()),"AirPilotLab-"+id))
                throw new InvalidOperationException("Missing private test desktop.");
        }

        internal static void CheckWorker(string[] args)
        {
            Validate(args);
            string id=args[12];
            CheckDesktop(id);
            workerDesktop="AirPilotLab-"+id;
            workerEdge=args[0]=="unused"?null:args[0];
            if(IsSwitchCase(ActionFixture(int.Parse(args[3]))) || IsPointerPractice(int.Parse(args[3])))switchId=id;
            var log=new StreamWriter(new FileStream(Log(id),FileMode.CreateNew,FileAccess.Write,FileShare.Read),
                new UTF8Encoding(false)) { AutoFlush=true };
            Console.SetOut(log);
            Console.SetError(Console.Out);
            Console.WriteLine("Separate test desktop verified.");
        }

        internal static void CheckWindow(IntPtr window,int pid)
        {
            if(workerDesktop==null)return;
            int owner;
            uint thread=GetWindowThreadProcessId(window,out owner);
            if(thread==0 || owner!=pid || !Named(GetThreadDesktop(thread),workerDesktop))
                throw new InvalidOperationException("Fixture window is not on the verified test desktop.");
        }

        internal static void CheckIdentity(Target target)
        {
            if(workerDesktop==null)return;
            var wrong=new Target { Handle=target.Handle,Pid=target.Pid,Name=target.Name,Born=target.Born+1 };
            if(Desktop.Current(wrong))throw new InvalidOperationException("Accepted a different process creation time.");
            wrong.Born=target.Born;
            wrong.Name="other-fixture";
            if(Desktop.Current(wrong))throw new InvalidOperationException("Accepted a different process image.");
            wrong.Name=target.Name.ToUpperInvariant();
            if(!Desktop.Current(wrong))throw new InvalidOperationException("Lost the verified Edge process.");
        }

        internal static Process StartEdge(ProcessStartInfo start)
        {
            if(workerDesktop==null)return Process.Start(start);
            if(start.UseShellExecute || start.FileName!=workerEdge)
                throw new InvalidOperationException("Unverified private Edge launch.");
            return StartChild(workerEdge,start.Arguments,0);
        }

        internal static void CheckSwitchDesktop()
        {
            if(switchId==null)throw new InvalidOperationException("Practice requires a private window switch case.");
            CheckDesktop(switchId);
        }

        internal static Process StartPractice(bool chinese,bool countEdits=false)
        {
            CheckSwitchDesktop();
            return StartChild(typeof(BrowserLab).Assembly.Location,
                (countEdits?"--copy-practice-worker ":"--practice-worker ")+switchId+(chinese?" zh":" en"),0x08000000);
        }

        // Change only the caption of this case's private Practice process.
        // WM_SETTEXT goes to the verified top-level HWND, never an editor.
        internal static void ChangePracticeCaption(Process child,Target note)
        {
            CheckSwitchDesktop();
            child.Refresh();
            var handle=new IntPtr(note.Handle);
            CheckWindow(handle,child.Id);
            if(child.HasExited || child.Id!=note.Pid || child.MainWindowHandle!=handle ||
                child.StartTime.ToUniversalTime().Ticks!=note.Born || child.MainWindowTitle!=note.Title ||
                !note.Title.StartsWith("AirPilot  /  ",StringComparison.Ordinal) || !Desktop.Current(note))
                throw new InvalidOperationException("The private practice window changed.");
            string caption=note.Title+" (changed)";
            IntPtr result;
            if(SendMessageTimeout(handle,0x000C,IntPtr.Zero,caption,0x0002,1500,out result)==IntPtr.Zero ||
                result==IntPtr.Zero)throw new InvalidOperationException("Could not change the practice caption.");
            child.Refresh();
            CheckWindow(handle,child.Id);
            if(child.MainWindowHandle!=handle || child.MainWindowTitle!=caption)
                throw new InvalidOperationException("Unverified practice caption change.");
        }

        static Process StartChild(string exe,string arguments,int flags)
        {
            if(workerDesktop==null || !Named(GetThreadDesktop(GetCurrentThreadId()),workerDesktop))
                throw new InvalidOperationException("Unverified private child launch.");
            var info=new Startup { Size=Marshal.SizeOf(typeof(Startup)),Desktop=@"WinSta0\"+workerDesktop };
            var command=new StringBuilder("\""+exe+"\" "+arguments);
            Child child;
            if(!CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,false,flags,IntPtr.Zero,null,ref info,out child))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Process process=null;
            try {
                if(WaitForSingleObject(child.Process,0)!=WaitTimeout)
                    throw new InvalidOperationException("Private child exited during startup.");
                process=Process.GetProcessById(child.Pid);
                // Pin a managed handle while the exact process returned by
                // CreateProcess is still alive. Never attach to a reused PID.
                if(process.Handle==IntPtr.Zero || WaitForSingleObject(child.Process,0)!=WaitTimeout)
                    throw new InvalidOperationException("Private child exited before attachment.");
                return process;
            } catch {
                if(process!=null)process.Dispose();
                if(WaitForSingleObject(child.Process,0)==WaitTimeout && TerminateProcess(child.Process,1))
                    WaitForSingleObject(child.Process,3000);
                throw;
            } finally { CloseHandle(child.Thread);CloseHandle(child.Process); }
        }

        internal static int Run(string[] args)
        {
            Validate(args);
            string id=Guid.NewGuid().ToString("N");
            string name="AirPilotLab-"+id;
            var start=new Startup { Size=Marshal.SizeOf(typeof(Startup)),Desktop=@"WinSta0\"+name };
            IntPtr desktop=IntPtr.Zero;
            int error=0;
            // CloseDesktop cannot release a desktop attached to a live thread.
            var creator=new Thread(()=>{
                desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x0002,IntPtr.Zero);
                if(desktop==IntPtr.Zero)error=Marshal.GetLastWin32Error();
            });
            creator.Start();
            creator.Join();
            if(desktop==IntPtr.Zero)throw new Win32Exception(error);
            try {
                string exe=typeof(BrowserLab).Assembly.Location;
                var command=new StringBuilder("\""+exe+"\" "+string.Join(" ",args.Take(11).Select(a=>"\""+a+"\""))+
                    " --worker "+id);
                Child worker;
                if(!CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,
                    null,ref start,out worker))throw new Win32Exception(Marshal.GetLastWin32Error());
                try {
                    int code;
                    if(WaitForSingleObject(worker.Process,uint.MaxValue)!=0 || !GetExitCodeProcess(worker.Process,out code))
                        throw new InvalidOperationException("Cannot verify the test process exit.");
                    if(!File.Exists(Log(id)))throw new InvalidOperationException("Test desktop did not initialize.");
                    Console.Write(File.ReadAllText(Log(id),Encoding.UTF8));
                    return code;
                } finally { CloseHandle(worker.Thread);CloseHandle(worker.Process); }
            } finally {
                if(!CloseDesktop(desktop))throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
    }
}
