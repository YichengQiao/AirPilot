using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AirPilot
{
    internal sealed class CalcRead
    {
        internal SheetRequest Request;
        internal string[] Values;
        internal string Sheet,Total,Title,Identity,Ticket;
        internal bool Checked;
    }

    public static partial class Desktop
    {
        internal static bool CalcExists(Target t)
        {
            if(t==null || Owner(new IntPtr(t.Handle))!=t.Pid)return false;
            try {
                using(var p=Process.GetProcessById(t.Pid))return !p.HasExited && Birth(p)==t.Born;
            } catch(Exception) {return false;}
        }

        // Address only the frame supplied by the private UNO connection.
        // Never enumerate all open spreadsheets or switch to another one.
        internal static Target CalcWindow(long handle,string program,Target before)
        {
            var hwnd=new IntPtr(handle);
            int pid=Owner(hwnd);
            if(pid<=0 || !Visible(hwnd) || IsHungAppWindow(hwnd) || !IsWindowEnabled(hwnd))
                throw new InvalidOperationException("请还原表格并关闭对话框。 Restore the sheet and dismiss its dialogs.");
            using(var process=Process.GetProcessById(pid)) {
                var caption=new StringBuilder(512);
                int length=GetWindowText(hwnd,caption,caption.Capacity);
                var t=new Target { Handle=handle, Pid=pid, Born=Birth(process), Name=process.ProcessName, Title=caption.ToString() };
                if(length<1 || length>=caption.Capacity-1 || !Current(t) ||
                    !string.Equals(process.MainModule.FileName,Path.Combine(program,"soffice.bin"),StringComparison.OrdinalIgnoreCase) ||
                    (before!=null && (before.Pid!=t.Pid || before.Born!=t.Born || before.Handle!=handle)))
                    throw new InvalidOperationException("表格窗口已变化。 Spreadsheet window changed.");
                return t;
            }
        }
    }

    internal sealed partial class CalcLink : IDisposable
    {
        readonly string program;
        readonly Process helper;
        readonly SemaphoreSlim gate=new SemaphoreSlim(1,1);
        int disposed;
        internal Target Window { get; private set; }
        static string ProgramFolder { get { return Environment.GetEnvironmentVariable("AIRPILOT_CALC_HOME"); } }
        internal static bool Available { get {
            var path=ProgramFolder;
            return !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) &&
                File.Exists(Path.Combine(path,"python.exe")) && File.Exists(Path.Combine(path,"soffice.exe"));
        } }
        internal bool Alive { get {
            return disposed==0 && !helper.HasExited && Window!=null && Owns(Window) && Desktop.CalcExists(Window);
        } }
        internal bool Owns(Target t)
        {
            return Window!=null && t!=null && t.Handle==Window.Handle && t.Pid==Window.Pid && t.Born==Window.Born;
        }

        sealed class Answer
        {
            public long hwnd { get; set; }
            public string identity { get; set; }
            public string sheet { get; set; }
            public string[] values { get; set; }
            public string ticket { get; set; }
            public string formula { get; set; }
            public bool verified { get; set; }
            public string error { get; set; }
        }

        static void CheckRuntime(string path,string name,string expected)
        {
            using(var hash=SHA256.Create())
            using(var file=File.OpenRead(Path.Combine(path,name))) {
                if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=expected)
                    throw new InvalidOperationException("Calc 文件校验失败。 Calc runtime verification failed.");
            }
        }
        static string WorkerCode()
        {
            using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("AirPilot.CalcWorker")) {
                if(source==null)throw new InvalidOperationException("Missing Calc helper.");
                using(var data=new MemoryStream()) { source.CopyTo(data);return Convert.ToBase64String(data.ToArray()); }
            }
        }
        CalcLink(string home,CancellationToken stop)
        {
            program=Path.GetFullPath(home);
            CheckRuntime(program,"python.exe","EA71FFF0710D5C5E65A8128631EC9369812F36F985A5A7A98DE8AEC8E9F8EDEB");
            CheckRuntime(program,"soffice.exe","B5C4D2AE9FB6F83813D8BFFAF0256FF232313431194487D87BD0169D526DB91F");
            CheckRuntime(program,"soffice.bin","B96AA13D0BF7569A28FBA0E50350679E2D9C3632593FC04382390F0D0C41F7E4");
            CheckRuntime(program,"pyuno.pyd","32D98B1700FE1D903698432587579AFD848500568C4CFCC68BD035529FC63266");
            CheckRuntime(program,"uno.py","B3595C91A0660AD99E85F82504B9EFE1092F2DD6FA9300E27D02180A42AA4183");
            var code=WorkerCode();
            string profile=Path.Combine(Path.GetTempPath(),"AirPilot-Calc-"+Guid.NewGuid().ToString("N"));
            var start=new ProcessStartInfo(Path.Combine(program,"python.exe"),
                "-I -u -B -c \"import base64,sys;exec(base64.b64decode(sys.stdin.buffer.readline()));run()\" \""+profile+"\"") {
                WorkingDirectory=program,UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            stop.ThrowIfCancellationRequested();
            helper=Process.Start(start);
            try {
                helper.BeginErrorReadLine(); // Never echo a workbook name or provider traceback.
                helper.StandardInput.WriteLine(code);
                helper.StandardInput.Flush();
            } catch { Dispose();throw; }
        }
        internal static async Task<CalcLink> Open(CancellationToken stop)
        {
            if(!Available) throw new InvalidOperationException("请先准备 Calc。 Prepare Calc first.");
            string path=ProgramFolder;
            var link=await Task.Run(()=>new CalcLink(path,stop),stop);
            try {
                var first=await link.Exchange(null,stop,70000);
                link.Window=Desktop.CalcWindow(first.hwnd,path,null);
                return link;
            } catch { link.Dispose();throw; }
        }
        static InvalidOperationException Issue(string error)
        {
            switch(error) {
                case "occupied":return new InvalidOperationException("目标单元格不为空。 Choose an empty cell.");
                case "number":return new InvalidOperationException("仅接受普通数值，不接受公式、日期或文本。 Use plain numbers, without dates, text or formulas.");
                case "protected":return new InvalidOperationException("无法使用受保护、隐藏或合并的单元格。 Protected, hidden or merged cells are unavailable.");
                case "startup":return new InvalidOperationException("无法连接到独立的 Calc 窗口。 Could not connect to the new Calc window.");
                case "automatic":return new InvalidOperationException("请启用自动计算。 Enable automatic calculation first.");
                case "unverified":return new InvalidOperationException("无法核实公式，请检查表格。 Unverified formula. Check the spreadsheet.");
                default:return new InvalidOperationException("表格已变化或连接中断，请重新核对。 Sheet changed or disconnected. Review again.");
            }
        }

        async void Drain(Task<string> pending)
        {
            try {
                if(await Task.WhenAny(pending,Task.Delay(8000))!=pending || await pending==null)Dispose();
            } catch(Exception) { Dispose(); }
            finally { gate.Release(); }
        }

        async Task<Answer> Exchange(object message,CancellationToken stop,int timeout=8000,bool writing=false)
        {
            await gate.WaitAsync(stop);
            bool draining=false;
            try {
                if(disposed!=0 || helper.HasExited)throw Issue("changed");
                var json=new JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=6};
                if(message!=null) {
                    Desktop.CalcWindow(Window.Handle,program,Window);
                    string wire=json.Serialize(message);
                    stop.ThrowIfCancellationRequested();
                    helper.StandardInput.WriteLine(wire);
                    helper.StandardInput.Flush();
                }
                var read=helper.StandardOutput.ReadLineAsync();
                if(await Task.WhenAny(read,Task.Delay(timeout,writing?CancellationToken.None:stop))!=read) {
                    if(message!=null && stop.IsCancellationRequested && !writing) {
                        draining=true;
                        Drain(read);
                        throw new OperationCanceledException(stop);
                    }
                    // Never associate a late reply with a subsequent operation.
                    Dispose();
                    if(writing)throw Issue("unverified");
                    stop.ThrowIfCancellationRequested();
                    throw new TimeoutException("表格响应超时，请检查结果。 Calc timed out. Check the workbook.");
                }
                var line=await read;
                if(!writing)stop.ThrowIfCancellationRequested();
                if(line==null || line.Length>16384)throw Issue(writing?"unverified":"changed");
                var reply=json.Deserialize<Answer>(line);
                if(reply!=null && reply.error=="canceled" && stop.IsCancellationRequested)
                    throw new OperationCanceledException(stop);
                if(reply==null || !string.IsNullOrEmpty(reply.error))throw Issue(reply==null?"changed":reply.error);
                if(reply.hwnd==0 || string.IsNullOrEmpty(reply.identity) || string.IsNullOrEmpty(reply.sheet))throw Issue("changed");
                if(Window!=null)Window.Title=Desktop.CalcWindow(reply.hwnd,program,Window).Title;
                return reply;
            } catch(IOException) { Dispose();throw Issue(writing?"unverified":"changed"); }
            finally {if(!draining)gate.Release();}
        }
        internal async Task<Shot> View(CancellationToken stop)
        {
            var reply=await Exchange(new{op="view"},stop);
            return new Shot {Target=Window,Surface=reply.identity,SheetName=reply.sheet,Sensitive=true};
        }
        internal async Task<CalcRead> Read(SheetRequest request,string identity,CancellationToken stop)
        {
            var r=await Exchange(new{op="read",cells=request.Cells,dest=request.Destination,identity=identity},stop);
            string total;
            if(string.IsNullOrEmpty(r.ticket) || !request.TryTotal(r.values,out total))throw Issue("number");
            return new CalcRead{Request=request,Values=r.values,Sheet=r.sheet,Identity=r.identity,
                Title=Window.Title,Ticket=r.ticket,Total=total};
        }
        internal async Task Verify(CalcRead approved,CancellationToken stop)
        {
            if(approved.Checked || Window.Title!=approved.Title)throw Issue("changed");
            var r=await Exchange(new{op="check",ticket=approved.Ticket},stop);
            if(r.identity!=approved.Identity || Window.Title!=approved.Title)throw Issue("changed");
            approved.Checked=true;
        }
        internal async Task Write(CalcRead approved,CancellationToken stop)
        {
            if(!approved.Checked || !approved.Request.IsFormula ||
                Desktop.CalcWindow(Window.Handle,program,Window).Title!=approved.Title)throw Issue("changed");
            approved.Checked=false;
            string name=@"Local\AirPilotCalc-"+Guid.NewGuid().ToString("N");
            using(var permit=new EventWaitHandle(false,EventResetMode.ManualReset,name))
            using(stop.Register(()=>permit.Set())) {
                var r=await Exchange(new{op="write",ticket=approved.Ticket,total=approved.Total,
                    formula=approved.Request.Formula,permit=name},stop,8000,true);
                if(!r.verified || r.formula!=approved.Request.Formula || r.sheet!=approved.Sheet)throw Issue("unverified");
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            // Closing stdin ends the private connection. Never terminate Calc
            // or close a workbook just because AirPilot has stopped.
            try { helper.StandardInput.Close(); } catch(Exception) {}
            helper.Dispose();
        }
    }
}
