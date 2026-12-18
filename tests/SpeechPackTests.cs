// Offline only. Compile together with src/Portable/SpeechPack.cs into
// .build/portable-pack-tests. Never consult or prepare the user's speech cache.
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using AirPilot;

internal static class SpeechPackTests
{
    const string Wheel="sherpa_onnx_core-2.0.4-py3-none-win_amd64.whl";
    static int checks;
    static void Check(bool ok,string name)
    {
        if(!ok)throw new Exception(name);
        checks++;
    }
    static void Reject(Action action,string name)
    {
        try { action(); }
        catch(IOException) { checks++;return; }
        catch(InvalidDataException) { checks++;return; }
        catch(UnauthorizedAccessException) { checks++;return; }
        throw new Exception(name);
    }
    static void Cancel(Action action)
    {
        try { action(); }
        catch(OperationCanceledException) { checks++;return; }
        throw new Exception("Cancellation ignored.");
    }
    static void Flip(string file)
    {
        using(var stream=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
            int b=stream.ReadByte();
            stream.Position=0;
            stream.WriteByte((byte)(b^1));
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLinkW(string link,string target,IntPtr security);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.U1)]
    static extern bool CreateSymbolicLinkW(string link,string target,int flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,IntPtr security,
        FileMode mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle path,uint operation,byte[] buffer,int length,
        IntPtr output,int outputSize,out int returned,IntPtr overlapped);

