using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AirPilot
{
    // The portable worker needs only the two CPU libraries. Never install a
    // wheel, extract paths supplied by an archive, or run downloaded scripts.
    internal static class SpeechPack
    {
        const string ModelUrl="https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07/";
        const string WheelUrl="https://files.pythonhosted.org/packages/17/1c/c257f40d17c228c627961f7d65fbb2aa4397c7393cb6779b99eeb32f9947/";
        const int Block=128*1024;
        const string PackageName="sense-20240717-2.0.4";
        sealed class Asset
        {
            internal readonly string Name,Hash;
            internal readonly int Size;
            internal Asset(string name,int size,string hash) { Name=name;Size=size;Hash=hash; }
        }
        static readonly Asset[] Files={
            new Asset("LICENSE",71,"221c6df10b0931a5629adad671ea48fb7747e034c414b6d2bfa275bc3dd4ea17"),
            new Asset("tokens.txt",315894,"f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb731a31429a1dc"),
            new Asset("model.int8.onnx",239233841,"c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51"),
            new Asset("onnxruntime.dll",17799168,"7f66f939a881baf4f46a2216496798edf4a1429878b646d12674aa62f27d8a25"),
            new Asset("sherpa-onnx-c-api.dll",5864960,"ed3560d8abd22766f97c873c00e51701fa92be2a2b9a20646e21a8cde681fb6a")
        };
        static readonly Asset Wheel=new Asset("sherpa_onnx_core-2.0.4-py3-none-win_amd64.whl",18346926,
            "c4ae7a06bedc35b52f1278c2dbddd5d33758ae0573a11357bcf87577c8502574");

        internal static string DefaultDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AirPilot","Speech",PackageName); }
        }

        static string LocalPath(string directory)
        {
            if(string.IsNullOrEmpty(directory) || directory.Length<4 || directory[1]!=':' ||
               (directory[2]!='\\' && directory[2]!='/') || directory.IndexOf(':',2)>=0)
                throw new ArgumentException("Expected a local speech directory.");
            var path=Path.GetFullPath(directory).TrimEnd('\\');
            if(path.Length<4 || new DriveInfo(path.Substring(0,3)).DriveType==DriveType.Network)
                throw new IOException("Expected a local speech directory.");
            return path;
        }

        // Pin every path component against replacement. Inspect the opened
        // object itself, without following a junction or a file symlink.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,IntPtr security,
            FileMode mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateDirectoryW(string path,IntPtr security);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int info,out long attributes,int size);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int info,byte[] buffer,int size);

        static IOException FileError()
        {
            return new IOException("Could not access the speech package.",new Win32Exception(Marshal.GetLastWin32Error()));
        }
        // FileStandardInfo also detects hard links, which have no reparse flag.
        [StructLayout(LayoutKind.Sequential)]
        struct StandardInfo
        {
            public long AllocationSize,EndOfFile;
            public uint Links;
            public byte DeletePending,Directory;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int info,out StandardInfo attributes,int size);
        static void SingleFile(SafeFileHandle file)
        {
            StandardInfo info;
            if(!GetFileInformationByHandleEx(file,1,out info,Marshal.SizeOf(typeof(StandardInfo))))throw FileError();
            if(info.Links!=1 || info.DeletePending!=0 || info.Directory!=0)
                throw new IOException("Linked or unavailable speech package file.");
        }
        static SafeFileHandle Pin(string path,bool folder,bool staging=false,bool exclusive=false)
        {
            const uint OpenReparse=0x200000,BackupSemantics=0x2000000,ReadAttributes=0x80,Delete=0x10000;
            var h=CreateFileW(path,folder?ReadAttributes|(staging?Delete:0):0x80000000,
                exclusive?FileShare.None:FileShare.Read,IntPtr.Zero,FileMode.Open,
                OpenReparse|(folder?BackupSemantics:0),IntPtr.Zero);
            try {
                long flags;
                if(h.IsInvalid || !GetFileInformationByHandleEx(h,9,out flags,8))throw FileError(); // FileAttributeTagInfo
                var attr=(FileAttributes)flags;
                if((attr&FileAttributes.ReparsePoint)!=0 || folder!=((attr&FileAttributes.Directory)!=0))
                    throw new IOException("Unexpected link or file type in speech package.");
                if(exclusive)SingleFile(h);
                return h;
            } catch { h.Dispose();throw; }
        }
        static FileStream Open(string directory,Asset item,bool exclusive=false)
        {
            var h=Pin(Path.Combine(directory,item.Name),false,false,exclusive);
            try { return new FileStream(h,FileAccess.Read,Block,false); }
            catch { h.Dispose();throw; }
        }
        sealed class Lease : IDisposable
        {
            readonly Stack<IDisposable> locks=new Stack<IDisposable>();
            internal void Folders(string path,bool create)
            {
                var parent=Path.GetDirectoryName(path);
                if(parent!=null)Folders(parent,create);
                if(create && parent!=null && !CreateDirectoryW(path,IntPtr.Zero) && Marshal.GetLastWin32Error()!=183)
                    throw FileError();
                locks.Push(Pin(path,true));
            }
            internal void CheckFiles(string path,CancellationToken stop,Action<int> advance)
            {
                foreach(var item in Files) {
                    stop.ThrowIfCancellationRequested();
                    var file=Open(path,item);
                    locks.Push(file);
                    Check(file,item,stop,advance);
                }
                int count=0;
                foreach(string entry in Directory.EnumerateFileSystemEntries(path))
                    if(++count>Files.Length)throw new IOException("Unexpected files in the speech package.");
            }
            public void Dispose() { while(locks.Count>0)locks.Pop().Dispose(); }
        }

        internal static bool Present(string directory)
        {
            try {
                var path=LocalPath(directory);
                using(var lease=new Lease()) {
                    lease.Folders(path,false);
                    foreach(var item in Files)using(var file=Open(path,item))if(file.Length!=item.Size)return false;
                }
                return true;
            } catch(IOException) { return false; }
            catch(UnauthorizedAccessException) { return false; }
            catch(ArgumentException) { return false; }
            catch(NotSupportedException) { return false; }
        }
        internal static IDisposable VerifyAndLock(string directory,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var path=LocalPath(directory);
            var lease=new Lease();
            try {
                lease.Folders(path,false);
                lease.CheckFiles(path,stop,null);
                stop.ThrowIfCancellationRequested();
                return lease;
            } catch { lease.Dispose();throw; }
        }

        // Only an explicit user request reaches this path. An unreadable or busy
        // file is not evidence of corruption. Lock every member before checking
        // the first digest, including when a different member is missing.
        internal static string SetAside(string directory,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            string path=LocalPath(directory);
            string backup=path+".damaged-"+Guid.NewGuid().ToString("N");
            using(var parents=new Lease()) {
                parents.Folders(Path.GetDirectoryName(path),false);
                using(var folder=Pin(path,true,true)) {
                    var entries=new Dictionary<Asset,FileStream>();
                    try {
                        foreach(string entry in Directory.EnumerateFileSystemEntries(path)) {
                            stop.ThrowIfCancellationRequested();
                            var item=Array.Find(Files,f=>f.Name==Path.GetFileName(entry));
                            if(item==null || entries.ContainsKey(item))
                                throw new IOException("Unexpected entry in speech package.");
                            entries.Add(item,Open(path,item,true));
                        }
                        if(entries.Count==0 && Path.GetFileName(path)!=PackageName)
                            throw new IOException("Unrecognized empty directory.");
                        bool damaged=entries.Count!=Files.Length;
                        if(!damaged) {
                            foreach(var pair in entries) {
                                try { Check(pair.Value,pair.Key,stop,null); }
                                catch(InvalidDataException) { damaged=true;break; }
                            }
                            if(!damaged)throw new IOException("The speech package passed verification.");
                        }
                        // Names already opened cannot have been replaced. Refuse
                        // newly arrived entries or links while the digest ran.
                        foreach(var file in entries.Values)SingleFile(file.SafeFileHandle);
                        int count=0;
                        foreach(string entry in Directory.EnumerateFileSystemEntries(path))
                            if(++count>entries.Count)throw new IOException("The speech package changed.");
                        if(count!=entries.Count)throw new IOException("The speech package changed.");
                    } finally {
                        // Windows requires child handles to close for a directory
                        // rename. The parent chain and the directory stay pinned.
                        foreach(var file in entries.Values)file.Dispose();
                    }
                    stop.ThrowIfCancellationRequested();
                    Publish(folder,backup);
                    return backup;
                }
            }
        }
        static void Check(Stream file,Asset item,CancellationToken stop,Action<int> advance)
        {
            if(file.Length!=item.Size)throw new InvalidDataException("Unexpected file size: "+item.Name);
            using(var sha=SHA256.Create()) {
                var buffer=new byte[Block];
                for(;;) {
                    stop.ThrowIfCancellationRequested();
                    int n=file.Read(buffer,0,buffer.Length);
                    if(n==0)break;
                    sha.TransformBlock(buffer,0,n,null,0);
                    if(advance!=null)advance(n);
                }
                sha.TransformFinalBlock(buffer,0,0);
                if(!string.Equals(BitConverter.ToString(sha.Hash).Replace("-",""),item.Hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 mismatch: "+item.Name);
            }
        }
        static void Copy(Stream input,Stream output,Asset item,CancellationToken stop,Action<int> advance)
        {
            byte[] buffer=new byte[Block];
            int left=item.Size;
            for(;;) {
                stop.ThrowIfCancellationRequested();
                int n=input.Read(buffer,0,Math.Min(left+1,buffer.Length));
                if(n>left || (n==0 && left!=0))throw new InvalidDataException("Unexpected size: "+item.Name);
                if(n==0)return;
                output.Write(buffer,0,n);
                left-=n;
                advance(n);
            }
        }

        internal static bool TrustedDownload(Uri url)
        {
            if(url==null || !url.IsAbsoluteUri || url.Scheme!="https" || !url.IsDefaultPort ||
                url.UserInfo!="" || url.Fragment!="")return false;
            return url.Host=="files.pythonhosted.org" || url.Host=="huggingface.co" ||
                url.Host.EndsWith(".huggingface.co",StringComparison.OrdinalIgnoreCase) ||
                url.Host.EndsWith(".hf.co",StringComparison.OrdinalIgnoreCase);
        }
        static void Fetch(string source,Stream output,Asset item,CancellationToken stop,Action<int> advance)
        {
            if(source!=null) {
                using(var file=Open(source,item))Copy(file,output,item,stop,advance);
                return;
            }
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop))
            using(var http=new HttpClient(new HttpClientHandler {
                UseDefaultCredentials=false,Credentials=null,UseCookies=false,
                UseProxy=true,Proxy=WebRequest.GetSystemWebProxy(),
                SslProtocols=System.Security.Authentication.SslProtocols.Tls12,
                AutomaticDecompression=DecompressionMethods.None,AllowAutoRedirect=false
            })) {
                // Large models can take several minutes on a slow link.
                // Bound stalls and connect time separately from actual progress.
                http.Timeout=Timeout.InfiniteTimeSpan;
                var idle=TimeSpan.FromMinutes(2);
                timeout.CancelAfter(idle);
                var token=timeout.Token;
                var url=new Uri((item==Wheel?WheelUrl:ModelUrl)+item.Name);
                for(int redirects=0;redirects<=5 && TrustedDownload(url);redirects++) {
                    using(var reply=http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token).GetAwaiter().GetResult()) {
                        int code=(int)reply.StatusCode;
                        if(code==301 || code==302 || code==303 || code==307 || code==308) {
                            var next=reply.Headers.Location;
                            if(next==null)break;
                            url=new Uri(url,next);
                            continue;
                        }
                        var length=reply.Content.Headers.ContentLength;
                        if(code!=200 || (length.HasValue && length!=item.Size))
                            throw new IOException("Unexpected download response: "+item.Name);
                        using(token.Register(reply.Dispose))
                        using(var data=reply.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                            Copy(data,output,item,token,bytes=>{
                                timeout.CancelAfter(idle);
                                advance(bytes);
                            });
                        return;
                    }
                }
                throw new IOException("Unexpected speech download redirect.");
            }
        }
        // FileRenameInfo with ReplaceIfExists=false, addressed by the pinned
        // staging handle. There is no unlock/reopen gap and no cross-volume copy.
        static void Publish(SafeFileHandle staging,string destination)
        {
            var name=Encoding.Unicode.GetBytes(destination);
            int offset=2*IntPtr.Size;
            var info=new byte[offset+4+name.Length+2];
            BitConverter.GetBytes(name.Length).CopyTo(info,offset);
            name.CopyTo(info,offset+4);
            if(!SetFileInformationByHandle(staging,3,info,info.Length))throw FileError();
        }
        internal static void Prepare(string directory,string source,CancellationToken stop,Action<int> progress)
        {
            stop.ThrowIfCancellationRequested();
            string path=LocalPath(directory),parent=Path.GetDirectoryName(path);
            if(source!=null) {
                source=LocalPath(source);
                if(path.Equals(source,StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(source+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("The import cache must be read-only.");
            }
            if(progress!=null)progress(0);
            using(var lease=new Lease()) {
                stop.ThrowIfCancellationRequested();
                lease.Folders(parent,true);
                if(Directory.Exists(path)) {
                    using(VerifyAndLock(path,stop)) { }
                } else {
                    if(source!=null)lease.Folders(source,false);
                    string stage=Path.Combine(parent,".sense-"+Guid.NewGuid().ToString("N"));
                    if(!CreateDirectoryW(stage,IntPtr.Zero))throw FileError();
                    using(var handle=Pin(stage,true,true)) {
                        var created=new List<string>();
                        bool published=false;
                        try {
                            long done=0,total=Wheel.Size;
                            foreach(var item in Files)total+=2L*item.Size;
                            int last=0;
                            Action<int> advance=bytes=>{
                                done+=bytes;
                                int percent=(int)(99*done/total);
                                if(progress!=null && percent>last)progress(last=percent);
                            };
                            using(var wheel=new MemoryStream(Wheel.Size)) {
                                Fetch(source,wheel,Wheel,stop,advance);
                                wheel.Position=0;
                                Check(wheel,Wheel,stop,null);
                                wheel.Position=0;
                                using(var archive=new ZipArchive(wheel,ZipArchiveMode.Read)) {
                                    foreach(var item in Files) {
                                        stop.ThrowIfCancellationRequested();
                                        string file=Path.Combine(stage,item.Name);
                                        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                                            created.Add(file);
                                            if(item.Name.EndsWith(".dll",StringComparison.Ordinal)) {
                                                var entry=archive.GetEntry("sherpa_onnx/lib/"+item.Name);
                                                if(entry==null || entry.Length!=item.Size)throw new InvalidDataException("Missing runtime.");
                                                using(var data=entry.Open())Copy(data,output,item,stop,advance);
                                            } else Fetch(source,output,item,stop,advance);
                                        }
                                    }
                                }
                            }
                            // Windows requires closing child handles for a directory
                            // rename. The worker locks and hashes its own inputs again.
                            using(var check=new Lease())check.CheckFiles(stage,stop,advance);
                            stop.ThrowIfCancellationRequested();
                            Publish(handle,path);
                            published=true;
                        } catch { stop.ThrowIfCancellationRequested();throw; }
                        finally {
                            if(!published) {
                                foreach(var file in created) {
                                    try { File.Delete(file); }
                                    catch(IOException) { }
                                    catch(UnauthorizedAccessException) { }
                                }
                                // FileDispositionInfo: only our still-pinned, empty
                                // staging directory can be removed, never its parent.
                                SetFileInformationByHandle(handle,4,BitConverter.GetBytes(1),4);
                            }
                        }
                    }
                }
            }
            if(progress!=null)progress(100);
        }
    }
}
