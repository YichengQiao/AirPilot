// Disposable RichEditD2DPT or system RICHEDIT50W control. No Notepad activation, files, restored tabs,
// desktop enumeration, foreground input or screenshots.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AirPilot;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static bool LabEditor(Shot shot,Node node,IntPtr expected)
        {
            return node!=null && EditHandle(Reference(shot,node.Id).Element,shot.Target)==expected &&
                node.ValueHash==Convert.ToBase64String(Digest(node.Value));
        }
        internal static string LabFieldInfo(Shot shot,Node node,IntPtr expected,string value)
        {
            if(node==null)return "no unique editable field";
            var e=Reference(shot,node.Id).Element;
            var hwnd=new IntPtr(e.Current.NativeWindowHandle);
            object pattern;
            bool hasValue=e.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern,out pattern);
            return string.Format("HWND match={0}, class={1}, recognized={2}, length={3}, exact={4}, +CR={5}, +LF={6}, ValuePattern={7}, native exact={8}",
                hwnd==expected,hwnd==expected?WindowClass(hwnd):"unknown",EditHandle(e,shot.Target)==expected,
                node.Value.Length,node.Value==value,node.Value==value+"\r",node.Value==value+"\n",hasValue,
                hwnd==expected && ClassicValue(e,shot.Target)==value);
        }
    }
}

static class RichEditLab
{
    const string Seed="Delta 42", Edit="Friday meeting", Revision="周一早会";
    const string Lines=Seed+"\r\nK7\r\n\r\n", Appended=Lines+"Z9";
    static string EditorClass(string package) {return package=="system"?"RICHEDIT50W":"RichEditD2DPT";}
    const uint SystemOnly=0x800, LibraryDirectory=0x100;
    static string Caption(string key) { return "AirPilot native editor "+key; }
    static void Require(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException(message);
    }