    // Local NTFS junction in the scratch tree. Directory symlinks may require
    // a privilege unavailable to standard users on a non-developer machine.
    static void CheckJunction(string parent,string target)
    {
        string link=Directory.CreateDirectory(Path.Combine(parent,"junction")).FullName;
        try {
            byte[] substitute=Encoding.Unicode.GetBytes(@"\??\"+target);
            byte[] print=Encoding.Unicode.GetBytes(target);
            byte[] data=new byte[20+substitute.Length+print.Length];
            BitConverter.GetBytes(0xA0000003u).CopyTo(data,0);
            BitConverter.GetBytes((ushort)(data.Length-8)).CopyTo(data,4);
            BitConverter.GetBytes((ushort)substitute.Length).CopyTo(data,10);
            BitConverter.GetBytes((ushort)(substitute.Length+2)).CopyTo(data,12);
            BitConverter.GetBytes((ushort)print.Length).CopyTo(data,14);
            substitute.CopyTo(data,16);print.CopyTo(data,18+substitute.Length);
            int returned;
            using(var h=CreateFileW(link,0x40000000,FileShare.None,IntPtr.Zero,FileMode.Open,0x02200000,IntPtr.Zero))
                Check(!h.IsInvalid && DeviceIoControl(h,0x900A4,data,data.Length,IntPtr.Zero,0,out returned,IntPtr.Zero),
                    "Could not create scratch junction.");
            Check(File.Exists(Path.Combine(link,"tokens.txt")),"Invalid junction fixture.");
            Reject(()=>SpeechPack.SetAside(link,CancellationToken.None),"Moved a junction.");
            Check(Directory.Exists(target) && Directory.Exists(link),"Changed the junction.");
        } finally { Directory.Delete(link,false); }
    }

    static void Recovery(string target)
    {
        string parent=Path.GetDirectoryName(target);
        string license=Path.Combine(target,"LICENSE"),tokens=Path.Combine(target,"tokens.txt");
        var none=CancellationToken.None;
        Reject(()=>SpeechPack.SetAside(target,none),"Moved a valid package.");
        using(SpeechPack.VerifyAndLock(target,none))
            Reject(()=>SpeechPack.SetAside(target,none),"Moved a leased package.");
        Flip(license);
        byte[] damaged=File.ReadAllBytes(license);
        using(var cancel=new CancellationTokenSource()) {
            cancel.Cancel();
            Cancel(()=>SpeechPack.SetAside(target,cancel.Token));
        }
        using(File.Open(tokens,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            Reject(()=>SpeechPack.SetAside(target,none),"Moved a damaged package with a shared reader.");
        Check(File.ReadAllBytes(license).SequenceEqual(damaged),"Edited corrupt bytes on refusal.");
        string marker=Path.Combine(target,"foreign.txt");
        File.WriteAllText(marker,"keep");
        Reject(()=>SpeechPack.SetAside(target,none),"Moved foreign content.");
        Check(File.ReadAllText(marker)=="keep","Changed foreign content.");
        File.Delete(marker);
        Directory.CreateDirectory(marker);
        Reject(()=>SpeechPack.SetAside(target,none),"Moved an extra directory.");
        Directory.Delete(marker);
        string external=Path.Combine(parent,"test-link");
        Check(CreateHardLinkW(external,tokens,IntPtr.Zero),"Could not create the local hard-link fixture.");
        Reject(()=>SpeechPack.SetAside(target,none),"Moved a hard-linked member.");
        File.Delete(external);
        CheckJunction(parent,target);
        if(CreateSymbolicLinkW(external,target,3)) {
            try { Reject(()=>SpeechPack.SetAside(external,none),"Moved a directory symlink."); }
            finally { Directory.Delete(external); }
            File.Move(license,external);
            Check(CreateSymbolicLinkW(license,external,2),"Could not create the local file symlink.");
            try { Reject(()=>SpeechPack.SetAside(target,none),"Moved a linked license."); }
            finally { File.Delete(license);File.Move(external,license); }
        } else Console.WriteLine("SKIP symlink creation unavailable ({0}).",Marshal.GetLastWin32Error());

        string saved=SpeechPack.SetAside(target,none);
        Check(Path.GetDirectoryName(saved)==parent && !Directory.Exists(target) && Directory.GetFiles(saved).Length==5 &&
            File.ReadAllBytes(Path.Combine(saved,"LICENSE")).SequenceEqual(damaged),"Corrupt package was not preserved.");
        Reject(()=>SpeechPack.SetAside(target,none),"Moved missing package.");
        Directory.Move(saved,target);
        Flip(license);
        using(SpeechPack.VerifyAndLock(target,none)) { }
    }
    static void Run(string root,string source)
    {
        foreach(var url in new[]{"https://huggingface.co/path","https://cas-bridge.xethub.hf.co/asset?signed=1",
            "https://files.pythonhosted.org/packages/runtime.whl"})
            Check(SpeechPack.TrustedDownload(new Uri(url)),"Unexpected origin refusal.");
        foreach(var url in new[]{"http://huggingface.co/", "https://user@huggingface.co/",
            "https://huggingface.co.invalid/", "https://127.0.0.1/", "https://huggingface.co:4999/",
            "file:///C:/asset", "https://files.pythonhosted.org.invalid/"})
            Check(!SpeechPack.TrustedDownload(new Uri(url)),"Unsafe redirect accepted.");
        var target=Path.Combine(root,"speech","pack");
        var parent=Path.GetDirectoryName(target);
        var none=CancellationToken.None;
        Check(!SpeechPack.Present(target) && !Directory.Exists(parent),"Unexpected initial package.");
        using(var cancel=new CancellationTokenSource()) {
            cancel.Cancel();
            Cancel(()=>SpeechPack.Prepare(target,source,cancel.Token,null));
            Cancel(()=>SpeechPack.VerifyAndLock(target,cancel.Token).Dispose());
            Check(!Directory.Exists(parent),"Created directories after cancellation.");
        }
        var incomplete=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;
        Reject(()=>SpeechPack.Prepare(target,incomplete,none,null),"Missing wheel accepted.");
        string damaged=Path.Combine(incomplete,Wheel);
        File.Copy(Path.Combine(source,Wheel),damaged);
        Flip(damaged);
        try {
            SpeechPack.Prepare(target,incomplete,none,null);
            throw new Exception("Unverified wheel accepted.");
        } catch(InvalidDataException e) {
            Check(e.Message.Contains("SHA-256") && e.Message.Contains(Wheel),"Wheel opened before verification.");
        }
        Check(!Directory.EnumerateFileSystemEntries(parent).Any(),"Failed import left a staging directory.");
        foreach(int limit in new[]{3,30,90,99})using(var cancel=new CancellationTokenSource()) {
            Cancel(()=>SpeechPack.Prepare(target,source,cancel.Token,p=>{if(p>=limit)cancel.Cancel();}));
            Check(!Directory.EnumerateFileSystemEntries(parent).Any(),"Cancellation published partial data.");
        }
        string marker=Path.Combine(target,"other.txt");
        bool collision=false;
        Reject(()=>SpeechPack.Prepare(target,source,none,p=>{
            if(p==99) { Directory.CreateDirectory(target);File.WriteAllText(marker,"keep");collision=true; }
        }),"Overwrote a concurrent destination.");
        Check(collision && File.ReadAllText(marker)=="keep" && Directory.GetFiles(target).Length==1 &&
            Directory.EnumerateFileSystemEntries(parent).Count()==1,"Changed an unrelated file.");
        Reject(()=>SpeechPack.Prepare(target,source,none,null),"Replaced an existing folder.");
        File.Delete(marker);Directory.Delete(target);

        int previous=-1;
        SpeechPack.Prepare(target,source,none,p=>{
            if(p<=previous || p>100 || Directory.Exists(target)!=(p==100))throw new Exception("Publication or progress.");
            if(p==3) {
                string stage=Directory.GetDirectories(parent).Single();
                Reject(()=>Directory.Move(stage,target+".replaced"),"Staging directory could be redirected.");
            }
            previous=p;
        });
        Check(previous==100 && SpeechPack.Present(target),"Package missing.");
        string[] names={"tokens.txt","LICENSE","model.int8.onnx","onnxruntime.dll","sherpa-onnx-c-api.dll"};
        Check(Directory.GetFileSystemEntries(target).Length==names.Length,"Not a minimal package.");
        SpeechPack.Prepare(target,source,none,null);
        File.WriteAllText(marker,"keep");
        Reject(()=>SpeechPack.VerifyAndLock(target,none).Dispose(),"Foreign file in runtime directory.");
        Check(File.ReadAllText(marker)=="keep","Changed an unrelated file during verification.");
        File.Delete(marker);
        using(var first=SpeechPack.VerifyAndLock(target,none))
        using(var second=SpeechPack.VerifyAndLock(target,none)) {
            foreach(var name in names) {
                string path=Path.Combine(target,name);
                using(var read=File.OpenRead(path))Check(read.Length>0,"Read sharing blocked.");
                Reject(()=>File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite).Dispose(),"Unlocked write.");
                Reject(()=>File.Delete(path),"Unlocked delete.");
            }
            Reject(()=>Directory.Move(target,target+".moved"),"Directory replacement not locked.");
        }
        foreach(var name in names) {
            string path=Path.Combine(target,name);
            Flip(path);
            Check(SpeechPack.Present(target),"Cheap presence check read the contents.");
            Reject(()=>SpeechPack.VerifyAndLock(target,none).Dispose(),"Accepted altered "+name);
            Flip(path);
        }
        Recovery(target);
        string license=Path.Combine(target,"LICENSE");
        File.WriteAllText(license,"short");
        Check(!SpeechPack.Present(target),"Wrong length accepted.");
        Reject(()=>SpeechPack.Prepare(target,source,none,null),"Overwrote a modified license.");
        Check(File.ReadAllText(license)=="short","A user edit was lost.");
        File.Delete(license);
        Check(!SpeechPack.Present(target),"Missing license accepted.");
        Directory.CreateDirectory(license);
        Reject(()=>SpeechPack.SetAside(target,none),"A folder with an expected file name passed.");
        Directory.Delete(license);
        using(File.OpenRead(Path.Combine(target,"tokens.txt")))
            Reject(()=>SpeechPack.SetAside(target,none),"Moved a busy partial package.");
        string partial=SpeechPack.SetAside(target,none);
        Check(!Directory.Exists(target) && Path.GetDirectoryName(partial)==parent && Directory.GetFiles(partial).Length==4,
            "Did not preserve an incomplete package.");
        Directory.CreateDirectory(target);
        Reject(()=>SpeechPack.SetAside(target,none),"Moved an arbitrary empty directory.");
        string empty=Directory.CreateDirectory(Path.Combine(parent,"sense-20240717-2.0.4")).FullName;
        string moved=SpeechPack.SetAside(empty,none);
        Check(Directory.Exists(moved) && !Directory.Exists(empty) && Directory.GetFiles(partial).Length==4,
            "Moving the empty version cache changed another backup.");
    }
    static int Main()
    {
        var here=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        if((here.Name!="portable-pack-tests" && here.Name!="portable-pack-tests-recovery") || here.Parent.Name!=".build" ||
            (here.Attributes&FileAttributes.ReparsePoint)!=0 || (here.Parent.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new Exception("Expected a private .build/portable-pack-tests output.");
        string source=Path.Combine(here.Parent.FullName,"sense");
        string root=Path.Combine(here.FullName,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            Run(root,source);
            Console.WriteLine("PASS SpeechPack offline checks={0}",checks);return 0;
        } catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        finally { Directory.Delete(root,true); }
    }
}
