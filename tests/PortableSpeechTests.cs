// Optional real-worker check with verified, local model files and synthetic
// PCM only. No account settings, desktop, microphone, or network requests.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using AirPilot;

internal static partial class PortableSpeechTests
{
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new InvalidOperationException(reason);
    }

    // Fail before launching an old desktop binary that would ignore the
    // worker argument and open the ordinary UI or signal an existing instance.
    static void CheckEntry(string exe)
    {
        var image=Assembly.ReflectionOnlyLoadFrom(exe);
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        var type=image.GetType("AirPilot.PortableSpeech");
        var argument=type==null?null:type.GetField("WorkerArgument",flags);
        var run=type==null?null:type.GetMethod("RunWorker",flags);
        Check(argument!=null && argument.IsLiteral && (string)argument.GetRawConstantValue()==PortableSpeech.WorkerArgument &&
            run!=null && image.EntryPoint!=null,"Rebuild AirPilot with the private speech worker.");
        // The entry point also declares WPF locals. Resolve their framework
        // metadata without loading the desktop assembly for execution.
        ResolveEventHandler resolve=(sender,args)=>Assembly.ReflectionOnlyLoad(args.Name);
        AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve+=resolve;
        byte[] code;
        try { code=image.EntryPoint.GetMethodBody().GetILAsByteArray(); }
        finally { AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve-=resolve; }
        Check(Enumerable.Range(0,code.Length-4).Any(i=>code[i]==0x28 &&
            BitConverter.ToInt32(code,i+1)==run.MetadataToken),"Missing speech worker entry point.");
    }

    static byte[] Synthesize(string locale,string text,bool command=false)
    {
        using(var audio=new MemoryStream())
        using(var voice=new SpeechSynthesizer()) {
            voice.SetOutputToAudioStream(audio,new SpeechAudioFormatInfo(16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
            var selected=voice.GetInstalledVoices().FirstOrDefault(v=>v.Enabled && v.VoiceInfo.Culture.Name==locale);
            Check(selected!=null,"Missing Windows synthesis voice for "+locale);
            voice.SelectVoice(selected.VoiceInfo.Name);
            if(!command)audio.Write(new byte[4800],0,4800);
            voice.Speak(text);
            voice.SetOutputToNull();
            int tail=command?32000:20800;
            audio.Write(new byte[tail],0,tail);
            return audio.ToArray();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicInfo { internal IntPtr Exit,Peb,Affinity,Priority,Pid,Parent; }
    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process,int kind,out BasicInfo info,int size,out int returned);
    [StructLayout(LayoutKind.Sequential)]
    struct Counters { internal ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes; }
    [DllImport("kernel32.dll")]
    static extern bool GetProcessIoCounters(IntPtr process,out Counters counters);
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table,ref int length,bool sort,int family,int kind,int reserved);
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable(IntPtr table,ref int length,bool sort,int family,int kind,int reserved);

    static void CheckChild(Process worker,string app)
    {
        BasicInfo info;
        int returned,size=Marshal.SizeOf(typeof(BasicInfo));
        using(var self=Process.GetCurrentProcess())
            Check(!worker.HasExited && NtQueryInformationProcess(worker.Handle,0,out info,size,out returned)==0 &&
                returned==size && info.Parent.ToInt64()==self.Id && info.Pid.ToInt64()==worker.Id &&
                string.Equals(worker.MainModule.FileName,app,StringComparison.OrdinalIgnoreCase),
                "Not the directly owned release worker.");
    }

    // Check PID ownership, not the availability of one particular port.
    // TCP_TABLE_OWNER_PID_LISTENER and UDP_TABLE_OWNER_PID, IPv4 and IPv6.
    static void NoListener(Process worker)
    {
        Check(!worker.HasExited,"Worker exited before the socket check.");
        foreach(bool tcp in new[]{true,false})
        foreach(int family in new[]{2,23}) {
            int row=tcp?(family==2?24:56):(family==2?12:28);
            int length=16384;
            for(int attempt=0;;attempt++) {
                Check(attempt<5 && length>=4 && length<=16*1024*1024,"Cannot inspect listener table.");
                var table=Marshal.AllocHGlobal(length);
                try {
                    uint code=tcp?GetExtendedTcpTable(table,ref length,false,family,3,0):
                        GetExtendedUdpTable(table,ref length,false,family,1,0);
                    if(code==122)continue;
                    Check(code==0,"Listener query failed.");
                    int count=Marshal.ReadInt32(table);
                    Check(count>=0 && count<=(length-4)/row,"Invalid listener table.");
                    for(int i=0;i<count;i++)
                        Check(Marshal.ReadInt32(table,(i+1)*row)!=worker.Id,"Speech worker opened a listening socket.");
                    break;
                } finally { Marshal.FreeHGlobal(table); }
            }
        }
    }

    static void Recognize(PortableSpeech client,byte[] pcm,string language,string expected)
    {
        var original=(byte[])pcm.Clone();
        var result=client.Transcribe(pcm,language,CancellationToken.None);
        Check(original.SequenceEqual(pcm),"The supplied PCM was modified.");
        Check(result!=null && !result.Any(char.IsControl) &&
            string.Equals(result.Trim().TrimEnd('.','。'),expected,StringComparison.OrdinalIgnoreCase),
            "The synthetic "+language+" phrase was not recognized.");
    }

    static ulong Received(Process worker)
    {
        Counters counters;
        Check(GetProcessIoCounters(worker.Handle,out counters),"Missing worker I/O counters.");
        return counters.ReadBytes;
    }

    static void CancelDuringDecode(PortableSpeech client,Process worker,byte[] zh,byte[] en)
    {
        var longer=Enumerable.Repeat(zh,5).SelectMany(part=>part).ToArray();
        using(var stop=new CancellationTokenSource()) {
            ulong expected=Received(worker)+(ulong)longer.Length;
            var request=Task.Run(()=>{
                try { client.Transcribe(longer,"zh-CN",stop.Token);return false; }
                catch(OperationCanceledException e) { return e.CancellationToken==stop.Token; }
            });
            // Cancel only once the real worker has consumed the PCM. No
            // sleeps calibrated to this machine's model-loading speed.
            var timer=Stopwatch.StartNew();
            while(!request.IsCompleted && Received(worker)<expected && timer.ElapsedMilliseconds<10000)
                Thread.Sleep(2);
            bool inFlight=Received(worker)>=expected && !request.IsCompleted;
            stop.Cancel();
            Check(inFlight,"Did not observe an in-flight decode to cancel.");
            // Queue different audio immediately. Neither a stale response nor
            // silently creating another decoder should satisfy this check.
            Recognize(client,en,"en-US","Highlight Notes");
            Check(request.Wait(5000) && request.Result && !worker.HasExited && worker.Id==client.ProcessId,
                "Cancellation leaked a reply or replaced the worker.");
        }
    }

    static void Exercise(string app,string pack,byte[] zh,byte[] en,bool terminate)
    {
        Console.WriteLine("Exercise worker, simulate exit="+terminate);
        using(var client=new PortableSpeech(pack,CancellationToken.None,app))
        using(var worker=Process.GetProcessById(client.ProcessId)) {
            CheckChild(worker,app);
            Check(client.Available,"New worker already stopped.");
            NoListener(worker);
            Recognize(client,zh,"zh-CN","点击保存");
            if(!terminate) {
                Recognize(client,en,"en-US","Highlight Notes");
                CancelDuringDecode(client,worker,zh,en);
                NoListener(worker);
                bool locked=false;
                try { using(File.Open(Path.Combine(pack,"tokens.txt"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){} }
                catch(IOException) { locked=true; }
                Check(locked,"Worker did not pin the verified assets.");
            } else {
                // The handle remains open. Never kill by name or by an
                // unverified PID, even if a stale build supplied the ID.
                CheckChild(worker,app);
                worker.Kill();
                Check(worker.WaitForExit(5000),"Could not simulate an unexpected worker exit.");
                bool refused=false;
                try { client.Transcribe(en,"en-US",CancellationToken.None); }
                catch(InvalidOperationException) { refused=true; }
                Check(refused && !client.Available && client.ProcessId==worker.Id,"Dead worker silently fell back or restarted.");
            }
            client.Dispose();
            Check(worker.WaitForExit(5000),"Owned worker remained after disposal.");
        }
    }

    static void RejectCorruption(string app,string pack)
    {
        // Same length, invalid digest. Touch only the copy under this test's
        // GUID directory, never the source cache or a user's installed pack.
        string file=Path.Combine(pack,"tokens.txt");
        var original=File.ReadAllBytes(file);
        var damaged=(byte[])original.Clone();
        damaged[damaged.Length/2]^=1;
        try {
            File.WriteAllBytes(file,damaged);
            bool rejected=false;
            try { using(var client=new PortableSpeech(pack,CancellationToken.None,app)){} }
            catch(InvalidOperationException) { rejected=true; }
            Check(rejected,"The worker opened a corrupt package.");
        } finally { File.WriteAllBytes(file,original); }
    }

    static int Main(string[] args)
    {
        try { Run(args);return 0; }
        catch(Exception ex) {
            for(var detail=ex;detail!=null;detail=detail.InnerException)
                Console.Error.WriteLine(detail.GetType().Name+": "+detail.Message);
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    static void CheckGreeting()
    {
        byte[] bom={0xef,0xbb,0xbf};
        byte[] header=BitConverter.GetBytes(0x41505332);
        var cases=new[]{new byte[0],bom,new byte[]{0xef},new byte[]{0xef,0xbb,0xbe},
            new byte[]{0,0},bom.Concat(bom).ToArray()};
        foreach(byte[] prefix in cases)
        using(var reader=new BinaryReader(new MemoryStream(prefix.Concat(header).Concat(bom).ToArray()))) {
            bool valid=prefix.Length==0 || prefix.SequenceEqual(bom);
            Check(PortableSpeech.ReadGreeting(reader)==valid,"Unexpected binary speech worker greeting.");
            if(valid)Check(reader.ReadBytes(3).SequenceEqual(bom),"Greeting consumed payload bytes.");
        }
    }

    static void Run(string[] args)
    {
        CheckGreeting();
        Check(args.Length==3 && IntPtr.Size==8,"Expected app, cache and fresh test directory.");
        string source=Path.GetFullPath(args[1]),root=Path.GetFullPath(args[2]);
        Guid run;
        Check(Directory.Exists(source) && Guid.TryParseExact(Path.GetFileName(root),"N",out run) &&
            Path.GetDirectoryName(root)==Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) &&
            Directory.GetFileSystemEntries(root).Length==0,"Expected a fresh local test directory.");
#if !COMMAND_THREAD_STUDY
        string app=Path.GetFullPath(args[0]);
        CheckEntry(app);
#endif
        string pack=Path.Combine(root,"便携 speech");
        string temp=Directory.CreateDirectory(Path.Combine(root,"tmp")).FullName;
        Environment.SetEnvironmentVariable("TEMP",temp);
        Environment.SetEnvironmentVariable("TMP",temp);
#if !COMMAND_NOISE_STUDY
        var zh=Synthesize("zh-CN","点击保存");
        var en=Synthesize("en-US","Highlight Notes");
#endif
        int progress=-1;
        SpeechPack.Prepare(pack,source,CancellationToken.None,p=>{
            Check(p>=progress && p<=100,"Invalid preparation progress.");
            progress=p;
        });
        Check(progress==100 && SpeechPack.Present(pack),"Speech package import did not complete.");
        var files=new[]{"LICENSE","model.int8.onnx","onnxruntime.dll","sherpa-onnx-c-api.dll","tokens.txt"};
        Check(Directory.GetFileSystemEntries(pack).Select(Path.GetFileName).OrderBy(n=>n,StringComparer.Ordinal)
            .SequenceEqual(files),"Unexpected package contents.");
#if COMMAND_THREAD_STUDY
        RunThreadStudy(pack);
#elif COMMAND_DRAFT_STUDY
        RunDraftStudy(app,pack);
#elif COMMAND_NOISE_STUDY
        RunNoiseStudy(app,pack);
#else
        RejectCorruption(app,pack);
        int changes=0;
        using(var watch=new FileSystemWatcher(root)) {
            watch.IncludeSubdirectories=true;
            watch.NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size;
            watch.Created+=delegate { Interlocked.Increment(ref changes); };
            watch.Deleted+=delegate { Interlocked.Increment(ref changes); };
            watch.Changed+=delegate { Interlocked.Increment(ref changes); };
            watch.Renamed+=delegate { Interlocked.Increment(ref changes); };
            watch.Error+=delegate { Interlocked.Increment(ref changes); };
            watch.EnableRaisingEvents=true;
            Exercise(app,pack,zh,en,false);
            // Reuse must still succeed with an absent local import source.
            // Passing null would allow HTTP. No call in this test does so.
            SpeechPack.Prepare(pack,Path.Combine(root,"absent"),CancellationToken.None,null);
            Exercise(app,pack,zh,en,true);
            Thread.Sleep(150);
            Check(Volatile.Read(ref changes)==0 && Directory.GetFileSystemEntries(temp).Length==0 &&
                Directory.GetFileSystemEntries(root).Length==2,"File activity under the scratch pack or worker TEMP.");
        }
        using(SpeechPack.VerifyAndLock(pack,CancellationToken.None)){}
        Console.WriteLine("PASS packaged CPU worker: zh/en, cancellation and reuse, pinned assets, "+
            "tamper refusal, no fallback, process exit, no listening sockets or scratch/TEMP writes observed.");
#endif
    }
}