    // WinVerifyTrust runs offline without UI. Check the embedded signer too.
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct TrustFile { public uint Size; public string Path; public IntPtr Handle,Subject; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct TrustCatalog
    {
        public uint Size,Version;
        public string Catalog,Tag,Member;
        public IntPtr File,Hash;
        public uint HashLength;
        public IntPtr Context,Admin;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct CatalogInfo
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Path;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public IntPtr Policy,Sip;
        public uint UI,Revocation,Choice;
        public IntPtr File;
        public uint Action;
        public IntPtr State,Url;
        public uint Flags,Context;
        public IntPtr Signature;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    static extern int WinVerifyTrust(IntPtr hwnd,ref Guid policy,ref TrustData data);
    [DllImport("wintrust.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern bool CryptCATAdminAcquireContext2(out IntPtr admin,IntPtr subsystem,string algorithm,IntPtr policy,uint flags);
    [DllImport("wintrust.dll")]
    static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin,IntPtr file,ref uint length,[Out]byte[] hash,uint flags);
    [DllImport("wintrust.dll")]
    static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin,byte[] hash,uint length,uint flags,IntPtr prior);
    [DllImport("wintrust.dll")]
    static extern bool CryptCATCatalogInfoFromContext(IntPtr context,ref CatalogInfo info,uint flags);
    [DllImport("wintrust.dll")]
    static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin,IntPtr context,uint flags);
    [DllImport("wintrust.dll")]
    static extern bool CryptCATAdminReleaseContext(IntPtr admin,uint flags);
    [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryEx(string path,IntPtr unused,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetModuleFileName(IntPtr module,StringBuilder name,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateWindowEx(int ex,string cls,string title,int style,int x,int y,int w,int h,
        IntPtr parent,IntPtr id,IntPtr instance,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd,StringBuilder name,int size);
    [DllImport("user32.dll",EntryPoint="GetClassLongPtrW")]
    static extern IntPtr ClassModule(IntPtr hwnd,int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool SetWindowText(IntPtr hwnd,string value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd,StringBuilder value,int count);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    static extern IntPtr RichMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);

    static void MicrosoftSignature<T>(T subject,uint choice,string signedPath) where T:struct
    {
        var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var trust=new TrustData { Size=(uint)Marshal.SizeOf(typeof(TrustData)),UI=2,Choice=choice,
            Flags=0x1000|0x10|0x2000,File=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(T))) };
        Marshal.StructureToPtr(subject,trust.File,false);
        try {
            int check=WinVerifyTrust(new IntPtr(-1),ref action,ref trust);
            Require(check==0,"Offline signature check failed: "+check.ToString("X8"));
            using(var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(signedPath)))
                Require(cert.GetNameInfo(X509NameType.SimpleName,false)==(choice==1?"Microsoft Corporation":"Microsoft Windows") &&
                    cert.GetNameInfo(X509NameType.SimpleName,true).StartsWith(choice==1?"Microsoft Code Signing PCA ":"Microsoft Windows Production PCA ",
                        StringComparison.Ordinal),"Unexpected DLL signer.");
        } finally { Marshal.DestroyStructure(trust.File,typeof(T)); Marshal.FreeHGlobal(trust.File); }
    }
    // The inbox DLL is catalog-signed. Verify the specific open file as a
    // member, not just the signature of a nearby catalog.
    static void SystemSignature(FileStream stream)
    {
        IntPtr admin,context=IntPtr.Zero;
        Require(CryptCATAdminAcquireContext2(out admin,IntPtr.Zero,"SHA256",IntPtr.Zero,0),"Cannot open catalog store.");
        try {
            var file=stream.SafeFileHandle.DangerousGetHandle();
            uint length=32;
            var hash=new byte[length];
            Require(CryptCATAdminCalcHashFromFileHandle2(admin,file,ref length,hash,0) && length==32,
                "Cannot calculate the system DLL catalog hash.");
            context=CryptCATAdminEnumCatalogFromHash(admin,hash,length,0,IntPtr.Zero);
            var info=new CatalogInfo {Size=(uint)Marshal.SizeOf(typeof(CatalogInfo))};
            Require(context!=IntPtr.Zero && CryptCATCatalogInfoFromContext(context,ref info,0),"Missing Windows catalog.");
            var item=new TrustCatalog {Size=(uint)Marshal.SizeOf(typeof(TrustCatalog)),Admin=admin,File=file,
                Member=stream.Name,Catalog=info.Path,Tag=BitConverter.ToString(hash).Replace("-",""),
                Hash=Marshal.AllocHGlobal(32),HashLength=length};
            try { Marshal.Copy(hash,0,item.Hash,32); MicrosoftSignature(item,2,info.Path); }
            finally { Marshal.FreeHGlobal(item.Hash); }
        } finally {
            if(context!=IntPtr.Zero)CryptCATAdminReleaseCatalogContext(admin,context,0);
            CryptCATAdminReleaseContext(admin,0);
        }
    }

    static string Package(string name)
    {
        if(name=="system")return Environment.SystemDirectory;
        Require(Regex.IsMatch(name,@"\AMicrosoft\.WindowsNotepad_[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+_x64__8wekyb3d8bbwe\z"),
            "Invalid package identity.");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
        var folder=Path.Combine(root,name,"Notepad");
        foreach(string path in new[]{root,Path.Combine(root,name),folder})
            Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"Redirected package directory.");
        return folder;
    }
    static IntPtr Library(string folder,string file)
    {
        string path=Path.Combine(folder,file);
        Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"Redirected library.");
        using(var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            if(file=="msftedit.dll")SystemSignature(stream);
            else MicrosoftSignature(new TrustFile {Size=(uint)Marshal.SizeOf(typeof(TrustFile)),Path=path},1,path);
            var module=LoadLibraryEx(path,IntPtr.Zero,SystemOnly|LibraryDirectory);
            int error=Marshal.GetLastWin32Error();
            if(module==IntPtr.Zero && error==5 && file!="msftedit.dll")
                throw new PackageUnavailable("Windows denied loading the package library "+file+" (5).");
            Require(module!=IntPtr.Zero,"Cannot load "+file+" ("+error+").");
            var actual=new StringBuilder(1024);
            Require(GetModuleFileName(module,actual,actual.Capacity)>0 &&
                string.Equals(actual.ToString(),path,StringComparison.OrdinalIgnoreCase),"Unexpected DLL location.");
            return module;
        }
    }

    sealed class PackageUnavailable : Exception
    {
        internal PackageUnavailable(string reason):base(reason) {}
    }

    sealed class Host : Form
    {
        protected override bool ShowWithoutActivation { get {return true;} }
        internal IntPtr Editor;
        int changes;
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x111 && m.LParam==Editor && Editor!=IntPtr.Zero &&
                ((m.WParam.ToInt64()>>16)&0xffff)==0x300)changes++; // EN_CHANGE
            base.WndProc(ref m);
        }
        internal void Report()
        {
            var value=new StringBuilder(128);
            GetWindowText(Editor,value,value.Capacity);
            string text=value.ToString();
            // Only known synthetic states are reported over the private pipe.
            string state=text==Seed?"seed":text==Edit?"edit":text==Revision?"revision":
                text==Lines?"lines":text==Appended?"appended":text==""?"empty":
                text=="External 73"?"drift":"other";
            Console.WriteLine(state+" "+changes);
        }
    }
    static int Child(string package,string key)
    {
        Require(Regex.IsMatch(key,@"\A[0-9a-f]{32}\z"),"Invalid fixture ID.");
        Require(SetDefaultDllDirectories(SystemOnly),"Restricted library search unavailable.");
        string folder=Package(package);
        string clsName=EditorClass(package);
        if(package!="system")Library(folder,"msptls.dll");
        var module=Library(folder,package=="system"?"msftedit.dll":"riched20.dll");
        Application.OleRequired();
        using(var form=new Host {Text=Caption(key),ClientSize=new Size(500,200),ShowInTaskbar=false,
            StartPosition=FormStartPosition.Manual,Left=30,Top=30,FormBorderStyle=FormBorderStyle.FixedToolWindow})
        using(var timeout=new System.Windows.Forms.Timer {Interval=30000}) {
            var hwnd=CreateWindowEx(0,clsName,"",0x50001044,8,8,form.ClientSize.Width-16,
                form.ClientSize.Height-16,form.Handle,new IntPtr(100),module,IntPtr.Zero);
            if(hwnd==IntPtr.Zero) {
                Console.WriteLine("SKIP Cannot instantiate "+clsName+" ("+Marshal.GetLastWin32Error()+").");
                return 0;
            }
            var cls=new StringBuilder(100);
            Require(GetClassName(hwnd,cls,cls.Capacity)>0 && cls.ToString().Equals(clsName,StringComparison.OrdinalIgnoreCase) &&
                ClassModule(hwnd,-16)==module,"Wrong RichEdit class or module.");
            Require(SetWindowText(hwnd,Seed),"Cannot initialize fixture.");
            form.Editor=hwnd;
            var mask=RichMessage(hwnd,0x043B,IntPtr.Zero,IntPtr.Zero); // EM_GETEVENTMASK
            RichMessage(hwnd,0x0445,IntPtr.Zero,new IntPtr(mask.ToInt64()|1)); // ENM_CHANGE
            timeout.Tick+=delegate { form.Close(); };
            timeout.Start();
            form.Shown+=delegate {
                Console.WriteLine("ready "+form.Handle.ToInt64()+" "+hwnd.ToInt64());
                new Thread(delegate() {
                    try {
                        while(true) {
                            string command=Console.ReadLine();
                            form.Invoke(new Action(delegate {
                                if(command=="drift")SetWindowText(hwnd,"External 73");
                                if(command=="lock" || command=="unlock")
                                    RichMessage(hwnd,0x00CF,command=="lock"?new IntPtr(1):IntPtr.Zero,IntPtr.Zero);
                                if(command=="state" || command=="drift" || command=="lock" || command=="unlock")form.Report();
                                else form.Close();
                            }));
                            if(command==null || command=="close")return;
                        }
                    } catch(InvalidOperationException) {}
                }) {IsBackground=true}.Start();
            };
            Application.Run(form);
        }
        return 0;
    }

    static string Read(Process child)
    {
        var line=child.StandardOutput.ReadLineAsync();
        Require(line.Wait(6000) && line.Result!=null,"Editor did not respond.");
        return line.Result;
    }
    static int State(Process child,string expected,string command="state")
    {
        child.StandardInput.WriteLine(command);
        string[] parts=Read(child).Split(' ');
        Require(parts.Length==2 && parts[0]==expected,"Unexpected native content, expected "+expected+".");
        return int.Parse(parts[1]);
    }
    static Shot Capture(Target target,IntPtr editor,string expected,CancellationToken token)
    {
        var shot=Desktop.Capture(target,false,token);
        var field=Local.Find(shot,"",true);
        if(shot.Jpeg!=null || shot.Target.Title!=target.Title || field==null ||
            !Desktop.LabEditor(shot,field,editor) || field.Value!=expected || field.ValueClipped)
            throw new InvalidOperationException("No verified editable body. UIA roles: "+
                string.Join(",",shot.Nodes.Select(n=>n.Role+(n.Editable?"+":"")))+
                ". Caption match="+(shot.Target.Title==target.Title)+", "+Desktop.LabFieldInfo(shot,field,editor,expected));
        return shot;
    }
    static Step Parse(Shot shot,string text,string value,Step prior=null)
    {
        var step=Local.Parse(shot,text,prior);
        Require(step!=null && step.Op=="set" && step.Text==value && Rules.Bound(shot,step)==Local.Find(shot,"",true),
            "Command did not bind to the body.");
        Rules.Validate(shot,step);
        return step;
    }
    static void Verify(Process child,Target target,IntPtr editor,CancellationToken token)
    {
        int start=State(child,"seed");
        var first=Capture(target,editor,Seed,token);
        var edit=Parse(first,"Type "+Edit,Edit);
        bool canceled=false;
        try { Desktop.Execute(first,edit,false,new CancellationToken(true)); }
        catch(OperationCanceledException) { canceled=true; }
        Require(canceled && State(child,"seed")==start,"Canceled write reached editor.");
        Console.WriteLine("OK preview and pre-canceled operation left the native body unchanged.");
        var receipt=Desktop.Execute(first,edit,false,token);
        int written=State(child,"edit");
        Require(receipt.Verified && written-start==1,"Unverified or duplicate replacement.");
        var next=Capture(target,editor,Edit,token);
        var follow=Parse(next,"改成"+Revision,Revision,Desktop.FollowUp(first,edit,receipt));
        receipt=Desktop.Execute(next,follow,false,token);
        int revised=State(child,"revision");
        Require(receipt.Verified && revised-written==1,"Unverified or duplicate follow-up.");
        Console.WriteLine("OK English replacement and Chinese follow-up, EN_CHANGE notifications {0}/{1}.",
            written-start,revised-written);
        var current=Capture(target,editor,Revision,token);
        foreach(var item in new[] {
            new {Op="set",Text=Lines,Expected=Lines,State="lines"},
            new {Op="append",Text="Z9",Expected=Appended,State="appended"},
            new {Op="set",Text="",Expected="",State="empty"},
            new {Op="append",Text=Seed,Expected=Seed,State="seed"}
        }) {
            var step=new Step{Op=item.Op,Text=item.Text,Id=Local.Find(current,"",true).Id};
            var result=Desktop.Execute(current,step,false,token);
            int notices=State(child,item.State);
            Require(result.Verified && notices-revised==1,"Readback or notification failure for "+item.State);
            Console.WriteLine("OK {0}, EN_CHANGE notifications {1}.",item.State,notices-revised);
            revised=notices;
            current=Capture(target,editor,item.Expected,token);
        }
        var denied=Parse(current,"Type Never apply","Never apply");
        Require(State(child,"seed","lock")==revised,"Read-only transition changed the text.");
        var locked=Desktop.Capture(target,false,token);
        Require(!locked.Nodes.Any(n=>n.Editable),"Read-only editor exposed as writable.");
        bool refused=false;
        try { Desktop.Execute(current,denied,false,token); }
        catch(InvalidOperationException) { refused=true; }
        Require(refused && State(child,"seed")==revised,"A read-only editor received a write.");
        Require(State(child,"seed","unlock")==revised,"Unlock changed the text.");
        Console.WriteLine("OK the read-only transition revoked the pending operation.");
        var stale=Capture(target,editor,Seed,token);
        var reject=Parse(stale,"Type Never apply","Never apply");
        int afterDrift=State(child,"drift","drift");
        refused=false;
        try { Desktop.Execute(stale,reject,false,token); }
        catch(InvalidOperationException) { refused=true; }
        Require(refused && State(child,"drift")==afterDrift,"Stale write reached editor.");
        var closing=Capture(target,editor,"External 73",token);
        var last=Parse(closing,"Type Never apply","Never apply");
        child.StandardInput.WriteLine("close");
        Require(child.WaitForExit(3000) && child.ExitCode==0,"Fixture did not close.");
        refused=false;
        try { Desktop.Execute(closing,last,false,token); }
        catch(InvalidOperationException) { refused=true; }
        Require(refused,"Closed target accepted.");
        Console.WriteLine("OK rejected stale and closed targets.");
    }

    static int Parent(string package)
    {
        string key=Guid.NewGuid().ToString("N");
        string binary=typeof(RichEditLab).Assembly.Location;
        using(var child=Process.Start(new ProcessStartInfo(binary,"--host "+package+" "+key) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            WorkingDirectory=Path.GetDirectoryName(binary) }))
        using(var stop=new CancellationTokenSource(20000)) {
            try {
                string ready=Read(child);
                if(ready.StartsWith("SKIP ")) { Console.WriteLine(ready);return 0; }
                if(ready.StartsWith("FAIL "))throw new InvalidOperationException(ready.Substring(5));
                var parts=ready.Split(' ');
                Require(parts.Length==3 && parts[0]=="ready","Unexpected fixture startup.");
                var target=new Target {Pid=child.Id,Born=child.StartTime.ToUniversalTime().Ticks,
                    Handle=long.Parse(parts[1]),Name=child.ProcessName,Title=Caption(key)};
                var editor=new IntPtr(long.Parse(parts[2]));
                Require(Desktop.Current(target),"Child window identity mismatch.");
                var work=Task.Run(()=>Verify(child,target,editor,stop.Token));
                Require(work.Wait(22000),"Timed out while inspecting the dedicated control.");
                Console.WriteLine("PASS "+EditorClass(package)+" only. Notepad was not launched.");
                return 0;
            } finally {
                stop.Cancel();
                if(!child.HasExited) {
                    try { child.StandardInput.WriteLine("close"); } catch(IOException) {}
                    if(!child.WaitForExit(1500)) { child.Kill(); child.WaitForExit(2000); }
                }
            }
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool host=args.Length==3 && args[0]=="--host";
        try {
            if(args.Length==1 && args[0]=="--verify-system") {
                Require(SetDefaultDllDirectories(SystemOnly),"Restricted library search unavailable.");
                using(var file=File.OpenRead(Path.Combine(Environment.SystemDirectory,"msftedit.dll")))SystemSignature(file);
                Console.WriteLine("OK offline Windows catalog membership and signer. No control loaded.");
                return 0;
            }
            if(host)return Child(args[1],args[2]);
            Require(args.Length==2 && args[0]=="--run","Run tests/RichEditLab.ps1.");
            Package(args[1]);
            return Parent(args[1]);
        } catch(PackageUnavailable unavailable) {
            Console.WriteLine("SKIP "+unavailable.Message);
            return 0;
        } catch(Exception error) {
            Console.WriteLine("FAIL "+error.GetBaseException().Message);
            return 1;
        }
    }
}
